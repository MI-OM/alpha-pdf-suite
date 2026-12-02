using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>A picture of a signature, placed as a signature stamp (decisions for review, Q77).</summary>
public sealed class PictureSignatureTests
{
    [Fact]
    public async Task APictureSignature_DrawsItsInk_AndShowsThePageThroughTheRest()
    {
        // 200 by 80 pixels: the left half dark blue ink, the right half see-through.
        const int width = 200, height = 80;
        byte[] rgb = new byte[width * height * 3], alpha = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width) + x;
                (rgb[i * 3], rgb[(i * 3) + 1], rgb[(i * 3) + 2]) = ((byte)13, (byte)26, (byte)89);
                alpha[i] = x < width / 2 ? (byte)255 : (byte)0;
            }
        }

        var picture = new PlacedPicture(width, height, rgb, alpha);
        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, Fixtures.SimpleText(), null, Ct);

        byte[] signed = await session.EditAnnotationsAsync([new AddSignature(0, 400, 600, 180, [], string.Empty, "Tester", picture)], Ct);

        using var document = (PdfiumDocument)new PdfiumEngine().Open(signed);
        // 180 points wide, so 72 high; the ink is the left 90 points.
        byte[] ink = Pixel(document, 440, 636), clear = Pixel(document, 530, 636);
        Assert.True(ink[0] > 60 && ink[2] < 40, $"The ink should be dark blue, not {ink[2]},{ink[1]},{ink[0]}.");
        Assert.Equal([255, 255, 255], clear[..3]);
        using DocumentSession reopened = await DocumentSession.OpenAsync(StartWorker, signed, null, Ct);
        PageAnnotation stamp = Assert.Single(await reopened.GetAnnotationPlacesAsync(Ct), a => a.Kind == AnnotationKind.Stamp);
        Assert.Equal(180, stamp.Bounds.Right - stamp.Bounds.Left, 1);
        Assert.Equal(72, stamp.Bounds.Bottom - stamp.Bounds.Top, 1);
    }

    // Add Image (Q78): a picture placed as a stamp draws, and Flatten makes it part of the page.
    [Fact]
    public async Task APlacedPicture_Draws_AndFlattenMakesItPartOfThePage()
    {
        const int width = 120, height = 60;
        byte[] rgb = new byte[width * height * 3], alpha = new byte[width * height];
        Array.Fill(alpha, (byte)255);
        for (int i = 0; i < width * height; i++)
        {
            (rgb[i * 3], rgb[(i * 3) + 1], rgb[(i * 3) + 2]) = ((byte)200, (byte)30, (byte)30);
        }

        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, Fixtures.SimpleText(), null, Ct);
        byte[] placed = await session.EditAnnotationsAsync([new AddPicture(0, 400, 600, 120, new PlacedPicture(width, height, rgb, alpha), "Tester")], Ct);

        using (var document = (PdfiumDocument)new PdfiumEngine().Open(placed))
        {
            byte[] red = Pixel(document, 460, 630);
            Assert.True(red[2] > 150 && red[1] < 80, $"The picture should be red, not {red[2]},{red[1]},{red[0]}.");
        }

        using DocumentSession withPicture = await DocumentSession.OpenAsync(StartWorker, placed, null, Ct);
        PageAnnotation stamp = Assert.Single(await withPicture.GetAnnotationPlacesAsync(Ct), a => a.Kind == AnnotationKind.Stamp);
        Assert.Equal(AddPicture.Comment, stamp.Contents);
        Assert.Equal(new PageRect(400, 600, 520, 660), new PageRect(Math.Round(stamp.Bounds.Left), Math.Round(stamp.Bounds.Top), Math.Round(stamp.Bounds.Right), Math.Round(stamp.Bounds.Bottom)));

        (byte[] flat, int flattened, _) = await withPicture.FlattenCommentsAsync(Ct);
        Assert.Equal(1, flattened);
        using var flattenedDocument = (PdfiumDocument)new PdfiumEngine().Open(flat);
        byte[] stillRed = Pixel(flattenedDocument, 460, 630);
        Assert.True(stillRed[2] > 150 && stillRed[1] < 80, "The flattened picture should still be drawn.");
        using DocumentSession after = await DocumentSession.OpenAsync(StartWorker, flat, null, Ct);
        Assert.Empty(await after.GetAnnotationPlacesAsync(Ct));
    }

    private static byte[] Pixel(PdfiumDocument document, double x, double y)
    {
        byte[] bgra = new byte[4];
        document.RenderRegion(0, 1, new PixelRegion((int)x, (int)y, 1, 1), bgra);
        return bgra;
    }

    private static WorkerClient StartWorker() => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
