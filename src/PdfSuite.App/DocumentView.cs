using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Threading;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

internal enum ZoomMode
{
    Custom,
    FitWidth,
    FitPage,

    /// <summary>The page's width fitted to the view, but never larger than actual size (Q54).</summary>
    Automatic,
}

/// <summary>Per-frame drawing statistics, read by the status bar, the S1 benchmark and the smoke test.</summary>
internal readonly record struct FrameStats(
    int VisibleTiles, int SharpTiles, int PreviewOnlyTiles, int BlankTiles, TimeSpan RenderTime,
    int MatchHighlights = 0, bool CurrentMatchVisible = false);

/// <summary>
/// A continuous vertical view of a document's pages, drawn from tiles that the worker renders.
/// Each visible tile is drawn sharp if cached, otherwise from the page's low-resolution
/// preview if that is cached, otherwise left blank (white). Requests are made for visible
/// tiles first, then for tiles within one viewport above and below; requests for tiles that
/// leave that range are cancelled.
///
/// For assistive technology (spike S2), the view hosts a <see cref="PageElement"/> for each
/// visible page and for the page being read, holding one focusable <see cref="ReadingLine"/>
/// per text line. Up and Down move the reading position line by line, PageUp and PageDown move
/// by page, and the view scrolls to keep the focused line in sight.
///
/// While a search is shown, its matches on visible pages are highlighted, and the current match
/// is drawn in a stronger colour with an outline, so it does not rely on colour alone.
/// </summary>
internal sealed partial class DocumentView : Control
{
    private const double PageGap = 12;
    private const double DipsPerPoint = 96.0 / 72.0;
    private const double PreviewPixelsPerPoint = 0.3;
    private const int MaxRequestsInFlight = 24;

    /// <summary>The colour around the pages, from the theme (Appearance.Canvas).</summary>
    public static readonly StyledProperty<IBrush?> CanvasBrushProperty = AvaloniaProperty.Register<DocumentView, IBrush?>(nameof(CanvasBrush));

    private static readonly IBrush DefaultCanvas = new ImmutableSolidColorBrush(Color.FromRgb(0xE9, 0xEA, 0xEC));
    private static readonly IBrush PageBrush = new ImmutableSolidColorBrush(Colors.White);

    // A soft shadow under each page, so white pages stand out from a light canvas (docs/fiypdf-plan.md §3).
    private static readonly BoxShadows PageShadows = new(
        new BoxShadow { OffsetY = 1, Blur = 3, Color = Color.FromArgb(0x30, 0, 0, 0) },
        [new BoxShadow { OffsetY = 4, Blur = 12, Color = Color.FromArgb(0x1C, 0, 0, 0) }]);

    // The selection and outlines drawn on pages: the accent, on white paper in every theme (Palette.PageAccent).
    // A property, not a field: pens in the other files of this class are made from it, and C# does not
    // say which file's static fields are set first, so a field read there could still be transparent.
    private static Color PageAccent => Color.FromRgb(0x0F, 0x6E, 0x62);

    static DocumentView() => AffectsRender<DocumentView>(CanvasBrushProperty);

    public IBrush? CanvasBrush
    {
        get => GetValue(CanvasBrushProperty);
        set => SetValue(CanvasBrushProperty, value);
    }
    private static readonly IBrush MatchBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xD5, 0x00));
    private static readonly IBrush CurrentMatchBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x80, 0xFF, 0x8C, 0x00));
    private static readonly IPen CurrentMatchPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xB3, 0x40, 0x00)), 2);

    private readonly TileCache _cache = new(capacityBytes: 384L * 1024 * 1024);
    private readonly Dictionary<TileKey, CancellationTokenSource> _inFlight = [];
    private readonly HashSet<TileKey> _failed = [];
    private DocumentSession? _session;
    private double[] _pageTops = [];
    private double[] _pageLefts = [];
    private PageArrangement _arrangement = PageArrangement.OnePage;
    private double _extentHeight;
    private double _extentWidth;
    private double _zoom = 1;
    private Vector _offset;
    private long _frame;
    private bool _updateQueued;

    private readonly Dictionary<int, IReadOnlyList<TextLine>> _textLines = [];
    private readonly HashSet<int> _unreadableText = [];
    private readonly HashSet<int> _textRequests = [];
    private readonly Dictionary<int, PageElement> _pageElements = [];
    private int? _readingPage;

    private DocumentSearch? _search;
    private SearchHit? _currentHit;
    private int _searchRedrawQueued;

    // Text selection: carets (page, position between characters) at each end, in the order made.
    private static readonly IBrush SelectionBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x50, PageAccent.R, PageAccent.G, PageAccent.B));
    private const int CharacterCacheSize = 48;
    private readonly Dictionary<int, PageCharacters> _characters = [];
    private readonly HashSet<int> _characterRequests = [];
    private (int Page, int Caret)? _selectionAnchor;
    private (int Page, int Caret)? _selectionFocus;
    private (int Page, Point At)? _pendingDrag;
    private bool _dragging;

    // The line last read with the keyboard. Choosing Highlight moves focus to its button, so the
    // line is remembered for it; a click on the page forgets it.
    private (int Page, int Line)? _lastReadLine;

    // The comment chosen in the Comments list, outlined so it can be found on the page.
    private (int Page, PageRect Bounds)? _commentFocus;
    private static readonly IPen CommentFocusPen = new ImmutablePen(new ImmutableSolidColorBrush(PageAccent), 2);

    public DocumentView()
    {
        Focusable = true;
        ClipToBounds = true;

        // Tab enters the document once and lands on the last reading position, instead of
        // stepping through every line.
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Once);
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is ReadingLine line)
            {
                _lastReadLine = (line.PageIndex, line.Index);
            }
        });

        // The wheel scrolls wherever the pointer is over the document, even over a line or a page
        // element that handled the event on its way up.
        AddHandler(PointerWheelChangedEvent, (_, e) => Wheel(e), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    // Up and Down scroll by a step, as in Acrobat and browsers; the wheel by a larger one a notch (Q68).
    private const double LineStep = 40;
    private const double WheelStep = 100;

    /// <summary>How big the document is in the view, in device-independent pixels: all its pages and the gaps.</summary>
    public Size Extent => new(_extentWidth, _extentHeight);

    /// <summary>Raised when the offset, the document's size in the view or the view's own size may have changed.</summary>
    public event Action? ScrollChanged;

    /// <summary>Draws every page afresh, as after Hide Comments (Q81): the tiles drawn so far are dropped.</summary>
    public void RedrawPages()
    {
        _cache.Clear();
        _failed.Clear();
        InvalidateAndUpdate();
    }

    /// <summary>Raised when F7 turns reading line by line on (true) or off.</summary>
    public event Action<bool>? LineByLineChanged;

    // F7, as caret browsing in browsers: the arrow keys move from line to line instead of scrolling.
    private bool _lineByLine;

    /// <summary>Turns reading line by line on or off; on, it starts at the top of the page in view.</summary>
    public void ToggleLineByLine()
    {
        _lineByLine = !_lineByLine;
        if (_lineByLine)
        {
            if (CurrentReadingPosition() is null)
            {
                _ = FocusPositionAsync(CurrentPage, 0);
            }
        }
        else if (CurrentReadingPosition() is not null)
        {
            Focus();
        }

        LineByLineChanged?.Invoke(_lineByLine);
    }

    /// <summary>How far the view is scrolled, in device-independent pixels.</summary>
    public Vector Offset => _offset;

    /// <summary>Tile edge in device pixels.</summary>
    public int TileSize { get; init; } = 256;

    /// <summary>Whether to build the accessible page and line elements. Off only for the S2 A/B benchmark.</summary>
    public bool ReadingElementsEnabled { get; init; } = true;

    public double Zoom => _zoom;

    public FrameStats LastFrame { get; private set; }

    public int RequestsInFlight => _inFlight.Count;

    public long CacheBytes => _cache.Bytes;

    public DocumentSession? Session => _session;

    public DocumentSearch? Search => _search;

    public SearchHit? CurrentHit => _currentHit;

    /// <summary>Raised on the UI thread when a tile arrives: its latency and the worker's render time.</summary>
    public event Action<TimeSpan, TimeSpan>? TileArrived;

    /// <summary>Raised on the UI thread when what the status bar shows may have changed.</summary>
    public event Action? StatusChanged;

    /// <summary>Raised when the reader asks to copy (Ctrl+C, or Cmd+C on macOS). The window decides, as copying depends on the document's permissions.</summary>
    public event Action? CopyRequested;

    /// <summary>The page at the middle of the view; in two-page arrangements, the first of its row.</summary>
    public int CurrentPage
    {
        get
        {
            int index = Array.BinarySearch(_pageTops, _offset.Y + (Bounds.Height / 2));
            return RowStart(Math.Clamp(index >= 0 ? index : ~index - 1, 0, Math.Max(_pageTops.Length - 1, 0)));
        }
    }

    /// <summary>The pages of the row at the middle of the view: one, or two side by side.</summary>
    public IReadOnlyList<int> CurrentPages => _pageTops.Length == 0 ? [] : PageLayout.RowOf(CurrentPage, _pageTops.Length, _arrangement);

    /// <summary>
    /// How pages are placed: one to a row, or two side by side, with or without a cover page alone
    /// first (decisions for review, Q40). Changing it keeps the page in view, and a fit mode.
    /// </summary>
    public PageArrangement Arrangement
    {
        get => _arrangement;
        set
        {
            if (value == _arrangement)
            {
                return;
            }

            int page = CurrentPage;
            _arrangement = value;
            RecomputePageLayout();
            if (ZoomMode != ZoomMode.Custom)
            {
                ApplyFit(ZoomMode);
            }
            else
            {
                ScrollToPage(page);
            }

            InvalidateAndUpdate();
        }
    }

    // Pages in one row share a top; this is the first page of the row a page is in.
    private int RowStart(int page)
    {
        while (page > 0 && page < _pageTops.Length && _pageTops[page - 1] == _pageTops[page])
        {
            page--;
        }

        return page;
    }

    /// <summary>
    /// Shows a document, or none. With <paramref name="keepPicture"/>, for a new version of the document
    /// shown whose pages are laid out as before, the old version stays on screen until the new one's
    /// tiles arrive, and a freehand drawing in progress carries on.
    /// </summary>
    public void SetDocument(DocumentSession? session, bool keepPicture = false)
    {
        if (_session is not null)
        {
            _session.StateChanged -= OnSessionStateChanged;
        }

        CancelAll();
        KeepOrDropPicture(session, keepPicture);
        _cache.Clear();
        _failed.Clear();
        foreach (int page in _pageElements.Keys.ToArray())
        {
            RemovePageElement(page);
        }

        _textLines.Clear();
        _unreadableText.Clear();
        _readingPage = null;
        _lastReadLine = null;
        _commentFocus = null;
        SetSearch(null);
        ClearSelection();
        _characters.Clear();
        _characterRequests.Clear();
        ClearLinks();
        ClearFormFields();
        _differences = [];
        _session = session;
        _offset = default;
        _commentPlaces = [];
        _commentDrag = null;
        _commentResize = null;
        _chosen = null;
        if (session is not null)
        {
            session.StateChanged += OnSessionStateChanged;
            _ = LoadCommentPlacesAsync(session);
        }

        RecomputePageLayout();

        // Placed like going to a page: in a document with wider pages elsewhere, starting at the far left
        // showed the first page shifted and cut off.
        if (session is not null && _pageTops.Length > 0 && Bounds.Width > 0)
        {
            ScrollTo(new Vector(HorizontalOffsetFor(0), 0));
        }

        InvalidateAndUpdate();
    }

    /// <summary>How the zoom was chosen. A fit mode is applied again when the view is resized.</summary>
    public ZoomMode ZoomMode { get; private set; } = ZoomMode.Custom;

    public int PageCount => _pageTops.Length;

    /// <summary>Zooms so the page in view fills the view's width, and keeps that as the view is resized.</summary>
    public void FitWidth() => ApplyFit(ZoomMode.FitWidth);

    /// <summary>Zooms so the whole page in view fits, and keeps that as the view is resized.</summary>
    public void FitPage() => ApplyFit(ZoomMode.FitPage);

    /// <summary>
    /// Fits the page's width to the view, but never beyond actual size, so a page always shows whole
    /// across and centred, at a size that reads well; kept as the view is resized (Q54).
    /// </summary>
    public void FitAutomatically() => ApplyFit(ZoomMode.Automatic);

    // From a command, the page in view is brought to the top; on a resize, the view only rescales.
    private void ApplyFit(ZoomMode mode, bool toPageTop = true)
    {
        if (_session is null || _pageTops.Length == 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        // One page to a row fits the page in view; two to a row fits a whole spread, so every row
        // keeps the same zoom.
        int page = CurrentPage;
        PageSize size = _session.PageSizes[page];
        double width = size.Width, gaps = 2 * PageGap;
        if (_arrangement != PageArrangement.OnePage)
        {
            PageLayout points = PageLayout.Arrange(_session.PageSizes, 1, 0, _arrangement);
            width = points.Width;
            gaps = PageLayout.Rows(_pageTops.Length, _arrangement).Any(r => r.Count == 2) ? 3 * PageGap : 2 * PageGap;
        }

        double height = PageLayout.RowOf(page, _pageTops.Length, _arrangement).Max(p => _session.PageSizes[p].Height);
        double byWidth = (Bounds.Width - gaps) / (width * DipsPerPoint);
        double byHeight = (Bounds.Height - (2 * PageGap)) / (height * DipsPerPoint);
        SetZoom(mode switch
        {
            ZoomMode.FitPage => Math.Min(byWidth, byHeight),
            ZoomMode.Automatic => Math.Min(byWidth, 1),
            _ => byWidth,
        });
        ZoomMode = mode;

        // Pages are centred across the widest page, so a wider page elsewhere (a landscape page in
        // a portrait document) makes the view scroll sideways. Centring it shows the fitted page whole.
        double centreX = Math.Max(0, (_extentWidth - Bounds.Width) / 2);
        double y = toPageTop ? _pageTops[page] - PageGap : _offset.Y;
        ScrollTo(new Vector(centreX, y));
    }

    /// <summary>Sets the zoom (1 = actual size), keeping the document point at the viewport's centre still.</summary>
    public void SetZoom(double zoom)
    {
        ZoomMode = ZoomMode.Custom;
        zoom = Math.Clamp(zoom, 0.1, 16);
        if (_session is null || zoom == _zoom)
        {
            _zoom = zoom;
            return;
        }

        double ratio = zoom / _zoom;
        var centre = new Vector(_offset.X + (Bounds.Width / 2), _offset.Y + (Bounds.Height / 2));
        _zoom = zoom;
        RecomputePageLayout();
        ScrollTo(new Vector((centre.X * ratio) - (Bounds.Width / 2), (centre.Y * ratio) - (Bounds.Height / 2)));
    }

    public void ScrollTo(Vector offset)
    {
        double maxX = Math.Max(0, _extentWidth - Bounds.Width);
        double maxY = Math.Max(0, _extentHeight - Bounds.Height);
        _offset = new Vector(Math.Clamp(offset.X, 0, maxX), Math.Clamp(offset.Y, 0, maxY));
        InvalidateAndUpdate();
    }

    public void ScrollBy(double dy) => ScrollTo(_offset + new Vector(0, dy));

    public void ScrollToPage(int pageIndex)
    {
        if (_pageTops.Length > 0)
        {
            int page = Math.Clamp(pageIndex, 0, _pageTops.Length - 1);
            ScrollTo(new Vector(HorizontalOffsetFor(page), _pageTops[page] - PageGap));
        }
    }

    /// <summary>Shows a search's matches, or none. The caller owns the search and disposes it.</summary>
    public void SetSearch(DocumentSearch? search)
    {
        if (_search is not null)
        {
            _search.Changed -= OnSearchChanged;
        }

        _search = search;
        _currentHit = null;
        if (search is not null)
        {
            search.Changed += OnSearchChanged;
        }

        InvalidateVisual();
    }

    /// <summary>Goes to a page, with a point on it (points from its top) near the top of the view if given.</summary>
    public void ShowPagePoint(int page, double? top)
    {
        if (_session is null || page < 0 || page >= _pageTops.Length)
        {
            return;
        }

        double offset = top is double y ? (y * DipsPerPoint * _zoom) - PageGap : -PageGap;
        ScrollTo(new Vector(HorizontalOffsetFor(page), _pageTops[page] + offset));
    }

    // Pages are centred across the widest page. When the view is narrower than that, a page that fits
    // is centred in the view, and a wider one starts at the view's left edge, where its text starts.
    private double HorizontalOffsetFor(int page)
    {
        if (_extentWidth <= Bounds.Width)
        {
            return _offset.X;
        }

        // A row that fits is centred; else the page, if it fits; else the page's left edge.
        IReadOnlyList<int> row = PageLayout.RowOf(page, _pageTops.Length, _arrangement);
        double scale = DipsPerPoint * _zoom;
        double rowLeft = row.Min(p => _pageLefts[p]), rowRight = row.Max(p => _pageLefts[p] + (_session!.PageSizes[p].Width * scale));
        if (rowRight - rowLeft <= Bounds.Width)
        {
            return rowLeft - ((Bounds.Width - (rowRight - rowLeft)) / 2);
        }

        double width = _session!.PageSizes[page].Width * scale;
        double pageLeft = _pageLefts[page];
        return width <= Bounds.Width ? pageLeft - ((Bounds.Width - width) / 2) : pageLeft - PageGap;
    }

    /// <summary>Makes a match the current one and scrolls it into view.</summary>
    public void ShowHit(SearchHit hit)
    {
        if (_session is null || hit.Page >= _pageTops.Length || hit.Match.Bounds.Count == 0)
        {
            return;
        }

        _currentHit = hit;
        double scale = DipsPerPoint * _zoom;
        double top = _pageTops[hit.Page] + (hit.Match.Bounds.Min(b => b.Top) * scale);
        double bottom = _pageTops[hit.Page] + (hit.Match.Bounds.Max(b => b.Bottom) * scale);
        double margin = Math.Min(48, Bounds.Height / 4);
        double y = top < _offset.Y + margin || bottom > _offset.Y + Bounds.Height - margin
            ? top - (Bounds.Height / 3)
            : _offset.Y;

        // Only when the page is wider than the view: centre the match across it.
        double x = _offset.X;
        if (_extentWidth > Bounds.Width)
        {
            double pageLeft = _pageLefts[hit.Page];
            double left = pageLeft + (hit.Match.Bounds.Min(b => b.Left) * scale);
            double right = pageLeft + (hit.Match.Bounds.Max(b => b.Right) * scale);
            if (left < _offset.X + margin || right > _offset.X + Bounds.Width - margin)
            {
                x = ((left + right) / 2) - (Bounds.Width / 2);
            }
        }

        ScrollTo(new Vector(x, y));
    }

    /// <summary>
    /// Moves the reading position (keyboard focus, for screen readers) to the line holding a
    /// match, so reading carries on from where the search ended.
    /// </summary>
    public async Task FocusHitLineAsync(SearchHit hit)
    {
        IReadOnlyList<TextLine> lines = await GetTextLinesAsync(hit.Page) ?? [];
        if (lines.Count == 0 || hit.Match.Bounds.Count == 0)
        {
            await FocusPositionAsync(hit.Page, 0);
            return;
        }

        PageRect first = hit.Match.Bounds[0];
        double middle = (first.Top + first.Bottom) / 2;
        int best = 0;
        double bestDistance = double.MaxValue;
        for (int i = 0; i < lines.Count; i++)
        {
            double distance = middle < lines[i].Top ? lines[i].Top - middle
                : middle > lines[i].Bottom ? middle - lines[i].Bottom
                : 0;
            if (distance < bestDistance)
            {
                best = i;
                bestDistance = distance;
            }
        }

        await FocusPositionAsync(hit.Page, best);
    }

    public bool AtEnd => _offset.Y >= Math.Max(0, _extentHeight - Bounds.Height) - 0.5;

    public override void Render(DrawingContext context)
    {
        long started = Stopwatch.GetTimestamp();
        _frame++;
        context.FillRectangle(CanvasBrush ?? DefaultCanvas, new Rect(Bounds.Size));
        if (_session is null)
        {
            return;
        }

        int visible = 0, sharp = 0, previewOnly = 0, blank = 0, highlights = 0, previous = 0;
        bool currentMatchVisible = false;
        double scaling = RenderScaling;
        double pixelsPerPoint = DipsPerPoint * _zoom * scaling;
        long scaleKey = TileKey.ToScaleKey(pixelsPerPoint);

        foreach (int page in VisiblePages())
        {
            Rect pageRect = PageRect(page);
            context.DrawRectangle(PageBrush, null, new RoundedRect(pageRect), PageShadows);

            var key = new TileKey(page, TileKey.ToScaleKey(PreviewPixelsPerPoint), -1, -1);
            bool hasPreview = _cache.TryGet(key, _frame, out WriteableBitmap preview) || TryGetPrevious(key, out preview);
            if (hasPreview)
            {
                context.DrawImage(preview, new Rect(preview.Size), pageRect);
            }

            foreach (var (tile, region) in VisibleTiles(page, pixelsPerPoint, scaleKey))
            {
                visible++;
                bool fresh = _cache.TryGet(tile, _frame, out WriteableBitmap bitmap);
                if (fresh || TryGetPrevious(tile, out bitmap))
                {
                    // A tile of the previous version stands in until this version's arrives.
                    sharp += fresh ? 1 : 0;
                    previous += fresh ? 0 : 1;
                    var destination = new Rect(
                        pageRect.X + (region.Left / scaling),
                        pageRect.Y + (region.Top / scaling),
                        region.Width / scaling,
                        region.Height / scaling);
                    context.DrawImage(bitmap, new Rect(0, 0, region.Width, region.Height), destination);
                }
                else if (hasPreview)
                {
                    previewOnly++;
                }
                else
                {
                    blank++;
                }
            }

            DrawFormFields(context, page, pageRect);
            if (_search?.MatchesOn(page) is { Count: > 0 } matches)
            {
                highlights += DrawMatches(context, page, pageRect, matches, ref currentMatchVisible);
            }

            DrawDifferences(context, page, pageRect);
            DrawSelection(context, page, pageRect);
            DrawCommentFocus(context, page, pageRect);
            DrawCommentHandles(context, page, pageRect);
            DrawCommentDrag(context, page, pageRect);
            DrawCommentResize(context, page, pageRect);
            DrawDrawings(context, page, pageRect);
        }

        // Every tile in view is this version's: the previous version's picture is no longer needed.
        if (_previousPicture is not null && sharp == visible)
        {
            DropPreviousPicture();
        }

        LastFrame = new FrameStats(
            visible, sharp, previewOnly, blank, Stopwatch.GetElapsedTime(started), highlights, currentMatchVisible);
    }

    /// <summary>Draws a page's matches over its tiles; returns how many rectangles it drew.</summary>
    private int DrawMatches(DrawingContext context, int page, Rect pageRect, IReadOnlyList<TextMatch> matches, ref bool currentMatchVisible)
    {
        double scale = DipsPerPoint * _zoom;
        int drawn = 0;
        for (int i = 0; i < matches.Count; i++)
        {
            bool current = _currentHit is SearchHit hit && hit.Page == page && hit.Index == i;
            foreach (PageRect bounds in matches[i].Bounds)
            {
                var rect = new Rect(
                    pageRect.X + (bounds.Left * scale),
                    pageRect.Y + (bounds.Top * scale),
                    Math.Max(1, (bounds.Right - bounds.Left) * scale),
                    Math.Max(1, (bounds.Bottom - bounds.Top) * scale)).Inflate(1);
                if (!rect.Intersects(new Rect(Bounds.Size)))
                {
                    continue;
                }

                context.DrawRectangle(current ? CurrentMatchBrush : MatchBrush, current ? CurrentMatchPen : null, rect);
                currentMatchVisible |= current;
                drawn++;
            }
        }

        return drawn;
    }

    // Raised on a background thread after every page searched; one redraw per batch is enough.
    private void OnSearchChanged()
    {
        if (Interlocked.Exchange(ref _searchRedrawQueued, 1) == 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                Volatile.Write(ref _searchRedrawQueued, 0);
                InvalidateVisual();
            }, DispatcherPriority.Background);
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        RecomputePageLayout();
        ScrollTo(_offset);
        if (ZoomMode != ZoomMode.Custom)
        {
            ApplyFit(ZoomMode, toPageTop: false);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_session is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || StartDrawing(e))
        {
            return;
        }

        if (PageAt(e.GetPosition(this), clamp: false) is not (int page, Point at))
        {
            ClearSelection();
            ClearChoice();
            return;
        }

        _lastReadLine = null;
        _chooseNewest = null;
        if (e.ClickCount == 1 && (StartCommentResize(e, page, at) || StartCommentDrag(e, page, at) || PressField(e, page, at)))
        {
            return;
        }

        // A press anywhere else on the page lets go of the chosen comment (Q69).
        ClearChoice();
        if (ClickToEdit && e.ClickCount == 1)
        {
            _ = ClickLineAsync(page, at);
            return;
        }

        if (e.ClickCount == 2)
        {
            _ = SelectWordAsync(page, at);
            return;
        }

        ClearSelection();
        PressLink(page, at);
        _dragging = true;
        e.Pointer.Capture(this);
        _pendingDrag = (page, at);
        _ = StartDragAsync(page, at);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (ContinueDrawing(e) || ContinueCommentResize(e) || ContinueCommentDrag(e))
        {
            return;
        }

        if (!ShowCommentCursor(e.GetPosition(this)))
        {
            ShowLinkCursor(e.GetPosition(this));
        }

        if (_dragging && PageAt(e.GetPosition(this), clamp: true) is (int page, Point at))
        {
            _pendingDrag = (page, at);
            ExtendSelection();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (EndDrawing(e) || EndCommentResize(e) || EndCommentDrag(e) || ReleaseField(e) || !_dragging)
        {
            return;
        }

        _dragging = false;
        e.Pointer.Capture(null);

        // A click without a drag selects nothing, and on a link follows it.
        if (_selectionAnchor == _selectionFocus)
        {
            ClearSelection();
        }

        ReleaseLink(e.GetPosition(this));
    }

    /// <summary>Whether any text is selected.</summary>
    public bool HasSelection => _selectionAnchor is not null && _selectionFocus is not null && _selectionAnchor != _selectionFocus;

    public void ClearSelection()
    {
        _selectionAnchor = null;
        _selectionFocus = null;
        _pendingDrag = null;
        InvalidateVisual();
    }

    /// <summary>Selects the text of the page in view (decisions for review, D5: not the whole document).</summary>
    public async Task SelectAllOnPageAsync()
    {
        int page = CurrentReadingPosition()?.Page ?? CurrentPage;
        if (await CharactersAsync(page) is { Count: > 0 } characters)
        {
            _selectionAnchor = (page, 0);
            _selectionFocus = (page, characters.Count);
            InvalidateVisual();
        }
    }

    /// <summary>
    /// The selected text, or with nothing selected the focused reading line's, so keyboard and
    /// screen-reader users can copy too. Null if there is nothing to copy.
    /// </summary>
    public async Task<string?> GetSelectedTextAsync()
    {
        if (!HasSelection)
        {
            return CurrentReadingPosition() is (int page, int line) && line >= 0 && _textLines.TryGetValue(page, out var lines) && line < lines.Count
                ? lines[line].Text
                : null;
        }

        var (start, end) = OrderedSelection();
        var pages = new List<string>();
        for (int page = start.Page; page <= end.Page; page++)
        {
            PageCharacters characters = await CharactersAsync(page) ?? PageCharacters.Empty;
            int from = page == start.Page ? start.Caret : 0;
            int to = page == end.Page ? end.Caret : characters.Count;
            pages.Add(TextSelection.Extract(characters, from, to));
        }

        string text = TextSelection.JoinPages(pages);
        return text.Length > 0 ? text : null;
    }

    /// <summary>
    /// The text Edit Text would change (Q61): the selection, if it is on one page, with the box of its
    /// first character; or with nothing selected the line being read. Null if there is neither.
    /// </summary>
    public async Task<(int Page, string Text, PageRect First)?> GetEditTargetAsync()
    {
        if (HasSelection)
        {
            var (start, end) = OrderedSelection();
            if (start.Page != end.Page || await CharactersAsync(start.Page) is not { } characters)
            {
                return null;
            }

            int from = start.Caret;
            while (from < end.Caret && char.IsWhiteSpace(characters.Text[from]))
            {
                from++;
            }

            string text = TextSelection.Extract(characters, from, end.Caret).TrimEnd();
            return text.Length > 0 && from < characters.Boxes.Count ? (start.Page, text, characters.Boxes[from]) : null;
        }

        if ((CurrentReadingPosition() ?? _lastReadLine) is (int page, int line) && line >= 0
            && _textLines.TryGetValue(page, out IReadOnlyList<TextLine>? lines) && line < lines.Count && lines[line].Text.Trim().Length > 0)
        {
            TextLine read = lines[line];
            return (page, read.Text.Trim(), new PageRect(read.Left, read.Top, read.Right, read.Bottom));
        }

        return null;
    }

    /// <summary>
    /// The text a highlight, underline or strikethrough would mark: the selection's lines on each page
    /// it covers, or with nothing selected the line being read, or last read, with the keyboard.
    /// Empty if there is neither.
    /// </summary>
    public async Task<IReadOnlyList<(int Page, IReadOnlyList<PageRect> Lines)>> GetMarkupTargetsAsync()
    {
        var targets = new List<(int, IReadOnlyList<PageRect>)>();
        if (HasSelection)
        {
            var (start, end) = OrderedSelection();
            for (int page = start.Page; page <= end.Page; page++)
            {
                if (await CharactersAsync(page) is not { } characters)
                {
                    continue;
                }

                int from = page == start.Page ? start.Caret : 0;
                int to = page == end.Page ? end.Caret : characters.Count;
                IReadOnlyList<PageRect> lines = TextSelection.Highlight(characters, from, to);
                if (lines.Count > 0)
                {
                    targets.Add((page, lines));
                }
            }
        }
        else if ((CurrentReadingPosition() ?? _lastReadLine) is (int page, int line) && line >= 0
            && _textLines.TryGetValue(page, out IReadOnlyList<TextLine>? lines) && line < lines.Count)
        {
            TextLine read = lines[line];
            targets.Add((page, [new PageRect(read.Left, read.Top, read.Right, read.Bottom)]));
        }

        return targets;
    }

    /// <summary>
    /// Where a new note goes when there is no text to put it beside: near the top-left corner of the
    /// part of the page in view that is showing, in points on that page.
    /// </summary>
    public (int Page, double X, double Y) VisiblePageCorner()
    {
        int page = CurrentPage;
        if (_session is null || page >= _pageTops.Length)
        {
            return (page, 18, 18);
        }

        Rect rect = PageRect(page);
        double scale = DipsPerPoint * _zoom;
        PageSize size = _session.PageSizes[page];
        double x = Math.Clamp((Math.Max(0, -rect.X) / scale) + 18, 0, Math.Max(0, size.Width - 20));
        double y = Math.Clamp((Math.Max(0, -rect.Y) / scale) + 18, 0, Math.Max(0, size.Height - 20));
        return (page, x, y);
    }

    private ((int Page, int Caret) Start, (int Page, int Caret) End) OrderedSelection()
    {
        var a = _selectionAnchor!.Value;
        var b = _selectionFocus!.Value;
        return a.Page < b.Page || (a.Page == b.Page && a.Caret <= b.Caret) ? (a, b) : (b, a);
    }

    private async Task StartDragAsync(int page, Point at)
    {
        if (await CharactersAsync(page) is not { } characters || !_dragging)
        {
            return;
        }

        int caret = TextSelection.CaretAt(characters, at.X, at.Y);
        _selectionAnchor = (page, caret);
        _selectionFocus ??= (page, caret);
        ExtendSelection();
    }

    // Moves the selection's far end to the pointer, once that page's characters are loaded.
    private void ExtendSelection()
    {
        if (_selectionAnchor is null || _pendingDrag is not (int page, Point at))
        {
            return;
        }

        if (_characters.TryGetValue(page, out PageCharacters? characters))
        {
            _selectionFocus = (page, TextSelection.CaretAt(characters, at.X, at.Y));
            InvalidateVisual();
        }
        else
        {
            _ = LoadCharactersThenExtendAsync(page);
        }
    }

    private async Task LoadCharactersThenExtendAsync(int page)
    {
        await CharactersAsync(page);
        if (_dragging || _pendingDrag?.Page == page)
        {
            ExtendSelection();
        }
    }

    private async Task SelectWordAsync(int page, Point at)
    {
        if (await CharactersAsync(page) is not { Count: > 0 } characters)
        {
            return;
        }

        int caret = TextSelection.CaretAt(characters, at.X, at.Y);
        var (start, end) = TextSelection.WordAt(characters, Math.Min(caret, characters.Count - 1));
        _selectionAnchor = (page, start);
        _selectionFocus = (page, end);
        InvalidateVisual();
    }

    /// <summary>A page's characters, from the cache or the worker; null if they could not be read.</summary>
    private async Task<PageCharacters?> CharactersAsync(int page)
    {
        if (_characters.TryGetValue(page, out PageCharacters? cached))
        {
            return cached;
        }

        DocumentSession? session = _session;
        if (session is null || !_characterRequests.Add(page))
        {
            return null;
        }

        try
        {
            PageCharacters characters = await session.GetCharactersAsync(page);
            if (session != _session)
            {
                return null;
            }

            TrimCharacterCache();
            _characters[page] = characters;
            InvalidateVisual();
            return characters;
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or OperationCanceledException or InvalidDataException)
        {
            return null;
        }
        finally
        {
            _characterRequests.Remove(page);
        }
    }

    // Keeps the pages at the selection's ends and in view; drops others once the cache is full.
    private void TrimCharacterCache()
    {
        if (_characters.Count < CharacterCacheSize)
        {
            return;
        }

        var keep = new HashSet<int>(VisiblePages());
        if (_selectionAnchor is (int anchorPage, _))
        {
            keep.Add(anchorPage);
        }

        if (_selectionFocus is (int focusPage, _))
        {
            keep.Add(focusPage);
        }

        foreach (int page in _characters.Keys.Where(p => !keep.Contains(p)).Take(_characters.Count - CharacterCacheSize + 1).ToArray())
        {
            _characters.Remove(page);
        }
    }

    /// <summary>
    /// The page under a point in the view and the point in that page's coordinates (points from its
    /// top-left corner). With <paramref name="clamp"/>, a point between or beside pages goes to the
    /// nearest page, so a drag can carry on past a page's edge.
    /// </summary>
    private (int Page, Point At)? PageAt(Point point, bool clamp)
    {
        double scale = DipsPerPoint * _zoom;
        int? best = null;
        double bestDistance = double.MaxValue;
        foreach (int page in VisiblePages())
        {
            Rect rect = PageRect(page);
            if (rect.Contains(point))
            {
                best = page;
                break;
            }

            double distance = point.Y < rect.Top ? rect.Top - point.Y : point.Y > rect.Bottom ? point.Y - rect.Bottom : 0;
            if (clamp && distance < bestDistance)
            {
                best = page;
                bestDistance = distance;
            }
        }

        if (best is not int found)
        {
            return null;
        }

        Rect pageRect = PageRect(found);
        PageSize size = _session!.PageSizes[found];
        double x = Math.Clamp((point.X - pageRect.X) / scale, 0, size.Width);
        double y = Math.Clamp((point.Y - pageRect.Y) / scale, 0, size.Height);
        return (found, new Point(x, y));
    }

    /// <summary>Goes to a comment and outlines it until another is chosen or the document changes.</summary>
    public void ShowComment(int page, PageRect bounds)
    {
        _commentFocus = (page, bounds);
        ShowPagePoint(page, Math.Max(0, bounds.Top - 36));
        InvalidateVisual();
    }

    private void DrawCommentFocus(DrawingContext context, int page, Rect pageRect)
    {
        if (_commentFocus is not (int focusPage, PageRect b) || focusPage != page)
        {
            return;
        }

        double scale = DipsPerPoint * _zoom;
        context.DrawRectangle(null, CommentFocusPen, new Rect(
            pageRect.X + (b.Left * scale) - 3, pageRect.Y + (b.Top * scale) - 3, ((b.Right - b.Left) * scale) + 6, ((b.Bottom - b.Top) * scale) + 6));
    }

    private void DrawSelection(DrawingContext context, int page, Rect pageRect)
    {
        if (!HasSelection)
        {
            return;
        }

        var (start, end) = OrderedSelection();
        if (page < start.Page || page > end.Page)
        {
            return;
        }

        if (!_characters.TryGetValue(page, out PageCharacters? characters))
        {
            // A page inside a long selection that scrolled into view: draw it once loaded.
            _ = CharactersAsync(page);
            return;
        }

        int from = page == start.Page ? start.Caret : 0;
        int to = page == end.Page ? end.Caret : characters.Count;
        double scale = DipsPerPoint * _zoom;
        foreach (PageRect r in TextSelection.Highlight(characters, from, to))
        {
            context.FillRectangle(SelectionBrush, new Rect(
                pageRect.X + (r.Left * scale), pageRect.Y + (r.Top * scale), (r.Right - r.Left) * scale, (r.Bottom - r.Top) * scale));
        }
    }

    private bool _clickToEdit;

    /// <summary>While on, a click on a line of text raises <see cref="LineClicked"/> instead of selecting (Edit tool set, Q78).</summary>
    public bool ClickToEdit
    {
        get => _clickToEdit;
        set
        {
            _clickToEdit = value;
            Cursor = value ? TextCursor : Cursor.Default;
        }
    }

    private static readonly Cursor TextCursor = new(StandardCursorType.Ibeam);

    /// <summary>Raised on a click while <see cref="ClickToEdit"/> is on: the page, and the line clicked, or null if no text is there.</summary>
    public event Action<int, TextLine?>? LineClicked;

    /// <summary>Raised when Escape turns <see cref="ClickToEdit"/> off.</summary>
    public event Action? ClickToEditEnded;

    private async Task ClickLineAsync(int page, Point at)
    {
        IReadOnlyList<TextLine> lines = await GetTextLinesAsync(page) ?? [];
        TextLine? line = lines.FirstOrDefault(l => l.Text.Trim().Length > 0 && l.Left - 2 <= at.X && at.X <= l.Right + 2 && l.Top - 2 <= at.Y && at.Y <= l.Bottom + 2);
        LineClicked?.Invoke(page, line);
    }

    /// <summary>
    /// The wheel, over the document or its scroll bars: it scrolls through the pages; with Shift,
    /// sideways; with Ctrl (Cmd on macOS), it zooms.
    /// </summary>
    public void Wheel(PointerWheelEventArgs e)
    {
        e.Handled = true;
        if (_session is null)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(Shortcuts.Command))
        {
            if (e.Delta.Y != 0)
            {
                SetZoom(_zoom * (e.Delta.Y > 0 ? 1.25 : 0.8));
            }

            return;
        }

        Vector delta = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Delta.X == 0 ? new Vector(e.Delta.Y, 0) : e.Delta;
        ScrollTo(_offset - (delta * WheelStep));
    }

    // Left and Right: sideways when the pages are wider than the view; otherwise the previous or
    // next page (or two-page row), as in Acrobat.
    private void Sideways(int direction)
    {
        if (_extentWidth > Bounds.Width)
        {
            ScrollTo(_offset + new Vector(direction * LineStep, 0));
            return;
        }

        int count = _session?.PageSizes.Count ?? 0;
        IReadOnlyList<int> row = PageLayout.RowOf(CurrentPage, count, _arrangement);
        if (row.Count == 0)
        {
            return;
        }

        int target = direction > 0 ? row.Max() + 1 : row.Min() - 1;
        if (target >= 0 && target < count)
        {
            ScrollToPage(target);
        }
    }

    // Keys reach here from the focused line or page too, because key events bubble.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_session is null)
        {
            return;
        }

        if (DrawingKey(e))
        {
            e.Handled = true;
            return;
        }

        bool control = e.KeyModifiers.HasFlag(Shortcuts.Command);
        int readingPage = CurrentReadingPosition()?.Page ?? CurrentPage;

        // Reading line by line: F7 turned it on, a line already has focus (from Find, a link or
        // F7), or a screen reader is running. Otherwise the keys scroll, as in Acrobat (Q68).
        bool reading = _lineByLine || CurrentReadingPosition() is not null || Appearance.ScreenReaderRunning();
        e.Handled = true;
        switch (e.Key)
        {
            case Key.F7 when e.KeyModifiers == KeyModifiers.None: ToggleLineByLine(); break;
            case Key.Down when !control && reading: _ = MoveReadingAsync(+1); break;
            case Key.Up when !control && reading: _ = MoveReadingAsync(-1); break;
            case Key.PageDown when reading: _ = FocusPositionAsync(Math.Min(readingPage + 1, _session.PageSizes.Count - 1), 0); break;
            case Key.PageUp when reading: _ = FocusPositionAsync(Math.Max(readingPage - 1, 0), 0); break;
            case Key.Home when control && reading: _ = FocusPositionAsync(0, 0); break;
            case Key.End when control && reading: _ = FocusPositionAsync(_session.PageSizes.Count - 1, 0); break;
            case Key.Down when !control: ScrollBy(LineStep); break;
            case Key.Up when !control: ScrollBy(-LineStep); break;
            case Key.Right when !control && !reading: Sideways(+1); break;
            case Key.Left when !control && !reading: Sideways(-1); break;
            case Key.PageDown: ScrollBy(Bounds.Height * 0.9); break;
            case Key.PageUp: ScrollBy(-Bounds.Height * 0.9); break;
            case Key.Home when !reading: ScrollTo(new Vector(_offset.X, 0)); break;
            case Key.End when !reading: ScrollTo(new Vector(_offset.X, _extentHeight)); break;
            case Key.Space: ScrollBy(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -Bounds.Height * 0.9 : Bounds.Height * 0.9); break;
            case Key.OemPlus or Key.Add when control: SetZoom(_zoom * 1.25); break;
            case Key.OemMinus or Key.Subtract when control: SetZoom(_zoom * 0.8); break;

            // The usual PDF reader keys: Ctrl+0 fit page, Ctrl+1 actual size, Ctrl+2 fit width.
            case Key.D0 or Key.NumPad0 when control: FitPage(); break;
            case Key.D1 or Key.NumPad1 when control: SetZoom(1); break;
            case Key.D2 or Key.NumPad2 when control: FitWidth(); break;
            case Key.A when control: _ = SelectAllOnPageAsync(); break;
            case Key.C when control: CopyRequested?.Invoke(); break;
            case Key.Escape when CancelCommentDrag(): break;
            case Key.Escape when HasSelection: ClearSelection(); break;
            case Key.Escape when ClearChoice(): break;
            case Key.Escape when ClickToEdit:
                ClickToEdit = false;
                ClickToEditEnded?.Invoke();
                break;

            // Delete or Backspace removes the comment, signature or stamp chosen on the page (Q69).
            case Key.Delete or Key.Back when e.KeyModifiers == KeyModifiers.None && _commentDrag is null && _commentResize is null && _chosen is PageAnnotation chosen:
                DeleteChosenRequested?.Invoke(chosen);
                break;
            case Key.Enter when !control && e.Source is ReadingLine { Links.Count: > 0 } line: ActivateLine(line); break;
            default: e.Handled = false; break;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (PageElement element in _pageElements.Values)
        {
            element.Measure(Size.Infinity);
        }

        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (page, element) in _pageElements)
        {
            element.Scale = DipsPerPoint * _zoom;
            element.Arrange(PageRect(page));
        }

        return finalSize;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new DocumentViewPeer(this);

    /// <summary>The focused line or text-less page, as (page, line); line is -1 for a page element.</summary>
    private (int Page, int Line)? CurrentReadingPosition() =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() switch
        {
            ReadingLine line => (line.PageIndex, line.Index),
            PageElement page => (page.PageIndex, -1),
            _ => null,
        };

    /// <summary>Moves to the next or previous line, crossing into neighbouring pages.</summary>
    private async Task MoveReadingAsync(int direction)
    {
        if (CurrentReadingPosition() is not (int page, int line))
        {
            // Not reading yet: start at the top of the page in view.
            await FocusPositionAsync(CurrentPage, 0);
            return;
        }

        IReadOnlyList<TextLine> lines = await GetTextLinesAsync(page) ?? [];
        int next = line + direction;
        if (lines.Count > 0 && next >= 0 && next < lines.Count)
        {
            await FocusPositionAsync(page, next);
            return;
        }

        int target = page + direction;
        if (_session is null || target < 0 || target >= _session.PageSizes.Count)
        {
            return;
        }

        IReadOnlyList<TextLine> targetLines = await GetTextLinesAsync(target) ?? [];
        await FocusPositionAsync(target, direction > 0 ? 0 : targetLines.Count - 1);
    }

    /// <summary>Scrolls a line (or a whole text-less page) into view and gives it keyboard focus.</summary>
    private async Task FocusPositionAsync(int page, int line)
    {
        if (_session is null)
        {
            return;
        }

        _readingPage = page;
        IReadOnlyList<TextLine> lines = await GetTextLinesAsync(page) ?? [];
        TextLine? target = lines.Count == 0 ? null : lines[Math.Clamp(line, 0, lines.Count - 1)];
        ScrollIntoView(page, target);
        SyncPageElements();

        if (_pageElements.TryGetValue(page, out PageElement? element))
        {
            Control focusTarget = target is null ? element : element.Lines[lines.ToList().IndexOf(target)];

            // The element is laid out in the next layout pass; focus it after that so it has bounds.
            Dispatcher.UIThread.Post(() => focusTarget.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
        }
    }

    private void ScrollIntoView(int page, TextLine? line)
    {
        double scale = DipsPerPoint * _zoom;
        double top = _pageTops[page] + ((line?.Top ?? 0) * scale);
        double bottom = _pageTops[page] + ((line?.Bottom ?? _session!.PageSizes[page].Height) * scale);
        double margin = Math.Min(48, Bounds.Height / 4);
        if (top < _offset.Y + margin || bottom > _offset.Y + Bounds.Height - margin)
        {
            ScrollTo(new Vector(_offset.X, top - (Bounds.Height / 3)));
        }
    }

    /// <summary>Keeps page elements for the visible pages and the page being read, loading text as needed.</summary>
    private void SyncPageElements()
    {
        if (_session is null || !ReadingElementsEnabled)
        {
            return;
        }

        var wanted = new HashSet<int>(VisiblePages());
        if (_readingPage is int reading)
        {
            wanted.Add(reading);
        }

        bool changed = false;
        foreach (int page in wanted)
        {
            if (_pageElements.ContainsKey(page))
            {
                continue;
            }

            if (_textLines.TryGetValue(page, out IReadOnlyList<TextLine>? lines))
            {
                var element = new PageElement(page, _session.PageSizes.Count, lines, _unreadableText.Contains(page), _links.GetValueOrDefault(page) ?? []);
                _pageElements[page] = element;
                VisualChildren.Add(element);
                LogicalChildren.Add(element);
                changed = true;
            }
            else if (_textRequests.Add(page))
            {
                _ = LoadTextLinesAsync(page);
            }
        }

        foreach (var (page, element) in _pageElements.ToArray())
        {
            if (!wanted.Contains(page) && !element.IsKeyboardFocusWithin)
            {
                RemovePageElement(page);
                changed = true;
            }
        }

        // This runs after every tile arrives; invalidating layout when nothing changed caused
        // hundreds of extra render passes per second (spike S2 A/B benchmark).
        if (changed)
        {
            InvalidateMeasure();
            InvalidateArrange();
        }
    }

    private async Task LoadTextLinesAsync(int page)
    {
        try
        {
            await GetTextLinesAsync(page);
        }
        finally
        {
            _textRequests.Remove(page);
        }

        SyncPageElements();
    }

    private async Task<IReadOnlyList<TextLine>?> GetTextLinesAsync(int page)
    {
        if (_textLines.TryGetValue(page, out IReadOnlyList<TextLine>? cached))
        {
            return cached;
        }

        DocumentSession? session = _session;
        if (session is null)
        {
            return null;
        }

        try
        {
            IReadOnlyList<TextLine> lines = await session.GetTextLinesAsync(page);

            // The page's links first, so its reading lines know theirs when they are made.
            await LinksAsync(page);
            if (session == _session)
            {
                _textLines[page] = lines;
            }

            return lines;
        }
        catch (WorkerException)
        {
            // Record the failure so the page says its text could not be read, rather than
            // claiming it has none, and so it is not requested again.
            if (session == _session)
            {
                _unreadableText.Add(page);
                _textLines[page] = [];
            }

            return [];
        }
        catch (Exception ex) when (ex is WorkerExitedException or OperationCanceledException)
        {
            // Asked again after the session restarts the worker.
            return null;
        }
    }

    private void RemovePageElement(int page)
    {
        if (_pageElements.Remove(page, out PageElement? element))
        {
            VisualChildren.Remove(element);
            LogicalChildren.Remove(element);
        }
    }

    // The document scrolls for assistive technology too (UI Automation's Scroll pattern), as a
    // browser's page does.
    private sealed class DocumentViewPeer(DocumentView owner) : ControlAutomationPeer(owner), IScrollProvider
    {
        public bool HorizontallyScrollable => owner._extentWidth > owner.Bounds.Width;

        public bool VerticallyScrollable => owner._extentHeight > owner.Bounds.Height;

        public double HorizontalScrollPercent => HorizontallyScrollable ? 100 * owner._offset.X / (owner._extentWidth - owner.Bounds.Width) : -1;

        public double VerticalScrollPercent => VerticallyScrollable ? 100 * owner._offset.Y / (owner._extentHeight - owner.Bounds.Height) : -1;

        public double HorizontalViewSize => owner._extentWidth <= 0 ? 100 : Math.Min(100, 100 * owner.Bounds.Width / owner._extentWidth);

        public double VerticalViewSize => owner._extentHeight <= 0 ? 100 : Math.Min(100, 100 * owner.Bounds.Height / owner._extentHeight);

        public void Scroll(ScrollAmount horizontalAmount, ScrollAmount verticalAmount) =>
            owner.ScrollTo(owner._offset + new Vector(Step(horizontalAmount, owner.Bounds.Width), Step(verticalAmount, owner.Bounds.Height)));

        public void SetScrollPercent(double horizontalPercent, double verticalPercent) =>
            owner.ScrollTo(new Vector(
                horizontalPercent < 0 ? owner._offset.X : horizontalPercent / 100 * Math.Max(0, owner._extentWidth - owner.Bounds.Width),
                verticalPercent < 0 ? owner._offset.Y : verticalPercent / 100 * Math.Max(0, owner._extentHeight - owner.Bounds.Height)));

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;

        private static double Step(ScrollAmount amount, double viewport) => amount switch
        {
            ScrollAmount.SmallIncrement => LineStep,
            ScrollAmount.SmallDecrement => -LineStep,
            ScrollAmount.LargeIncrement => viewport * 0.9,
            ScrollAmount.LargeDecrement => -viewport * 0.9,
            _ => 0,
        };
    }

    private double RenderScaling => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    private void RecomputePageLayout()
    {
        PageLayout layout = PageLayout.Arrange(_session?.PageSizes ?? [], DipsPerPoint * _zoom, PageGap, _arrangement);
        _pageTops = layout.Tops;
        _pageLefts = layout.Lefts;
        _extentHeight = layout.Height;
        _extentWidth = layout.Width;
    }

    private Rect PageRect(int page)
    {
        PageSize size = _session!.PageSizes[page];
        double width = size.Width * DipsPerPoint * _zoom;
        double height = size.Height * DipsPerPoint * _zoom;
        // Everything is centred in a view wider than the pages; otherwise it scrolls.
        double x = _extentWidth <= Bounds.Width
            ? _pageLefts[page] + ((Bounds.Width - _extentWidth) / 2)
            : _pageLefts[page] - _offset.X;
        return new Rect(x, _pageTops[page] - _offset.Y, width, height);
    }

    private IEnumerable<int> VisiblePages() => PagesBetween(_offset.Y, _offset.Y + Bounds.Height);

    private IEnumerable<int> PagesBetween(double top, double bottom)
    {
        if (_pageTops.Length == 0)
        {
            yield break;
        }

        int index = Array.BinarySearch(_pageTops, top);
        int first = RowStart(Math.Max(0, index >= 0 ? index : ~index - 1));
        for (int page = first; page < _pageTops.Length && _pageTops[page] < bottom; page++)
        {
            yield return page;
        }
    }

    /// <summary>The tiles of one page that intersect the band [top, bottom] (document DIPs), with their pixel regions.</summary>
    private IEnumerable<(TileKey Key, PixelRegion Region)> TilesBetween(int page, double pixelsPerPoint, long scaleKey, double top, double bottom)
    {
        double scaling = RenderScaling;
        Rect pageRect = PageRect(page);
        var (pageWidth, pageHeight) = _session!.PageSizes[page].ToPixels(pixelsPerPoint);

        // Band and viewport in this page's device pixels.
        double pageTop = _pageTops[page];
        int left = (int)Math.Floor(Math.Max(0, -pageRect.X) * scaling);
        int right = (int)Math.Ceiling(Math.Min(pageRect.Width, Bounds.Width - pageRect.X) * scaling);
        int upper = (int)Math.Floor(Math.Max(0, top - pageTop) * scaling);
        int lower = (int)Math.Ceiling(Math.Min(pageRect.Height, bottom - pageTop) * scaling);
        if (right <= left || lower <= upper)
        {
            yield break;
        }

        int tile = TileSize;
        for (int ty = upper / tile; ty <= Math.Min((lower - 1) / tile, (pageHeight - 1) / tile); ty++)
        {
            for (int tx = left / tile; tx <= Math.Min((right - 1) / tile, (pageWidth - 1) / tile); tx++)
            {
                int x = tx * tile;
                int y = ty * tile;
                yield return (new TileKey(page, scaleKey, tx, ty),
                    new PixelRegion(x, y, Math.Min(tile, pageWidth - x), Math.Min(tile, pageHeight - y)));
            }
        }
    }

    private IEnumerable<(TileKey Key, PixelRegion Region)> VisibleTiles(int page, double pixelsPerPoint, long scaleKey) =>
        TilesBetween(page, pixelsPerPoint, scaleKey, _offset.Y, _offset.Y + Bounds.Height);

    private void InvalidateAndUpdate()
    {
        InvalidateVisual();
        if (_pageElements.Count > 0)
        {
            // Page elements move with the scroll offset.
            InvalidateArrange();
        }

        StatusChanged?.Invoke();
        ScrollChanged?.Invoke();
        if (!_updateQueued)
        {
            _updateQueued = true;
            Dispatcher.UIThread.Post(UpdateRequests, DispatcherPriority.Background);
        }
    }

    /// <summary>Cancels requests that are no longer wanted and starts the most wanted missing tiles.</summary>
    private void UpdateRequests()
    {
        _updateQueued = false;
        if (_session is null || _session.State != SessionState.Ready)
        {
            return;
        }

        SyncPageElements();

        double pixelsPerPoint = DipsPerPoint * _zoom * RenderScaling;
        long scaleKey = TileKey.ToScaleKey(pixelsPerPoint);
        double margin = Bounds.Height;
        double viewTop = _offset.Y;
        double viewBottom = _offset.Y + Bounds.Height;

        // In order of priority: previews of visible pages (cheap, and they fill gaps at once),
        // visible tiles, then tiles and previews within one viewport above and below.
        var wanted = new List<(TileKey Key, PixelRegion Region, double PixelsPerPoint)>();
        foreach (int page in PagesBetween(viewTop, viewBottom))
        {
            wanted.Add(Preview(page));
        }

        foreach (int page in PagesBetween(viewTop, viewBottom))
        {
            foreach (var (key, region) in TilesBetween(page, pixelsPerPoint, scaleKey, viewTop, viewBottom))
            {
                wanted.Add((key, region, pixelsPerPoint));
            }
        }

        foreach (int page in PagesBetween(viewTop - margin, viewBottom + margin))
        {
            wanted.Add(Preview(page));
            foreach (var (key, region) in TilesBetween(page, pixelsPerPoint, scaleKey, viewTop - margin, viewBottom + margin))
            {
                wanted.Add((key, region, pixelsPerPoint));
            }
        }

        var wantedKeys = new HashSet<TileKey>(wanted.Select(w => w.Key));
        foreach (var (key, cts) in _inFlight.ToArray())
        {
            if (!wantedKeys.Contains(key))
            {
                cts.Cancel();
                _inFlight.Remove(key);
            }
        }

        foreach (var (key, region, scale) in wanted)
        {
            if (_inFlight.Count >= MaxRequestsInFlight)
            {
                break;
            }

            if (!_cache.Contains(key) && !_inFlight.ContainsKey(key) && !_failed.Contains(key))
            {
                var cts = new CancellationTokenSource();
                _inFlight[key] = cts;
                _ = RequestTileAsync(_session, key, scale, region, cts);
            }
        }

        StatusChanged?.Invoke();
    }

    private (TileKey Key, PixelRegion Region, double PixelsPerPoint) Preview(int page)
    {
        var (width, height) = _session!.PageSizes[page].ToPixels(PreviewPixelsPerPoint);
        return (new TileKey(page, TileKey.ToScaleKey(PreviewPixelsPerPoint), -1, -1),
            new PixelRegion(0, 0, Math.Min(width, 4096), Math.Min(height, 4096)),
            PreviewPixelsPerPoint);
    }

    private async Task RequestTileAsync(
        DocumentSession session, TileKey key, double pixelsPerPoint, PixelRegion region, CancellationTokenSource cts)
    {
        long requested = Stopwatch.GetTimestamp();
        bool requestAgainNow = true;
        try
        {
            // Started on the UI thread, so the code after the await runs there too.
            using RenderedTile tile = await session.RenderTileAsync(key.Page, pixelsPerPoint, region, cts.Token);
            if (session != _session)
            {
                return;
            }

            var bitmap = new WriteableBitmap(
                new PixelSize(tile.Width, tile.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using (ILockedFramebuffer frame = bitmap.Lock())
            {
                CopyPixels(tile, frame);
            }

            _cache.Add(key, bitmap, (long)tile.Width * tile.Height * 4, _frame);
            TileArrived?.Invoke(Stopwatch.GetElapsedTime(requested), tile.RenderTime);
        }
        catch (OperationCanceledException)
        {
            // No longer wanted.
        }
        catch (WorkerExitedException)
        {
            // The session restarts the worker and raises StateChanged(Ready); requesting again
            // before then would only send requests to the worker that has gone.
            requestAgainNow = false;
        }
        catch (WorkerException)
        {
            // Do not retry a tile the engine could not render; it stays blank.
            _failed.Add(key);
        }
        finally
        {
            if (_inFlight.TryGetValue(key, out CancellationTokenSource? current) && current == cts)
            {
                _inFlight.Remove(key);
            }

            cts.Dispose();
            if (session == _session && requestAgainNow)
            {
                InvalidateAndUpdate();
            }
        }
    }

    private static unsafe void CopyPixels(RenderedTile tile, ILockedFramebuffer frame)
    {
        ReadOnlySpan<byte> source = tile.Pixels;
        int rowBytes = tile.Width * 4;
        for (int y = 0; y < tile.Height; y++)
        {
            source.Slice(y * rowBytes, rowBytes)
                .CopyTo(new Span<byte>((byte*)frame.Address + ((long)y * frame.RowBytes), rowBytes));
        }
    }

    private void OnSessionStateChanged(SessionState state) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (state == SessionState.Ready)
            {
                // Requests that were in flight failed with the old worker; ask again.
                CancelAll();
            }

            InvalidateAndUpdate();
        });

    private void CancelAll()
    {
        foreach (CancellationTokenSource cts in _inFlight.Values)
        {
            cts.Cancel();
        }

        _inFlight.Clear();
    }
}
