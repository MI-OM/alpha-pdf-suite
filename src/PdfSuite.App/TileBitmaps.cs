using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>Turns a tile the worker rendered (opaque BGRA, rows packed) into a bitmap the UI can draw.</summary>
internal static class TileBitmaps
{
    public static unsafe WriteableBitmap ToBitmap(RenderedTile tile)
    {
        var bitmap = new WriteableBitmap(new PixelSize(tile.Width, tile.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using ILockedFramebuffer frame = bitmap.Lock();
        ReadOnlySpan<byte> source = tile.Pixels;
        int rowBytes = tile.Width * 4;
        for (int y = 0; y < tile.Height; y++)
        {
            source.Slice(y * rowBytes, rowBytes).CopyTo(new Span<byte>((byte*)frame.Address + ((long)y * frame.RowBytes), rowBytes));
        }

        return bitmap;
    }
}
