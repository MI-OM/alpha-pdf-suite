using System.IO.Compression;
using System.Text;
using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>Export to Word (decisions for review, Q79).</summary>
public sealed class WordExportTests
{
    [Fact]
    public async Task TheText_BecomesParagraphs_WithSizesAndPageBreaks()
    {
        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, Fixtures.SimpleText(), null, Ct);

        byte[] docx = await session.ExportWordAsync("simple-text", Ct);

        string document = Part(docx, "word/document.xml");
        Assert.Contains("Simple text page 1", document, StringComparison.Ordinal);
        Assert.Contains("Simple text page 3", document, StringComparison.Ordinal);
        Assert.Equal(2, Count(document, "w:type=\"page\""));
        Assert.Contains("<w:sz w:val=\"32\"/>", document, StringComparison.Ordinal);
        Assert.Contains("<w:sz w:val=\"22\"/>", document, StringComparison.Ordinal);

        // A page's wrapped lines flow again: far fewer paragraphs than lines.
        using var pdf = (PdfiumDocument)new PdfiumEngine().Open(Fixtures.SimpleText());
        int lines = Enumerable.Range(0, pdf.PageCount).Sum(p => pdf.GetTextLines(p).Count);
        int paragraphs = Count(document, "<w:p>");
        Assert.True(paragraphs * 3 < lines, $"{paragraphs} paragraphs for {lines} lines.");
        Assert.Contains("<dc:title>simple-text</dc:title>", Part(docx, "docProps/core.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PicturesGoIn_AsPngs()
    {
        byte[] pixels = new byte[300 * 200 * 3];
        for (int i = 0; i < pixels.Length; i += 3)
        {
            (pixels[i], pixels[i + 1], pixels[i + 2]) = ((byte)200, (byte)60, (byte)30);
        }

        byte[] pictures = QpdfImages.Build([new ImageInput(pixels, ImageEncoding.Rgb, 300, 200, 100, 0)]);
        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, pictures, null, Ct);

        byte[] docx = await session.ExportWordAsync("picture", Ct);

        using var zip = new ZipArchive(new MemoryStream(docx));
        ZipArchiveEntry png = Assert.Single(zip.Entries, e => e.FullName.StartsWith("word/media/", StringComparison.Ordinal));
        using (Stream stream = png.Open())
        {
            byte[] header = new byte[8];
            stream.ReadExactly(header);
            Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], header[..4]);
        }

        Assert.Contains("r:embed=\"rIdPicture1\"", Part(docx, "word/document.xml"), StringComparison.Ordinal);
        Assert.Contains("media/picture1.png", Part(docx, "word/_rels/document.xml.rels"), StringComparison.Ordinal);
    }

    // Explicit: Word opens the exported document and turns it back into a PDF with the same text.
    [Fact(Explicit = true)]
    public async Task Word_OpensTheExportedDocument()
    {
        Assert.SkipWhen(OfficeConversion.For("check.docx") is null, "Needs Microsoft Word or LibreOffice.");
        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, Fixtures.SimpleText(), null, Ct);
        byte[] docx = await session.ExportWordAsync("simple-text", Ct);
        string folder = Path.Combine(Path.GetTempPath(), "fiypdf-word-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "simple-text.docx");
            await File.WriteAllBytesAsync(path, docx, Ct);
            byte[] back = await OfficeConversion.ConvertAsync(path, OfficeConversion.For(path)!, Ct);
            using var document = (PdfiumDocument)new PdfiumEngine().Open(back);
            string text = string.Join('\n', Enumerable.Range(0, document.PageCount).Select(document.GetPageText));
            Assert.Contains("Simple text page 1", text, StringComparison.Ordinal);
            Assert.Contains("Simple text page 3", text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string Part(byte[] docx, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(docx));
        using var reader = new StreamReader(zip.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static int Count(string text, string what)
    {
        int count = 0;
        for (int at = text.IndexOf(what, StringComparison.Ordinal); at >= 0; at = text.IndexOf(what, at + what.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static WorkerClient StartWorker() => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
