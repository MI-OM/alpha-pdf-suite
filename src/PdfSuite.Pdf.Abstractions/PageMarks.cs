using System.Globalization;

namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// A header and footer on every page (decisions for review, Q62): text at the left, centre and right
/// of the top and bottom, <see cref="Margin"/> points from the edges of the page as shown, in
/// Helvetica of <see cref="FontSize"/> points. <see cref="PageToken"/>, <see cref="PagesToken"/>
/// and <see cref="DateToken"/> stand for the page's number (counting from <see cref="FirstNumber"/>),
/// the number of pages, and <see cref="Date"/>.
/// </summary>
public sealed record HeaderFooter(
    string TopLeft = "",
    string TopCenter = "",
    string TopRight = "",
    string BottomLeft = "",
    string BottomCenter = "",
    string BottomRight = "",
    double FontSize = 10,
    double Margin = 36,
    int FirstNumber = 1,
    string Date = "")
{
    public const string PageToken = "<<page>>";
    public const string PagesToken = "<<pages>>";
    public const string DateToken = "<<date>>";
    public const int MaxLength = 200;
    public const double MinFontSize = 4, MaxFontSize = 72, MaxMargin = 144;

    public IReadOnlyList<string> Texts => [TopLeft, TopCenter, TopRight, BottomLeft, BottomCenter, BottomRight];

    public bool IsEmpty => Texts.All(t => t.Trim().Length == 0);

    /// <summary>A slot's text for a page (0-based), its tokens filled in.</summary>
    public string Resolve(string text, int pageIndex, int pageCount) => text
        .Replace(PageToken, (FirstNumber + pageIndex).ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
        .Replace(PagesToken, (FirstNumber + pageCount - 1).ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
        .Replace(DateToken, Date, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A watermark on every page (Q62): one line of text across the centre of the page as shown, turned
/// <see cref="Angle"/> degrees up from the horizontal, see-through by <see cref="Opacity"/>, over the
/// page's content.
/// </summary>
public sealed record Watermark(string Text, double FontSize = 72, double Opacity = 0.25, double Angle = 45, AnnotationColor Color = default)
{
    public const int MaxLength = 100;
    public const double MinFontSize = 8, MaxFontSize = 200;
}
