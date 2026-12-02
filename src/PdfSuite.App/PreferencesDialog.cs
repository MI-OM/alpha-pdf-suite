using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Edit, Preferences (docs/04-UI-COPY-AND-PRODUCT-RULES.md §14; decisions for review, Q31 and Q49):
/// the theme, the author name for comments, the recent-documents list, and the zoom documents open
/// at. Closes with true when the reader chose Save.
/// </summary>
internal sealed class PreferencesDialog : Window
{
    private readonly Preferences _preferences;
    private readonly TextBox _author;
    private readonly CheckBox _remember;
    private readonly ComboBox _zoom;
    private readonly ComboBox _theme;

    // The zooms a document can open at, Automatic first as the default (Q54).
    private static readonly (string Name, DefaultZoom Zoom)[] ZoomChoices =
    [
        ("Automatic: fit the width, up to actual size", DefaultZoom.Automatic),
        ("Actual size", DefaultZoom.ActualSize),
        ("Fit width", DefaultZoom.FitWidth),
        ("Fit page", DefaultZoom.FitPage),
    ];

    public PreferencesDialog(Preferences preferences, Action clearRecent)
    {
        _preferences = preferences;
        Title = "Preferences";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock { Text = "Preferences", FontSize = 16, FontWeight = FontWeight.SemiBold });

        content.Children.Add(Heading("Appearance"));
        var themeLabel = new TextBlock { Text = "Theme", Margin = new Thickness(0, 0, 0, 4) };
        _theme = new ComboBox
        {
            ItemsSource = new[] { "Use Windows setting", "Light", "Dark" },
            SelectedIndex = (int)preferences.Theme,
        };
        AutomationProperties.SetLabeledBy(_theme, themeLabel);
        content.Children.Add(themeLabel);
        content.Children.Add(_theme);
        content.Children.Add(new TextBlock
        {
            Text = "Pages keep their own colours in every theme. When Windows uses a contrast theme, fiypdf follows it.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
        });

        content.Children.Add(Heading("Comments"));
        var authorLabel = new TextBlock { Text = "Your name on new comments", Margin = new Thickness(0, 0, 0, 4) };
        _author = new TextBox { Text = preferences.AuthorName, MaxLength = AddNote.MaxAuthorLength, PlaceholderText = "No name" };
        AutomationProperties.SetLabeledBy(_author, authorLabel);
        var authorHint = new TextBlock
        {
            Text = "Saved with each new comment, where anyone you share the document with can read it. Leave it empty to add no name.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
        };
        AutomationProperties.SetHelpText(_author, authorHint.Text);
        content.Children.Add(authorLabel);
        content.Children.Add(_author);
        content.Children.Add(authorHint);

        content.Children.Add(Heading("Recent documents"));
        _remember = new CheckBox { Content = "Remember recently opened documents", IsChecked = preferences.RememberRecent };
        content.Children.Add(_remember);
        content.Children.Add(new TextBlock
        {
            Text = "Only their names and locations are kept, on this device. Turning this off clears the list.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
        });
        var clear = new Button { Content = "Clear Recent History", Margin = new Thickness(0, 8, 0, 0) };
        var cleared = new TextBlock { Text = string.Empty, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetLiveSetting(cleared, AutomationLiveSetting.Polite);
        clear.Click += (_, _) =>
        {
            clearRecent();
            cleared.Text = "The recent documents list is cleared.";
        };
        content.Children.Add(clear);
        content.Children.Add(cleared);

        content.Children.Add(Heading("Zoom"));
        var zoomLabel = new TextBlock { Text = "Open documents at", Margin = new Thickness(0, 0, 0, 4) };
        _zoom = new ComboBox
        {
            ItemsSource = ZoomChoices.Select(z => z.Name).ToArray(),
            SelectedIndex = Math.Max(0, Array.FindIndex(ZoomChoices, z => z.Zoom == preferences.DefaultZoom)),
        };
        AutomationProperties.SetLabeledBy(_zoom, zoomLabel);
        content.Children.Add(zoomLabel);
        content.Children.Add(_zoom);

        var reset = new Button { Content = "Reset to Defaults" };
        reset.Click += (_, _) =>
        {
            _author.Text = string.Empty;
            _remember.IsChecked = true;
            _zoom.SelectedIndex = 0;
            _theme.SelectedIndex = (int)AppTheme.System;
        };
        var save = new Button { Content = "Save", IsDefault = true, Margin = new Thickness(8, 0, 0, 0), Classes = { "accent" } };
        save.Click += (_, _) => SaveAndClose();
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(false);
        var buttons = new DockPanel { Margin = new Thickness(0, 20, 0, 0) };
        DockPanel.SetDock(reset, Dock.Left);
        buttons.Children.Add(reset);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(save);
        right.Children.Add(cancel);
        buttons.Children.Add(right);
        content.Children.Add(buttons);
        Content = content;
        Opened += (_, _) => _theme.Focus();
    }

    private static TextBlock Heading(string text)
    {
        var heading = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 16, 0, 6) };
        AutomationProperties.SetHeadingLevel(heading, 2);
        return heading;
    }

    private void SaveAndClose()
    {
        _preferences.AuthorName = Preferences.Clean(_author.Text);
        _preferences.RememberRecent = _remember.IsChecked == true;
        _preferences.DefaultZoom = ZoomChoices[Math.Clamp(_zoom.SelectedIndex, 0, ZoomChoices.Length - 1)].Zoom;
        _preferences.Theme = (AppTheme)Math.Clamp(_theme.SelectedIndex, 0, 2);
        Close(true);
    }
}
