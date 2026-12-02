using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Images to make pages of (decisions for review, Q63). A JPEG whose header says it has one or three
/// colour components and is only turned, not mirrored, goes to the worker as it is, to be put in the
/// PDF untouched; any other image is decoded here (Skia, through Avalonia), set on white where it is
/// see-through, and sent as RGB pixels. Decoding here, not in the worker, is because the worker has
/// no image decoder; the files are ones the reader chose from their own device.
/// </summary>
internal static class ImageLoader
{
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff"];

    public static FilePickerFileType ImageFiles { get; } = new("Images")
    {
        Patterns = [.. Extensions.Select(e => "*" + e)],
        MimeTypes = ["image/jpeg", "image/png", "image/bmp", "image/gif", "image/webp", "image/tiff"],
        AppleUniformTypeIdentifiers = ["public.image"],
    };

    public static bool IsImageName(string name) => Extensions.Contains(Path.GetExtension(name).ToLowerInvariant());

    /// <summary>The image as a page's source, or null when it cannot be read or is too large.</summary>
    public static unsafe ImageInput? Load(byte[] data)
    {
        if (data.LongLength > ImageInput.MaxBytes)
        {
            return null;
        }

        if (JpegInfo.Read(data) is JpegInfo jpeg && jpeg.Components is 1 or 3 && JpegInfo.TurnsFor(jpeg.Orientation) is int turns
            && jpeg.Width <= ImageInput.MaxSide && jpeg.Height <= ImageInput.MaxSide)
        {
            return new ImageInput(data, ImageEncoding.Jpeg, jpeg.Width, jpeg.Height, jpeg.Dpi, turns);
        }

        try
        {
            using var decoded = new Bitmap(new MemoryStream(data));
            PixelSize size = decoded.PixelSize;
            if (size.Width < 1 || size.Height < 1 || size.Width > ImageInput.MaxSide || size.Height > ImageInput.MaxSide
                || (long)size.Width * size.Height * 3 > ImageInput.MaxBytes)
            {
                return null;
            }

            // Drawn on white, as the page under it, then read back as pixels.
            using var target = new RenderTargetBitmap(size, new Vector(96, 96));
            using (DrawingContext context = target.CreateDrawingContext())
            {
                context.FillRectangle(Brushes.White, new Rect(0, 0, size.Width, size.Height));
                context.DrawImage(decoded, new Rect(0, 0, size.Width, size.Height));
            }

            byte[] bgra = new byte[size.Width * size.Height * 4];
            fixed (byte* buffer = bgra)
            {
                target.CopyPixels(new PixelRect(size), (nint)buffer, bgra.Length, size.Width * 4);
            }

            byte[] rgb = new byte[size.Width * size.Height * 3];
            for (int i = 0, o = 0; i < bgra.Length; i += 4, o += 3)
            {
                (rgb[o], rgb[o + 1], rgb[o + 2]) = (bgra[i + 2], bgra[i + 1], bgra[i]);
            }

            return new ImageInput(rgb, ImageEncoding.Rgb, size.Width, size.Height, decoded.Dpi.X, 0);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or IOException or OutOfMemoryException)
        {
            return null;
        }
    }
}
