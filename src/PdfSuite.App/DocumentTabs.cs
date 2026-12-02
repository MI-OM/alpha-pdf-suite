using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// One open document (roadmap Milestone 2, "tabs"; decisions for review, Q30): its worker session and
/// everything that belongs to it alone. The window shows one tab at a time; while a tab is shown, its
/// state lives in the window's fields, and it is stored back here when another tab is shown.
/// </summary>
internal sealed class DocumentTab(DocumentSession session, string name, string? path, byte[] data)
{
    public DocumentSession Session { get; set; } = session;

    public string Name { get; set; } = name;

    public string? Path { get; set; } = path;

    public long Size { get; set; } = data.LongLength;

    public byte[] CurrentData { get; set; } = data;

    public byte[] SavedData { get; set; } = data;

    public List<byte[]> Undo { get; set; } = [];

    public List<byte[]> Redo { get; set; } = [];

    /// <summary>Where the view was scrolled; null for a tab not yet left, which keeps the place it opened at.</summary>
    public Vector? Offset { get; set; }

    public double Zoom { get; set; } = 1;

    /// <summary>What the document holds that never runs or opens here, once looked for (Q36).</summary>
    public PdfSuite.Pdf.Abstractions.ActiveContent? Content { get; set; }

    /// <summary>Whether the reader dismissed the notice about <see cref="Content"/>.</summary>
    public bool NoticeDismissed { get; set; }

    /// <summary>The document's signatures, once checked (Q42).</summary>
    public IReadOnlyList<PdfSuite.Pdf.Abstractions.DocumentSignature>? Signatures { get; set; }

    /// <summary>Whether the reader agreed to change this signed document, breaking its signatures.</summary>
    public bool SignedChangeAccepted { get; set; }

    public bool Unsaved => !ReferenceEquals(CurrentData, SavedData);
}

/// <summary>
/// The tab strip above the document: one tab per open document, named by its file, marked when it has
/// changes not saved, each with its own close button. Built anew when the tabs change, as Avalonia's
/// lists can keep an old entry alive when their items are replaced (spike results, finding 56).
/// </summary>
internal sealed class DocumentTabsBar : ContentControl
{
    private string _shown = string.Empty;
    private bool _showing;

    public DocumentTabsBar()
    {
        IsVisible = false;
        Margin = new Thickness(8, 0, 8, 4);
    }

    /// <summary>Raised when the reader chooses another tab.</summary>
    public event Action<DocumentTab>? Chosen;

    /// <summary>Raised when the reader asks to close a tab.</summary>
    public event Action<DocumentTab>? CloseRequested;

    /// <summary>Raised by the + button after the tabs, which opens another document (Q50).</summary>
    public event Action? NewRequested;

    public void Show(IReadOnlyList<DocumentTab> tabs, DocumentTab? active, Func<DocumentTab, bool> unsaved)
    {
        // Rebuilt only when something shown changes, so keyboard focus on a tab is not lost for nothing.
        string signature = string.Join('|', tabs.Select(t => $"{t.Name}:{unsaved(t)}:{t == active}"));
        if (signature == _shown)
        {
            return;
        }

        _shown = signature;
        IsVisible = tabs.Count > 0;
        bool focused = (Content as Control)?.IsKeyboardFocusWithin == true;
        var strip = new TabStrip();
        AutomationProperties.SetName(strip, "Open documents");
        var items = new List<TabStripItem>();
        foreach (DocumentTab tab in tabs)
        {
            bool edited = unsaved(tab);
            var close = new Button
            {
                Content = "×",
                Padding = new Thickness(6, 0),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = Brushes.Transparent,
            };
            AutomationProperties.SetName(close, $"Close {tab.Name}");
            ToolTip.SetTip(close, $"Close {tab.Name} ({Shortcuts.Label("W")})");
            close.Click += (_, e) =>
            {
                e.Handled = true;
                CloseRequested?.Invoke(tab);
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock
            {
                Text = edited ? $"{tab.Name} •" : tab.Name,
                MaxWidth = 220,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            row.Children.Add(close);
            var item = new TabStripItem { Content = row, FontSize = 14, Padding = new Thickness(10, 4) };
            AutomationProperties.SetName(item, edited ? $"{tab.Name}, edited, not saved" : tab.Name);
            ToolTip.SetTip(item, tab.Path ?? tab.Name);
            items.Add(item);
        }

        _showing = true;
        try
        {
            strip.ItemsSource = items;
            strip.SelectedIndex = active is null ? -1 : IndexOf(tabs, active);
        }
        finally
        {
            _showing = false;
        }

        strip.SelectionChanged += (_, _) =>
        {
            if (!_showing && strip.SelectedIndex >= 0 && strip.SelectedIndex < tabs.Count)
            {
                Chosen?.Invoke(tabs[strip.SelectedIndex]);
            }
        };
        Button add = new Button { Margin = new Thickness(4, 0, 0, 0) }.WithIcon("Open a PDF in a new tab", FluentIcons.Add, $"Open a PDF in a new tab ({Shortcuts.Label("O")})");
        Ui.ShowLabel(add, false);
        add.Click += (_, _) => NewRequested?.Invoke();
        Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { strip, add } };
        if (focused)
        {
            strip.Focus();
        }
    }

    private static int IndexOf(IReadOnlyList<DocumentTab> tabs, DocumentTab tab)
    {
        for (int i = 0; i < tabs.Count; i++)
        {
            if (tabs[i] == tab)
            {
                return i;
            }
        }

        return -1;
    }
}
