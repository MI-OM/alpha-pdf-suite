namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// fiypdf's colours for one theme, as 0xRRGGBB values (docs/fiypdf-plan.md §3; decisions for review,
/// Q49). The app turns them into brushes; tests check every pair a person reads against WCAG 2.2.
/// Pages are drawn white in every theme, as their authors made them, so <see cref="Paper"/> does not
/// change.
/// </summary>
public sealed record Palette(
    uint WindowBackground,
    uint Surface,
    uint Canvas,
    uint Text,
    uint TextSecondary,
    uint Stroke,
    uint ControlBorder,
    uint Accent,
    uint OnAccent,
    uint AccentTint,
    uint NoticeBackground,
    uint NoticeBorder,
    uint Success,
    uint Warning,
    uint Error,
    bool IsDark,
    bool IsHighContrast = false)
{
    /// <summary>The page itself.</summary>
    public const uint Paper = 0xFFFFFF;

    /// <summary>The selection and the reading highlight on a page: the light accent, on white paper in every theme.</summary>
    public const uint PageAccent = 0x0F6E62;

    public static Palette Light { get; } = new(
        WindowBackground: 0xF3F3F3,
        Surface: 0xFBFBFB,
        Canvas: 0xE9EAEC,
        Text: 0x1A1A1A,
        TextSecondary: 0x5D5D5D,
        Stroke: 0xE0E0E0,
        ControlBorder: 0x8A8A8A,
        Accent: 0x0F6E62,
        OnAccent: 0xFFFFFF,
        AccentTint: 0xE6F2EF,
        NoticeBackground: 0xFFF4CE,
        NoticeBorder: 0xE0C060,
        Success: 0x0F7B3E,
        Warning: 0xB45309,
        Error: 0xB42318,
        IsDark: false);

    public static Palette Dark { get; } = new(
        WindowBackground: 0x202020,
        Surface: 0x2B2B2B,
        Canvas: 0x161718,
        Text: 0xFFFFFF,
        TextSecondary: 0xC5C5C5,
        Stroke: 0x3A3B3B,
        ControlBorder: 0x9A9A9A,
        Accent: 0x4CC2AE,
        OnAccent: 0x0B1F1B,
        AccentTint: 0x314643,
        NoticeBackground: 0x433519,
        NoticeBorder: 0x6B5A2A,
        Success: 0x5BD08A,
        Warning: 0xF5B94A,
        Error: 0xFF8A80,
        IsDark: true);

    /// <summary>
    /// The palette for a Windows contrast theme, from its system colours: everything in the window's
    /// text and background colours, with the highlight colours for the accent. Success, warning and
    /// error use the text colour, as state is always said in words too.
    /// </summary>
    public static Palette FromContrastTheme(uint window, uint windowText, uint highlight, uint highlightText) => new(
        WindowBackground: window,
        Surface: window,
        Canvas: window,
        Text: windowText,
        TextSecondary: windowText,
        Stroke: windowText,
        ControlBorder: windowText,
        Accent: highlight,
        OnAccent: highlightText,
        AccentTint: window,
        NoticeBackground: window,
        NoticeBorder: windowText,
        Success: windowText,
        Warning: windowText,
        Error: windowText,
        IsDark: RelativeLuminance(window) < 0.5,
        IsHighContrast: true);

    /// <summary>WCAG 2.2's relative luminance of a 0xRRGGBB colour.</summary>
    public static double RelativeLuminance(uint rgb)
    {
        static double Channel(uint value)
        {
            double c = value / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel((rgb >> 16) & 0xFF)) + (0.7152 * Channel((rgb >> 8) & 0xFF)) + (0.0722 * Channel(rgb & 0xFF));
    }

    /// <summary>WCAG 2.2's contrast ratio between two 0xRRGGBB colours, from 1 to 21.</summary>
    public static double ContrastRatio(uint a, uint b)
    {
        double la = RelativeLuminance(a), lb = RelativeLuminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
