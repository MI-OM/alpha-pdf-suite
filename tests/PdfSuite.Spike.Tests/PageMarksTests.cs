using System.Text;
using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;

namespace PdfSuite.Spike.Tests;

/// <summary>Headers, footers, page numbers and watermarks (decisions for review, Q62).</summary>
public sealed class PageMarksTests
{
    private static readonly Lazy<AnnotationFonts> Fonts = new(() => AnnotationFonts.From(PdfiumEngine.StandardFontWidths));

    [Fact]
    public void PageNumbers_AreCentredAtTheFoot_AndTheText_StaysWhereItWas()
    {
        byte[] pdf = Fixtures.SimpleText();
        byte[] marked = AddHeaderFooter(pdf, new HeaderFooter(TopRight: "Draft", BottomCenter: "Page <<page>> of <<pages>>", Margin: 36));

        using var before = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        using var after = (PdfiumDocument)new PdfiumEngine().Open(marked);
        Assert.Contains("Page 1 of 3", after.GetPageText(0));
        Assert.Contains("Page 3 of 3", after.GetPageText(2));
        Assert.Contains("Draft", after.GetPageText(1));
        Assert.StartsWith(before.GetPageText(0).Trim()[..20], after.GetPageText(0).Trim());

        PageSize size = after.GetPageSize(0);
        PageRect number = after.FindText(0, "Page 1 of 3")[0].Bounds[0];
        Assert.Equal(size.Width / 2, (number.Left + number.Right) / 2, 1.5);
        Assert.InRange(number.Bottom, size.Height - 40, size.Height - 32);
        PageRect draft = after.FindText(1, "Draft")[0].Bounds[0];
        Assert.InRange(draft.Right, size.Width - 38, size.Width - 34);
        Assert.InRange(draft.Top, 34, 40);

        // The page's own text has not moved.
        TextMatch first = before.FindText(0, before.GetPageText(0).Trim().Split(' ')[0])[0];
        Assert.Equal(first.Bounds[0], after.FindText(0, before.GetPageText(0).Trim().Split(' ')[0])[0].Bounds[0]);
    }

    [Fact]
    public void OnATurnedPage_TheFooterIsAtTheFootOfThePageAsShown()
    {
        byte[] turned = QpdfPages.Rebuild([new(Fixtures.SimpleText())], [new(0, 0, 1)]);
        byte[] marked = AddHeaderFooter(turned, new HeaderFooter(BottomCenter: "Folio <<page>>"));

        using var after = (PdfiumDocument)new PdfiumEngine().Open(marked);
        PageSize shown = after.GetPageSize(0);
        Assert.True(shown.Width > shown.Height, "The turned page should be shown landscape.");
        PageRect folio = after.FindText(0, "Folio 1")[0].Bounds[0];
        Assert.Equal(shown.Width / 2, (folio.Left + folio.Right) / 2, 1.5);
        Assert.InRange(folio.Bottom, shown.Height - 40, shown.Height - 32);
        Assert.True(folio.Right - folio.Left > folio.Bottom - folio.Top, "The footer should read across the page as shown.");
    }

    [Fact]
    public void AWatermark_IsSeeThroughText_AcrossTheCentre()
    {
        byte[] marked = AddWatermark(Fixtures.SimpleText(), new Watermark("CONFIDENTIAL", Color: new AnnotationColor(0.5, 0.5, 0.5)));

        using var after = (PdfiumDocument)new PdfiumEngine().Open(marked);
        Assert.Contains("CONFIDENTIAL", after.GetPageText(0));
        PageSize size = after.GetPageSize(0);
        TextMatch match = after.FindText(0, "CONFIDENTIAL")[0];
        double cx = match.Bounds.Average(b => (b.Left + b.Right) / 2), cy = match.Bounds.Average(b => (b.Top + b.Bottom) / 2);
        Assert.Equal(size.Width / 2, cx, 30.0);
        Assert.Equal(size.Height / 2, cy, 30.0);
        string content = Encoding.Latin1.GetString(QpdfStructure.Rewrite(marked, inspectable: true));
        Assert.Contains("/ca 0.25", content);
    }

    [Fact]
    public void AWatermarkAfterAHeader_LeavesTheHeadersFontAlone()
    {
        // Found in use: both once shared one font name, and the watermark's bold took over the header.
        byte[] both = AddWatermark(AddHeaderFooter(Fixtures.SimpleText(), new HeaderFooter(TopLeft: "Header")), new Watermark("DRAFT"));

        string content = Encoding.Latin1.GetString(QpdfStructure.Rewrite(both, inspectable: true));
        Assert.Contains("/FiyHelvetica 10 Tf", content);
        Assert.Contains("/FiyHelveticaBold ", content);
        Assert.Contains("/BaseFont /Helvetica-Bold", content);
        Assert.Contains("/BaseFont /Helvetica /", content);
    }

    [Fact]
    public void TextTheFontCannotDraw_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => AddHeaderFooter(Fixtures.SimpleText(), new HeaderFooter(BottomCenter: "第 <<page>> 页")));
        Assert.Throws<ArgumentException>(() => AddWatermark(Fixtures.SimpleText(), new Watermark("")));
    }

    [Fact]
    public async Task ThroughTheWorker_PageNumbersAndAWatermarkAreAdded()
    {
        Func<PdfSuite.Pdf.Remote.WorkerClient> start = () => PdfSuite.Pdf.Remote.WorkerClient.Start(new PdfSuite.Pdf.Remote.WorkerOptions(PdfSuite.Pdf.Remote.WorkerOptions.DefaultWorkerPath()));
        using var session = await PdfSuite.Pdf.Remote.DocumentSession.OpenAsync(start, Fixtures.SimpleText(), null, TestContext.Current.CancellationToken);
        byte[] numbered = await session.AddHeaderFooterAsync(new HeaderFooter(BottomRight: "<<page>>/<<pages>>", FirstNumber: 5), TestContext.Current.CancellationToken);
        byte[] marked = await session.AddWatermarkAsync(new Watermark("DRAFT", Angle: 0), TestContext.Current.CancellationToken);

        using IPdfDocument first = new PdfiumEngine().Open(numbered);
        Assert.Contains("5/7", first.GetPageText(0));
        Assert.Contains("7/7", first.GetPageText(2));
        using IPdfDocument second = new PdfiumEngine().Open(marked);
        Assert.Contains("DRAFT", second.GetPageText(1));
    }

    private static byte[] AddHeaderFooter(byte[] pdf, HeaderFooter spec)
    {
        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        return QpdfPageMarks.AddHeaderFooter(new PageSource(pdf), spec, document.GetPageGeometry, Fonts.Value.Regular);
    }

    private static byte[] AddWatermark(byte[] pdf, Watermark spec)
    {
        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        return QpdfPageMarks.AddWatermark(new PageSource(pdf), spec, document.GetPageGeometry, Fonts.Value.Bold);
    }
}
