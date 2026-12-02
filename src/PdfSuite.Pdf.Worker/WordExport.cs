using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using PdfSuite.Pdf.Abstractions;
using SkiaSharp;

namespace PdfSuite.Pdf.Worker;

/// <summary>
/// A Word document (.docx, Office Open XML, ISO/IEC 29500) made from a PDF's pages (decisions for
/// review, Q79), for editing in a word processor. Each page's lines become paragraphs: a line joins
/// the one before when it follows closely in the same size, so wrapped text flows again; runs keep
/// their size, bold and italic; the page's pictures are placed between the paragraphs where they
/// are, at their size on the page; and each page after the first starts on a new page. Layout
/// beyond that (columns, tables, exact positions, fonts) is not kept: the aim is text to edit.
/// </summary>
public static class WordExport
{
    private const double MaxPictureWidth = 6.5 * 72;
    private const long EmuPerPoint = 12700;
    private const int MaxPictureSide = 1600;

    public static byte[] Write(IReadOnlyList<PageContent> pages, string title)
    {
        var body = new StringBuilder();
        var media = new List<byte[]>();
        for (int p = 0; p < pages.Count; p++)
        {
            if (p > 0)
            {
                body.Append("<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>");
            }

            WritePage(body, pages[p], media);
        }

        PageSize first = pages.Count > 0 ? pages[0].Size : new PageSize(612, 792);
        body.Append(CultureInfo.InvariantCulture, $"<w:sectPr><w:pgSz w:w=\"{Twips(first.Width)}\" w:h=\"{Twips(first.Height)}\"{(first.Width > first.Height ? " w:orient=\"landscape\"" : string.Empty)}/>")
            .Append("<w:pgMar w:top=\"1080\" w:right=\"1080\" w:bottom=\"1080\" w:left=\"1080\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr>");

        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "[Content_Types].xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Default Extension="png" ContentType="image/png"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/><Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/></Types>""");
            Add(zip, "_rels/.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/></Relationships>""");
            Add(zip, "docProps/core.xml", $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>{Escape(title)}</dc:title></cp:coreProperties>""");
            var relationships = new StringBuilder("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""");
            for (int i = 0; i < media.Count; i++)
            {
                relationships.Append(CultureInfo.InvariantCulture, $"<Relationship Id=\"rIdPicture{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/picture{i + 1}.png\"/>");
                ZipArchiveEntry entry = zip.CreateEntry($"word/media/picture{i + 1}.png", CompressionLevel.NoCompression);
                using Stream stream = entry.Open();
                stream.Write(media[i]);
            }

            Add(zip, "word/_rels/document.xml.rels", relationships.Append("</Relationships>").ToString());
            Add(zip, "word/document.xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture"><w:body>"""
                + body + "</w:body></w:document>");
        }

        return output.ToArray();
    }

    // The page's lines and pictures from top to bottom; lines that follow closely in the same size
    // are one paragraph.
    private static void WritePage(StringBuilder body, PageContent page, List<byte[]> media)
    {
        // Lines keep PDFium's reading order; a picture goes before the first line below its top.
        var ordered = new List<(PageTextLine? Line, PagePicture? Picture)>();
        var pictures = new Queue<PagePicture>(page.Pictures.OrderBy(p => p.Bounds.Top));
        foreach (PageTextLine line in page.Lines)
        {
            while (pictures.Count > 0 && pictures.Peek().Bounds.Top <= line.Bounds.Top)
            {
                ordered.Add((null, pictures.Dequeue()));
            }

            ordered.Add((line, null));
        }

        while (pictures.Count > 0)
        {
            ordered.Add((null, pictures.Dequeue()));
        }

        List<PageRun>? paragraph = null;
        PageTextLine? previous = null;
        foreach (var (line, picture) in ordered)
        {
            if (picture is not null)
            {
                Flush(body, ref paragraph);
                previous = null;
                WritePicture(body, picture, media);
                continue;
            }

            PageTextLine current = line!;
            if (paragraph is null || previous is null || !Continues(previous, current))
            {
                Flush(body, ref paragraph);
                paragraph = [];
            }
            else
            {
                // A line ending in a hyphen joins the next without a space.
                PageRun last = paragraph[^1];
                string trimmed = last.Text.TrimEnd();
                paragraph[^1] = last with { Text = trimmed.EndsWith('-') ? trimmed : trimmed + " " };
            }

            paragraph.AddRange(current.Runs);
            previous = current;
        }

        Flush(body, ref paragraph);
    }

    // The same paragraph: about the same size, starting within a line's height below the last.
    private static bool Continues(PageTextLine previous, PageTextLine current)
    {
        double size = previous.Runs.Max(r => r.Size), next = current.Runs.Max(r => r.Size);
        double height = Math.Max(1, previous.Bounds.Bottom - previous.Bounds.Top);
        double gap = current.Bounds.Top - previous.Bounds.Bottom;
        return Math.Abs(size - next) <= 0.6 && gap >= -height / 2 && gap <= height * 0.6;
    }

    private static void Flush(StringBuilder body, ref List<PageRun>? paragraph)
    {
        if (paragraph is null || paragraph.Count == 0)
        {
            paragraph = null;
            return;
        }

        body.Append("<w:p>");
        foreach (PageRun run in Merge(paragraph))
        {
            body.Append("<w:r><w:rPr>");
            if (run.Bold)
            {
                body.Append("<w:b/>");
            }

            if (run.Italic)
            {
                body.Append("<w:i/>");
            }

            int halfPoints = (int)Math.Clamp(Math.Round(run.Size * 2), 2, 3276);
            body.Append(CultureInfo.InvariantCulture, $"<w:sz w:val=\"{halfPoints}\"/><w:szCs w:val=\"{halfPoints}\"/></w:rPr><w:t xml:space=\"preserve\">{Escape(run.Text)}</w:t></w:r>");
        }

        body.Append("</w:p>");
        paragraph = null;
    }

    // Neighbouring runs in the same style, as one.
    private static List<PageRun> Merge(List<PageRun> runs)
    {
        var merged = new List<PageRun>();
        foreach (PageRun run in runs)
        {
            if (merged.Count > 0 && merged[^1] is var last && last.Size == run.Size && last.Bold == run.Bold && last.Italic == run.Italic)
            {
                merged[^1] = last with { Text = last.Text + run.Text };
            }
            else
            {
                merged.Add(run);
            }
        }

        return merged;
    }

    // A picture in a paragraph of its own, at its size on the page (no wider than the text).
    private static void WritePicture(StringBuilder body, PagePicture picture, List<byte[]> media)
    {
        if (Png(picture) is not byte[] png)
        {
            return;
        }

        media.Add(png);
        int id = media.Count;
        double width = Math.Max(1, picture.Bounds.Right - picture.Bounds.Left), height = Math.Max(1, picture.Bounds.Bottom - picture.Bounds.Top);
        if (width > MaxPictureWidth)
        {
            height *= MaxPictureWidth / width;
            width = MaxPictureWidth;
        }

        long cx = (long)(width * EmuPerPoint), cy = (long)(height * EmuPerPoint);
        body.Append(CultureInfo.InvariantCulture, $"""<w:p><w:r><w:drawing><wp:inline distT="0" distB="0" distL="0" distR="0"><wp:extent cx="{cx}" cy="{cy}"/><wp:docPr id="{id}" name="Picture {id}"/><wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect="1"/></wp:cNvGraphicFramePr><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/picture"><pic:pic><pic:nvPicPr><pic:cNvPr id="{id}" name="picture{id}.png"/><pic:cNvPicPr/></pic:nvPicPr><pic:blipFill><a:blip r:embed="rIdPicture{id}"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill><pic:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="{cx}" cy="{cy}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></pic:spPr></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>""");
    }

    // The picture as PNG, at most 1600 pixels on a side.
    private static byte[]? Png(PagePicture picture)
    {
        var info = new SKImageInfo(picture.Width, picture.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        Marshal.Copy(picture.Bgra, 0, bitmap.GetPixels(), Math.Min(picture.Bgra.Length, bitmap.ByteCount));
        SKBitmap image = bitmap;
        try
        {
            int longest = Math.Max(picture.Width, picture.Height);
            if (longest > MaxPictureSide)
            {
                double scale = (double)MaxPictureSide / longest;
                image = bitmap.Resize(new SKImageInfo(Math.Max(1, (int)(picture.Width * scale)), Math.Max(1, (int)(picture.Height * scale)), SKColorType.Bgra8888, SKAlphaType.Unpremul), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                if (image is null)
                {
                    return null;
                }
            }

            using SKData? data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data?.ToArray();
        }
        finally
        {
            if (!ReferenceEquals(image, bitmap))
            {
                image?.Dispose();
            }
        }
    }

    private static int Twips(double points) => (int)Math.Round(points * 20);

    // Text for XML: the five escapes, and characters XML 1.0 does not allow left out.
    private static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            switch (c)
            {
                case '&': escaped.Append("&amp;"); break;
                case '<': escaped.Append("&lt;"); break;
                case '>': escaped.Append("&gt;"); break;
                case '"': escaped.Append("&quot;"); break;
                case '\t': escaped.Append(' '); break;
                default:
                    if (c >= 0x20 && c != 0xFFFE && c != 0xFFFF)
                    {
                        escaped.Append(c);
                    }

                    break;
            }
        }

        return escaped.ToString();
    }

    private static void Add(ZipArchive zip, string name, string content)
    {
        using Stream stream = zip.CreateEntry(name).Open();
        stream.Write(Encoding.UTF8.GetBytes(content));
    }
}
