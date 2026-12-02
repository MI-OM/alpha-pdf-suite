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

    private static byte[] Pixel(PdfiumDocument document, double x, double y)
    {
        byte[] bgra = new byte[4];
        document.RenderRegion(0, 1, new PixelRegion((int)x, (int)y, 1, 1), bgra);
        return bgra;
    }

    private static WorkerClient StartWorker() => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
