namespace PdfSuite.Pdf.Abstractions;

/// <summary>How hard Compress PDF works (decisions for review, Q70).</summary>
public enum CompressionStrength
{
    /// <summary>The file is packed tighter; no picture changes.</summary>
    KeepQuality = 0,

    /// <summary>Pictures sharper than 150 pixels an inch at the size of the largest page are made 150.</summary>
    Balanced = 1,

    /// <summary>Pictures down to 96 pixels an inch, and photos compressed further.</summary>
    Smallest = 2,
}

/// <summary>What each strength does to pictures.</summary>
public static class CompressionSettings
{
    /// <summary>The most pixels an inch a picture keeps, at the size of the document's largest page; null keeps every picture as it is.</summary>
    public static int? PixelsPerInch(CompressionStrength strength) => strength switch
    {
        CompressionStrength.Balanced => 150,
        CompressionStrength.Smallest => 96,
        _ => null,
    };

    /// <summary>The JPEG quality, 1 to 100, for pictures made smaller.</summary>
    public static int JpegQuality(CompressionStrength strength) => strength == CompressionStrength.Smallest ? 60 : 80;

    /// <summary>Whether photos already small enough are compressed again at <see cref="JpegQuality"/>, kept only if that saves a tenth.</summary>
    public static bool RecompressPhotos(CompressionStrength strength) => strength == CompressionStrength.Smallest;
}

/// <summary>A compressed document, how many pictures were made smaller and how many other streams packed tighter.</summary>
public sealed record CompressionResult(byte[] Pdf, int Pictures, int Streams);

/// <summary>
/// A picture to make smaller: its samples, 8 bits a component, gray (1) or RGB (3), row after row
/// with no padding; or, when <see cref="IsJpeg"/>, a JPEG's bytes. The result is a JPEG of
/// <see cref="TargetWidth"/> by <see cref="TargetHeight"/> with the same number of components.
/// </summary>
public sealed record PictureToRecode(int Width, int Height, int Components, byte[] Data, bool IsJpeg, int TargetWidth, int TargetHeight, int Quality);

/// <summary>Makes a JPEG of a picture, resampled; null if it cannot.</summary>
public interface IPictureRecoder
{
    byte[]? Recode(PictureToRecode picture);
}
