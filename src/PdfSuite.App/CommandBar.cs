using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace PdfSuite.App;

/// <summary>The command bar's tool sets (docs/fiypdf-plan.md §3; decisions for review, Q50).</summary>
internal enum ToolSet
{
    Home,
    Edit,
    Comment,
    Organize,
    Protect,
}

/// <summary>Icons and command buttons in fiypdf's style.</summary>
internal static class Ui
{
    /// <summary>A 20-pixel Fluent icon (FluentIcons), drawn in the text colour.</summary>
    public static PathIcon Icon(string data, double size = 18) => new()
    {
        Data = StreamGeometry.Parse(data),
        Width = size,
        Height = size,
    };

    /// <summary>Gives a button an icon and a label, the label shown or not by the command bar.</summary>
    public static T WithIcon<T>(this T button, string label, string icon, string tip, double iconSize = 18)
        where T : Button
    {
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        text.Classes.Add("label");
        button.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { Icon(icon, iconSize), text },
        };
        button.Classes.Add("command");
        AutomationProperties.SetName(button, label);
        button.Tag = new CommandInfo(label, icon, tip);
        ToolTip.SetTip(button, tip);
        return button;
    }

    /// <summary>Shows or hides a command button's label; with it hidden, the tooltip starts with the name.</summary>
    public static void ShowLabel(Control control, bool shown)
    {
        if (control is Button { Tag: CommandInfo info, Content: StackPanel { Children: [_, TextBlock label] } } button)
        {
            label.IsVisible = shown;
            ToolTip.SetTip(button, shown ? info.Tip : $"{info.Label}\n{info.Tip}");
        }
    }

    /// <summary>A thin line between groups of commands.</summary>
    public static Control Separator()
    {
        var line = new Border { Width = 1, Height = 22, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };
        line.Classes.Add("separator");
        line.UseBrush(Border.BackgroundProperty, Appearance.Stroke);
        return line;
    }

    /// <summary>The styles for command buttons, the tool-set switch and the panel rail; added once, at start-up.</summary>
    public static IEnumerable<IStyle> Styles()
    {
        // Command buttons: no fill until pointed at, as Fluent's subtle buttons.
        yield return new Style(x => x.OfType<Button>().Class("command"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(8, 6)),
                new Setter(Layoutable.MinHeightProperty, 34.0),
                new Setter(Layoutable.MinWidthProperty, 34.0),
                new Setter(Layoutable.VerticalAlignmentProperty, VerticalAlignment.Center),
            },
        };
        // Disabled, they stay without a fill: their dimmed icon says so.
        foreach (Func<Selector?, Selector> type in new Func<Selector?, Selector>[] { x => x.OfType<Button>(), x => x.OfType<ToggleButton>() })
        {
            yield return new Style(x => type(x).Class("command").Class(":disabled").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent) },
            };
        }

        yield return new Style(x => x.OfType<ToggleButton>().Class("command"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(8, 6)),
                new Setter(Layoutable.MinHeightProperty, 34.0),
                new Setter(Layoutable.MinWidthProperty, 34.0),
                new Setter(Layoutable.VerticalAlignmentProperty, VerticalAlignment.Center),
            },
        };
    }
}

/// <summary>What a command button is called, its icon and its tooltip, for the More menu.</summary>
internal sealed record CommandInfo(string Label, string Icon, string Tip);

/// <summary>
/// A row of commands that keeps to the width it is given (docs/fiypdf-plan.md §3): first the labels
/// go, leaving icons; then commands that still do not fit move, from the end, into a More menu.
/// </summary>
internal sealed class OverflowPanel : Panel
{
    private readonly Button _more;
    private readonly Dictionary<Control, double> _widths = [];
    private IReadOnlyList<Control> _items = [];
    private int _shown = -1;
    private double _moreWidth = 40;
    private bool _labelsWanted;
    private bool _labelsOn;

    // The row's width with labels, measured the last time they were all shown; NaN until then.
    private double _labelledWidth = double.NaN;

    public OverflowPanel()
    {
        _more = new Button { IsVisible = false }.WithIcon("More commands", FluentIcons.MoreHorizontal, "More commands, which do not fit in the window");
        Ui.ShowLabel(_more, false);
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) => flyout.ItemsSource = HiddenItems();
        _more.Flyout = flyout;
    }

    /// <summary>Shows these commands, with or without their labels.</summary>
    public void SetItems(IReadOnlyList<Control> items, bool labels)
    {
        Children.Clear();
        _items = items;
        _labelsWanted = labels;
        _labelledWidth = double.NaN;
        foreach (Control item in items)
        {
            Children.Add(item);
        }

        Children.Add(_more);
        Reset(labels);
    }

    // Every command shown again, with or without labels, to be measured afresh.
    private void Reset(bool labels)
    {
        _labelsOn = labels;
        _shown = -1;
        foreach (Control item in _items)
        {
            item.IsVisible = true;
            Ui.ShowLabel(item, labels);
        }

        _more.IsVisible = false;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var unbounded = new Size(double.PositiveInfinity, availableSize.Height);
        double height = 0, total = 0;
        var widths = new double[_items.Count];
        for (int i = 0; i < _items.Count; i++)
        {
            Control item = _items[i];
            item.Measure(unbounded);
            if (item.IsVisible)
            {
                _widths[item] = item.DesiredSize.Width;
                height = Math.Max(height, item.DesiredSize.Height);
            }

            widths[i] = _widths.GetValueOrDefault(item);
            total += widths[i];
        }

        _more.Measure(unbounded);
        if (_more.IsVisible)
        {
            _moreWidth = _more.DesiredSize.Width;
            height = Math.Max(height, _more.DesiredSize.Height);
        }

        bool allShown = _items.All(i => i.IsVisible || i.Classes.Contains("separator"));
        if (_labelsOn && allShown)
        {
            _labelledWidth = total;
        }

        // Labels give way before commands do, and come back when there is room for them all.
        if (_labelsOn && total > availableSize.Width)
        {
            Dispatcher.UIThread.Post(() => Reset(false), DispatcherPriority.Render);
            return new Size(Math.Min(total, availableSize.Width), height);
        }

        if (!_labelsOn && _labelsWanted && !double.IsNaN(_labelledWidth) && _labelledWidth <= availableSize.Width)
        {
            Dispatcher.UIThread.Post(() => Reset(true), DispatcherPriority.Render);
            return new Size(Math.Min(total, availableSize.Width), height);
        }

        int shown = _items.Count;
        if (total > availableSize.Width)
        {
            double run = 0;
            shown = 0;
            while (shown < _items.Count && run + widths[shown] + _moreWidth <= availableSize.Width)
            {
                run += widths[shown++];
            }
        }

        if (shown != _shown)
        {
            _shown = shown;
            Dispatcher.UIThread.Post(Apply, DispatcherPriority.Render);
        }

        return new Size(Math.Min(total + (shown < _items.Count ? _moreWidth : 0), availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        foreach (Control child in Children)
        {
            if (!child.IsVisible)
            {
                continue;
            }

            child.Arrange(new Rect(x, 0, child.DesiredSize.Width, finalSize.Height));
            x += child.DesiredSize.Width;
        }

        return finalSize;
    }

    private void Apply()
    {
        int shown = Math.Max(0, _shown);
        for (int i = 0; i < _items.Count; i++)
        {
            _items[i].IsVisible = i < shown;
        }

        // No separator left at the end of the row.
        for (int i = Math.Min(shown, _items.Count) - 1; i >= 0 && _items[i].Classes.Contains("separator"); i--)
        {
            _items[i].IsVisible = false;
        }

        _more.IsVisible = shown < _items.Count;
    }

    // The hidden commands, as menu items that do what their buttons do.
    private List<Control> HiddenItems()
    {
        var items = new List<Control>();
        foreach (Control item in _items.Where(i => !i.IsVisible && i is Button { Tag: CommandInfo }))
        {
            var button = (Button)item;
            var info = (CommandInfo)button.Tag!;
            var entry = new MenuItem { Header = info.Label, Icon = Ui.Icon(info.Icon, 16), IsEnabled = button.IsEnabled };
            entry.Click += (_, _) =>
            {
                if (button.Flyout is { } menu)
                {
                    menu.ShowAt(_more);
                }
                else
                {
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            };
            items.Add(entry);
        }

        return items;
    }
}

/// <summary>
/// The command bar under the tabs (docs/fiypdf-plan.md §3; decisions for review, Q50): the tool sets
/// as a switch on the left, the chosen set's commands in the middle, and find, page navigation, zoom,
/// page layout and full screen on the right. Every command is also in the menus, with its shortcut.
/// </summary>
internal sealed class CommandBar : Border
{
    private static readonly (ToolSet Set, string Name)[] Sets =
    [
        (ToolSet.Home, "Home"),
        (ToolSet.Edit, "Edit"),
        (ToolSet.Comment, "Comment"),
        (ToolSet.Organize, "Organize"),
        (ToolSet.Protect, "Protect"),
    ];

    private readonly TabStrip _switch;
    private readonly OverflowPanel _tools = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
    private readonly IReadOnlyDictionary<ToolSet, IReadOnlyList<Control>> _commands;

    /// <summary>The width below which the controls given to <see cref="Collapse"/> are hidden.</summary>
    private const double NarrowWidth = 1000;

    private Control[] _collapsible = [];

    public CommandBar(IReadOnlyDictionary<ToolSet, IReadOnlyList<Control>> commands, Control right)
    {
        SizeChanged += (_, e) => Narrow(e.NewSize.Width < NarrowWidth);
        _commands = commands;
        Padding = new Thickness(8, 4);
        BorderThickness = new Thickness(0, 0, 0, 1);
        this.UseBrush(BackgroundProperty, Appearance.Surface);
        this.UseBrush(BorderBrushProperty, Appearance.Stroke);

        _switch = new TabStrip
        {
            ItemsSource = Sets.Select(s => new TabStripItem { Content = s.Name, FontSize = 14, MinHeight = 32, Padding = new Thickness(12, 0) }).ToList(),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_switch, "Tool sets");
        _switch.SelectionChanged += (_, _) => Show();

        DockPanel.SetDock(_switch, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        right.VerticalAlignment = VerticalAlignment.Center;
        Child = new DockPanel { Children = { _switch, right, _tools } };

        // The strip selects its first item as soon as it has items, before the handler above existed.
        _switch.SelectedIndex = 0;
        Show();
    }

    /// <summary>Controls at the right that are hidden in a narrow window; each is also in a menu.</summary>
    public void Collapse(params Control[] controls)
    {
        _collapsible = controls;
        Narrow(Bounds.Width > 0 && Bounds.Width < NarrowWidth);
    }

    private void Narrow(bool narrow)
    {
        foreach (Control control in _collapsible)
        {
            control.IsVisible = !narrow;
        }
    }

    /// <summary>Raised when another tool set is chosen.</summary>
    public event Action<ToolSet>? SetChanged;

    public ToolSet Current
    {
        get => Sets[Math.Max(0, _switch.SelectedIndex)].Set;
        set => _switch.SelectedIndex = Array.FindIndex(Sets, s => s.Set == value);
    }

    private void Show()
    {
        IReadOnlyList<Control> commands = _commands[Current];

        // Labels where the set is short enough to show them in a window of ordinary width.
        int count = commands.Count(c => !c.Classes.Contains("separator"));
        _tools.SetItems(commands, labels: count <= 6);
        SetChanged?.Invoke(Current);
    }
}
