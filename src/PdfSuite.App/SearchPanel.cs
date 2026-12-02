using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Media;

namespace PdfSuite.App;

/// <summary>
/// The find bar (docs/04-UI-COPY-AND-PRODUCT-RULES.md §5). It only collects the query, the
/// replacement and options, and shows a status line; <see cref="MainWindow"/> runs the search.
/// Enter finds the next match and Shift+Enter the previous one; in the replacement, Enter replaces
/// the match shown. Escape closes the bar. The Replace row opens with its toggle or Ctrl+H (Q58).
/// </summary>
internal sealed class SearchPanel : Border
{
    private readonly TextBox _query;
    private readonly TextBox _replacement;
    private readonly ToggleButton _expand;
    private readonly StackPanel _replaceRow;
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
        var listAll = new Button { Content = "List All", Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(listAll, "List every match in the Search Results panel");
        listAll.Click += (_, _) => ListRequested?.Invoke();

        Button close = new Button().WithIcon("Close", FluentIcons.Dismiss, "Close find (Escape)", iconSize: 14);
        Ui.ShowLabel(close, false);
        close.Click += (_, _) => CloseRequested?.Invoke();

        // Replace (Q58): a toggle before the query opens a second row, as in Office.
        _expand = new ToggleButton { Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        _expand.IsCheckedChanged += (_, _) => UpdateExpand();
        _replacement = new TextBox { Width = 240, PlaceholderText = "Replace with", VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_replacement, "Replace with");
        var replace = new Button { Content = "Replace", Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(replace, "Replace the match shown, then show the next (Enter)");
        replace.Click += (_, _) => ReplaceRequested?.Invoke(false);
        var replaceAll = new Button { Content = "Replace All", Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(replaceAll, "Replace every match in this document");
        replaceAll.Click += (_, _) => ReplaceRequested?.Invoke(true);
        _replaceRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 6, 0, 0),
            IsVisible = false,
            Children = { new Border { Width = 36 }, _replacement, replace, replaceAll },
        };
        UpdateExpand();

        // Announced by screen readers when it changes, so match counts are heard without moving focus.
        _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 };
        _status.UseBrush(TextBlock.ForegroundProperty, Appearance.TextSecondary);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        // The query and its buttons, then the options, then the match count.
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { heading, _expand, _query, previous, next, close } };
        var options = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(38, 6, 0, 0), Children = { _matchCase, _wholeWords, listAll } };
        _status.Margin = new Thickness(38, 6, 0, 0);
        Child = new StackPanel { Children = { row, _replaceRow, options, _status } };
    }

    /// <summary>Raised to find the next match (true) or the previous one (false).</summary>
    public event Action<bool>? FindRequested;

    public event Action? QueryChanged;

    public event Action? OptionsChanged;

    public event Action? CloseRequested;

    /// <summary>Raised to list every match in the Search Results panel.</summary>
    public event Action? ListRequested;

    /// <summary>Raised to replace the match shown (false) or every match (true).</summary>
    public event Action<bool>? ReplaceRequested;

    public string Replacement => _replacement.Text ?? string.Empty;

    /// <summary>Whether the Replace row is open.</summary>
    public bool ShowReplace
    {
        get => _expand.IsChecked == true;
        set => _expand.IsChecked = value;
    }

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

    /// <summary>Puts the cursor in the replacement box, with its text selected.</summary>
    public void FocusReplacement()
    {
        _replacement.Focus(NavigationMethod.Tab);
        _replacement.SelectAll();
    }

    private void UpdateExpand()
    {
        bool open = _expand.IsChecked == true;
        _expand.WithIcon(open ? "Hide Replace" : "Show Replace", open ? FluentIcons.ChevronDown : FluentIcons.ChevronRight, open ? "Hide replace" : "Show replace (Ctrl+H)", iconSize: 14);
        Ui.ShowLabel(_expand, false);
        if (_replaceRow is not null)
        {
            _replaceRow.IsVisible = open;
        }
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
        else if (e.Key == Key.Enter && e.Source is Visual target && (target == _replacement || _replacement.IsVisualAncestorOf(target)))
        {
            e.Handled = true;
            ReplaceRequested?.Invoke(false);
        }
    }
}
