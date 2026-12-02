using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Comments on the page (decisions for review, Q38 and Q54). While no tool is chosen, a press on a
/// comment that can move (anything but marked text) chooses it, and a drag moves it: an outline follows
/// the pointer, kept on the page, and on release the window moves the comment, with Undo. A chosen
/// rectangle, ellipse, drawing, text box or stamp has handles at its corners and sides (a stamp, at
/// its corners only, as it keeps its shape); dragging one resizes it the same way. Escape cancels
/// either. The pointer shows what a press would do. Where comments are is read once per version of
/// the document, without the text they mark.
/// </summary>
internal sealed partial class DocumentView
{
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    private static readonly IPen DragPen = new ImmutablePen(new ImmutableSolidColorBrush(PageAccent), 2, new ImmutableDashStyle([3, 2], 0));

    private const double HandleSize = 8;
    private static readonly IPen HandlePen = new ImmutablePen(new ImmutableSolidColorBrush(PageAccent), 1.5);

    // The handles, each a side or two of the comment's rectangle.
    private static readonly Handle[] SideHandles = [Handle.Left | Handle.Top, Handle.Top, Handle.Right | Handle.Top, Handle.Right, Handle.Right | Handle.Bottom, Handle.Bottom, Handle.Left | Handle.Bottom, Handle.Left];
    private static readonly Handle[] CornerHandles = [Handle.Left | Handle.Top, Handle.Right | Handle.Top, Handle.Right | Handle.Bottom, Handle.Left | Handle.Bottom];

    private IReadOnlyList<PageAnnotation> _commentPlaces = [];
    private (PageAnnotation Comment, Point Start, Point Now)? _commentDrag;
    private (PageAnnotation Comment, Handle Handle, Point Start, Point Now)? _commentResize;

    // The comment chosen on the page or in the Comments list, and one to choose again once the next
    // version of the document has been read (after moving or resizing it).
    private PageAnnotation? _chosen;
    private (int Page, int Index)? _rechoose;

    // A page whose newest comment to choose once the next version has been read: the one just
    // placed there, so Delete removes it and its handles show (Q69).
    private int? _chooseNewest;

    [Flags]
    private enum Handle
    {
        None = 0,
        Left = 1,
        Top = 2,
        Right = 4,
        Bottom = 8,
    }

    /// <summary>Raised when a comment has been resized, with its new rectangle, in points on the page as shown.</summary>
    public event Action<PageAnnotation, PageRect>? CommentResized;

    /// <summary>After the next change to the document, chooses the comment at this page and index again.</summary>
    public void Rechoose(int page, int index) => _rechoose = (page, index);

    /// <summary>After the next change to the document, chooses the newest comment on this page: the one just added.</summary>
    public void ChooseNewest(int page) => _chooseNewest = page;

    /// <summary>Raised when Delete or Backspace is pressed while a comment on the page is chosen.</summary>
    public event Action<PageAnnotation>? DeleteChosenRequested;

    /// <summary>The comment chosen on the page or in the Comments list, if any.</summary>
    public PageAnnotation? Chosen => _chosen;

    // Forgets the chosen comment, so its handles go and Delete no longer reaches it.
    private bool ClearChoice()
    {
        if (_chosen is null)
        {
            return false;
        }

        _chosen = null;
        _commentFocus = null;
        InvalidateVisual();
        return true;
    }

    /// <summary>Goes to a comment chosen in the Comments list and outlines it, with handles if it can be resized.</summary>
    public void ShowComment(PageAnnotation comment)
    {
        ShowComment(comment.PageIndex, comment.Bounds);
        _chosen = comment;
        InvalidateVisual();
    }

    private void Choose(PageAnnotation comment)
    {
        _chosen = comment;
        _commentFocus = (comment.PageIndex, comment.Bounds);
    }

    /// <summary>Raised when a comment on the page is pressed: the window can choose it in the Comments tab.</summary>
    public event Action<PageAnnotation>? CommentPressed;

    /// <summary>Raised when a comment has been dragged, with how far, in points on the page as shown, right and down.</summary>
    public event Action<PageAnnotation, double, double>? CommentMoved;

    private async Task LoadCommentPlacesAsync(DocumentSession session)
    {
        try
        {
            IReadOnlyList<PageAnnotation> places = await session.GetAnnotationPlacesAsync();
            if (session == _session)
            {
                _commentPlaces = [.. places.Where(p => MoveAnnotation.CanMove(p.Kind) && !p.Hidden && !p.IsReply)];
                if (_rechoose is (int page, int index) && _commentPlaces.FirstOrDefault(c => c.PageIndex == page && c.Index == index) is PageAnnotation again)
                {
                    Choose(again);
                    InvalidateVisual();
                }
                else if (_chooseNewest is int newestPage && _commentPlaces.Where(c => c.PageIndex == newestPage).MaxBy(c => c.Index) is PageAnnotation newest)
                {
                    Choose(newest);
                    InvalidateVisual();
                }

                _rechoose = null;
                _chooseNewest = null;
            }
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            // Comments cannot be moved on the page; the Comments tab still lists them.
        }
    }

    // The movable comment under a point, the one drawn last on top.
    private PageAnnotation? CommentAt(int page, Point at)
    {
        for (int i = _commentPlaces.Count - 1; i >= 0; i--)
        {
            PageAnnotation place = _commentPlaces[i];
            if (place.PageIndex == page && place.Bounds.Contains(at.X, at.Y))
            {
                return place;
            }
        }

        return null;
    }

    private bool StartCommentDrag(PointerPressedEventArgs e, int page, Point at)
    {
        if (_tool != DrawTool.None || CommentAt(page, at) is not PageAnnotation comment)
        {
            return false;
        }

        ClearSelection();
        _commentDrag = (comment, at, at);
        Choose(comment);
        e.Pointer.Capture(this);
        InvalidateVisual();
        CommentPressed?.Invoke(comment);
        return true;
    }

    private bool ContinueCommentDrag(PointerEventArgs e)
    {
        if (_commentDrag is not var (comment, start, _))
        {
            return false;
        }

        if (OnPage(comment.PageIndex, e.GetPosition(this)) is Point now)
        {
            _commentDrag = (comment, start, now);
            InvalidateVisual();
        }

        return true;
    }

    private bool EndCommentDrag(PointerReleasedEventArgs e)
    {
        if (_commentDrag is not var (comment, start, now))
        {
            return false;
        }

        _commentDrag = null;
        e.Pointer.Capture(null);
        var (dx, dy) = Kept(comment, now.X - start.X, now.Y - start.Y);
        if (Math.Abs(dx) + Math.Abs(dy) >= 1)
        {
            Choose(comment with { Bounds = Moved(comment.Bounds, dx, dy) });
            CommentMoved?.Invoke(comment, dx, dy);
        }

        InvalidateVisual();
        return true;
    }

    private bool CancelCommentDrag()
    {
        if (_commentDrag is null && _commentResize is null)
        {
            return false;
        }

        _commentDrag = null;
        _commentResize = null;
        InvalidateVisual();
        return true;
    }

    // The handle of the chosen comment under a point on its page, if it can be resized.
    private Handle HandleAt(int page, Point at)
    {
        if (_chosen is not PageAnnotation chosen || chosen.PageIndex != page || !ResizeAnnotation.CanResize(chosen.Kind))
        {
            return Handle.None;
        }

        double reach = ((HandleSize / 2) + 3) / (DipsPerPoint * _zoom);
        foreach (Handle handle in HandlesOf(chosen))
        {
            var (x, y) = HandlePoint(chosen.Bounds, handle);
            if (Math.Abs(at.X - x) <= reach && Math.Abs(at.Y - y) <= reach)
            {
                return handle;
            }
        }

        return Handle.None;
    }

    private static Handle[] HandlesOf(PageAnnotation comment) => comment.Kind == AnnotationKind.Stamp ? CornerHandles : SideHandles;

    private static (double X, double Y) HandlePoint(PageRect b, Handle handle) => (
        handle.HasFlag(Handle.Left) ? b.Left : handle.HasFlag(Handle.Right) ? b.Right : (b.Left + b.Right) / 2,
        handle.HasFlag(Handle.Top) ? b.Top : handle.HasFlag(Handle.Bottom) ? b.Bottom : (b.Top + b.Bottom) / 2);

    private bool StartCommentResize(PointerPressedEventArgs e, int page, Point at)
    {
        if (_tool != DrawTool.None || _chosen is not PageAnnotation chosen || HandleAt(page, at) is not (var handle and not Handle.None))
        {
            return false;
        }

        ClearSelection();
        _commentResize = (chosen, handle, at, at);
        e.Pointer.Capture(this);
        InvalidateVisual();
        return true;
    }

    private bool ContinueCommentResize(PointerEventArgs e)
    {
        if (_commentResize is not var (comment, handle, start, _))
        {
            return false;
        }

        if (OnPage(comment.PageIndex, e.GetPosition(this)) is Point now)
        {
            _commentResize = (comment, handle, start, now);
            InvalidateVisual();
        }

        return true;
    }

    private bool EndCommentResize(PointerReleasedEventArgs e)
    {
        if (_commentResize is not var (comment, handle, start, now))
        {
            return false;
        }

        _commentResize = null;
        e.Pointer.Capture(null);
        PageRect bounds = Resized(comment, handle, now.X - start.X, now.Y - start.Y);
        PageRect b = comment.Bounds;
        if (Math.Abs(bounds.Left - b.Left) + Math.Abs(bounds.Top - b.Top) + Math.Abs(bounds.Right - b.Right) + Math.Abs(bounds.Bottom - b.Bottom) >= 1)
        {
            Choose(comment with { Bounds = bounds });
            CommentResized?.Invoke(comment, bounds);
        }

        InvalidateVisual();
        return true;
    }

    // The rectangle a drag of a handle gives: the sides the handle holds follow the pointer, at least
    // the smallest size and on the page. A stamp keeps its shape, its far corner staying put.
    private PageRect Resized(PageAnnotation comment, Handle handle, double dx, double dy)
    {
        PageSize size = _session!.PageSizes[comment.PageIndex];
        PageRect b = comment.Bounds;
        const double Min = ResizeAnnotation.MinSize;
        double left = b.Left, top = b.Top, right = b.Right, bottom = b.Bottom;
        if (handle.HasFlag(Handle.Left))
        {
            left = Math.Clamp(b.Left + dx, 0, Math.Max(0, b.Right - Min));
        }

        if (handle.HasFlag(Handle.Right))
        {
            right = Math.Clamp(b.Right + dx, Math.Min(size.Width, b.Left + Min), size.Width);
        }

        if (handle.HasFlag(Handle.Top))
        {
            top = Math.Clamp(b.Top + dy, 0, Math.Max(0, b.Bottom - Min));
        }

        if (handle.HasFlag(Handle.Bottom))
        {
            bottom = Math.Clamp(b.Bottom + dy, Math.Min(size.Height, b.Top + Min), size.Height);
        }

        if (comment.Kind == AnnotationKind.Stamp)
        {
            double aspect = (b.Bottom - b.Top) / Math.Max(1e-6, b.Right - b.Left);
            double width = right - left, height = width * aspect;
            if (handle.HasFlag(Handle.Top))
            {
                top = Math.Max(0, bottom - height);
            }
            else
            {
                bottom = Math.Min(size.Height, top + height);
            }
        }

        return new PageRect(left, top, right, bottom);
    }

    // The chosen comment's handles, while nothing is being dragged.
    private void DrawCommentHandles(DrawingContext context, int page, Rect pageRect)
    {
        if (_chosen is not PageAnnotation chosen || chosen.PageIndex != page || !ResizeAnnotation.CanResize(chosen.Kind)
            || _commentDrag is not null || _commentResize is not null || _tool != DrawTool.None)
        {
            return;
        }

        double scale = DipsPerPoint * _zoom;
        foreach (Handle handle in HandlesOf(chosen))
        {
            var (x, y) = HandlePoint(chosen.Bounds, handle);
            context.DrawRectangle(PageBrush, HandlePen, new Rect(
                pageRect.X + (x * scale) - (HandleSize / 2), pageRect.Y + (y * scale) - (HandleSize / 2), HandleSize, HandleSize));
        }
    }

    // The comment's outline at the size the drag would give it.
    private void DrawCommentResize(DrawingContext context, int page, Rect pageRect)
    {
        if (_commentResize is not var (comment, handle, start, now) || comment.PageIndex != page)
        {
            return;
        }

        PageRect b = Resized(comment, handle, now.X - start.X, now.Y - start.Y);
        double scale = DipsPerPoint * _zoom;
        context.DrawRectangle(null, DragPen, new Rect(
            pageRect.X + (b.Left * scale) - 2, pageRect.Y + (b.Top * scale) - 2, ((b.Right - b.Left) * scale) + 4, ((b.Bottom - b.Top) * scale) + 4));
    }

    private static readonly Dictionary<Handle, Cursor> HandleCursors = new()
    {
        [Handle.Left | Handle.Top] = new(StandardCursorType.TopLeftCorner),
        [Handle.Right | Handle.Top] = new(StandardCursorType.TopRightCorner),
        [Handle.Right | Handle.Bottom] = new(StandardCursorType.BottomRightCorner),
        [Handle.Left | Handle.Bottom] = new(StandardCursorType.BottomLeftCorner),
        [Handle.Left] = new(StandardCursorType.LeftSide),
        [Handle.Right] = new(StandardCursorType.RightSide),
        [Handle.Top] = new(StandardCursorType.TopSide),
        [Handle.Bottom] = new(StandardCursorType.BottomSide),
    };

    // A move shortened to keep the comment on its page, as the document will.
    private (double Dx, double Dy) Kept(PageAnnotation comment, double dx, double dy)
    {
        PageSize size = _session!.PageSizes[comment.PageIndex];
        PageRect b = comment.Bounds;
        return (Clamp(dx, -b.Left, size.Width - b.Right), Clamp(dy, -b.Top, size.Height - b.Bottom));

        static double Clamp(double d, double low, double high) => low > high ? 0 : Math.Clamp(d, low, high);
    }

    private static PageRect Moved(PageRect b, double dx, double dy) => new(b.Left + dx, b.Top + dy, b.Right + dx, b.Bottom + dy);

    // The comment's outline where the drag would put it.
    private void DrawCommentDrag(DrawingContext context, int page, Rect pageRect)
    {
        if (_commentDrag is not var (comment, start, now) || comment.PageIndex != page)
        {
            return;
        }

        var (dx, dy) = Kept(comment, now.X - start.X, now.Y - start.Y);
        PageRect b = Moved(comment.Bounds, dx, dy);
        double scale = DipsPerPoint * _zoom;
        context.DrawRectangle(null, DragPen, new Rect(
            pageRect.X + (b.Left * scale) - 2, pageRect.Y + (b.Top * scale) - 2, ((b.Right - b.Left) * scale) + 4, ((b.Bottom - b.Top) * scale) + 4));
    }

    // Over a comment that can move, the pointer says so; over a link, a hand.
    private bool ShowCommentCursor(Point position)
    {
        if (_tool != DrawTool.None || _dragging || PageAt(position, clamp: false) is not (int page, Point at))
        {
            return false;
        }

        if (HandleAt(page, at) is var handle and not Handle.None)
        {
            Cursor cursor = HandleCursors[handle];
            if (Cursor != cursor)
            {
                Cursor = cursor;
            }

            return true;
        }

        if (CommentAt(page, at) is null)
        {
            return false;
        }

        if (Cursor != MoveCursor)
        {
            Cursor = MoveCursor;
        }

        return true;
    }
}
