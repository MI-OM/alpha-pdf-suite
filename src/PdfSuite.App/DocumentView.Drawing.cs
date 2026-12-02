using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>What a drag on the page does: select text, or draw with one of the drawing tools.</summary>
internal enum DrawTool
{
    None,
    Rectangle,
    Ellipse,
    Freehand,
    TextBox,
    Stamp,
    Line,
    Arrow,
    Callout,
}

/// <summary>
/// A rectangle, an ellipse or a freehand drawing made on one page, in points on the page as shown.
/// <paramref name="Strokes"/> is empty for a rectangle or an ellipse.
/// </summary>
internal sealed record Drawing(int Page, AnnotationKind Kind, PageRect Bounds, IReadOnlyList<IReadOnlyList<PagePoint>> Strokes, AnnotationColor Color, double Width, bool Arrow = false);

/// <summary>
/// The drawing tools (decisions for review, Q32).
/// - Rectangle and Ellipse: a drag draws one; a click without a drag places one of
///   <see cref="DefaultShapeWidth"/> by <see cref="DefaultShapeHeight"/> points there, so no drag is
///   needed (WCAG 2.5.7); Enter places one near the top-left corner of the page in view. The tool ends
///   after each shape. Escape ends it without drawing.
/// - Text Box: placed like a rectangle (a click gives one <see cref="AddTextBox.DefaultWidth"/> points
///   wide); the window then asks for its text.
/// - Stamp: a click or Enter places it, its top-left corner there; the engine sizes it.
/// - Freehand: strokes on one page make one drawing. It is added when the reader presses Enter or
///   Escape, chooses the tool again or another command, or starts drawing on another page.
/// - What is drawn stays on screen until the new version of the page, which has it, is shown: the
///   previous version's picture is kept until then (<see cref="SetDocument"/>), so nothing flickers.
/// </summary>
internal sealed partial class DocumentView
{
    public const double DefaultShapeWidth = 144;

    /// <summary>While set, a click with the rectangle tool places a box of this size, as a form field of a kind takes (Q82).</summary>
    public (double Width, double Height)? ClickSize { get; set; }

    // A text box one 12-point line tall; it grows to its text when added.
    private const double TextBoxMinimum = (2 * AddTextBox.Padding) + (AddTextBox.DefaultFontSize * 1.2);
    public const double DefaultShapeHeight = 72;

    // A press and release closer than this, in points, is a click; freehand points closer than
    // MinStep to the last are not kept.
    private const double ClickSlop = 3;
    private const double MinStep = 0.75;

    private DrawTool _tool;
    private AnnotationColor _toolColor = AnnotationColor.Red;
    private double _toolWidth = 2;
    private int? _drawPage;
    private Point? _shapeStart;
    private Point? _shapeEnd;
    private List<PagePoint>? _stroke;
    private List<IReadOnlyList<PagePoint>> _strokes = [];

    // Drawings being added, and those added whose page is still shown from the previous version's picture.
    private readonly List<Drawing> _shownDrawings = [];
    private readonly List<Drawing> _releasedDrawings = [];
    private Dictionary<TileKey, WriteableBitmap>? _previousPicture;

    /// <summary>The drawing tool chosen, or <see cref="DrawTool.None"/> to select text.</summary>
    public DrawTool Tool => _tool;

    /// <summary>Whether freehand strokes have been drawn that are not yet added to the document.</summary>
    public bool HasPendingDrawing => _strokes.Count > 0 || _stroke is { Count: > 0 };

    /// <summary>
    /// Raised when a rectangle or an ellipse has been drawn, or a freehand drawing is finished from the
    /// page (Enter, Escape, or drawing on another page). It stays shown until <see cref="ReleaseDrawing"/>.
    /// </summary>
    public event Action<Drawing>? Drawn;

    /// <summary>Raised when the tool changes, so the toolbar and menu can show it.</summary>
    public event Action? ToolChanged;

    /// <summary>Chooses a drawing tool, which draws in <paramref name="color"/> with lines <paramref name="width"/> points wide.</summary>
    public void StartTool(DrawTool tool, AnnotationColor color, double width)
    {
        ClearSelection();
        _toolColor = color;
        _toolWidth = width;
        SetTool(tool);
    }

    /// <summary>
    /// Ends the tool. A freehand drawing in progress is returned, to be added, and stays shown until
    /// <see cref="ReleaseDrawing"/>; a rectangle or an ellipse being dragged is dropped.
    /// </summary>
    public Drawing? FinishTool()
    {
        Drawing? drawing = _tool == DrawTool.Freehand ? TakeFreehand() : null;
        _shapeStart = _shapeEnd = null;
        SetTool(DrawTool.None);
        return drawing;
    }

    /// <summary>Takes back the last freehand stroke not yet added; false if there is none.</summary>
    public bool UndoStroke()
    {
        if (_tool != DrawTool.Freehand || _strokes.Count == 0)
        {
            return false;
        }

        _strokes.RemoveAt(_strokes.Count - 1);
        InvalidateVisual();
        return true;
    }

    /// <summary>
    /// The drawing has been added, or could not be: it is drawn from the document from now on, once the
    /// new version's tiles are in.
    /// </summary>
    public void ReleaseDrawing(Drawing drawing)
    {
        if (_previousPicture is null)
        {
            _shownDrawings.Remove(drawing);
            InvalidateVisual();
        }
        else
        {
            _releasedDrawings.Add(drawing);
        }
    }

    private void SetTool(DrawTool tool)
    {
        bool changed = tool != _tool;
        _tool = tool;
        Cursor = tool == DrawTool.None ? Cursor.Default : new Cursor(StandardCursorType.Cross);
        InvalidateVisual();
        if (changed)
        {
            ToolChanged?.Invoke();
        }
    }

    /// <summary>
    /// When a new version of the same document is shown, its pages laid out as before, the tiles in
    /// view are kept to draw until the new ones arrive; otherwise the tool and drawings are dropped.
    /// </summary>
    private void KeepOrDropPicture(DocumentSession? next, bool keepPicture)
    {
        DropPreviousPicture();
        if (keepPicture && _session is not null && next is not null && _session.PageSizes.SequenceEqual(next.PageSizes))
        {
            var pages = new HashSet<int>(VisiblePages());
            _previousPicture = _cache.Take(key => pages.Contains(key.Page)).ToDictionary(t => t.Key, t => t.Bitmap);
            return;
        }

        _stroke = null;
        _strokes = [];
        _drawPage = null;
        _shapeStart = _shapeEnd = null;
        _shownDrawings.Clear();
        _releasedDrawings.Clear();
        SetTool(DrawTool.None);
    }

    private void DropPreviousPicture()
    {
        if (_previousPicture is not null)
        {
            foreach (WriteableBitmap bitmap in _previousPicture.Values)
            {
                bitmap.Dispose();
            }

            _previousPicture = null;
        }

        foreach (Drawing drawing in _releasedDrawings)
        {
            _shownDrawings.Remove(drawing);
        }

        _releasedDrawings.Clear();
    }

    private bool TryGetPrevious(TileKey key, out WriteableBitmap bitmap)
    {
        if (_previousPicture is not null && _previousPicture.TryGetValue(key, out WriteableBitmap? found))
        {
            bitmap = found;
            return true;
        }

        bitmap = null!;
        return false;
    }

    private bool StartDrawing(PointerPressedEventArgs e)
    {
        if (_tool == DrawTool.None)
        {
            return false;
        }

        if (PageAt(e.GetPosition(this), clamp: false) is not (int page, Point at))
        {
            return true;
        }

        if (_tool == DrawTool.Freehand)
        {
            // Strokes on another page make another drawing: the one so far is added.
            if (_drawPage is int other && other != page && HasPendingDrawing && TakeFreehand() is Drawing previous)
            {
                Drawn?.Invoke(previous);
            }

            _stroke = [new PagePoint(at.X, at.Y)];
        }
        else
        {
            _shapeStart = _shapeEnd = at;
        }

        _drawPage = page;
        e.Pointer.Capture(this);
        InvalidateVisual();
        return true;
    }

    private bool ContinueDrawing(PointerEventArgs e)
    {
        if (_tool == DrawTool.None)
        {
            return false;
        }

        if (_drawPage is not int page || OnPage(page, e.GetPosition(this)) is not Point at)
        {
            return true;
        }

        if (_stroke is { Count: > 0 } stroke)
        {
            PagePoint last = stroke[^1];
            if (Math.Abs(at.X - last.X) + Math.Abs(at.Y - last.Y) >= MinStep && _strokes.Sum(s => s.Count) + stroke.Count < AddInk.MaxPoints)
            {
                stroke.Add(new PagePoint(at.X, at.Y));
                InvalidateVisual();
            }
        }
        else if (_shapeStart is not null)
        {
            _shapeEnd = at;
            InvalidateVisual();
        }

        return true;
    }

    private bool EndDrawing(PointerReleasedEventArgs e)
    {
        if (_tool == DrawTool.None)
        {
            return false;
        }

        e.Pointer.Capture(null);
        EndStroke();
        if (_drawPage is int page && _shapeStart is Point start && _shapeEnd is Point end)
        {
            _shapeStart = _shapeEnd = null;
            AddShape(page, start, end);
        }

        return true;
    }

    // A drag that ends some other way, such as the window losing the mouse, keeps the stroke drawn
    // so far and drops a shape.
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        CancelCommentDrag();
        EndStroke();
        if (_shapeStart is not null)
        {
            _shapeStart = _shapeEnd = null;
            InvalidateVisual();
        }
    }

    private void EndStroke()
    {
        if (_stroke is { Count: > 0 } stroke)
        {
            _strokes.Add(stroke);
            InvalidateVisual();
        }

        _stroke = null;

        // A drawing that has reached the most points one may have is added, and a new one begun.
        if (_strokes.Sum(s => s.Count) >= AddInk.MaxPoints - 100 && TakeFreehand() is Drawing full)
        {
            Drawn?.Invoke(full);
        }
    }

    private bool DrawingKey(KeyEventArgs e)
    {
        if (_tool == DrawTool.None || e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Enter or Key.Escape))
        {
            return false;
        }

        if (_tool == DrawTool.Freehand)
        {
            if (FinishTool() is Drawing drawing)
            {
                Drawn?.Invoke(drawing);
            }
        }
        else if (e.Key == Key.Enter)
        {
            var (page, x, y) = VisiblePageCorner();
            AddShape(page, new Point(x, y), new Point(x, y));
        }
        else
        {
            FinishTool();
        }

        return true;
    }

    // A rectangle or an ellipse from a drag, or of the default size from a click, kept on the page.
    private void AddShape(int page, Point start, Point end)
    {
        if (_session is null || page >= _session.PageSizes.Count)
        {
            return;
        }

        PageSize size = _session.PageSizes[page];

        // A line or an arrow (Q80): from the press to the release; a click gives one 2 inches long.
        if (_tool is DrawTool.Line or DrawTool.Arrow)
        {
            bool click = Math.Abs(end.X - start.X) < ClickSlop && Math.Abs(end.Y - start.Y) < ClickSlop;
            Point to = click ? new Point(Math.Min(size.Width, start.X + DefaultShapeWidth), start.Y) : end;
            var line = new Drawing(page, AnnotationKind.Line, new PageRect(Math.Min(start.X, to.X), Math.Min(start.Y, to.Y), Math.Max(start.X, to.X), Math.Max(start.Y, to.Y)),
                [[new PagePoint(start.X, start.Y), new PagePoint(to.X, to.Y)]], _toolColor, _toolWidth, _tool == DrawTool.Arrow);
            _shownDrawings.Add(line);
            SetTool(DrawTool.None);
            Drawn?.Invoke(line);
            return;
        }

        // A callout (Q80): it points where the press was; its text box goes where the drag ends, or
        // up and to the right of a click.
        if (_tool == DrawTool.Callout)
        {
            bool click = Math.Abs(end.X - start.X) < ClickSlop && Math.Abs(end.Y - start.Y) < ClickSlop;
            double boxWidth = Math.Min(AddTextBox.DefaultWidth, size.Width), boxHeight = Math.Min(TextBoxMinimum, size.Height);
            Point corner = click ? new Point(start.X + 48, start.Y - 72) : end;
            double boxLeft = Math.Clamp(corner.X, 0, size.Width - boxWidth), boxTop = Math.Clamp(corner.Y, 0, size.Height - boxHeight);
            var callout = new Drawing(page, AnnotationKind.TextBox, new PageRect(boxLeft, boxTop, boxLeft + boxWidth, boxTop + boxHeight),
                [[new PagePoint(start.X, start.Y)]], _toolColor, 1);
            _shownDrawings.Add(callout);
            SetTool(DrawTool.None);
            Drawn?.Invoke(callout);
            return;
        }

        bool textBox = _tool == DrawTool.TextBox;
        double minimum = textBox ? TextBoxMinimum : _toolWidth + 4;
        PageRect bounds;
        if (_tool == DrawTool.Stamp)
        {
            bounds = new PageRect(start.X, start.Y, start.X, start.Y);
        }
        else if (Math.Abs(end.X - start.X) < ClickSlop && Math.Abs(end.Y - start.Y) < ClickSlop)
        {
            double width = Math.Min(ClickSize?.Width ?? (textBox ? AddTextBox.DefaultWidth : DefaultShapeWidth), size.Width);
            double height = Math.Min(ClickSize?.Height ?? (textBox ? TextBoxMinimum : DefaultShapeHeight), size.Height);
            double left = Math.Clamp(start.X, 0, size.Width - width), top = Math.Clamp(start.Y, 0, size.Height - height);
            bounds = new PageRect(left, top, left + width, top + height);
        }
        else
        {
            double left = Math.Min(start.X, end.X), right = Math.Max(start.X, end.X);
            double top = Math.Min(start.Y, end.Y), bottom = Math.Max(start.Y, end.Y);
            right = Math.Min(size.Width, Math.Max(right, left + minimum));
            left = Math.Max(0, Math.Min(left, right - minimum));
            bottom = Math.Min(size.Height, Math.Max(bottom, top + minimum));
            top = Math.Max(0, Math.Min(top, bottom - minimum));
            bounds = new PageRect(left, top, right, bottom);
        }

        AnnotationKind kind = _tool switch
        {
            DrawTool.Ellipse => AnnotationKind.Ellipse,
            DrawTool.TextBox => AnnotationKind.TextBox,
            DrawTool.Stamp => AnnotationKind.Stamp,
            _ => AnnotationKind.Rectangle,
        };
        var drawing = new Drawing(page, kind, bounds, [], _toolColor, textBox ? 1 : _toolWidth);
        _shownDrawings.Add(drawing);
        SetTool(DrawTool.None);
        Drawn?.Invoke(drawing);
    }

    private Drawing? TakeFreehand()
    {
        if (_stroke is { Count: > 0 } stroke)
        {
            _strokes.Add(stroke);
        }

        _stroke = null;
        List<IReadOnlyList<PagePoint>> strokes = _strokes;
        _strokes = [];
        if (strokes.Count == 0 || _drawPage is not int page)
        {
            return null;
        }

        PagePoint[] all = [.. strokes.SelectMany(s => s)];
        var bounds = new PageRect(all.Min(p => p.X), all.Min(p => p.Y), all.Max(p => p.X), all.Max(p => p.Y));
        var drawing = new Drawing(page, AnnotationKind.Drawing, bounds, strokes, _toolColor, _toolWidth);
        _shownDrawings.Add(drawing);
        InvalidateVisual();
        return drawing;
    }

    // A point in the view as a point on a given page, kept on that page.
    private Point? OnPage(int page, Point point)
    {
        if (_session is null || page >= _session.PageSizes.Count)
        {
            return null;
        }

        double scale = DipsPerPoint * _zoom;
        Rect rect = PageRect(page);
        PageSize size = _session.PageSizes[page];
        return new Point(Math.Clamp((point.X - rect.X) / scale, 0, size.Width), Math.Clamp((point.Y - rect.Y) / scale, 0, size.Height));
    }

    // What is being drawn on a page, and drawings being added, over the page's tiles.
    private void DrawDrawings(DrawingContext context, int page, Rect pageRect)
    {
        double scale = DipsPerPoint * _zoom;
        Point At(double x, double y) => new(pageRect.X + (x * scale), pageRect.Y + (y * scale));

        foreach (Drawing drawing in _shownDrawings)
        {
            if (drawing.Page == page)
            {
                Draw(drawing.Kind, drawing.Bounds, drawing.Strokes, drawing.Color, drawing.Width, drawing.Arrow);
            }
        }

        if (_drawPage != page)
        {
            return;
        }

        IReadOnlyList<IReadOnlyList<PagePoint>> strokes = _stroke is { Count: > 0 } stroke ? [.. _strokes, stroke] : _strokes;
        if (strokes.Count > 0)
        {
            Draw(AnnotationKind.Drawing, default, strokes, _toolColor, _toolWidth);
        }

        if (_shapeStart is Point ca && _shapeEnd is Point cb && _tool == DrawTool.Callout)
        {
            var box = new PageRect(cb.X, cb.Y, cb.X + AddTextBox.DefaultWidth, cb.Y + TextBoxMinimum);
            Draw(AnnotationKind.TextBox, box, [[new PagePoint(ca.X, ca.Y)]], _toolColor, 1);
        }
        else if (_shapeStart is Point la && _shapeEnd is Point lb && _tool is DrawTool.Line or DrawTool.Arrow)
        {
            Draw(AnnotationKind.Line, default, [[new PagePoint(la.X, la.Y), new PagePoint(lb.X, lb.Y)]], _toolColor, _toolWidth, _tool == DrawTool.Arrow);
        }
        else if (_shapeStart is Point a && _shapeEnd is Point b && _tool != DrawTool.Stamp)
        {
            Draw(_tool == DrawTool.Ellipse ? AnnotationKind.Ellipse : AnnotationKind.Rectangle,
                new PageRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)), [], _toolColor, _tool == DrawTool.TextBox ? 1 : _toolWidth);
        }

        void Draw(AnnotationKind kind, PageRect bounds, IReadOnlyList<IReadOnlyList<PagePoint>> strokes, AnnotationColor color, double width, bool arrow = false)
        {
            var brush = new SolidColorBrush(Color.FromRgb((byte)(color.R * 255), (byte)(color.G * 255), (byte)(color.B * 255)));
            var pen = new Pen(brush, width * scale, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            if (kind == AnnotationKind.Line && strokes is [[var from, var to]])
            {
                context.DrawLine(pen, At(from.X, from.Y), At(to.X, to.Y));
                if (arrow)
                {
                    // As the document draws it: two strokes 30 degrees either side, at the end.
                    double angle = Math.Atan2(to.Y - from.Y, to.X - from.X), length = Math.Max(8, width * 4);
                    foreach (double side in new[] { -Math.PI / 6, Math.PI / 6 })
                    {
                        double turned = angle + Math.PI + side;
                        context.DrawLine(pen, At(to.X + (length * Math.Cos(turned)), to.Y + (length * Math.Sin(turned))), At(to.X, to.Y));
                    }
                }

                return;
            }

            if (kind == AnnotationKind.Drawing)
            {
                foreach (IReadOnlyList<PagePoint> points in strokes)
                {
                    if (points.Count == 1)
                    {
                        context.DrawEllipse(brush, null, At(points[0].X, points[0].Y), width * scale / 2, width * scale / 2);
                        continue;
                    }

                    var geometry = new StreamGeometry();
                    using (StreamGeometryContext path = geometry.Open())
                    {
                        path.BeginFigure(At(points[0].X, points[0].Y), isFilled: false);
                        for (int i = 1; i < points.Count; i++)
                        {
                            path.LineTo(At(points[i].X, points[i].Y));
                        }

                        path.EndFigure(isClosed: false);
                    }

                    context.DrawGeometry(null, pen, geometry);
                }

                return;
            }

            // A stamp's size is the engine's to work out, so nothing is drawn for it here.
            if (kind == AnnotationKind.Stamp)
            {
                return;
            }

            // A callout's leader, from the middle of the box's nearest side to the spot it points at.
            if (kind == AnnotationKind.TextBox && strokes is [[var spot]])
            {
                double cx = (bounds.Left + bounds.Right) / 2, cy = (bounds.Top + bounds.Bottom) / 2;
                (double X, double Y) side = spot.X < bounds.Left ? (bounds.Left, cy) : spot.X > bounds.Right ? (bounds.Right, cy) : spot.Y < bounds.Top ? (cx, bounds.Top) : (cx, bounds.Bottom);
                context.DrawLine(new Pen(brush, scale, lineCap: PenLineCap.Round), At(side.X, side.Y), At(spot.X, spot.Y));
            }

            // Inside the bounds, as the document draws it.
            double inset = width * scale / 2;
            var rect = new Rect(At(bounds.Left, bounds.Top), At(bounds.Right, bounds.Bottom));
            rect = rect.Width > 2 * inset && rect.Height > 2 * inset ? rect.Deflate(inset) : rect;
            if (kind == AnnotationKind.Ellipse)
            {
                context.DrawEllipse(null, pen, rect.Center, rect.Width / 2, rect.Height / 2);
            }
            else
            {
                context.DrawRectangle(null, new Pen(brush, width * scale), rect);
            }
        }
    }
}
