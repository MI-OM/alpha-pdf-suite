namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// The stamps offered (decisions for review, Q34). Each is one of the names ISO 32000-2 gives rubber
/// stamp annotations (§12.5.6.12), so other applications recognise it, drawn as its label in capitals
/// in Helvetica-Bold inside a rounded border, in a colour of its own that keeps at least 4.5:1
/// contrast with a white page.
/// </summary>
public enum StampKind
{
    Approved,
    NotApproved,
    Draft,
    Final,
    Confidential,
    ForComment,
}

public static class Stamps
{
    /// <summary>The label's size, in points.</summary>
    public const double FontSize = 16;

    /// <summary>Space between the border and the label, across and up, in points.</summary>
    public const double PaddingX = 10;
    public const double PaddingY = 7;

    /// <summary>The border's width and its corners' radius, in points.</summary>
    public const double BorderWidth = 2;
    public const double CornerRadius = 4;

    // Helvetica-Bold's capitals are 0.718 em tall; the label is capitals only.
    private const double CapHeight = 0.72;

    private static readonly AnnotationColor Green = new(0.1, 0.45, 0.2);
    private static readonly AnnotationColor Red = new(0.75, 0.1, 0.1);
    private static readonly AnnotationColor Blue = new(0.1, 0.3, 0.75);

    public static IReadOnlyList<StampKind> All { get; } = Enum.GetValues<StampKind>();

    /// <summary>The stamp's /Name, without the slash ("NotApproved").</summary>
    public static string Name(StampKind kind) => kind switch
    {
        StampKind.Approved => "Approved",
        StampKind.NotApproved => "NotApproved",
        StampKind.Draft => "Draft",
        StampKind.Final => "Final",
        StampKind.Confidential => "Confidential",
        StampKind.ForComment => "ForComment",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>What the stamp is called in the menu and the Comments list ("Not Approved").</summary>
    public static string Title(StampKind kind) => kind switch
    {
        StampKind.NotApproved => "Not Approved",
        StampKind.ForComment => "For Comment",
        _ => Name(kind),
    };

    /// <summary>What the stamp shows ("NOT APPROVED").</summary>
    public static string Label(StampKind kind) => Title(kind).ToUpperInvariant();

    public static AnnotationColor Color(StampKind kind) => kind switch
    {
        StampKind.Approved or StampKind.Final => Green,
        StampKind.NotApproved or StampKind.Confidential => Red,
        _ => Blue,
    };

    /// <summary>The stamp's size on the page as shown, in points, given its label's width at <see cref="FontSize"/>.</summary>
    public static PageSize SizeFor(double labelWidth) => new((2 * PaddingX) + labelWidth, (2 * PaddingY) + (CapHeight * FontSize));
}

/// <summary>
/// Adds a stamp with its top-left corner at (<paramref name="X"/>, <paramref name="Y"/>) on the page as
/// shown, kept on the page and upright as the reader sees it.
/// </summary>
public sealed record AddStamp(int PageIndex, StampKind Kind, double X, double Y, string Author = "") : AnnotationEdit(PageIndex);

/// <summary>
/// The standard fonts annotations are drawn in: Helvetica for text boxes, Helvetica-Bold for stamps,
/// Times Italic for typed signatures (Q56).
/// </summary>
public sealed record AnnotationFonts(TextBoxFont Regular, TextBoxFont Bold, TextBoxFont? Script = null)
{
    /// <summary>The fonts, their widths read by <paramref name="widths"/> (a font's name, then the code points).</summary>
    public static AnnotationFonts From(Func<string, IReadOnlyList<int>, double[]> widths) => new(
        new TextBoxFont(widths(TextBoxFont.BaseFont, TextBoxFont.Characters)),
        new TextBoxFont(widths(TextBoxFont.BoldFont, TextBoxFont.Characters), TextBoxFont.BoldFont),
        new TextBoxFont(widths(TextBoxFont.ScriptFont, TextBoxFont.Characters), TextBoxFont.ScriptFont));
}
