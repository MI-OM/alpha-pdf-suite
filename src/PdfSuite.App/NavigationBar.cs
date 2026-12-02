using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace PdfSuite.App;

/// <summary>
/// Page and zoom controls at the right of the command bar (docs/04-UI-COPY-AND-PRODUCT-RULES.md §4;
/// docs/fiypdf-plan.md §3): previous and next page, the current page out of the total, zoom out and
/// in, and the zoom, whose menu has Fit Width, Fit Page, Actual Size and set percentages. Typing a
/// page number and pressing Enter goes to it; Ctrl+G focuses it.
/// </summary>
internal sealed class NavigationBar : StackPanel
{
    private static readonly double[] Zooms = [0.5, 0.75, 1, 1.25, 1.5, 2, 4];

    private readonly DocumentView _view;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly TextBox _page;
    private readonly TextBlock _total;
    private readonly Button _zoom;
    private readonly TextBlock _zoomText;
    private readonly Control[] _documentControls;
    private readonly Button _zoomOut;
    private readonly Button _zoomIn;

    public NavigationBar(DocumentView view)
    {
        _view = view;
        Orientation = Orientation.Horizontal;
        Spacing = 2;

        _previous = Command("Previous page", FluentIcons.ChevronLeft, "Go to the previous page", () => GoTo(_view.CurrentPage - 1));
        _page = new TextBox { Width = 52, MinHeight = 30, HorizontalContentAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        AutomationProperties.SetName(_page, "Current page");
        ToolTip.SetTip(_page, $"Type a page number, then press Enter ({Shortcuts.Label("G")})");
        _page.AddHandler(KeyDownEvent, OnPageKeyDown, RoutingStrategies.Tunnel);
        _page.LostFocus += (_, _) => Update();
        _total = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
        _total.UseBrush(TextBlock.ForegroundProperty, Appearance.TextSecondary);
        _next = Command("Next page", FluentIcons.ChevronRight, "Go to the next page", () => GoTo(LastInView() + 1));

        Button zoomOut = _zoomOut = Command("Zoom out", FluentIcons.ZoomOut, $"Zoom out ({Shortcuts.Label("−")})", () => _view.SetZoom(_view.Zoom * 0.8));
        zoomOut.Margin = new Thickness(8, 0, 0, 0);
        Button zoomIn = _zoomIn = Command("Zoom in", FluentIcons.ZoomIn, $"Zoom in ({Shortcuts.Label("+")})", () => _view.SetZoom(_view.Zoom * 1.25));

        // The zoom in use, with a menu of fits and percentages.
        _zoomText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MinWidth = 44, TextAlignment = Avalonia.Media.TextAlignment.Right };
        _zoom = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _zoomText, Ui.Icon(FluentIcons.ChevronDown, 12) } },
            MinHeight = 30,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8, 2),
        };
        AutomationProperties.SetName(_zoom, "Zoom");
        ToolTip.SetTip(_zoom, "Choose a zoom, or fit the page to the window");
        var menu = new MenuFlyout();
        var items = new List<Control>
        {
            MenuItem("Automatic", null, _view.FitAutomatically),
            MenuItem("Fit Width", Shortcuts.Gesture(Key.D2), _view.FitWidth),
            MenuItem("Fit Page", Shortcuts.Gesture(Key.D0), _view.FitPage),
            MenuItem("Actual Size", Shortcuts.Gesture(Key.D1), () => _view.SetZoom(1)),
            new Separator(),
        };
        items.AddRange(Zooms.Select(z => MenuItem(string.Create(CultureInfo.CurrentCulture, $"{z:P0}"), null, () => _view.SetZoom(z))));
        menu.ItemsSource = items;
        _zoom.Flyout = menu;

        _documentControls = [_previous, _page, _next, zoomOut, _zoom, zoomIn];
        foreach (Control control in new Control[] { _previous, _page, _total, _next, zoomOut, _zoom, zoomIn })
        {
            Children.Add(control);
        }

        _view.StatusChanged += Update;
        Update();
    }

    /// <summary>The controls that step aside in a narrow window: the zoom menu and View, Zoom In and Out keep them.</summary>
    public Control[] Collapsible => [_zoomOut, _zoomIn];

    /// <summary>Puts the cursor in the page number box, with the number selected.</summary>
    public void FocusPageNumber()
    {
        _page.Focus(NavigationMethod.Tab);
        _page.SelectAll();
    }

    private static Button Command(string name, string icon, string tip, Action click)
    {
        Button button = new Button().WithIcon(name, icon, tip);
        Ui.ShowLabel(button, false);
        button.Click += (_, _) => click();
        return button;
    }

    private static MenuItem MenuItem(string header, KeyGesture? gesture, Action click)
    {
        var item = new MenuItem { Header = header, InputGesture = gesture };
        item.Click += (_, _) => click();
        return item;
    }

    private void GoTo(int pageIndex)
    {
        if (_view.PageCount > 0)
        {
            _view.ScrollToPage(Math.Clamp(pageIndex, 0, _view.PageCount - 1));
        }
    }

    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (int.TryParse(_page.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int number))
            {
                GoTo(number - 1);
                _view.Focus();
            }

            Update(force: true);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Update(force: true);
            _view.Focus();
        }
    }

    private void Update() => Update(force: false);

    private void Update(bool force)
    {
        int count = _view.PageCount;
        foreach (Control control in _documentControls)
        {
            control.IsEnabled = count > 0;
        }

        string total = count > 0 ? string.Create(CultureInfo.CurrentCulture, $"of {count:N0}") : string.Empty;
        string zoom = count > 0 ? string.Create(CultureInfo.CurrentCulture, $"{_view.Zoom:P0}") : "—";
        if (_total.Text != total || _zoomText.Text != zoom)
        {
            _total.Text = total;
            _zoomText.Text = zoom;

            // A text's new width is measured, but the rows holding it keep their first layout, cutting
            // it off (Avalonia 12.1.4; finding 60). Asking them to lay out again fixes that.
            for (Visual? row = this; row is Layoutable layoutable; row = row.GetVisualParent())
            {
                layoutable.InvalidateMeasure();
                if (row is CommandBar)
                {
                    break;
                }
            }
        }
        AutomationProperties.SetName(_zoom, count > 0 ? string.Create(CultureInfo.CurrentCulture, $"Zoom, {_view.Zoom:P0}") : "Zoom");

        // Not while someone is typing a page number.
        if (force || !_page.IsFocused)
        {
            _page.Text = count > 0 ? (_view.CurrentPage + 1).ToString(CultureInfo.CurrentCulture) : string.Empty;
        }

        _previous.IsEnabled = count > 0 && _view.CurrentPage > 0;
        _next.IsEnabled = count > 0 && LastInView() < count - 1;
    }

    // With two pages side by side, Next goes past both: to the first page of the next row.
    private int LastInView() => _view.CurrentPages is { Count: > 0 } pages ? pages[^1] : _view.CurrentPage;
}
