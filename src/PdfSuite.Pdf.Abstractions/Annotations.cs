namespace PdfSuite.Pdf.Abstractions;

// Annotations (PRD §4.2; roadmap Milestone 2). The app reads and changes them through the worker;
// positions are points on the page as shown, like every other position here (PageRect).

/// <summary>The kinds of annotation the Comments list names. Anything else is <see cref="Other"/>.</summary>
public enum AnnotationKind
{
    Highlight,
    Underline,
    StrikeOut,
    Squiggly,
    Note,
    TextBox,
    Drawing,
    Rectangle,
    Ellipse,
    Line,
    Polygon,
    Stamp,
    Caret,
    Attachment,
    Other,

    /// <summary>An area marked for redaction, not yet applied (ISO 32000-2 §12.5.6.23; Q75).</summary>
    Redact,
}

/// <summary>An annotation colour, each part from 0 to 1 (DeviceRGB).</summary>
public readonly record struct AnnotationColor(double R, double G, double B)
{
    public static AnnotationColor Yellow { get; } = new(1, 0.86, 0);

    public static AnnotationColor Green { get; } = new(0.1, 0.55, 0.2);

    public static AnnotationColor Red { get; } = new(0.82, 0.1, 0.1);

    public static AnnotationColor Blue { get; } = new(0.15, 0.4, 0.85);
}

/// <summary>
/// An annotation as the Comments list shows it.
/// - <paramref name="Index"/> is its place in the page's annotation list; with <paramref name="PageIndex"/> it identifies it for an edit.
/// - <paramref name="Bounds"/> is where it is on the page as shown.
/// - <paramref name="MarkedText"/> is the page text a highlight, underline or strikethrough covers; empty for other kinds.
/// - Every string comes from the document, so it is untrusted text: display it, never interpret it.
/// </summary>
public sealed record PageAnnotation(
    int PageIndex,
    int Index,
    AnnotationKind Kind,
    string Subtype,
    PageRect Bounds,
    AnnotationColor? Color,
    string Contents,
    string Author,
    DateTimeOffset? Modified,
    string MarkedText,
    bool Hidden,
    int ReplyTo = -1,
    string State = "")
{
    /// <summary>Whether this is a reply to, or the review status of, another comment (its place on the page in <see cref="ReplyTo"/>; Q81).</summary>
    public bool IsReply => ReplyTo >= 0;

    /// <summary>The most annotations listed for one document, so a hostile file cannot exhaust memory.</summary>
    public const int MaxListed = 10_000;

    /// <summary>The most characters of a comment or marked text passed on; longer ones are cut.</summary>
    public const int MaxTextLength = 10_000;

    /// <summary>Whether this is a highlight, underline, squiggly underline or strikethrough over text.</summary>
    public bool IsTextMarkup => Kind is AnnotationKind.Highlight or AnnotationKind.Underline or AnnotationKind.StrikeOut or AnnotationKind.Squiggly;
}

/// <summary>A change to a document's annotations. Edits in one request apply in order, each to the result of the one before.</summary>
public abstract record AnnotationEdit(int PageIndex);

/// <summary>
/// Adds a highlight, underline, squiggly underline or strikethrough over text: one rectangle per line,
/// on the page as shown. <paramref name="Comment"/> is the reader's comment on it, if any;
/// <paramref name="Author"/> the name they chose in Preferences, or empty for none.
/// </summary>
public sealed record AddTextMarkup(int PageIndex, AnnotationKind Kind, IReadOnlyList<PageRect> Lines, AnnotationColor Color, string Comment = "", string Author = "")
    : AnnotationEdit(PageIndex);

/// <summary>
/// Adds a note (a sticky note) with its top-left corner at a point on the page as shown.
/// <paramref name="Author"/> is the name the reader chose in Preferences, or empty for none.
/// </summary>
public sealed record AddNote(int PageIndex, double X, double Y, AnnotationColor Color, string Comment, string Author = "")
    : AnnotationEdit(PageIndex)
{
    /// <summary>The longest author name written, in characters.</summary>
    public const int MaxAuthorLength = 200;

    /// <summary>The size of a note's icon on the page, in points.</summary>
    public const double IconSize = 20;
}

/// <summary>A point on the page as shown, in points from its top-left corner.</summary>
public readonly record struct PagePoint(double X, double Y);

/// <summary>
/// Adds a straight line from <paramref name="From"/> to <paramref name="To"/> on the page as shown
/// (decisions for review, Q80), <paramref name="Width"/> points wide; with <paramref name="Arrow"/>,
/// an open arrowhead at <paramref name="To"/>.
/// </summary>
public sealed record AddLine(int PageIndex, PagePoint From, PagePoint To, AnnotationColor Color, double Width = 2, bool Arrow = false, string Comment = "", string Author = "")
    : AnnotationEdit(PageIndex)
{
    /// <summary>The shortest line, in points.</summary>
    public const double MinLength = 2;
}

/// <summary>A comment's review status, as Acrobat sets it (ISO 32000-2 §12.5.6.3, the Review state model; Q81).</summary>
public enum ReviewState
{
    None,
    Accepted,
    Rejected,
    Cancelled,
    Completed,
}

/// <summary>
/// Replies to the comment at <paramref name="Index"/> on the page (decisions for review, Q81): a note
/// in reply to it (/IRT), drawn nowhere on the page, shown with the comment it answers.
/// </summary>
public sealed record AddReply(int PageIndex, int Index, string Text, string Author = "") : AnnotationEdit(PageIndex);

/// <summary>Sets the review status of the comment at <paramref name="Index"/> on the page (Q81): a state note in reply to it, by <paramref name="Author"/>.</summary>
public sealed record SetReviewState(int PageIndex, int Index, ReviewState State, string Author = "") : AnnotationEdit(PageIndex);

/// <summary>
/// Marks an area for redaction (decisions for review, Q75): a redaction annotation over
/// <paramref name="Bounds"/> on the page as shown, drawn as a light red area with a red outline inside
/// it, that does not print. Nothing is removed until the marks are applied.
/// </summary>
public sealed record AddRedactionMark(int PageIndex, PageRect Bounds, string Author = "") : AnnotationEdit(PageIndex);

/// <summary>
/// Adds a rectangle or an ellipse (<see cref="AnnotationKind.Rectangle"/>, <see cref="AnnotationKind.Ellipse"/>)
/// outlined inside <paramref name="Bounds"/> on the page as shown, with a line <paramref name="Width"/> points wide.
/// </summary>
public sealed record AddShape(int PageIndex, AnnotationKind Kind, PageRect Bounds, AnnotationColor Color, double Width = 2, string Comment = "", string Author = "")
    : AnnotationEdit(PageIndex)
{
    /// <summary>The widest line drawn, in points.</summary>
    public const double MaxWidth = 20;
}

/// <summary>Adds a freehand drawing: one or more strokes, each a run of points on the page as shown.</summary>
public sealed record AddInk(int PageIndex, IReadOnlyList<IReadOnlyList<PagePoint>> Strokes, AnnotationColor Color, double Width = 2, string Comment = "", string Author = "")
    : AnnotationEdit(PageIndex)
{
    /// <summary>The most points one drawing may have, all strokes together.</summary>
    public const int MaxPoints = 10_000;
}

/// <summary>
/// Adds a text box: <paramref name="Text"/> in Helvetica (<see cref="TextBoxFont"/>), black, at
/// <paramref name="FontSize"/> points, with a border in <paramref name="Color"/>. Its top-left corner and
/// width are <paramref name="Bounds"/>' on the page as shown; it is as tall as its text needs, and at
/// least as tall as <paramref name="Bounds"/>. It reads upright on a turned page.
/// </summary>
/// <remarks>With <paramref name="Pointer"/>, a callout (Q80): a leader line with an arrow from the box to that point on the page as shown.</remarks>
public sealed record AddTextBox(int PageIndex, PageRect Bounds, string Text, AnnotationColor Color, double FontSize = AddTextBox.DefaultFontSize, string Author = "", PagePoint? Pointer = null)
    : AnnotationEdit(PageIndex)
{
    public const double DefaultWidth = 200;
    public const double DefaultFontSize = 12;
    public const double MinFontSize = 6;
    public const double MaxFontSize = 72;

    /// <summary>The space between the border and the text, in points.</summary>
    public const double Padding = 4;
}

/// <summary>
/// Moves a comment by (<paramref name="Dx"/>, <paramref name="Dy"/>) points on the page as shown, right
/// and down, kept on the page (decisions for review, Q38). Its appearance moves with it. Highlights,
/// underlines, strikethroughs and squiggly underlines mark text, so they do not move.
/// </summary>
public sealed record MoveAnnotation(int PageIndex, int Index, double Dx, double Dy) : AnnotationEdit(PageIndex)
{
    /// <summary>Whether comments of this kind can be moved.</summary>
    public static bool CanMove(AnnotationKind kind) =>
        kind is not (AnnotationKind.Highlight or AnnotationKind.Underline or AnnotationKind.StrikeOut or AnnotationKind.Squiggly or AnnotationKind.Other);
}

/// <summary>
/// Gives a comment a new rectangle, in points on the page as shown, kept on the page (decisions for
/// review, Q54). Rectangles, ellipses and drawings are drawn again to fill it, their lines as wide as
/// before; a text box's text is wrapped again to its new width, and it grows down if the text needs
/// more room; a stamp keeps its proportions, taking the new width. Notes, which are icons, and marked
/// text cannot be resized.
/// </summary>
public sealed record ResizeAnnotation(int PageIndex, int Index, PageRect Bounds) : AnnotationEdit(PageIndex)
{
    /// <summary>The smallest width and height, in points.</summary>
    public const double MinSize = 6;

    /// <summary>Whether comments of this kind can be resized.</summary>
    public static bool CanResize(AnnotationKind kind) =>
        kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse or AnnotationKind.Drawing or AnnotationKind.TextBox or AnnotationKind.Stamp or AnnotationKind.Redact;
}

/// <summary>
/// Replaces an annotation's comment (its /Contents); an empty one removes it. A text box's appearance
/// is drawn again with the new text.
/// </summary>
public sealed record SetAnnotationComment(int PageIndex, int Index, string Comment)
    : AnnotationEdit(PageIndex);

/// <summary>
/// Changes a comment's colour and redraws it: highlights, underlines, squiggly underlines,
/// strikethroughs, notes, rectangles, ellipses and drawings, which are the kinds this project can draw.
/// </summary>
public sealed record SetAnnotationColor(int PageIndex, int Index, AnnotationColor Color)
    : AnnotationEdit(PageIndex);

/// <summary>Deletes an annotation, and the pop-up window that belongs to it.</summary>
public sealed record RemoveAnnotation(int PageIndex, int Index)
    : AnnotationEdit(PageIndex);

/// <summary>
/// The document's permissions do not allow adding or changing comments (ISO 32000-1 Table 22,
/// bit 6), and its owner password was not given.
/// </summary>
public sealed class AnnotationsNotAllowedException()
    : Exception("This document's permissions do not allow adding or changing comments.");
