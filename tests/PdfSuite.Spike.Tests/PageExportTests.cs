using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>Export pages as images: sizes, tiles, and joining them (roadmap Milestone 3).</summary>
public sealed class PageExportTests
{
    [Fact]
    public void ImageSizes_FollowTheResolution_AndHugeOnesAreRefused()
    {
        var letter = new PageSize(612, 792);
        Assert.Equal((612, 792), PageExport.ImageSize(letter, 72));
        Assert.Equal((1275, 1650), PageExport.ImageSize(letter, 150));
        Assert.Equal((2550, 3300), PageExport.ImageSize(letter, 300));
        Assert.True(PageExport.Fits(letter, 300));
        Assert.True(PageExport.Fits(new PageSize(1684, 2384), 300));
        Assert.False(PageExport.Fits(new PageSize(2384, 3370), 300));
        Assert.True(PageExport.Fits(new PageSize(2384, 3370), 150));
    }

    [Fact]
    public void Tiles_CoverTheImageExactlyOnce()
    {
        IReadOnlyList<PixelRegion> tiles = PageExport.Tiles(5000, 3000, 2048);
        Assert.Equal(6, tiles.Count);
        Assert.Equal(5000L * 3000, tiles.Sum(t => (long)t.Width * t.Height));
        Assert.All(tiles, t => Assert.True(t.Width <= 2048 && t.Height <= 2048));
        Assert.Equal(new PixelRegion(4096, 2048, 904, 952), tiles[^1]);
        Assert.Equal("Report page 3", PageExport.FileName("Report", 2));
        Assert.Equal("Document page 1", PageExport.FileName(" ", 0));
    }

    // Rendering in tiles through the worker and joining them gives the same image as one render of
    // the whole page, so a page too big for one tile comes out whole.
    [Fact]
    public async Task TilesJoined_MatchOneRenderOfTheWholePage()
    {
        byte[] source = Fixtures.SimpleText();
        const int Dpi = 150;
        var engine = new PdfiumEngine();
        PageSize size;
        byte[] whole;
        using (IPdfDocument document = engine.Open(source))
        {
            size = document.GetPageSize(0);
            var (w, h) = PageExport.ImageSize(size, Dpi);
            whole = new byte[w * h * 4];
            document.RenderRegion(0, Dpi / 72.0, new PixelRegion(0, 0, w, h), whole);
        }

        var (width, height) = PageExport.ImageSize(size, Dpi);
        byte[] joined = new byte[width * height * 4];
        using DocumentSession session = await DocumentSession.OpenAsync(
            () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath())), source, null, TestContext.Current.CancellationToken);
        foreach (PixelRegion tile in PageExport.Tiles(width, height, 500))
        {
            using RenderedTile rendered = await session.RenderTileAsync(0, Dpi / 72.0, tile, TestContext.Current.CancellationToken);
            PageExport.Place(joined, width * 4, tile, rendered.Pixels);
        }

        // Small tiles, as a page too large for one render would need: a few anti-aliased pixels differ
        // (0.07% of bytes here, at seams and elsewhere), nothing a reader would see.
        int differing = Enumerable.Range(0, whole.Length).Count(i => Math.Abs(whole[i] - joined[i]) > 8);
        Assert.True(differing <= whole.Length / 1_000, $"{differing} of {whole.Length} bytes differ.");
        Assert.Contains(joined.Where((_, i) => i % 4 == 0), b => b < 100);

        // At the export's own tile size, this page is one render: identical to the whole page.
        IReadOnlyList<PixelRegion> exportTiles = PageExport.Tiles(width, height);
        PixelRegion only = Assert.Single(exportTiles);
        using RenderedTile single = await session.RenderTileAsync(0, Dpi / 72.0, only, TestContext.Current.CancellationToken);
        Assert.True(single.Pixels.SequenceEqual(whole));
    }
}
