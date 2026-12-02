namespace PdfSuite.Pdf.Abstractions;

/// <summary>How an image's data is given: a JPEG file's bytes, kept as they are, or 8-bit RGB pixels.</summary>
public enum ImageEncoding
{
    Jpeg = 1,
    Rgb = 2,
}

/// <summary>
/// One image to make a page of (decisions for review, Q63): its data, its size in pixels, its
/// resolution (dots per inch, which sets the page's size) and how many quarter turns clockwise to
/// show it (from a photo's EXIF orientation).
/// </summary>
public sealed record ImageInput(byte[] Data, ImageEncoding Encoding, int Width, int Height, double Dpi, int QuarterTurns)
{
    public const int MaxSide = 20_000;
    public const long MaxBytes = 256L * 1024 * 1024;

    /// <summary>The longest side of a page made from an image, in points: 17 inches.</summary>
    public const double MaxPageSide = 17 * 72;
}

/// <summary>What a JPEG file's header says: its size, colour components, resolution and orientation.</summary>
public readonly record struct JpegInfo(int Width, int Height, int Components, double Dpi, int Orientation)
{
    /// <summary>
    /// Reads a JPEG's start-of-frame, JFIF density and EXIF orientation; null for anything else or a
    /// header that does not hold together. It reads markers only, never the image data.
    /// </summary>
    public static JpegInfo? Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            return null;
        }

        double dpi = 0;
        int orientation = 1;
        int i = 2;
        while (i + 4 <= data.Length)
        {
            if (data[i] != 0xFF)
            {
                return null;
            }

            byte marker = data[i + 1];
            if (marker == 0xFF)
            {
                i++;
                continue;
            }

            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                i += 2;
                continue;
            }

            int length = (data[i + 2] << 8) | data[i + 3];
            if (length < 2 || i + 2 + length > data.Length)
            {
                return null;
            }

            ReadOnlySpan<byte> segment = data.Slice(i + 4, length - 2);
            if (marker == 0xE0 && segment.Length >= 12 && segment[..5].SequenceEqual("JFIF\0"u8))
            {
                int units = segment[7], x = (segment[8] << 8) | segment[9];
                dpi = units == 1 ? x : units == 2 ? x * 2.54 : dpi;
            }
            else if (marker == 0xE1 && segment.Length > 14 && segment[..6].SequenceEqual("Exif\0\0"u8))
            {
                orientation = ExifOrientation(segment[6..]) ?? orientation;
            }
            else if (marker is (>= 0xC0 and <= 0xC3) or (>= 0xC5 and <= 0xC7) or (>= 0xC9 and <= 0xCB) or (>= 0xCD and <= 0xCF))
            {
                if (segment.Length < 6)
                {
                    return null;
                }

                int height = (segment[1] << 8) | segment[2], width = (segment[3] << 8) | segment[4], components = segment[5];
                return width > 0 && height > 0 ? new JpegInfo(width, height, components, dpi, orientation) : null;
            }
            else if (marker == 0xDA)
            {
                return null;
            }

            i += 2 + length;
        }

        return null;
    }

    // The orientation tag (0x0112) of a TIFF header's first directory, either byte order.
    private static int? ExifOrientation(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8)
        {
            return null;
        }

        bool little = tiff[0] == 'I' && tiff[1] == 'I';
        if (!little && !(tiff[0] == 'M' && tiff[1] == 'M'))
        {
            return null;
        }

        long directory = U32(tiff, little, 4);
        if (directory < 8 || directory + 2 > tiff.Length)
        {
            return null;
        }

        int entries = U16(tiff, little, (int)directory);
        for (int e = 0; e < entries && e < 512; e++)
        {
            int at = (int)directory + 2 + (e * 12);
            if (at + 12 > tiff.Length)
            {
                return null;
            }

            if (U16(tiff, little, at) == 0x0112)
            {
                int value = U16(tiff, little, at + 8);
                return value is >= 1 and <= 8 ? value : null;
            }
        }

        return null;
    }

    private static int U16(ReadOnlySpan<byte> tiff, bool little, int at) =>
        at < 0 || at + 2 > tiff.Length ? -1 : little ? tiff[at] | (tiff[at + 1] << 8) : (tiff[at] << 8) | tiff[at + 1];

    private static long U32(ReadOnlySpan<byte> tiff, bool little, int at) => at < 0 || at + 4 > tiff.Length ? -1 : little
        ? (long)((uint)tiff[at] | ((uint)tiff[at + 1] << 8) | ((uint)tiff[at + 2] << 16) | ((uint)tiff[at + 3] << 24))
        : (long)(((uint)tiff[at] << 24) | ((uint)tiff[at + 1] << 16) | ((uint)tiff[at + 2] << 8) | tiff[at + 3]);

    /// <summary>Quarter turns clockwise for an EXIF orientation that only turns (1, 6, 3, 8); null for a mirrored one.</summary>
    public static int? TurnsFor(int orientation) => orientation switch
    {
        1 => 0,
        6 => 1,
        3 => 2,
        8 => 3,
        _ => null,
    };
}
