using System.Runtime.InteropServices;
using PdfSuite.Pdf.Abstractions;
using SkiaSharp;

namespace PdfSuite.Pdf.Worker;

/// <summary>
/// Makes the JPEGs Compress PDF stores (decisions for review, Q70), with Skia, which the app
/// already ships: a picture's samples (or a JPEG, decoded here, in the worker, as it comes from the
/// document) are resampled with mipmaps, which keeps fine detail from shimmering, and encoded at the
/// quality asked for, gray as gray and RGB as RGB.
/// </summary>
public sealed class SkiaPictureRecoder : IPictureRecoder
{
    public byte[]? Recode(PictureToRecode picture)
    {
        if (picture.Components is not (1 or 3) || picture.TargetWidth <= 0 || picture.TargetHeight <= 0)
        {
            return null;
        }

        using SKBitmap? source = picture.IsJpeg ? Decode(picture) : FromSamples(picture);
        if (source is null || source.Width != picture.Width || source.Height != picture.Height)
        {
            return null;
        }

        SKBitmap scaled = source;
        try
        {
            if (picture.TargetWidth != picture.Width || picture.TargetHeight != picture.Height)
            {
                var info = new SKImageInfo(picture.TargetWidth, picture.TargetHeight, source.ColorType, SKAlphaType.Opaque);
                scaled = source.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                if (scaled is null)
                {
                    return null;
                }
            }

            using SKData? encoded = scaled.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(picture.Quality, 1, 100));
            return encoded?.ToArray();
        }
        finally
        {
            if (!ReferenceEquals(scaled, source))
            {
                scaled?.Dispose();
            }
        }
    }

    // A JPEG decoded as gray or RGB, as its components say.
    private static SKBitmap? Decode(PictureToRecode picture)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(picture.Data));
        if (codec is null)
        {
            return null;
        }

        SKColorType type = picture.Components == 1 ? SKColorType.Gray8 : SKColorType.Rgba8888;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, type, SKAlphaType.Opaque);
        var bitmap = new SKBitmap(info);
        SKCodecResult result = codec.GetPixels(info, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            bitmap.Dispose();
            return null;
        }

        return bitmap;
    }

    // Samples, row after row, into a gray or RGBA bitmap.
    private static SKBitmap FromSamples(PictureToRecode picture)
    {
        int width = picture.Width, height = picture.Height;
        bool gray = picture.Components == 1;
        var bitmap = new SKBitmap(new SKImageInfo(width, height, gray ? SKColorType.Gray8 : SKColorType.Rgba8888, SKAlphaType.Opaque));
        nint pixels = bitmap.GetPixels();
        int rowBytes = bitmap.RowBytes;
        byte[] row = new byte[gray ? width : width * 4];
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> source = picture.Data.AsSpan(y * width * picture.Components, width * picture.Components);
            if (gray)
            {
                source.CopyTo(row);
            }
            else
            {
                for (int x = 0; x < width; x++)
                {
                    row[(x * 4) + 0] = source[(x * 3) + 0];
                    row[(x * 4) + 1] = source[(x * 3) + 1];
                    row[(x * 4) + 2] = source[(x * 3) + 2];
                    row[(x * 4) + 3] = 255;
                }
            }

            Marshal.Copy(row, 0, pixels + (y * rowBytes), row.Length);
        }

        return bitmap;
    }
}
