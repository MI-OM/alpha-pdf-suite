using System.IO.Compression;
using System.Text;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Redaction;

namespace PdfSuite.Spike.Tests;

/// <summary>
/// Find and Replace on a PDF made by another program (Q58). Explicit, as the PDF is made on the
/// tester's computer (for example by printing a page to PDF in Edge) and is not committed: set
/// FIYPDF_REPLACE_SAMPLE to its path, and FIYPDF_REPLACE_OUT to a folder for the report and pictures.
/// </summary>
public sealed class TextReplaceRealWorldTests
{
    [Fact(Explicit = true)]
    public void Probe_ReplacementsInARealDocument()
    {
        string? path = Environment.GetEnvironmentVariable("FIYPDF_REPLACE_SAMPLE");
        string output = Environment.GetEnvironmentVariable("FIYPDF_REPLACE_OUT") ?? Path.GetTempPath();
        Assert.SkipWhen(path is null || !File.Exists(path), "Set FIYPDF_REPLACE_SAMPLE.");
        byte[] pdf = File.ReadAllBytes(path!);
        var report = new StringBuilder();
        report.AppendLine("BEFORE: " + Text(pdf));
        File.WriteAllBytes(Path.Combine(output, "replace-before-inspectable.pdf"), PdfSuite.Pdf.Qpdf.QpdfStructure.Rewrite(pdf, inspectable: true));
        Render(pdf, Path.Combine(output, "replace-before.png"));

        (string Query, string Replacement)[] cases =
        [
            ("Customer", "Client"), ("thirty", "sixty"), ("ACME-7731", "ACME-9999"), ("2026-114", "2026-115"),
            ("$1,250.00", "$2,000.00"), ("résumé", "resume"), ("Café", "Bistro"), ("invoice number", "reference"),
        ];
        byte[] all = pdf;
        foreach ((string query, string replacement) in cases)
        {
            using var document = (PdfiumDocument)new PdfiumEngine().Open(all);
            TextReplaceResult result = TextReplacer.Replace(document, new PageSource(all), new TextReplaceRequest(query, replacement, MatchCase: true, WholeWords: false));
            report.AppendLine($"{query} -> {replacement}: replaced {result.Replaced}, standard font {result.WithStandardFont}, hidden {result.InHiddenText}, not replaced {result.NotReplaced}");
            all = result.Pdf ?? all;
        }

        report.AppendLine("AFTER: " + Text(all));
        Render(all, Path.Combine(output, "replace-after.png"));
        File.WriteAllBytes(Path.Combine(output, "replace-after.pdf"), all);
        File.WriteAllText(Path.Combine(output, "replace-report.txt"), report.ToString());
    }

    private static string Text(byte[] pdf)
    {
        using IPdfDocument document = new PdfiumEngine().Open(pdf);
        return document.GetPageText(0).Replace("\r\n", " | ", StringComparison.Ordinal);
    }

    // The top of page 1 at 2 pixels per point, as a PNG.
    private static void Render(byte[] pdf, string path)
    {
        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        var region = new PixelRegion(0, 0, 1224, 700);
        byte[] bgra = new byte[region.Width * region.Height * 4];
        document.RenderRegion(0, 2, region, bgra);
        File.WriteAllBytes(path, Png(region.Width, region.Height, bgra));
    }

    private static byte[] Png(int width, int height, byte[] bgra)
    {
        using var raw = new MemoryStream();
        for (int y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            for (int x = 0; x < width; x++)
            {
                int i = ((y * width) + x) * 4;
                raw.WriteByte(bgra[i + 2]);
                raw.WriteByte(bgra[i + 1]);
                raw.WriteByte(bgra[i]);
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            raw.Position = 0;
            raw.CopyTo(zlib);
        }

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        byte[] header = new byte[13];
        WriteBigEndian(header, 0, width);
        WriteBigEndian(header, 4, height);
        header[8] = 8;
        header[9] = 2;
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        byte[] length = new byte[4];
        WriteBigEndian(length, 0, data.Length);
        png.Write(length);
        byte[] typed = [.. Encoding.ASCII.GetBytes(type), .. data];
        png.Write(typed);
        byte[] crc = new byte[4];
        WriteBigEndian(crc, 0, (int)Crc32(typed));
        png.Write(crc);
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
        }

        return ~crc;
    }

    private static void WriteBigEndian(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }
}
