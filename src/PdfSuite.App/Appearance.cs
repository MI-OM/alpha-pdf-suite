using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>The theme a person chose in Preferences.</summary>
internal enum AppTheme
{
    /// <summary>Light or dark, as Windows (or the desktop) is set.</summary>
    System,
    Light,
    Dark,
}

/// <summary>
/// fiypdf's look (docs/fiypdf-plan.md §3; decisions for review, Q49): Avalonia's Fluent theme with the
/// teal accent, named brushes for light and dark from <see cref="Palette"/>, the person's choice of
/// theme, and Windows contrast themes, which replace every colour with the system's. Controls take
/// their colours with <see cref="UseBrush"/>, so they change when the theme does.
/// </summary>
internal static partial class Appearance
{
    public const string WindowBackground = "Fiy.WindowBackground";
    public const string Surface = "Fiy.Surface";
    public const string Canvas = "Fiy.Canvas";
    public const string Text = "Fiy.Text";
    public const string TextSecondary = "Fiy.TextSecondary";
    public const string Stroke = "Fiy.Stroke";
    public const string ControlBorder = "Fiy.ControlBorder";
    public const string Accent = "Fiy.Accent";
    public const string OnAccent = "Fiy.OnAccent";
    public const string AccentTint = "Fiy.AccentTint";
    public const string NoticeBackground = "Fiy.NoticeBackground";
    public const string NoticeBorder = "Fiy.NoticeBorder";
    public const string Success = "Fiy.Success";
    public const string Warning = "Fiy.Warning";
    public const string Error = "Fiy.Error";

    /// <summary>The brand colour, which Fluent shades for each theme (its buttons, check boxes, selection).</summary>
    private static readonly Color BrandAccent = Color.FromRgb(0x0F, 0x6E, 0x62);

    // Fluent's lighter and darker accent shades. Avalonia takes them from Windows' own accent colour,
    // which would put a person's Windows accent into fiypdf's selections, so they are set here from
    // the brand colour. Light3 is the dark theme's accent (Palette.Dark.Accent). Black text on Light2
    // is 6.8:1, and white text on Dark1 above 7:1.
    private static readonly (string Key, Color Value)[] AccentShades =
    [
        ("SystemAccentColor", BrandAccent),
        ("SystemAccentColorLight1", Color.FromRgb(0x1C, 0x86, 0x76)),
        ("SystemAccentColorLight2", Color.FromRgb(0x2F, 0xA3, 0x91)),
        ("SystemAccentColorLight3", Color.FromRgb(0x4C, 0xC2, 0xAE)),
        ("SystemAccentColorDark1", Color.FromRgb(0x0C, 0x5C, 0x52)),
        ("SystemAccentColorDark2", Color.FromRgb(0x09, 0x4A, 0x42)),
        ("SystemAccentColorDark3", Color.FromRgb(0x06, 0x37, 0x31)),
    ];

    private static readonly ResourceDictionary s_light = new();
    private static readonly ResourceDictionary s_dark = new();
    private static FluentTheme? s_fluent;
    private static AppTheme s_choice = AppTheme.System;

    /// <summary>Raised after the colours change: another theme chosen, or a contrast theme turned on or off.</summary>
    public static event Action? Changed;

    /// <summary>Whether a Windows contrast theme is on, so fiypdf uses the system's colours and no backdrop.</summary>
    public static bool IsHighContrast { get; private set; }

    /// <summary>Adds the Fluent theme, the named brushes and the font, once, when the app starts.</summary>
    public static void Install(Application app)
    {
        s_fluent = new FluentTheme();
        app.Styles.Add(s_fluent);

        var tokens = new ResourceDictionary();
        tokens.ThemeDictionaries[ThemeVariant.Light] = s_light;
        tokens.ThemeDictionaries[ThemeVariant.Dark] = s_dark;
        app.Resources.MergedDictionaries.Add(tokens);

        // Windows 11's interface font, with Windows 10's after it (docs/fiypdf-plan.md §3).
        if (OperatingSystem.IsWindows())
        {
            app.Styles.Add(new Style(x => x.Is<Window>())
            {
                Setters = { new Setter(TemplatedControl.FontFamilyProperty, new FontFamily("Segoe UI Variable Text, Segoe UI")) },
            });
        }

        foreach (IStyle style in Ui.Styles())
        {
            app.Styles.Add(style);
        }

        // The panel host names the panel shown, so the tab control's own headers are hidden (Q50).
        app.Styles.Add(new Style(x => x.OfType<TabControl>().Class("panels").Template().OfType<ItemsPresenter>().Name("PART_ItemsPresenter"))
        {
            Setters = { new Setter(Visual.IsVisibleProperty, false) },
        });

        Refresh(app);
        if (app.PlatformSettings is { } settings)
        {
            settings.ColorValuesChanged += (_, _) => Refresh(app);
        }
    }

    /// <summary>Applies the person's choice of theme.</summary>
    public static void Apply(AppTheme choice)
    {
        s_choice = choice;
        if (Application.Current is { } app)
        {
            Refresh(app);
        }
    }

    /// <summary>Binds a brush property to one of the named brushes, following theme changes.</summary>
    public static T UseBrush<T>(this T element, AvaloniaProperty property, string key)
        where T : StyledElement
    {
        element.Bind(property, element.GetResourceObservable(key));
        return element;
    }

    /// <summary>A named brush as the theme now has it, for drawing code that is not bound.</summary>
    public static IBrush Brush(StyledElement element, string key) =>
        element.TryFindResource(key, element.ActualThemeVariant, out object? value) && value is IBrush brush ? brush : Brushes.Gray;

    private static void Refresh(Application app)
    {
        Palette? contrast = ContrastTheme(app);
        IsHighContrast = contrast is not null;
        Fill(s_light, contrast ?? Palette.Light);
        Fill(s_dark, contrast ?? Palette.Dark);
        if (s_fluent is not null)
        {
            s_fluent.Palettes[ThemeVariant.Light] = FluentPalette(contrast);
            s_fluent.Palettes[ThemeVariant.Dark] = FluentPalette(contrast);
        }

        app.RequestedThemeVariant = contrast is not null
            ? (contrast.IsDark ? ThemeVariant.Dark : ThemeVariant.Light)
            : s_choice switch
            {
                AppTheme.Light => ThemeVariant.Light,
                AppTheme.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        Changed?.Invoke();
    }

    private static void Fill(ResourceDictionary target, Palette p)
    {
        target[WindowBackground] = Solid(p.WindowBackground);
        target[Surface] = Solid(p.Surface);
        target[Canvas] = Solid(p.Canvas);
        target[Text] = Solid(p.Text);
        target[TextSecondary] = Solid(p.TextSecondary);
        target[Stroke] = Solid(p.Stroke);
        target[ControlBorder] = Solid(p.ControlBorder);
        target[Accent] = Solid(p.Accent);
        target[OnAccent] = Solid(p.OnAccent);
        target[AccentTint] = Solid(p.AccentTint);
        target[NoticeBackground] = Solid(p.NoticeBackground);
        target[NoticeBorder] = Solid(p.NoticeBorder);
        target[Success] = Solid(p.Success);
        target[Warning] = Solid(p.Warning);
        target[Error] = Solid(p.Error);
        foreach ((string key, Color value) in AccentShades)
        {
            target[key] = p.IsHighContrast ? ToColor(p.Accent) : value;
        }
    }

    private static ImmutableSolidColorBrush Solid(uint rgb) => new(ToColor(rgb));

    private static Color ToColor(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    // Fluent shades the brand colour for each theme. Under a contrast theme, its text, background and
    // accent colours become the system's; the control fills it does not cover keep their defaults,
    // drawn over the system background.
    private static ColorPaletteResources FluentPalette(Palette? contrast)
    {
        if (contrast is null)
        {
            return new ColorPaletteResources { Accent = BrandAccent };
        }

        Color background = ToColor(contrast.WindowBackground), text = ToColor(contrast.Text);
        return new ColorPaletteResources
        {
            Accent = ToColor(contrast.Accent),
            RegionColor = background,
            AltHigh = background,
            BaseHigh = text,
            BaseMediumHigh = text,
            BaseMedium = text,
            ErrorText = text,
        };
    }

    // The contrast theme's colours, when Windows has one on; null otherwise, and on other systems,
    // where the desktop's contrast setting has no colours fiypdf can read.
    private static Palette? ContrastTheme(Application app)
    {
        // Windows itself is asked as well: on a CI runner, Avalonia did not report a contrast theme
        // turned on with SPI_SETHIGHCONTRAST (decisions for review, Q52).
        if (!OperatingSystem.IsWindows()
            || (app.PlatformSettings?.GetColorValues().ContrastPreference != ColorContrastPreference.High && !HighContrastOn()))
        {
            return null;
        }

        const int ColorWindow = 5, ColorWindowText = 8, ColorHighlight = 13, ColorHighlightText = 14;
        return Palette.FromContrastTheme(SystemColour(ColorWindow), SystemColour(ColorWindowText), SystemColour(ColorHighlight), SystemColour(ColorHighlightText));
    }

    // SPI_GETHIGHCONTRAST, and its HCF_HIGHCONTRASTON flag.
    private static bool HighContrastOn()
    {
        var value = new HighContrast { Size = Marshal.SizeOf<HighContrast>() };
        return SystemParametersInfo(0x0042, value.Size, ref value, 0) && (value.Flags & 1) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast
    {
        public int Size;
        public int Flags;
        public IntPtr Scheme;
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(int action, int param, ref HighContrast value, int flags);

    /// <summary>
    /// Whether a screen reader is running: Narrator, NVDA and JAWS say so with SPI_SETSCREENREADER.
    /// The document's arrow keys then move line by line, which screen readers read (Q68).
    /// </summary>
    public static bool ScreenReaderRunning()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        int on = 0;
        return SystemParametersInfoFlag(0x0046, 0, ref on, 0) && on != 0;
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfoFlag(int action, int param, ref int value, int flags);

    // GetSysColor gives 0x00BBGGRR.
    private static uint SystemColour(int index)
    {
        uint bgr = GetSysColor(index);
        return ((bgr & 0xFF) << 16) | (bgr & 0xFF00) | ((bgr >> 16) & 0xFF);
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetSysColor(int index);
}
