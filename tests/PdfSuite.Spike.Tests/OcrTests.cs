using System.Text;
using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;
using PdfSuite.Pdf.Worker;

namespace PdfSuite.Spike.Tests;

/// <summary>Recognizing text in scanned pages (decisions for review, Q71).</summary>
public sealed class OcrTests
{
    [Fact]
    public void InvisibleText_CanBeFound_AndChangesNothingShown()
    {
        byte[] scan = Scanned(out _);
        var words = new List<RecognizedWord>
        {
            new("Quarterly", 0, 72, 72, 160, 90),
            new("report", 0, 166, 72, 214, 90),
            new("Naïve", 1, 72, 100, 120, 116),
            new("café", 1, 126, 100, 160, 116),
        };

        byte[] result = QpdfTextLayer.Add(new PageSource(scan), [new PageWords(0, words)], Geometry(scan));

        using var document = (PdfiumDocument)new PdfiumEngine().Open(result);
        string text = document.GetPageText(0);
        Assert.Contains("Quarterly report", text, StringComparison.Ordinal);
        Assert.Contains("Naïve café", text, StringComparison.Ordinal);
        Assert.NotEmpty(document.FindText(0, "report"));
        Assert.Equal(0, Difference(scan, result));

        // The found word sits where it was recognized.
        TextMatch match = document.FindText(0, "report").Single();
        PageRect box = match.Bounds.Single();
        Assert.InRange(box.Left, 160, 172);
        Assert.InRange(box.Right, 208, 220);
        Assert.InRange((box.Top + box.Bottom) / 2, 76, 86);

        // The font is embedded, and the file holds together.
        string written = Encoding.Latin1.GetString(QpdfStructure.Rewrite(result, inspectable: true));
        Assert.Contains("/FontFile2", written, StringComparison.Ordinal);
        Assert.Contains("3 Tr", written, StringComparison.Ordinal);
    }

    [Fact]
    public void OnATurnedPage_TheWordsFollowThePageAsShown()
    {
        byte[] turned;
        using (QpdfEdit edit = QpdfEdit.Open(Scanned(out _)))
        {
            edit.Set(edit.Page(0), "/Rotate", edit.NewInteger(90));
            turned = edit.Save();
        }

        var words = new List<RecognizedWord> { new("Sideways", 0, 100, 50, 180, 68), new("words", 0, 186, 50, 230, 68) };

        byte[] result = QpdfTextLayer.Add(new PageSource(turned), [new PageWords(0, words)], Geometry(turned));

        using var document = (PdfiumDocument)new PdfiumEngine().Open(result);
        string turnedText = document.GetPageText(0);
        Assert.True(turnedText.Contains("Sideways", StringComparison.Ordinal) && turnedText.Contains("words", StringComparison.Ordinal), turnedText);
        PageRect box = document.FindText(0, "Sideways").Single().Bounds.Single();
        Assert.InRange(box.Left, 94, 106);
        Assert.InRange(box.Right, 174, 186);
        Assert.InRange((box.Top + box.Bottom) / 2, 52, 66);
    }

    [Fact]
    public void Windows_ReadsTheWordsOfAScannedPage()
    {
        byte[] pixels = Picture(out int width, out int height);
        Assert.SkipUnless(WindowsOcr.IsSupported, "Needs Windows 10 or later.");
        IReadOnlyList<RecognizedWord> words;
        try
        {
            words = WindowsOcr.Recognize(pixels, width, height, width * 4, null).Words;
        }
        catch (OcrUnavailableException ex)
        {
            Assert.Skip(ex.Message);
            return;
        }

        string text = string.Join(' ', words.Select(w => w.Text));
        Assert.Contains("Simple", text, StringComparison.Ordinal);
        Assert.Contains("page", text, StringComparison.Ordinal);
        Assert.All(words, w => Assert.True(w.Right > w.Left && w.Bottom > w.Top && w.Right <= width && w.Bottom <= height));
        Assert.NotEmpty(WindowsOcr.Languages());
    }

    [Fact]
    public async Task TheWorker_RecognizesAPage_AndAddsItsText()
    {
        Assert.SkipUnless(WindowsOcr.IsSupported, "Needs Windows 10 or later.");
        byte[] scan = Scanned(out _);
        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, scan, null, Ct);
        Assert.Equal(string.Empty, (await session.GetTextLinesAsync(0, Ct)).FirstOrDefault()?.Text ?? string.Empty);

        RecognizedPage page;
        try
        {
            page = await session.RecognizeTextAsync(0, null, Ct);
        }
        catch (OcrUnavailableException ex)
        {
            Assert.Skip(ex.Message);
            return;
        }

        Assert.NotEmpty(page.Language);
        Assert.Contains(page.Words, w => w.Text.Contains("Simple", StringComparison.Ordinal));
        PageSize size = session.PageSizes[0];
        Assert.All(page.Words, w => Assert.True(w.Left >= 0 && w.Right <= size.Width + 1 && w.Bottom <= size.Height + 1));

        byte[] result = await session.AddTextLayerAsync([new PageWords(0, page.Words)], Ct);

        using var document = (PdfiumDocument)new PdfiumEngine().Open(result);
        Assert.Contains("Simple", document.GetPageText(0), StringComparison.Ordinal);
        Assert.NotEmpty(document.FindText(0, "page"));
        Assert.Equal(0, Difference(scan, result));
    }

    // The first page of the simple text fixture, drawn at 200 pixels an inch, as a scan: a picture only.
    private static byte[] Scanned(out PageSize size)
    {
        byte[] bgra = Picture(out int width, out int height);
        byte[] rgb = new byte[width * height * 3];
        for (int i = 0, j = 0; i < bgra.Length; i += 4, j += 3)
        {
            rgb[j] = bgra[i + 2];
            rgb[j + 1] = bgra[i + 1];
            rgb[j + 2] = bgra[i];
        }

        byte[] pdf = QpdfImages.Build([new ImageInput(rgb, ImageEncoding.Rgb, width, height, 200, 0)]);
        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        size = document.GetPageSize(0);
        return pdf;
    }

    private static byte[] Picture(out int width, out int height)
    {
        using var document = (PdfiumDocument)new PdfiumEngine().Open(Fixtures.SimpleText());
        double scale = 200.0 / 72;
        (width, height) = document.GetPageSize(0).ToPixels(scale);
        byte[] bgra = new byte[width * height * 4];
        document.RenderRegion(0, scale, new PixelRegion(0, 0, width, height), bgra);
        return bgra;
    }

    private static Func<int, PageGeometry> Geometry(byte[] pdf)
    {
        var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        PageGeometry[] pages = [.. Enumerable.Range(0, document.PageCount).Select(document.GetPageGeometry)];
        document.Dispose();
        return page => pages[page];
    }

    // The mean difference, 0 to 255, between the first pages drawn at half their size.
    private static double Difference(byte[] a, byte[] b)
    {
        using var first = (PdfiumDocument)new PdfiumEngine().Open(a);
        using var second = (PdfiumDocument)new PdfiumEngine().Open(b);
        PageSize size = first.GetPageSize(0);
        var region = new PixelRegion(0, 0, (int)(size.Width / 2), (int)(size.Height / 2));
        byte[] one = new byte[region.Width * region.Height * 4], two = new byte[one.Length];
        first.RenderRegion(0, 0.5, region, one);
        second.RenderRegion(0, 0.5, region, two);
        long total = 0;
        for (int i = 0; i < one.Length; i++)
        {
            total += Math.Abs(one[i] - two[i]);
        }

        return (double)total / one.Length;
    }

    private static WorkerClient StartWorker() => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
