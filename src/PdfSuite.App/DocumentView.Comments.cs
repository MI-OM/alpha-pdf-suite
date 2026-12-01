using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Comments on the page (decisions for review, Q38). While no tool is chosen, a press on a comment that
/// can move (anything but marked text) chooses it, and a drag moves it: an outline follows the pointer,
/// kept on the page, and on release the window moves the comment, with Undo. Escape cancels the drag.
/// The pointer shows it can move. Where comments are is read once per version of the document,
/// without the text they mark.
/// </summary>
internal sealed partial class DocumentView
{
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    private static readonly IPen DragPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0x2B, 0x6C, 0xD9)), 2, new ImmutableDashStyle([3, 2], 0));

    private IReadOnlyList<PageAnnotation> _commentPlaces = [];
    private (PageAnnotation Comment, Point Start, Point Now)? _commentDrag;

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
                _commentPlaces = [.. places.Where(p => MoveAnnotation.CanMove(p.Kind) && !p.Hidden)];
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
        _commentFocus = (comment.PageIndex, comment.Bounds);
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
            _commentFocus = (comment.PageIndex, Moved(comment.Bounds, dx, dy));
            CommentMoved?.Invoke(comment, dx, dy);
        }

        InvalidateVisual();
        return true;
    }

    private bool CancelCommentDrag()
    {
        if (_commentDrag is null)
        {
            return false;
        }

        _commentDrag = null;
        InvalidateVisual();
        return true;
    }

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
        if (_tool != DrawTool.None || _dragging || PageAt(position, clamp: false) is not (int page, Point at) || CommentAt(page, at) is null)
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
