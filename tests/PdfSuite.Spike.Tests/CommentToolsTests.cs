using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>Lines, arrows and callouts (decisions for review, Q80).</summary>
public sealed class CommentToolsTests
{
    [Fact]
    public async Task AnArrow_IsALineAnnotation_DrawnWithItsHead_ThatMovesAndRecolors()
    {
        byte[] pdf = await EditAsync(Fixtures.SimpleText(), [new AddLine(0, new PagePoint(400, 600), new PagePoint(550, 600), AnnotationColor.Blue, 3, Arrow: true, Author: "Tester")]);

        using (QpdfEdit edit = QpdfEdit.Open(pdf))
        {
            QpdfObject annotation = edit.Items(edit.Get(edit.Page(0), "/Annots")).Single();
            Assert.Equal("/Line", edit.NameValue(edit.Get(annotation, "/Subtype")));
            Assert.Equal("/OpenArrow", edit.NameValue(edit.Items(edit.Get(annotation, "/LE"))[1]));
        }

        Assert.True(IsInk(pdf, 475, 600), "The line should be drawn along its middle.");
        Assert.True(IsInk(pdf, 545, 597), "The arrowhead should be drawn at its end.");
        Assert.False(IsInk(pdf, 475, 620), "Nothing should be drawn away from the line.");

        PageAnnotation line = Assert.Single(await PlacesAsync(pdf));
        Assert.Equal(AnnotationKind.Line, line.Kind);
        byte[] moved = await EditAsync(pdf, [new MoveAnnotation(0, line.Index, 0, 50)]);
        Assert.True(IsInk(moved, 475, 650), "The moved line should be drawn 50 points lower.");
        Assert.False(IsInk(moved, 475, 600), "Nothing should be left where it was.");

        byte[] red = await EditAsync(moved, [new SetAnnotationColor(0, line.Index, AnnotationColor.Red)]);
        byte[] pixel = Pixel(red, 475, 650);
        Assert.True(pixel[2] > 150 && pixel[0] < 100, "The recoloured line should be red.");
    }

    [Fact]
    public async Task ALine_TooShort_IsRefused()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => EditAsync(Fixtures.SimpleText(), [new AddLine(0, new PagePoint(100, 100), new PagePoint(100.5, 100), AnnotationColor.Red)]));
    }

    [Fact]
    public async Task ACallout_PointsAtItsSpot_AndKeepsPointingThroughEdits()
    {
        // The box at (300, 500), 200 wide; it points at (150, 650) on the page as shown.
        byte[] pdf = await EditAsync(Fixtures.SimpleText(), [new AddTextBox(0, new PageRect(300, 500, 500, 520), "Look here", AnnotationColor.Red, Author: "Tester", Pointer: new PagePoint(150, 650))]);

        Assert.Equal((150.0, 650.0), Pointer(pdf));
        // The leader runs from the box's left side, (300, 510), to the spot: a fifth of the way along is (180, 622).
        Assert.True(IsInkNear(pdf, 180, 622), "The leader should be drawn near the spot it points at.");
        Assert.True(IsInk(pdf, 400, 500), "The box's border should be drawn.");
        int index = Assert.Single(await PlacesAsync(pdf)).Index;

        byte[] edited = await EditAsync(pdf, [new SetAnnotationComment(0, index, "Look here, please")]);
        Assert.Equal((150.0, 650.0), Pointer(edited));

        PageRect whole = Assert.Single(await PlacesAsync(edited)).Bounds;
        byte[] resized = await EditAsync(edited, [new ResizeAnnotation(0, index, new PageRect(whole.Left, whole.Top, whole.Right + 60, whole.Bottom))]);
        Assert.Equal((150.0, 650.0), Pointer(resized));

        byte[] moved = await EditAsync(resized, [new MoveAnnotation(0, index, 20, -30)]);
        Assert.Equal((170.0, 620.0), Pointer(moved));
        Assert.True(IsInkNear(moved, 170, 620), "The moved leader and its arrow should be drawn at its new spot.");
        Assert.False(IsInkNear(moved, 150, 650), "Nothing should be left at the old spot.");
    }

    // The pointed-at spot, from /CL, on the page as shown (the fixture's pages are upright, 792 high).
    private static (double X, double Y) Pointer(byte[] pdf)
    {
        using QpdfEdit edit = QpdfEdit.Open(pdf);
        QpdfObject annotation = edit.Items(edit.Get(edit.Page(0), "/Annots")).Single();
        Assert.True(edit.IsName(edit.Get(annotation, "/IT"), "/FreeTextCallout"));
        IReadOnlyList<QpdfObject> leader = edit.Items(edit.Get(annotation, "/CL"));
        return (Math.Round(edit.NumberValue(leader[0])), Math.Round(792 - edit.NumberValue(leader[1])));
    }

    private static bool IsInkNear(byte[] pdf, double x, double y) =>
        new[] { -1, 0, 1 }.Any(dx => new[] { -1, 0, 1 }.Any(dy => IsInk(pdf, x + dx, y + dy)));

    private static bool IsInk(byte[] pdf, double x, double y)
    {
        byte[] p = Pixel(pdf, x, y);
        return p[0] < 200 || p[1] < 200 || p[2] < 200;
    }

    private static byte[] Pixel(byte[] pdf, double x, double y)
    {
        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        byte[] bgra = new byte[4];
        document.RenderRegion(0, 1, new PixelRegion((int)x, (int)y, 1, 1), bgra);
        return bgra;
    }

    private static async Task<byte[]> EditAsync(byte[] pdf, IReadOnlyList<AnnotationEdit> edits)
    {
        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, pdf, null, Ct);
        return await session.EditAnnotationsAsync(edits, Ct);
    }

    private static async Task<IReadOnlyList<PageAnnotation>> PlacesAsync(byte[] pdf)
    {
        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, pdf, null, Ct);
        return await session.GetAnnotationPlacesAsync(Ct);
    }

    private static WorkerClient StartWorker() => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
