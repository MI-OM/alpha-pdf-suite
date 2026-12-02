using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Spike.Tests;

/// <summary>
/// fiypdf's colours meet WCAG 2.2 level AA in both themes (docs/fiypdf-plan.md §3 and §5; decisions
/// for review, Q49): 4.5:1 for text (SC 1.4.3), 3:1 for control borders, focus rings and graphics
/// (SC 1.4.11).
/// </summary>
public sealed class PaletteTests
{
    public static TheoryData<string> Themes => ["Light", "Dark"];

    private static Palette Get(string name) => name == "Light" ? Palette.Light : Palette.Dark;

    [Theory]
    [MemberData(nameof(Themes))]
    public void TextIsReadable_OnEverySurface(string theme)
    {
        Palette p = Get(theme);
        foreach (uint background in new[] { p.WindowBackground, p.Surface, p.Canvas })
        {
            AtLeast(4.5, p.Text, background, $"{theme} text");
            AtLeast(4.5, p.TextSecondary, background, $"{theme} secondary text");
            AtLeast(4.5, p.Accent, background, $"{theme} accent text");
        }

        AtLeast(4.5, p.Text, p.NoticeBackground, $"{theme} notice text");
        AtLeast(4.5, p.Accent, p.AccentTint, $"{theme} accent on its tint");
        AtLeast(4.5, p.OnAccent, p.Accent, $"{theme} text on the accent");
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void StatesAreReadable(string theme)
    {
        Palette p = Get(theme);
        foreach (uint state in new[] { p.Success, p.Warning, p.Error })
        {
            AtLeast(4.5, state, p.Surface, $"{theme} state colour {state:X6}");
            AtLeast(4.5, state, p.WindowBackground, $"{theme} state colour {state:X6}");
        }
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void ControlsAndFocusAreVisible(string theme)
    {
        Palette p = Get(theme);
        AtLeast(3, p.ControlBorder, p.Surface, $"{theme} control border");
        AtLeast(3, p.ControlBorder, p.WindowBackground, $"{theme} control border");
        AtLeast(3, p.Accent, p.Surface, $"{theme} focus ring");
    }

    [Fact]
    public void ThePageAccent_IsVisibleOnPaper()
    {
        AtLeast(4.5, Palette.PageAccent, Palette.Paper, "selection and reading highlight on the page");
    }

    [Fact]
    public void TheMark_IsVisible()
    {
        // The white f on the teal tile (assets/brand/fiypdf-mark.svg).
        AtLeast(4.5, 0xFFFFFF, 0x0F6E62, "the mark's letter");
    }

    [Fact]
    public void ContrastThemes_UseTheSystemColours()
    {
        // Windows' "Night sky": black window, white text, highlight #8EE3F0 with black text.
        Palette p = Palette.FromContrastTheme(window: 0x000000, windowText: 0xFFFFFF, highlight: 0x8EE3F0, highlightText: 0x000000);

        Assert.True(p.IsHighContrast);
        Assert.True(p.IsDark);
        Assert.Equal(0x000000u, p.Surface);
        Assert.Equal(0xFFFFFFu, p.TextSecondary);
        Assert.Equal(0x8EE3F0u, p.Accent);
        Assert.Equal(0x000000u, p.OnAccent);
        Assert.False(Palette.FromContrastTheme(0xFFFFFF, 0x000000, 0x37006E, 0xFFFFFF).IsDark);
    }

    [Fact]
    public void ContrastRatio_MatchesWcagExamples()
    {
        Assert.Equal(21, Palette.ContrastRatio(0x000000, 0xFFFFFF), 2);
        Assert.Equal(1, Palette.ContrastRatio(0x777777, 0x777777), 2);
        Assert.Equal(4.48, Palette.ContrastRatio(0x777777, 0xFFFFFF), 2);
    }

    private static void AtLeast(double minimum, uint foreground, uint background, string what)
    {
        double ratio = Palette.ContrastRatio(foreground, background);
        Assert.True(ratio >= minimum, $"{what}: #{foreground:X6} on #{background:X6} is {ratio:F2}:1, below {minimum}:1.");
    }
}
