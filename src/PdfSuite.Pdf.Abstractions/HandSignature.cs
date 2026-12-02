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
    string Author = "") : AnnotationEdit(PageIndex)
{
    public const double DefaultWidth = 180;
    public const double MinWidth = 24;
    public const int MaxTextLength = 100;

    /// <summary>The ink: a dark blue, as a pen's (13.9:1 on white).</summary>
    public static AnnotationColor Ink { get; } = new(0.05, 0.1, 0.35);
}
