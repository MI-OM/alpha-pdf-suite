using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Redaction;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>Redaction marks kept in the document as redaction annotations (decisions for review, Q75).</summary>
public sealed class RedactionMarkTests
{
    private static readonly PageRect Area = new(450, 600, 550, 650);

    [Fact]
    public async Task AMark_IsARedactAnnotation_ShownOnScreen_ButNotPrinted()
    {
        byte[] marked = await EditAsync(Fixtures.SimpleText(), [new AddRedactionMark(0, Area, "Tester")]);

        PageAnnotation mark = Assert.Single(await PlacesAsync(marked));
        Assert.Equal(AnnotationKind.Redact, mark.Kind);
        Assert.Equal(Area.Left, mark.Bounds.Left, 1);
        Assert.Equal(Area.Bottom, mark.Bounds.Bottom, 1);

        byte[] middle = Pixel(marked, 500, 625, print: false);
        Assert.True(middle[2] > 200 && middle[1] < 230 && middle[2] > middle[1] + 20, "The mark should tint the page red on screen.");
        byte[] printed = Pixel(marked, 500, 625, print: true);
        Assert.Equal([255, 255, 255], printed[..3]);
    }

    [Fact]
    public async Task AMark_MovesAndResizes_LikeAComment_AndIsRemoved()
    {
        byte[] marked = await EditAsync(Fixtures.SimpleText(), [new AddRedactionMark(0, Area, "Tester")]);
        int index = Assert.Single(await PlacesAsync(marked)).Index;

        byte[] moved = await EditAsync(marked, [new MoveAnnotation(0, index, -100, 50)]);
        Assert.Equal(new PageRect(350, 650, 450, 700), Rounded(Assert.Single(await PlacesAsync(moved)).Bounds));

        byte[] resized = await EditAsync(moved, [new ResizeAnnotation(0, index, new PageRect(300, 640, 500, 720))]);
        Assert.Equal(new PageRect(300, 640, 500, 720), Rounded(Assert.Single(await PlacesAsync(resized)).Bounds));

        byte[] removed = await EditAsync(resized, [new RemoveAnnotation(0, index)]);
        Assert.Empty(await PlacesAsync(removed));
    }

    [Fact]
    public async Task ApplyingAMark_LeavesTheAreaBlack_AndNoMarkBehind()
    {
        byte[] marked = await EditAsync(Fixtures.SimpleText(), [new AddRedactionMark(0, new PageRect(60, 60, 300, 100), "Tester")]);
        PageAnnotation mark = Assert.Single(await PlacesAsync(marked));

        RedactionResult result = Redactor.Redact(marked, [new RedactionArea(mark.PageIndex, mark.Bounds)]);

        Assert.Equal([0, 0, 0], Pixel(result.Pdf, 180, 80, print: false)[..3]);
        Assert.Equal([0, 0, 0], Pixel(result.Pdf, 61, 61, print: false)[..3]);
        Assert.Empty(await PlacesAsync(result.Pdf));
    }

    private static async Task<byte[]> EditAsync(byte[] pdf, IReadOnlyList<AnnotationEdit> edits)
    {
        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, pdf, null, Ct);
        return await session.EditAnnotationsAsync(edits, Ct);
    }

    private static async Task<IReadOnlyList<PageAnnotation>> PlacesAsync(byte[] pdf)
    {
        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, pdf, null, Ct);
        return [.. (await session.GetAnnotationPlacesAsync(Ct)).Where(p => p.Kind == AnnotationKind.Redact)];
    }

    private static byte[] Pixel(byte[] pdf, double x, double y, bool print)
    {
        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        if (print)
        {
            document.FlattenForPrinting();
        }

        byte[] bgra = new byte[4];
        document.RenderRegion(0, 1, new PixelRegion((int)x, (int)y, 1, 1), bgra);
        return bgra;
    }

    private static PageRect Rounded(PageRect r) => new(Math.Round(r.Left), Math.Round(r.Top), Math.Round(r.Right), Math.Round(r.Bottom));

    private static WorkerClient StartWorker() => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
