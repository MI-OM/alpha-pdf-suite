namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// A signature the reader draws or types, placed on a page (decisions for review, Q56): its top-left
/// corner at (<paramref name="X"/>, <paramref name="Y"/>) on the page as shown, <paramref name="Width"/>
/// points wide, as tall as its shape needs, kept on the page. Drawn, it is its
/// <paramref name="Strokes"/>, in the drawing pad's own units with y down, fitted to the width; typed,
/// it is its <paramref name="Text"/>, set in Times Italic. It is written as a stamp, so it moves,
/// resizes and flattens like one, and its comment says it is a signature. It is not a digital
/// signature: it proves nothing about who placed it.
/// </summary>
public sealed record AddSignature(
    int PageIndex,
    double X,
    double Y,
    double Width,
    IReadOnlyList<IReadOnlyList<PagePoint>> Strokes,
    string Text,
    string Author = "",
    PlacedPicture? Picture = null) : AnnotationEdit(PageIndex)
{
    public const double DefaultWidth = 180;
    public const double MinWidth = 24;
    public const int MaxTextLength = 100;

    /// <summary>The ink: a dark blue, as a pen's (13.9:1 on white).</summary>
    public static AnnotationColor Ink { get; } = new(0.05, 0.1, 0.35);
}

/// <summary>
/// A picture to place on a page (decisions for review, Q77): its size in pixels, its RGB samples row
/// after row, and its opacity, one byte a pixel (255 opaque), which becomes the picture's soft mask.
/// </summary>
public sealed record PlacedPicture(int Width, int Height, byte[] Rgb, byte[] Alpha)
{
    /// <summary>The longest side kept, in pixels: sharp at 300 pixels an inch over more than 6 inches.</summary>
    public const int MaxSide = 2000;

    public bool IsValid => Width is > 0 and <= MaxSide && Height is > 0 and <= MaxSide
        && Rgb.LongLength == (long)Width * Height * 3 && Alpha.LongLength == (long)Width * Height;
}

/// <summary>
/// Places a picture on the page (decisions for review, Q78): a stamp showing it,
/// <paramref name="Width"/> points wide with its top left at (<paramref name="X"/>, <paramref name="Y"/>)
/// on the page as shown, keeping its proportions and kept on the page. It is moved, resized and
/// deleted like a comment, and made part of the page by Flatten.
/// </summary>
public sealed record AddPicture(int PageIndex, double X, double Y, double Width, PlacedPicture Picture, string Author = "") : AnnotationEdit(PageIndex)
{
    public const double MinWidth = 8;

    /// <summary>The comment the picture's stamp carries, which also names it in the Comments list.</summary>
    public const string Comment = "Picture";
}
