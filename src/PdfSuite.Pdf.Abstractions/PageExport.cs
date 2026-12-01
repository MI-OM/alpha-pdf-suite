namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// Export pages as images (roadmap Milestone 3; decisions for review, Q29): the size of each image,
/// the tiles it is rendered in, and joining them. Independent of the UI and the engines, so it is
/// tested on its own. Pixels are 32-bit BGRA, rows packed, as the renderer produces them.
/// </summary>
public static class PageExport
{
    /// <summary>
    /// The largest tile asked of the renderer, in pixels each way: the most the worker allows. A page
    /// up to 4,096 pixels each way (A4 or Letter up to 300 dpi) is one render. Tiles joined differ from
    /// one render in a few anti-aliased pixels (spike results), so only larger pages are tiled.
    /// </summary>
    public const int TileSize = 4096;

    /// <summary>
    /// The most pixels one image may have, 400 MB in memory while it is made: an A1 page at 300 dpi
    /// (70 million) fits; an A0 page at 300 dpi (140 million) needs a lower resolution.
    /// </summary>
    public const long MaxPixels = 100_000_000;

    /// <summary>The resolutions offered, in dots per inch.</summary>
    public static IReadOnlyList<int> Resolutions { get; } = [72, 150, 300];

    /// <summary>A page's image size at a resolution: the page as shown, at dpi / 72 pixels a point.</summary>
    public static (int Width, int Height) ImageSize(PageSize page, int dpi) => page.ToPixels(dpi / 72.0);

    /// <summary>Whether a page's image at this resolution is small enough to make.</summary>
    public static bool Fits(PageSize page, int dpi)
    {
        var (width, height) = ImageSize(page, dpi);
        return width > 0 && height > 0 && (long)width * height <= MaxPixels;
    }

    /// <summary>The tiles that cover an image, row by row, none larger than <paramref name="tile"/> each way.</summary>
    public static IReadOnlyList<PixelRegion> Tiles(int width, int height, int tile = TileSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(tile, 1);
        var tiles = new List<PixelRegion>();
        for (int top = 0; top < height; top += tile)
        {
            for (int left = 0; left < width; left += tile)
            {
                tiles.Add(new PixelRegion(left, top, Math.Min(tile, width - left), Math.Min(tile, height - top)));
            }
        }

        return tiles;
    }

    /// <summary>
    /// Copies a rendered tile into its place in the whole image, whose rows are <paramref name="imageStride"/>
    /// bytes apart (its width times 4 when packed).
    /// </summary>
    public static void Place(Span<byte> image, int imageStride, PixelRegion tile, ReadOnlySpan<byte> pixels)
    {
        int rowBytes = tile.Width * 4;
        for (int y = 0; y < tile.Height; y++)
        {
            pixels.Slice(y * rowBytes, rowBytes).CopyTo(image.Slice(((tile.Top + y) * imageStride) + (tile.Left * 4), rowBytes));
        }
    }

    /// <summary>An image's file name, without extension: "Report page 3".</summary>
    public static string FileName(string documentStem, int pageIndex) =>
        SplitPlan.SafeFileName($"{(string.IsNullOrWhiteSpace(documentStem) ? "Document" : documentStem.Trim())} page {pageIndex + 1}");
}
