using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// The document sidebar's outline (bookmarks; View menu "Show Document Outline" in
/// docs/04-UI-COPY-AND-PRODUCT-RULES.md §3). Choosing an entry, by click or with the arrow keys,
/// goes to its page. Entries that go nowhere in this document, such as links to websites, are
/// listed and do nothing. Add Bookmark, Rename… and Delete change the outline (Q65); entries are
/// named to the window by their place in a depth-first walk, as the engine numbers them.
/// </summary>
internal sealed class OutlinePanel : Border
{
    private readonly TreeView _tree;
    private readonly TextBlock _empty;
    private readonly Button _add;
    private readonly Button _rename;
    private readonly Button _delete;
    private readonly List<OutlineItem> _order = [];

    public OutlinePanel()
    {
        Width = 260;
        BorderThickness = new Thickness(0, 0, 1, 0);
        this.UseBrush(BorderBrushProperty, Appearance.Stroke);
        AutomationProperties.SetName(this, "Document outline");

        var heading = new TextBlock { Text = "Document outline", FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 6) };
        _empty = new TextBlock { Text = "This document has no outline.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8), IsVisible = false };
        _tree = new TreeView();
        AutomationProperties.SetLabeledBy(_tree, heading);
        _tree.SelectionChanged += (_, _) =>
        {
            if (_tree.SelectedItem is TreeViewItem { Tag: OutlineItem { PageIndex: int page } item })
            {
                EntryChosen?.Invoke(page, item.Top);
            }

            UpdateTools();
        };

        _add = new Button { IsEnabled = false }.WithIcon("Add Bookmark…", FluentIcons.Add, "Add a bookmark to the page in view, after the chosen one");
        _add.Click += (_, _) => AddRequested?.Invoke(Chosen() is (int ordinal, _) ? ordinal : null);
        _rename = new Button { IsEnabled = false }.WithIcon("Rename…", FluentIcons.DocumentEdit, "Rename the chosen bookmark");
        _rename.Click += (_, _) =>
        {
            if (Chosen() is (int ordinal, OutlineItem item))
            {
                RenameRequested?.Invoke(ordinal, item.Title);
            }
        };
        _delete = new Button { IsEnabled = false }.WithIcon("Delete", FluentIcons.Delete, "Delete the chosen bookmark and those under it");
        _delete.Click += (_, _) =>
        {
            if (Chosen() is (int ordinal, OutlineItem item))
            {
                DeleteRequested?.Invoke(ordinal, item);
            }
        };
        foreach (Button button in new[] { _add, _rename, _delete })
        {
            Ui.ShowLabel(button, false);
        }

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(4, 0, 0, 4), Children = { _add, _rename, _delete } };
        var layout = new DockPanel();
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(tools, Dock.Top);
        DockPanel.SetDock(_empty, Dock.Top);
        layout.Children.Add(heading);
        layout.Children.Add(tools);
        layout.Children.Add(_empty);
        layout.Children.Add(_tree);
        Child = layout;
    }

    /// <summary>Raised when an entry with a page is chosen: its page, and its point on the page if it has one.</summary>
    public event Action<int, double?>? EntryChosen;

    /// <summary>Raised to add a bookmark after the chosen one (its number), or at the end.</summary>
    public event Action<int?>? AddRequested;

    /// <summary>Raised to rename a bookmark: its number and title.</summary>
    public event Action<int, string>? RenameRequested;

    /// <summary>Raised to delete a bookmark: its number and entry.</summary>
    public event Action<int, OutlineItem>? DeleteRequested;

    /// <summary>Shows a document's outline; null while none is open or it is still loading.</summary>
    public void Show(IReadOnlyList<OutlineItem>? outline)
    {
        _tree.Items.Clear();
        _order.Clear();
        AddInOrder(outline ?? []);
        _add.IsEnabled = outline is not null;
        foreach (OutlineItem item in outline ?? [])
        {
            // Expanded one level: Avalonia's tree items do not offer UI Automation's expand and collapse
            // pattern (spike results, finding 55), so second-level entries are reachable at once.
            TreeViewItem node = Node(item);
            node.IsExpanded = item.Children.Count > 0;
            _tree.Items.Add(node);
        }

        _empty.IsVisible = outline is { Count: 0 };
        UpdateTools();
    }

    // The entries depth first, the order the engine numbers them in.
    private void AddInOrder(IReadOnlyList<OutlineItem> items)
    {
        foreach (OutlineItem item in items)
        {
            _order.Add(item);
            AddInOrder(item.Children);
        }
    }

    private (int Ordinal, OutlineItem Item)? Chosen()
    {
        if (_tree.SelectedItem is TreeViewItem { Tag: OutlineItem item })
        {
            int ordinal = _order.FindIndex(o => ReferenceEquals(o, item));
            return ordinal >= 0 ? (ordinal, item) : null;
        }

        return null;
    }

    private void UpdateTools()
    {
        bool chosen = Chosen() is not null;
        _rename.IsEnabled = chosen;
        _delete.IsEnabled = chosen;
    }

    // Items are built directly, with the title as a plain header and as the accessible name, so screen
    // readers announce each entry (a data template's text block is not used as the item's name).
    private static TreeViewItem Node(OutlineItem item)
    {
        string title = item.PageIndex is null ? $"{item.Title} (not a page in this document)" : item.Title;
        var node = new TreeViewItem { Header = title, Tag = item };
        if (item.PageIndex is null)
        {
            // Only these are greyed. Setting null for the others would draw their text in no colour.
            node.UseBrush(TreeViewItem.ForegroundProperty, Appearance.TextSecondary);
        }
        AutomationProperties.SetName(node, title);
        foreach (OutlineItem child in item.Children)
        {
            node.Items.Add(Node(child));
        }

        return node;
    }
}
