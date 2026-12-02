using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Pictures to place on a page, such as a photo or scan of a signature (decisions for review, Q77):
/// decoded here (Skia, through Avalonia), kept see-through where they are, turned as a photo's EXIF
/// orientation says, and made at most <see cref="PlacedPicture.MaxSide"/> pixels on a side. With
/// <c>removePaper</c>, the paper behind ink is made see-through: the paper's brightness is taken
/// from the picture's lightest tenth, and each pixel keeps opacity by how much darker it is, so
/// ink edges stay smooth; a picture that already has see-through parts, or a dark one, is left as it
/// is. Empty margins are then cut off.
/// </summary>
internal static class PictureLoader
{
    public static unsafe PlacedPicture? Load(byte[] data, bool removePaper)
    {
        if (data.LongLength > ImageInput.MaxBytes)
        {
            return null;
        }

        try
        {
            using var decoded = new Bitmap(new MemoryStream(data));
            PixelSize source = decoded.PixelSize;
            if (source.Width < 1 || source.Height < 1 || source.Width > ImageInput.MaxSide || source.Height > ImageInput.MaxSide)
            {
                return null;
            }

            double scale = Math.Min(1, (double)PlacedPicture.MaxSide / Math.Max(source.Width, source.Height));
            var size = new PixelSize(Math.Max(1, (int)Math.Round(source.Width * scale)), Math.Max(1, (int)Math.Round(source.Height * scale)));
            using var target = new RenderTargetBitmap(size, new Vector(96, 96));
            using (DrawingContext context = target.CreateDrawingContext())
            {
                context.DrawImage(decoded, new Rect(0, 0, size.Width, size.Height));
            }

            byte[] bgra = new byte[size.Width * size.Height * 4];
            fixed (byte* buffer = bgra)
            {
                target.CopyPixels(new PixelRect(size), (nint)buffer, bgra.Length, size.Width * 4);
            }

            // Premultiplied BGRA to RGB and opacity.
            int pixels = size.Width * size.Height;
            byte[] rgb = new byte[pixels * 3], alpha = new byte[pixels];
            for (int i = 0; i < pixels; i++)
            {
                int a = bgra[(i * 4) + 3];
                alpha[i] = (byte)a;
                if (a > 0)
                {
                    rgb[i * 3] = (byte)Math.Min(255, bgra[(i * 4) + 2] * 255 / a);
                    rgb[(i * 3) + 1] = (byte)Math.Min(255, bgra[(i * 4) + 1] * 255 / a);
                    rgb[(i * 3) + 2] = (byte)Math.Min(255, bgra[i * 4] * 255 / a);
                }
            }

            var picture = new PlacedPicture(size.Width, size.Height, rgb, alpha);
            if (JpegInfo.Read(data) is JpegInfo jpeg && JpegInfo.TurnsFor(jpeg.Orientation) is int turns)
            {
                for (int t = 0; t < turns; t++)
                {
                    picture = Turn(picture);
                }
            }

            if (removePaper)
            {
                RemovePaper(picture);
            }

            return Trim(picture);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or IOException or OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>The picture as a bitmap to show, on nothing.</summary>
    public static unsafe WriteableBitmap Preview(PlacedPicture picture)
    {
        var bitmap = new WriteableBitmap(new PixelSize(picture.Width, picture.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using ILockedFramebuffer frame = bitmap.Lock();
        for (int y = 0; y < picture.Height; y++)
        {
            byte* row = (byte*)frame.Address + ((long)y * frame.RowBytes);
            for (int x = 0; x < picture.Width; x++)
            {
                int i = (y * picture.Width) + x;
                row[(x * 4) + 0] = picture.Rgb[(i * 3) + 2];
                row[(x * 4) + 1] = picture.Rgb[(i * 3) + 1];
                row[(x * 4) + 2] = picture.Rgb[i * 3];
                row[(x * 4) + 3] = picture.Alpha[i];
            }
        }

        return bitmap;
    }

    /// <summary>The picture as PNG, to remember it.</summary>
    public static byte[] Png(PlacedPicture picture)
    {
        using WriteableBitmap bitmap = Preview(picture);
        using var output = new MemoryStream();
        bitmap.Save(output, PngBitmapEncoderOptions.Default);
        return output.ToArray();
    }

    private static void RemovePaper(PlacedPicture picture)
    {
        byte[] alpha = picture.Alpha, rgb = picture.Rgb;
        int pixels = alpha.Length;
        if (alpha.Count(a => a < 250) > pixels / 20)
        {
            // Already see-through around the ink: a prepared signature.
            return;
        }

        int[] histogram = new int[256];
        for (int i = 0; i < pixels; i++)
        {
            histogram[Luminance(rgb, i)]++;
        }

        // The paper: the brightness the lightest tenth of the picture reaches down to.
        int paper = 255, seen = 0;
        while (paper > 0 && (seen += histogram[paper]) < pixels / 10)
        {
            paper--;
        }

        if (paper < 128)
        {
            return;
        }

        for (int i = 0; i < pixels; i++)
        {
            double ink = Math.Clamp((paper - 12 - Luminance(rgb, i)) / 50.0, 0, 1);
            alpha[i] = (byte)Math.Round(alpha[i] * ink);
        }
    }

    private static int Luminance(byte[] rgb, int i) =>
        Math.Clamp((int)((0.299 * rgb[i * 3]) + (0.587 * rgb[(i * 3) + 1]) + (0.114 * rgb[(i * 3) + 2])), 0, 255);

    // The picture without its empty margins, keeping a few pixels round what shows.
    private static PlacedPicture Trim(PlacedPicture picture)
    {
        int left = picture.Width, top = picture.Height, right = -1, bottom = -1;
        for (int y = 0; y < picture.Height; y++)
        {
            for (int x = 0; x < picture.Width; x++)
            {
                if (picture.Alpha[(y * picture.Width) + x] >= 16)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        if (right < 0)
        {
            return picture;
        }

        int pad = 4;
        left = Math.Max(0, left - pad);
        top = Math.Max(0, top - pad);
        right = Math.Min(picture.Width - 1, right + pad);
        bottom = Math.Min(picture.Height - 1, bottom + pad);
        int width = right - left + 1, height = bottom - top + 1;
        if (width == picture.Width && height == picture.Height)
        {
            return picture;
        }

        byte[] rgb = new byte[width * height * 3], alpha = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            Array.Copy(picture.Rgb, (((top + y) * picture.Width) + left) * 3, rgb, y * width * 3, width * 3);
            Array.Copy(picture.Alpha, ((top + y) * picture.Width) + left, alpha, y * width, width);
        }

        return new PlacedPicture(width, height, rgb, alpha);
    }

    // A quarter turn clockwise.
    private static PlacedPicture Turn(PlacedPicture picture)
    {
        int width = picture.Height, height = picture.Width;
        byte[] rgb = new byte[picture.Rgb.Length], alpha = new byte[picture.Alpha.Length];
        for (int y = 0; y < picture.Height; y++)
        {
            for (int x = 0; x < picture.Width; x++)
            {
                int from = (y * picture.Width) + x, to = (x * width) + (width - 1 - y);
                alpha[to] = picture.Alpha[from];
                rgb[to * 3] = picture.Rgb[from * 3];
                rgb[(to * 3) + 1] = picture.Rgb[(from * 3) + 1];
                rgb[(to * 3) + 2] = picture.Rgb[(from * 3) + 2];
            }
        }

        return new PlacedPicture(width, height, rgb, alpha);
    }
}
