using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace PdfSuite.App;

/// <summary>
/// Scroll bars beside the document (decisions for review, Q68): one down the right edge, and one
/// along the bottom when the pages are wider than the view, kept in step with the view. They show
/// only when there is somewhere to scroll, and stay thin until the pointer comes to them, as
/// Windows 11's do. The wheel over them scrolls the document.
/// </summary>
internal sealed class DocumentScrollBars
{
    private const double Thickness = 16;
    private readonly DocumentView _view;
    private bool _syncing;
    private bool _enabled = true;

    public DocumentScrollBars(DocumentView view)
    {
        _view = view;
        Vertical = Make(Orientation.Vertical, "Vertical");
        Horizontal = Make(Orientation.Horizontal, "Horizontal");
        view.ScrollChanged += Sync;
    }

    public ScrollBar Vertical { get; }

    public ScrollBar Horizontal { get; }

    /// <summary>Whether the bars may show; off in full screen, where pages turn with the keys.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            Sync();
        }
    }

    private ScrollBar Make(Orientation orientation, string name)
    {
        bool vertical = orientation == Orientation.Vertical;
        var bar = new ScrollBar
        {
            Orientation = orientation,
            HorizontalAlignment = vertical ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            VerticalAlignment = vertical ? VerticalAlignment.Stretch : VerticalAlignment.Bottom,
            Minimum = 0,
            SmallChange = 40,
            IsVisible = false,
        };
        AutomationProperties.SetName(bar, name);
        AutomationProperties.SetAutomationId(bar, vertical ? "VerticalScrollBar" : "HorizontalScrollBar");
        bar.ValueChanged += (_, e) =>
        {
            if (!_syncing)
            {
                _view.ScrollTo(vertical ? new Vector(_view.Offset.X, e.NewValue) : new Vector(e.NewValue, _view.Offset.Y));
            }
        };
        bar.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) => _view.Wheel(e), RoutingStrategies.Bubble, handledEventsToo: true);
        return bar;
    }

    private void Sync()
    {
        _syncing = true;
        try
        {
            Size extent = _view.Extent, viewport = _view.Bounds.Size;
            bool open = _enabled && _view.Session is not null && viewport.Width > 0 && viewport.Height > 0;
            Set(Vertical, open && extent.Height > viewport.Height + 0.5, extent.Height, viewport.Height, _view.Offset.Y);
            Set(Horizontal, open && extent.Width > viewport.Width + 0.5, extent.Width, viewport.Width, _view.Offset.X);

            // Where both show, each stops short of the corner they share.
            Vertical.Margin = new Thickness(0, 0, 0, Horizontal.IsVisible ? Thickness : 0);
            Horizontal.Margin = new Thickness(0, 0, Vertical.IsVisible ? Thickness : 0, 0);
        }
        finally
        {
            _syncing = false;
        }
    }

    private static void Set(ScrollBar bar, bool shown, double extent, double viewport, double value)
    {
        bar.IsVisible = shown;
        if (!shown)
        {
            return;
        }

        bar.Maximum = Math.Max(0, extent - viewport);
        bar.ViewportSize = viewport;
        bar.LargeChange = viewport * 0.9;
        bar.Value = Math.Clamp(value, 0, bar.Maximum);
    }
}
