using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// The Search Results panel (decisions for review, Q64; copy rules §5w): every match of the search in
/// the find box, with its page and the line it is on. Choosing one (click, Enter or a screen reader's
/// select) shows it on the page, as Next match would.
/// </summary>
internal sealed class SearchResultsPanel : DockPanel
{
    /// <summary>The most matches listed; a search finds more, and the panel says so.</summary>
    public const int MaxListed = 1_000;

    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 8) };
    private ListBox _list;

    public SearchResultsPanel()
    {
        SetDock(_summary, Dock.Top);
        AutomationProperties.SetLiveSetting(_summary, AutomationLiveSetting.Polite);
        Children.Add(_summary);
        _list = NewList([]);
        Children.Add(_list);
        Show(null, string.Empty, 0, []);
    }

    /// <summary>Raised when a result is chosen.</summary>
    public event Action<SearchHit>? HitChosen;

    /// <summary>One match: where it is, and the text of its line.</summary>
    public sealed record Entry(SearchHit Hit, string Line)
    {
        public string Describe() => $"Page {Hit.Page + 1}: {Line}";
    }

    /// <summary>Shows a search's results; with no search, says how to start one.</summary>
    public void Show(DocumentSearch? search, string query, int total, IReadOnlyList<Entry> entries)
    {
        _summary.Text = search switch
        {
            null => "Find text (Ctrl+F) to list every match here.",
            { Status: SearchStatus.Searching } => $"Searching for “{query}”… {Matches(total)} so far.",
            _ when total == 0 => $"No matches for “{query}”.",
            _ when total > entries.Count => $"{Matches(total)} for “{query}”. Showing the first {entries.Count:N0}.",
            _ => $"{Matches(total)} for “{query}”.",
        };

        Children.Remove(_list);
        _list = NewList(entries);
        Children.Add(_list);
    }

    private static string Matches(int n) => n == 1 ? "1 match" : $"{n:N0} matches";

    // A new list for each search: a list given new items kept drawing an old row (Avalonia 12.1.4).
    private ListBox NewList(IReadOnlyList<Entry> entries)
    {
        var list = new ListBox
        {
            SelectionMode = SelectionMode.Single,
            ItemsSource = entries,
            IsVisible = entries.Count > 0,
            ItemTemplate = new FuncDataTemplate<Entry>((entry, _) => Row(entry), supportsRecycling: false),
        };
        AutomationProperties.SetName(list, "Search results");
        list.ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is Entry entry)
            {
                AutomationProperties.SetName(e.Container, entry.Describe());
            }
        };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is Entry entry)
            {
                HitChosen?.Invoke(entry.Hit);
            }
        };
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && list.SelectedItem is Entry entry)
            {
                e.Handled = true;
                HitChosen?.Invoke(entry.Hit);
            }
        };
        return list;
    }

    private static Control Row(Entry entry)
    {
        var page = new TextBlock { Text = $"Page {entry.Hit.Page + 1}", FontWeight = FontWeight.SemiBold, FontSize = 12 };
        var line = new TextBlock { Text = entry.Line, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        return new StackPanel { Margin = new Thickness(0, 2), Children = { page, line }, HorizontalAlignment = HorizontalAlignment.Stretch };
    }
}
