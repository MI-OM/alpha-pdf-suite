using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Media;

namespace PdfSuite.App;

/// <summary>
/// The find bar (docs/04-UI-COPY-AND-PRODUCT-RULES.md §5). It only collects the query and options
/// and shows a status line; <see cref="MainWindow"/> runs the search.
/// Enter finds the next match and Shift+Enter the previous one; Escape closes the bar.
/// </summary>
internal sealed class SearchPanel : Border
{
    private readonly TextBox _query;
    private readonly CheckBox _matchCase;
    private readonly CheckBox _wholeWords;
    private readonly TextBlock _status;

    public SearchPanel()
    {
        // A card floating over the top right of the document (docs/fiypdf-plan.md §3; Q50).
        Padding = new Thickness(10, 8);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        MaxWidth = 560;
        BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 4, Blur = 16, Color = Color.FromArgb(0x33, 0, 0, 0) });
        this.UseBrush(BackgroundProperty, Appearance.Surface);
        this.UseBrush(BorderBrushProperty, Appearance.Stroke);
        AutomationProperties.SetName(this, "Find in document");

        var heading = new TextBlock { Text = "Find in document", IsVisible = false };
        _query = new TextBox { Width = 240, PlaceholderText = "Find in document", VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_query, "Find in document");
        _query.TextChanged += (_, _) => QueryChanged?.Invoke();

        // Tunnelling, so Enter and Escape are seen before the text box acts on them.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);

        Button previous = new Button { Margin = new Thickness(4, 0, 0, 0) }.WithIcon("Previous match", FluentIcons.ChevronLeft, "Previous match (Shift+Enter or Shift+F3)");
        Ui.ShowLabel(previous, false);
        previous.Click += (_, _) => FindRequested?.Invoke(false);
        Button next = new Button().WithIcon("Next match", FluentIcons.ChevronRight, "Next match (Enter or F3)");
        Ui.ShowLabel(next, false);
        next.Click += (_, _) => FindRequested?.Invoke(true);

        _matchCase = new CheckBox { Content = "Match case" };
        _matchCase.IsCheckedChanged += (_, _) => OptionsChanged?.Invoke();
        _wholeWords = new CheckBox { Content = "Whole words", Margin = new Thickness(16, 0, 0, 0) };
        _wholeWords.IsCheckedChanged += (_, _) => OptionsChanged?.Invoke();

        Button close = new Button().WithIcon("Close", FluentIcons.Dismiss, "Close find (Escape)", iconSize: 14);
        Ui.ShowLabel(close, false);
        close.Click += (_, _) => CloseRequested?.Invoke();

        // Announced by screen readers when it changes, so match counts are heard without moving focus.
        _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 };
        _status.UseBrush(TextBlock.ForegroundProperty, Appearance.TextSecondary);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        // The query and its buttons, then the options, then the match count.
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { heading, _query, previous, next, close } };
        var options = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 0, 0), Children = { _matchCase, _wholeWords } };
        Child = new StackPanel { Children = { row, options, _status } };
    }

    /// <summary>Raised to find the next match (true) or the previous one (false).</summary>
    public event Action<bool>? FindRequested;

    public event Action? QueryChanged;

    public event Action? OptionsChanged;

    public event Action? CloseRequested;

    public string Query => _query.Text ?? string.Empty;

    public bool MatchCase => _matchCase.IsChecked == true;

    public bool WholeWords => _wholeWords.IsChecked == true;

    public string Status
    {
        get => _status.Text ?? string.Empty;
        set => _status.Text = value;
    }

    /// <summary>Puts the cursor in the query box, with its text selected for replacing.</summary>
    public void FocusQuery()
    {
        _query.Focus(NavigationMethod.Tab);
        _query.SelectAll();
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseRequested?.Invoke();
        }
        else if (e.Key == Key.Enter && e.Source is Visual source && (source == _query || _query.IsVisualAncestorOf(source)))
        {
            e.Handled = true;
            FindRequested?.Invoke(!e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        }
    }
}
