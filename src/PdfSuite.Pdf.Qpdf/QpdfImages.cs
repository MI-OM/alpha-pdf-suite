using System.Globalization;
using System.Text;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>
/// A PDF made of images, one to a page (decisions for review, Q63). A JPEG goes in as it is
/// (DCTDecode), so it is not decoded or compressed again; RGB pixels go in raw, and qpdf compresses
/// them when it writes the file, which also checks the file holds together. Each page is the image's
/// size at its resolution (96 dpi when it gives none), no side longer than 17 inches, turned as its
/// orientation says.
/// </summary>
public static class QpdfImages
{
    /// <exception cref="ArgumentException">An image whose header and size disagree, or too large.</exception>
    public static byte[] Build(IReadOnlyList<ImageInput> images)
    {
        if (images.Count == 0 || images.Sum(i => (long)i.Data.Length) > ImageInput.MaxBytes)
        {
            throw new ArgumentException("No images, or more than 256 MB of them.", nameof(images));
        }

        var objects = new List<byte[]>
        {
            Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"),
            Array.Empty<byte>(),
        };
        var kids = new List<int>();
        foreach (ImageInput image in images)
        {
            (string colorSpace, string filter) = Check(image);
            double dpi = image.Dpi is >= 10 and <= 10_000 ? image.Dpi : 96;
            double width = image.Width * 72 / dpi, height = image.Height * 72 / dpi;
            double fit = Math.Min(1, ImageInput.MaxPageSide / Math.Max(width, height));
            (width, height) = (Math.Max(1, width * fit), Math.Max(1, height * fit));

            int imageId = objects.Count + 1;
            objects.Add(Stream(
                $"<< /Type /XObject /Subtype /Image /Width {image.Width} /Height {image.Height} /ColorSpace /{colorSpace} /BitsPerComponent 8{filter} /Length {image.Data.Length} >>",
                image.Data));
            int contentId = objects.Count + 1;
            objects.Add(Stream($"<< /Length {{0}} >>", Encoding.ASCII.GetBytes($"q {F(width)} 0 0 {F(height)} 0 0 cm /Im0 Do Q")));
            int pageId = objects.Count + 1;
            objects.Add(Encoding.ASCII.GetBytes(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {F(width)} {F(height)}] /Rotate {(image.QuarterTurns & 3) * 90} /Resources << /XObject << /Im0 {imageId} 0 R >> >> /Contents {contentId} 0 R >>"));
            kids.Add(pageId);
        }

        objects[1] = Encoding.ASCII.GetBytes($"<< /Type /Pages /Kids [{string.Join(' ', kids.Select(k => $"{k} 0 R"))}] /Count {kids.Count} >>");
        return QpdfStructure.Rewrite(Write(objects));
    }

    // The colour space and filter for an image, after checking its data is what it says it is.
    private static (string ColorSpace, string Filter) Check(ImageInput image)
    {
        if (image.Width is < 1 or > ImageInput.MaxSide || image.Height is < 1 or > ImageInput.MaxSide)
        {
            throw new ArgumentException("An image is too large.", nameof(image));
        }

        if (image.Encoding == ImageEncoding.Jpeg)
        {
            if (JpegInfo.Read(image.Data) is not JpegInfo info || info.Width != image.Width || info.Height != image.Height || info.Components is not (1 or 3))
            {
                throw new ArgumentException("A JPEG's header does not match it.", nameof(image));
            }

            return (info.Components == 1 ? "DeviceGray" : "DeviceRGB", " /Filter /DCTDecode");
        }

        if (image.Data.LongLength != (long)image.Width * image.Height * 3)
        {
            throw new ArgumentException("An image's pixels do not match its size.", nameof(image));
        }

        return ("DeviceRGB", string.Empty);
    }

    private static byte[] Stream(string dictionary, byte[] data)
    {
        string head = dictionary.Replace("{0}", data.Length.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        return [.. Encoding.ASCII.GetBytes(head + "\nstream\n"), .. data, .. "\nendstream"u8];
    }

    private static byte[] Write(List<byte[]> objects)
    {
        using var pdf = new MemoryStream();
        pdf.Write("%PDF-1.7\n%âãÏÓ\n"u8);
        var offsets = new List<long>();
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Position);
            pdf.Write(Encoding.ASCII.GetBytes($"{i + 1} 0 obj\n"));
            pdf.Write(objects[i]);
            pdf.Write("\nendobj\n"u8);
        }

        long xref = pdf.Position;
        var tail = new StringBuilder($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (long offset in offsets)
        {
            tail.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        }

        tail.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        pdf.Write(Encoding.ASCII.GetBytes(tail.ToString()));
        return pdf.ToArray();
    }

    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
