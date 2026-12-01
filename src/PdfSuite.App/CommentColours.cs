using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// The colours offered for new comments (decisions for review, Q22). Each has a light shade, for
/// highlights and notes, which multiply with the page or sit on it and must keep black text readable,
/// and a dark shade for the thin lines of underlines and strikethroughs, which must stand out.
/// "Standard" gives each kind its usual colour. Every choice is named, so colour is never the only cue.
/// </summary>
internal sealed record CommentColour(string Name, AnnotationColor? Light, AnnotationColor? Dark)
{
    public static IReadOnlyList<CommentColour> All { get; } =
    [
        new("Standard", null, null),
        new("Yellow", AnnotationColor.Yellow, new AnnotationColor(0.8, 0.6, 0)),
        new("Green", new AnnotationColor(0.55, 0.9, 0.45), AnnotationColor.Green),
        new("Blue", new AnnotationColor(0.55, 0.8, 1), AnnotationColor.Blue),
        new("Pink", new AnnotationColor(1, 0.6, 0.8), new AnnotationColor(0.85, 0.2, 0.5)),
        new("Red", new AnnotationColor(1, 0.55, 0.5), AnnotationColor.Red),
    ];

    /// <summary>The colour for a new comment of this kind.</summary>
    public AnnotationColor For(AnnotationKind kind) => kind switch
    {
        AnnotationKind.Highlight or AnnotationKind.Note => Light ?? AnnotationColor.Yellow,
        AnnotationKind.Underline => Dark ?? AnnotationColor.Green,
        _ => Dark ?? AnnotationColor.Red,
    };

    /// <summary>A colour to show in a swatch: the light shade, or for Standard none.</summary>
    public AnnotationColor? Swatch => Light;

    /// <summary>
    /// The colour's name. UI Automation reports a closed choice's value as its item's text, so a
    /// screen reader says "Blue" rather than the record's contents.
    /// </summary>
    public override string ToString() => Name;
}
