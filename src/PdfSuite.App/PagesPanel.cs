using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// The document sidebar's page thumbnails (View menu "Show Thumbnails", docs/04-UI-COPY-AND-PRODUCT-RULES.md
/// §3). The list is virtualised: only visible pages are built, and thumbnails are rendered by the worker at
/// small size, two at a time and only while still in view, so they do not hold up the main view's tiles.
/// Choosing one page goes to it; Ctrl and Shift select several, for the page operations.
/// </summary>
internal sealed class PagesPanel : DockPanel
{
    private const double ThumbnailWidth = 112;
    private const double ThumbnailHeight = 150;
    private const int CacheSize = 400;

    private readonly ListBox _list;
    private readonly Dictionary<int, WriteableBitmap> _cache = [];
    private readonly Queue<int> _cacheOrder = new();
    private readonly HashSet<int> _wanted = [];
    private readonly SemaphoreSlim _renderSlots = new(2);
    private DocumentSession? _session;
    private bool _selecting;

    public PagesPanel(IReadOnlyList<Control> tools)
    {
        var bar = new WrapPanel { Margin = new Thickness(4) };
        foreach (Control tool in tools)
        {
            tool.Margin = new Thickness(2);
            bar.Children.Add(tool);
        }

        _list = new ListBox
        {
            SelectionMode = SelectionMode.Multiple,
            ItemTemplate = new FuncDataTemplate<int>((_, _) => new Thumbnail(this), supportsRecycling: true),
        };
        AutomationProperties.SetName(_list, "Pages");

        // Each item is named for screen readers: a template's text is not used as the item's name (finding 55).
        _list.ContainerPrepared += (_, e) => AutomationProperties.SetName(e.Container, $"Page {e.Index + 1}");
        _list.SelectionChanged += (_, _) =>
        {
            if (!_selecting && _list.Selection.SelectedIndexes.Count == 1)
            {
                PageChosen?.Invoke(_list.Selection.SelectedIndex);
            }

            SelectionChanged?.Invoke();
        };

        SetDock(bar, Dock.Top);
        Children.Add(bar);
        Children.Add(_list);
    }

    /// <summary>Raised when exactly one page is chosen, to go to it.</summary>
    public event Action<int>? PageChosen;

    public event Action? SelectionChanged;

    /// <summary>The selected pages, in document order.</summary>
    public IReadOnlyList<int> SelectedPages => [.. _list.Selection.SelectedIndexes.Order()];

    /// <summary>Shows a document's pages, or none. Thumbnails of a previous version are dropped.</summary>
    public void Show(DocumentSession? session)
    {
        _session = session;
        _cache.Clear();
        _cacheOrder.Clear();
        _wanted.Clear();
        _list.ItemsSource = session is null ? null : Enumerable.Range(0, session.PageSizes.Count).ToList();
    }

    /// <summary>Selects pages without going to them, and brings the first into view.</summary>
    public void Select(IEnumerable<int> pages)
    {
        _selecting = true;
        try
        {
            _list.Selection.Clear();
            foreach (int page in pages)
            {
                _list.Selection.Select(page);
            }
        }
        finally
        {
            _selecting = false;
        }

        if (_list.Selection.SelectedIndexes.Count > 0)
        {
            _list.ScrollIntoView(_list.Selection.SelectedIndexes.Min());
        }
    }

    private async Task<WriteableBitmap?> ThumbnailAsync(int page)
    {
        if (_cache.TryGetValue(page, out WriteableBitmap? cached))
        {
            return cached;
        }

        DocumentSession? session = _session;
        if (session is null || page >= session.PageSizes.Count)
        {
            return null;
        }

        await _renderSlots.WaitAsync();
        try
        {
            // Scrolled past while waiting: not worth rendering now.
            if (session != _session || !_wanted.Contains(page))
            {
                return null;
            }

            PageSize size = session.PageSizes[page];
            double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            double pixelsPerPoint = Math.Min(ThumbnailWidth / size.Width, ThumbnailHeight / size.Height) * scaling;
            var (width, height) = size.ToPixels(pixelsPerPoint);
            using RenderedTile tile = await session.RenderTileAsync(page, pixelsPerPoint, new PixelRegion(0, 0, width, height));
            if (session != _session)
            {
                return null;
            }

            WriteableBitmap bitmap = TileBitmaps.ToBitmap(tile);
            _cache[page] = bitmap;
            _cacheOrder.Enqueue(page);
            while (_cacheOrder.Count > CacheSize && _cacheOrder.TryDequeue(out int old))
            {
                if (!_wanted.Contains(old))
                {
                    _cache.Remove(old);
                }
            }

            return bitmap;
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or OperationCanceledException)
        {
            // Left blank; the page itself still shows in the view, or says why it cannot.
            return null;
        }
        finally
        {
            _renderSlots.Release();
        }
    }

    /// <summary>One page's thumbnail and number. Recycled as the list scrolls, so it follows its DataContext.</summary>
    private sealed class Thumbnail : StackPanel
    {
        private readonly PagesPanel _owner;
        private readonly Image _image = new() { Width = ThumbnailWidth, Height = ThumbnailHeight, Stretch = Stretch.Uniform };
        private readonly TextBlock _number = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        private int? _page;

        public Thumbnail(PagesPanel owner)
        {
            _owner = owner;
            HorizontalAlignment = HorizontalAlignment.Center;
            Children.Add(new Border { Child = _image, Background = Brushes.White, BorderThickness = new Thickness(1) }.UseBrush(Border.BorderBrushProperty, Appearance.ControlBorder));
            Children.Add(_number);
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (_page is int old)
            {
                _owner._wanted.Remove(old);
            }

            _page = DataContext as int?;
            _image.Source = null;
            _number.Text = _page is int page ? (page + 1).ToString(System.Globalization.CultureInfo.CurrentCulture) : string.Empty;
            if (_page is int wanted)
            {
                _owner._wanted.Add(wanted);
                _ = LoadAsync(wanted);
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            if (_page is int page)
            {
                _owner._wanted.Remove(page);
            }
        }

        private async Task LoadAsync(int page)
        {
            WriteableBitmap? bitmap = await _owner.ThumbnailAsync(page);
            if (_page == page && bitmap is not null)
            {
                _image.Source = bitmap;
            }
        }
    }
}
