using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>
/// Compress PDF (decisions for review, Q70). Always: every stream that general-purpose filters can
/// undo is packed again with Flate at its smallest, kept only when that is smaller; embedded page
/// thumbnails, which viewers make for themselves, are dropped; objects nothing uses are left out;
/// and objects go into compressed object streams, except in a document that says it is PDF/A-1,
/// which does not allow them. With a strength that changes pictures, a picture sharper than the
/// strength's pixels an inch at the size of the document's largest page is resampled to that and
/// stored as a JPEG, kept only when smaller. Only pictures that are safe to change are touched: 8
/// bits a component, gray or RGB (device or ICC-based, which is kept), no decode array, colour-key
/// mask or matte, stored raw, with general-purpose filters or as a JPEG. Nothing else on the pages
/// changes. Encryption and permissions are kept.
/// </summary>
public static partial class QpdfCompress
{
    private const long MaxPixels = 100_000_000;
    private static readonly string[] GeneralFilters = ["/FlateDecode", "/LZWDecode", "/ASCII85Decode", "/ASCIIHexDecode"];

    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions do not allow changing it, and its owner password was not given.</exception>
    public static CompressionResult Compress(PageSource source, CompressionStrength strength, IPictureRecoder? recoder)
    {
        using QpdfEdit edit = QpdfEdit.Open(source.Pdf, source.Password);
        if (!edit.AllowsOtherChanges && !source.OwnerAccess)
        {
            throw new DocumentChangeNotAllowedException();
        }

        edit.PushInheritedPageAttributes();
        double longestInches = LongestPageSide(edit) / 72;
        int? ppi = recoder is null ? null : CompressionSettings.PixelsPerInch(strength);
        int quality = CompressionSettings.JpegQuality(strength);
        bool recompressPhotos = CompressionSettings.RecompressPhotos(strength);

        // Thumbnails first, so they are not packed only to be left out.
        for (int i = 0; i < edit.PageCount; i++)
        {
            QpdfObject page = edit.Page(i);
            if (edit.Has(page, "/Thumb"))
            {
                edit.Remove(page, "/Thumb");
            }
        }

        int pictures = 0, streams = 0;
        foreach (QpdfObject stream in edit.AllObjects().Where(edit.IsStream).ToList())
        {
            QpdfObject dictionary = edit.StreamDictionary(stream);
            string? type = edit.NameValue(edit.Get(dictionary, "/Type"));
            if (type is "/XRef" or "/ObjStm" or "/Metadata")
            {
                // Cross-reference and object streams are written afresh; XMP metadata stays
                // readable as it is, as PDF/A asks.
                continue;
            }

            if (ppi is int target && edit.NameValue(edit.Get(dictionary, "/Subtype")) == "/Image"
                && TryPicture(edit, stream, dictionary, target * longestInches, quality, recompressPhotos, recoder!))
            {
                pictures++;
            }
            else if (TryPack(edit, stream, dictionary))
            {
                streams++;
            }
        }

        byte[] pdf = edit.SaveCompact(objectStreams: !ClaimsPdfA1(edit));
        return new CompressionResult(pdf, pictures, streams);
    }

    // The longest side of any page, in points (user units counted).
    private static double LongestPageSide(QpdfEdit edit)
    {
        double longest = 0;
        for (int i = 0; i < edit.PageCount; i++)
        {
            QpdfObject page = edit.Page(i);
            QpdfObject box = edit.Get(page, "/MediaBox");
            if (!edit.IsArray(box) || edit.Items(box) is not { Count: 4 } corners || !corners.All(edit.IsNumber))
            {
                continue;
            }

            QpdfObject unit = edit.Get(page, "/UserUnit");
            double scale = edit.IsNumber(unit) && edit.NumberValue(unit) is > 0 and var u ? u : 1;
            double width = Math.Abs(edit.NumberValue(corners[2]) - edit.NumberValue(corners[0])) * scale;
            double height = Math.Abs(edit.NumberValue(corners[3]) - edit.NumberValue(corners[1])) * scale;
            longest = Math.Max(longest, Math.Max(width, height));
        }

        // A document without a usable page box is taken as US Letter or A4 at their longest.
        return longest > 0 ? longest : 842;
    }

    private static IReadOnlyList<string> Filters(QpdfEdit edit, QpdfObject dictionary)
    {
        QpdfObject filter = edit.Get(dictionary, "/Filter");
        if (edit.IsArray(filter))
        {
            return [.. edit.Items(filter).Select(f => edit.NameValue(f) ?? "?")];
        }

        return edit.NameValue(filter) is string name ? [name] : [];
    }

    // Packs a stream's data again with Flate at its smallest, if all its filters are general-purpose.
    private static bool TryPack(QpdfEdit edit, QpdfObject stream, QpdfObject dictionary)
    {
        if (Filters(edit, dictionary).Any(f => !GeneralFilters.Contains(f)))
        {
            return false;
        }

        byte[] raw = edit.RawStreamData(stream);
        byte[] data = edit.DecodedStreamData(stream, out bool decoded);
        if (!decoded)
        {
            return false;
        }

        byte[] packed = Deflate(data);
        if (packed.Length + 16 >= raw.Length)
        {
            return false;
        }

        edit.ReplaceStreamData(stream, packed, edit.NewName("/FlateDecode"));
        return true;
    }

    private static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    // Resamples a picture sharper than allowed (or, for the smallest strength, compresses a photo
    // again) and stores it as a JPEG, if that is safe and smaller.
    private static bool TryPicture(QpdfEdit edit, QpdfObject stream, QpdfObject dictionary, double allowedLongSide, int quality, bool recompressPhotos, IPictureRecoder recoder)
    {
        if (IsTrue(edit, edit.Get(dictionary, "/ImageMask")) || edit.Has(dictionary, "/Decode") || edit.IsArray(edit.Get(dictionary, "/Mask"))
            || !edit.IsNumber(edit.Get(dictionary, "/BitsPerComponent")) || edit.IntValue(edit.Get(dictionary, "/BitsPerComponent")) != 8)
        {
            return false;
        }

        QpdfObject softMask = edit.Get(dictionary, "/SMask");
        if (edit.IsStream(softMask) && edit.Has(edit.StreamDictionary(softMask), "/Matte"))
        {
            // A matte needs the mask and the picture to stay the same size.
            return false;
        }

        if (Components(edit, edit.Get(dictionary, "/ColorSpace")) is not int components
            || !edit.IsNumber(edit.Get(dictionary, "/Width")) || !edit.IsNumber(edit.Get(dictionary, "/Height")))
        {
            return false;
        }

        int width = edit.IntValue(edit.Get(dictionary, "/Width")), height = edit.IntValue(edit.Get(dictionary, "/Height"));
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels || (long)width * height < 64 * 64)
        {
            return false;
        }

        IReadOnlyList<string> filters = Filters(edit, dictionary);
        bool jpeg = filters is ["/DCTDecode"];
        if (!jpeg && filters.Any(f => !GeneralFilters.Contains(f)))
        {
            return false;
        }

        int longSide = Math.Max(width, height);
        int targetWidth = width, targetHeight = height;
        if (longSide > allowedLongSide * 1.1)
        {
            double scale = allowedLongSide / longSide;
            targetWidth = Math.Max(1, (int)Math.Round(width * scale));
            targetHeight = Math.Max(1, (int)Math.Round(height * scale));
        }
        else if (!(jpeg && recompressPhotos))
        {
            return false;
        }

        byte[] raw = edit.RawStreamData(stream);
        byte[] data;
        if (jpeg)
        {
            // A JPEG whose own header disagrees with the dictionary, or that asks for no colour
            // transform, is left alone.
            if (edit.Has(dictionary, "/DecodeParms") || JpegInfo.Read(raw) is not { } info || info.Components != components || info.Width != width || info.Height != height)
            {
                return false;
            }

            data = raw;
        }
        else
        {
            data = edit.DecodedStreamData(stream, out bool decoded);
            long needed = (long)width * height * components;
            if (!decoded || data.Length < needed)
            {
                return false;
            }

            if (data.Length > needed)
            {
                Array.Resize(ref data, (int)needed);
            }
        }

        byte[]? result = recoder.Recode(new PictureToRecode(width, height, components, data, jpeg, targetWidth, targetHeight, quality));
        if (result is null || JpegInfo.Read(result) is not { } made || made.Components != components || made.Width != targetWidth || made.Height != targetHeight)
        {
            return false;
        }

        // Compressing again at the same size must save a tenth to be worth the loss.
        bool sameSize = targetWidth == width && targetHeight == height;
        if (sameSize ? result.Length > raw.Length * 0.9 : result.Length >= raw.Length)
        {
            return false;
        }

        edit.ReplaceStreamData(stream, result, edit.NewName("/DCTDecode"));
        edit.Set(dictionary, "/Width", edit.NewInteger(targetWidth));
        edit.Set(dictionary, "/Height", edit.NewInteger(targetHeight));
        return true;
    }

    // 1 for gray, 3 for RGB, device or ICC-based; null for any other colour space.
    private static int? Components(QpdfEdit edit, QpdfObject colourSpace)
    {
        if (edit.IsName(colourSpace, "/DeviceRGB"))
        {
            return 3;
        }

        if (edit.IsName(colourSpace, "/DeviceGray"))
        {
            return 1;
        }

        if (edit.IsArray(colourSpace) && edit.Items(colourSpace) is [var family, var profile] && edit.IsName(family, "/ICCBased") && edit.IsStream(profile))
        {
            QpdfObject n = edit.Get(edit.StreamDictionary(profile), "/N");
            return edit.IsNumber(n) && edit.IntValue(n) is 1 or 3 ? edit.IntValue(n) : null;
        }

        return null;
    }

    private static bool IsTrue(QpdfEdit edit, QpdfObject value) =>
        !edit.IsNull(value) && Encoding.ASCII.GetString(edit.Unparse(value)).Trim() == "true";

    // PDF/A-1 is based on PDF 1.4, which has no object streams (ISO 19005-1 §6.1.4).
    private static bool ClaimsPdfA1(QpdfEdit edit)
    {
        QpdfObject metadata = edit.Get(edit.Root, "/Metadata");
        if (!edit.IsStream(metadata))
        {
            return false;
        }

        string xmp = Encoding.UTF8.GetString(edit.DecodedStreamData(metadata, out _));
        return PdfAPartOne().IsMatch(xmp);
    }

    [GeneratedRegex("""pdfaid:part\s*(=\s*["']\s*1\s*["']|>\s*1\s*<)""")]
    private static partial Regex PdfAPartOne();
}
