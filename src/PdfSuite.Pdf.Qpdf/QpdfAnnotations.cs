using System.Globalization;
using System.Text;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>An annotation as qpdf reads it, in PDF space. <see cref="Quads"/> are its /QuadPoints, as rectangles.</summary>
public sealed record QpdfAnnotation(
    int PageIndex,
    int Index,
    string Subtype,
    (double Left, double Bottom, double Right, double Top) Rect,
    IReadOnlyList<(double Left, double Bottom, double Right, double Top)> Quads,
    AnnotationColor? Color,
    string Contents,
    string Author,
    string? Modified,
    int Flags);

/// <summary>
/// Reads and writes annotations with qpdf, the structural engine (ADR-0002). PDFium draws them.
/// - Every annotation written has an appearance stream, so every viewer draws it the same way
///   (ISO 32000-2 §12.5.5 requires one), and nothing depends on a viewer generating it.
/// - Highlights multiply with the page, so the text under them stays readable.
/// - No author (/T) is written unless the reader chose a name in Preferences: the app does not guess
///   it from the operating system (decisions for review, Q16 and Q31). Dates are written in UTC (Q16).
/// - The output is a complete new file that keeps the document's encryption, as page operations are.
/// </summary>
public static class QpdfAnnotations
{
    /// <summary>The size of a note's icon, in points.</summary>
    public const double NoteSize = AddNote.IconSize;

    private const int MaxQuads = 1_000;

    // ISO 32000-1 Table 170 lists the markup annotations: the ones a reader writes, as opposed to
    // links, form fields, pop-ups and the like. Only these are listed, and only these can be changed.
    private static readonly HashSet<string> MarkupSubtypes =
    [
        "/Text", "/FreeText", "/Line", "/Square", "/Circle", "/Polygon", "/PolyLine", "/Highlight", "/Underline",
        "/Squiggly", "/StrikeOut", "/Stamp", "/Caret", "/Ink", "/FileAttachment", "/Sound", "/Redact",
    ];

    public static bool IsMarkup(string subtype) => MarkupSubtypes.Contains(subtype);

    /// <summary>What the Comments list calls an annotation of this subtype ("/Highlight").</summary>
    public static AnnotationKind KindOf(string subtype) => subtype switch
    {
        "/Highlight" => AnnotationKind.Highlight,
        "/Underline" => AnnotationKind.Underline,
        "/StrikeOut" => AnnotationKind.StrikeOut,
        "/Squiggly" => AnnotationKind.Squiggly,
        "/Text" => AnnotationKind.Note,
        "/FreeText" => AnnotationKind.TextBox,
        "/Ink" => AnnotationKind.Drawing,
        "/Square" => AnnotationKind.Rectangle,
        "/Circle" => AnnotationKind.Ellipse,
        "/Line" => AnnotationKind.Line,
        "/Polygon" or "/PolyLine" => AnnotationKind.Polygon,
        "/Stamp" => AnnotationKind.Stamp,
        "/Caret" => AnnotationKind.Caret,
        "/FileAttachment" => AnnotationKind.Attachment,
        _ => AnnotationKind.Other,
    };

    /// <summary>The document's markup annotations, page by page, at most <see cref="PageAnnotation.MaxListed"/>.</summary>
    /// <exception cref="QpdfException">qpdf could not read the document.</exception>
    public static IReadOnlyList<QpdfAnnotation> List(ReadOnlySpan<byte> pdf, string? password = null)
    {
        using QpdfEdit edit = QpdfEdit.Open(pdf, password);
        var result = new List<QpdfAnnotation>();
        int pages = edit.PageCount;
        for (int p = 0; p < pages && result.Count < PageAnnotation.MaxListed; p++)
        {
            QpdfObject annots = edit.Get(edit.Page(p), "/Annots");
            if (!edit.IsArray(annots))
            {
                continue;
            }

            IReadOnlyList<QpdfObject> items = edit.Items(annots);
            for (int i = 0; i < items.Count && result.Count < PageAnnotation.MaxListed; i++)
            {
                QpdfObject annotation = items[i];
                if (!edit.IsDictionary(annotation) || edit.NameValue(edit.Get(annotation, "/Subtype")) is not string subtype || !IsMarkup(subtype)
                    || Rect(edit, edit.Get(annotation, "/Rect")) is not { } rect)
                {
                    continue;
                }

                result.Add(new QpdfAnnotation(
                    p,
                    i,
                    subtype,
                    rect,
                    Quads(edit, edit.Get(annotation, "/QuadPoints")),
                    Color(edit, edit.Get(annotation, "/C")),
                    Text(edit, edit.Get(annotation, "/Contents")),
                    Text(edit, edit.Get(annotation, "/T")),
                    edit.IsString(edit.Get(annotation, "/M")) ? Text(edit, edit.Get(annotation, "/M")) : null,
                    edit.IsNumber(edit.Get(annotation, "/F")) ? (int)edit.NumberValue(edit.Get(annotation, "/F")) : 0));
            }
        }

        return result;
    }

    /// <summary>
    /// Applies <paramref name="edits"/> in order and returns the new document. <paramref name="geometry"/>
    /// gives each page's box and rotation, from the rendering engine, to place what is added where
    /// the reader saw it.
    /// </summary>
    /// <exception cref="AnnotationsNotAllowedException">The document's permissions forbid changing annotations.</exception>
    /// <exception cref="ArgumentException">An edit names a page or annotation that is not there, or has no lines.</exception>
    /// <exception cref="QpdfException">qpdf could not read the document or write the result.</exception>
    public static byte[] Apply(PageSource source, IReadOnlyList<AnnotationEdit> edits, Func<int, PageGeometry> geometry, DateTimeOffset now)
    {
        using QpdfEdit edit = QpdfEdit.Open(source.Pdf, source.Password);

        // qpdf reports the document's restrictions even when the owner password was given.
        if (!edit.AllowsAnnotationChanges && !source.OwnerAccess)
        {
            throw new AnnotationsNotAllowedException();
        }

        string date = "D:" + now.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "Z";
        foreach (AnnotationEdit change in edits)
        {
            if (change.PageIndex < 0 || change.PageIndex >= edit.PageCount)
            {
                throw new ArgumentException($"The document has no page {change.PageIndex + 1}.", nameof(edits));
            }

            QpdfObject page = edit.Page(change.PageIndex);
            switch (change)
            {
                case AddTextMarkup markup:
                    Add(edit, page, TextMarkup(edit, page, geometry(change.PageIndex), markup, date));
                    break;
                case AddNote note:
                    Add(edit, page, Note(edit, page, geometry(change.PageIndex), note, date));
                    break;
                case AddShape shape:
                    Add(edit, page, Shape(edit, page, geometry(change.PageIndex), shape, date));
                    break;
                case AddInk ink:
                    Add(edit, page, Ink(edit, page, geometry(change.PageIndex), ink, date));
                    break;
                case SetAnnotationComment comment:
                    QpdfObject target = Markup(edit, page, comment.PageIndex, comment.Index);
                    if (comment.Comment.Length == 0)
                    {
                        edit.Remove(target, "/Contents");
                    }
                    else
                    {
                        edit.Set(target, "/Contents", edit.NewText(Limit(comment.Comment)));
                    }

                    edit.Set(target, "/M", edit.NewText(date));
                    break;
                case RemoveAnnotation removal:
                    Remove(edit, page, removal.PageIndex, removal.Index);
                    break;
                case SetAnnotationColor recolor:
                    Recolor(edit, page, geometry(recolor.PageIndex), recolor, date);
                    break;
                default:
                    throw new ArgumentException($"Unknown annotation change {change.GetType().Name}.", nameof(edits));
            }
        }

        return edit.Save();
    }

    private static QpdfObject TextMarkup(QpdfEdit edit, QpdfObject page, PageGeometry geometry, AddTextMarkup markup, string date)
    {
        string subtype = markup.Kind switch
        {
            AnnotationKind.Highlight => "/Highlight",
            AnnotationKind.Underline => "/Underline",
            AnnotationKind.StrikeOut => "/StrikeOut",
            AnnotationKind.Squiggly => "/Squiggly",
            _ => throw new ArgumentException($"{markup.Kind} is not a kind of text markup.", nameof(markup)),
        };

        PageRect[] lines = [.. markup.Lines.Where(r => double.IsFinite(r.Left + r.Top + r.Right + r.Bottom) && r.Right > r.Left && r.Bottom > r.Top)];
        if (lines.Length == 0 || lines.Length > MaxQuads)
        {
            throw new ArgumentException("A highlight, underline or strikethrough needs between 1 and 1,000 lines of text.", nameof(markup));
        }

        // Each line's corners as the reader saw them (upper left, upper right, lower left, lower right),
        // in PDF space. That is the order viewers read /QuadPoints in, whatever the page's rotation.
        Quad[] quads = [.. lines.Select(r => new Quad(
            Point(geometry, r.Left, r.Top), Point(geometry, r.Right, r.Top), Point(geometry, r.Left, r.Bottom), Point(geometry, r.Right, r.Bottom)))];

        AnnotationColor c = markup.Color;
        var bounds = Bounds(quads.SelectMany(q => new[] { q.UpperLeft, q.UpperRight, q.LowerLeft, q.LowerRight }));
        QpdfObject annotation = Annotation(edit, page, subtype, bounds, c, markup.Comment, markup.Author, date);
        QpdfObject quadPoints = edit.NewArray();
        foreach (Quad q in quads)
        {
            foreach (var (x, y) in new[] { q.UpperLeft, q.UpperRight, q.LowerLeft, q.LowerRight })
            {
                edit.Append(quadPoints, edit.NewReal(x));
                edit.Append(quadPoints, edit.NewReal(y));
            }
        }

        edit.Set(annotation, "/QuadPoints", quadPoints);
        SetMarkupAppearance(edit, annotation, markup.Kind, quads, c, bounds);
        return annotation;
    }

    // Draws a highlight, underline, squiggly underline or strikethrough over its lines, in a form
    // whose box is the annotation's rectangle, so it is drawn where it was written.
    private static void SetMarkupAppearance(QpdfEdit edit, QpdfObject annotation, AnnotationKind kind, Quad[] quads, AnnotationColor c, (double Left, double Bottom, double Right, double Top) rect)
    {
        var content = new StringBuilder();
        QpdfObject? resources = null;
        if (kind == AnnotationKind.Highlight)
        {
            content.Append("/GS0 gs ").Append(Rgb(c)).Append(" rg\n");
            foreach (Quad q in quads)
            {
                content.Append($"{Xy(q.UpperLeft)} m {Xy(q.UpperRight)} l {Xy(q.LowerRight)} l {Xy(q.LowerLeft)} l h f\n");
            }

            QpdfObject state = edit.NewDictionary();
            edit.Set(state, "/Type", edit.NewName("/ExtGState"));
            edit.Set(state, "/BM", edit.NewName("/Multiply"));
            edit.Set(state, "/CA", edit.NewInteger(1));
            edit.Set(state, "/ca", edit.NewInteger(1));
            QpdfObject states = edit.NewDictionary();
            edit.Set(states, "/GS0", state);
            resources = edit.NewDictionary();
            edit.Set(resources.Value, "/ExtGState", states);
        }
        else
        {
            content.Append(Rgb(c)).Append(" RG 0 J 0 j\n");
            foreach (Quad q in quads)
            {
                double height = Length(Minus(q.UpperLeft, q.LowerLeft));
                content.Append(Number(Math.Max(0.5, height * 0.07))).Append(" w\n");
                if (kind == AnnotationKind.Squiggly)
                {
                    content.Append(Squiggle(q, height)).Append(" S\n");
                }
                else
                {
                    // An underline sits just above the bottom of the line's box, which includes the
                    // font's descent; a strikethrough goes through the middle of it.
                    double at = kind == AnnotationKind.Underline ? 0.12 : 0.45;
                    content.Append($"{Xy(Along(q.LowerLeft, q.UpperLeft, at))} m {Xy(Along(q.LowerRight, q.UpperRight, at))} l S\n");
                }
            }
        }

        SetAppearance(edit, annotation, rect, content.ToString(), resources, matrix: null);
    }

    // A comment's new colour: its /C, and its appearance redrawn from its own /QuadPoints or
    // rectangle, which works for comments other applications wrote too.
    private static void Recolor(QpdfEdit edit, QpdfObject page, PageGeometry geometry, SetAnnotationColor recolor, string date)
    {
        QpdfObject target = Markup(edit, page, recolor.PageIndex, recolor.Index);
        AnnotationKind kind = QpdfAnnotations.KindOf(edit.NameValue(edit.Get(target, "/Subtype")) ?? string.Empty);
        var rect = Rect(edit, edit.Get(target, "/Rect"))
            ?? throw new ArgumentException($"Comment {recolor.Index + 1} on page {recolor.PageIndex + 1} has no usable rectangle.", nameof(recolor));
        AnnotationColor c = recolor.Color;
        switch (kind)
        {
            case AnnotationKind.Highlight or AnnotationKind.Underline or AnnotationKind.StrikeOut or AnnotationKind.Squiggly:
                Quad[] quads = QuadsOf(edit, edit.Get(target, "/QuadPoints"));
                if (quads.Length == 0)
                {
                    throw new ArgumentException($"Comment {recolor.Index + 1} on page {recolor.PageIndex + 1} has no lines to redraw.", nameof(recolor));
                }

                SetMarkupAppearance(edit, target, kind, quads, c, rect);
                break;
            case AnnotationKind.Note:
                SetNoteAppearance(edit, target, geometry, c);
                break;
            case AnnotationKind.Rectangle or AnnotationKind.Ellipse:
                SetShapeAppearance(edit, target, kind, rect, ShapeStyle(edit, target, recolor), c);
                break;
            case AnnotationKind.Drawing:
                (double X, double Y)[][] strokes = InkListOf(edit, edit.Get(target, "/InkList"));
                if (strokes.Length == 0)
                {
                    throw new ArgumentException($"Comment {recolor.Index + 1} on page {recolor.PageIndex + 1} has no strokes to redraw.", nameof(recolor));
                }

                SetInkAppearance(edit, target, strokes, BorderWidth(edit, target), c, rect);
                break;
            default:
                throw new ArgumentException("Only highlights, underlines, strikethroughs, notes, rectangles, ellipses and drawings can change colour here.", nameof(recolor));
        }

        edit.Set(target, "/C", NumberArray(edit, Unit(c.R), Unit(c.G), Unit(c.B)));
        edit.Set(target, "/M", edit.NewText(date));
    }

    // /QuadPoints as quads: each eight numbers are the upper-left, upper-right, lower-left and
    // lower-right corners, the order viewers read them in.
    private static Quad[] QuadsOf(QpdfEdit edit, QpdfObject value)
    {
        if (!edit.IsArray(value))
        {
            return [];
        }

        IReadOnlyList<QpdfObject> items = edit.Items(value);
        var quads = new List<Quad>();
        for (int q = 0; q + 8 <= items.Count && quads.Count < MaxQuads; q += 8)
        {
            if (Enumerable.Range(q, 8).Any(i => !edit.IsNumber(items[i])))
            {
                continue;
            }

            double[] n = [.. Enumerable.Range(q, 8).Select(i => edit.NumberValue(items[i]))];
            if (n.All(double.IsFinite))
            {
                quads.Add(new Quad((n[0], n[1]), (n[2], n[3]), (n[4], n[5]), (n[6], n[7])));
            }
        }

        return [.. quads];
    }

    private static QpdfObject Note(QpdfEdit edit, QpdfObject page, PageGeometry geometry, AddNote note, string date)
    {
        if (!double.IsFinite(note.X) || !double.IsFinite(note.Y))
        {
            throw new ArgumentException("A note needs a place on the page.", nameof(note));
        }

        // The icon stays on the page, and upright as the reader sees the page.
        PageSize shown = geometry.DisplaySize;
        double x = Math.Clamp(note.X, 0, Math.Max(0, shown.Width - NoteSize));
        double y = Math.Clamp(note.Y, 0, Math.Max(0, shown.Height - NoteSize));
        var (left, bottom, right, top) = geometry.ToPage(new PageRect(x, y, x + NoteSize, y + NoteSize));
        var bounds = (left, bottom, right, top);

        QpdfObject annotation = Annotation(edit, page, "/Text", bounds, note.Color, note.Comment, note.Author, date);
        edit.Set(annotation, "/Name", edit.NewName("/Note"));
        edit.Set(annotation, "/Open", edit.NewBoolean(false));
        SetNoteAppearance(edit, annotation, geometry, note.Color);
        return annotation;
    }

    // The note icon, drawn in a 20-point box turned back against the page's rotation. The box is fitted
    // to the annotation's rectangle, so a note another application made larger is drawn larger.
    private static void SetNoteAppearance(QpdfEdit edit, QpdfObject annotation, PageGeometry geometry, AnnotationColor color)
    {
        string icon =
            $"0.2 0.2 0.2 RG 1 w {Rgb(color)} rg\n" +
            "1.5 1.5 17 17 re B\n" +
            "4.5 14 m 15.5 14 l S\n" +
            "4.5 10 m 15.5 10 l S\n" +
            "4.5 6 m 12 6 l S\n";
        int turns = ((geometry.QuarterTurns % 4) + 4) % 4;
        double[] matrix = turns switch
        {
            1 => [0, 1, -1, 0, 0, 0],
            2 => [-1, 0, 0, -1, 0, 0],
            3 => [0, -1, 1, 0, 0, 0],
            _ => [1, 0, 0, 1, 0, 0],
        };

        SetAppearance(edit, annotation, (0, 0, NoteSize, NoteSize), icon, resources: null, matrix);
    }

    private static QpdfObject Shape(QpdfEdit edit, QpdfObject page, PageGeometry geometry, AddShape shape, string date)
    {
        string subtype = shape.Kind switch
        {
            AnnotationKind.Rectangle => "/Square",
            AnnotationKind.Ellipse => "/Circle",
            _ => throw new ArgumentException($"{shape.Kind} is not a rectangle or an ellipse.", nameof(shape)),
        };

        double width = LineWidth(shape.Width);
        PageRect b = shape.Bounds;
        if (!double.IsFinite(b.Left + b.Top + b.Right + b.Bottom))
        {
            throw new ArgumentException("A rectangle or an ellipse needs a place on the page.", nameof(shape));
        }

        // Kept on the page as shown, and larger than its own line.
        PageSize shown = geometry.DisplaySize;
        double left = Math.Clamp(Math.Min(b.Left, b.Right), 0, shown.Width), right = Math.Clamp(Math.Max(b.Left, b.Right), 0, shown.Width);
        double top = Math.Clamp(Math.Min(b.Top, b.Bottom), 0, shown.Height), bottom = Math.Clamp(Math.Max(b.Top, b.Bottom), 0, shown.Height);
        if (right - left < width + 1 || bottom - top < width + 1)
        {
            throw new ArgumentException("A rectangle or an ellipse needs to be larger than its line.", nameof(shape));
        }

        var bounds = geometry.ToPage(new PageRect(left, top, right, bottom));
        QpdfObject annotation = Annotation(edit, page, subtype, bounds, shape.Color, shape.Comment, shape.Author, date);
        edit.Set(annotation, "/BS", BorderStyle(edit, width));
        SetShapeAppearance(edit, annotation, shape.Kind, bounds, new ShapeLine(width, null, null, (0, 0, 0, 0)), shape.Color);
        return annotation;
    }

    private static QpdfObject Ink(QpdfEdit edit, QpdfObject page, PageGeometry geometry, AddInk ink, string date)
    {
        double width = LineWidth(ink.Width);
        int total = ink.Strokes.Sum(s => s.Count);
        if (total == 0 || total > AddInk.MaxPoints)
        {
            throw new ArgumentException("A drawing needs between 1 and 10,000 points.", nameof(ink));
        }

        // Each point kept on the page as shown, then turned into PDF space.
        PageSize shown = geometry.DisplaySize;
        (double X, double Y)[][] strokes = [.. ink.Strokes
            .Select(s => s.Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y))
                .Select(p => geometry.ToPage(Math.Clamp(p.X, 0, shown.Width), Math.Clamp(p.Y, 0, shown.Height)))
                .ToArray())
            .Where(s => s.Length > 0)];
        if (strokes.Length == 0)
        {
            throw new ArgumentException("A drawing needs a place on the page.", nameof(ink));
        }

        // The rectangle holds every stroke with its line's width around it.
        var inner = Bounds(strokes.SelectMany(s => s));
        double half = width / 2;
        var bounds = (inner.Left - half, inner.Bottom - half, inner.Right + half, inner.Top + half);
        QpdfObject annotation = Annotation(edit, page, "/Ink", bounds, ink.Color, ink.Comment, ink.Author, date);
        QpdfObject list = edit.NewArray();
        foreach ((double X, double Y)[] stroke in strokes)
        {
            QpdfObject points = edit.NewArray();
            foreach (var (x, y) in stroke)
            {
                edit.Append(points, edit.NewReal(Math.Round(x, 3)));
                edit.Append(points, edit.NewReal(Math.Round(y, 3)));
            }

            edit.Append(list, points);
        }

        edit.Set(annotation, "/InkList", list);
        edit.Set(annotation, "/BS", BorderStyle(edit, width));
        SetInkAppearance(edit, annotation, strokes, width, ink.Color, bounds);
        return annotation;
    }

    private static double LineWidth(double width) =>
        double.IsFinite(width) && width > 0 && width <= AddShape.MaxWidth
            ? width
            : throw new ArgumentException($"A line must be more than 0 and at most {AddShape.MaxWidth} points wide.", nameof(width));

    private static QpdfObject BorderStyle(QpdfEdit edit, double width)
    {
        QpdfObject style = edit.NewDictionary();
        edit.Set(style, "/Type", edit.NewName("/Border"));
        edit.Set(style, "/W", edit.NewReal(Math.Round(width, 3)));
        edit.Set(style, "/S", edit.NewName("/S"));
        return style;
    }

    // How a rectangle or an ellipse is outlined: its line's width and dashes, its fill (/IC), and the
    // space between its rectangle and the shape (/RD). Read from the annotation, so one another
    // application wrote keeps its look when only its colour changes.
    private readonly record struct ShapeLine(double Width, double[]? Dashes, AnnotationColor? Fill, (double Left, double Bottom, double Right, double Top) Inset);

    private static ShapeLine ShapeStyle(QpdfEdit edit, QpdfObject target, SetAnnotationColor recolor)
    {
        QpdfObject effect = edit.Get(target, "/BE");
        if (edit.IsDictionary(effect) && edit.NameValue(edit.Get(effect, "/S")) == "/C")
        {
            throw new ArgumentException($"Comment {recolor.Index + 1} on page {recolor.PageIndex + 1} has a cloud border, which cannot be redrawn here.", nameof(recolor));
        }

        double[]? dashes = null;
        QpdfObject style = edit.Get(target, "/BS");
        if (edit.IsDictionary(style) && edit.NameValue(edit.Get(style, "/S")) == "/D")
        {
            QpdfObject pattern = edit.Get(style, "/D");
            dashes = edit.IsArray(pattern) && edit.Items(pattern).All(edit.IsNumber)
                ? [.. edit.Items(pattern).Take(8).Select(edit.NumberValue).Where(d => double.IsFinite(d) && d >= 0 && d <= 1000)]
                : [3];
            if (dashes.Length == 0 || dashes.All(d => d == 0))
            {
                dashes = [3];
            }
        }

        var inset = (0d, 0d, 0d, 0d);
        QpdfObject differences = edit.Get(target, "/RD");
        if (edit.IsArray(differences) && edit.Items(differences) is { Count: 4 } rd && rd.All(edit.IsNumber))
        {
            double[] n = [.. rd.Select(edit.NumberValue)];
            if (n.All(d => double.IsFinite(d) && d >= 0))
            {
                inset = (n[0], n[1], n[2], n[3]);
            }
        }

        return new ShapeLine(BorderWidth(edit, target), dashes, Color(edit, edit.Get(target, "/IC")), inset);
    }

    // A line's width from /BS, or the older /Border array; 1 point when neither gives one (ISO 32000-1 Table 166).
    private static double BorderWidth(QpdfEdit edit, QpdfObject target)
    {
        QpdfObject style = edit.Get(target, "/BS");
        if (edit.IsDictionary(style) && edit.Get(style, "/W") is var width && edit.IsNumber(width) && double.IsFinite(edit.NumberValue(width)))
        {
            return Math.Clamp(edit.NumberValue(width), 0, 100);
        }

        QpdfObject border = edit.Get(target, "/Border");
        if (edit.IsArray(border) && edit.Items(border) is { Count: >= 3 } items && edit.IsNumber(items[2]) && double.IsFinite(edit.NumberValue(items[2])))
        {
            return Math.Clamp(edit.NumberValue(items[2]), 0, 100);
        }

        return 1;
    }

    // A rectangle or an ellipse drawn inside its rectangle: the line runs half its width in from the
    // edge, so all of it is inside. An ellipse is four Bezier curves (the usual 0.5523 approximation).
    private static void SetShapeAppearance(QpdfEdit edit, QpdfObject annotation, AnnotationKind kind, (double Left, double Bottom, double Right, double Top) rect, ShapeLine line, AnnotationColor c)
    {
        double half = line.Width / 2;
        double left = rect.Left + line.Inset.Left + half, bottom = rect.Bottom + line.Inset.Bottom + half;
        double right = rect.Right - line.Inset.Right - half, top = rect.Top - line.Inset.Top - half;
        if (right < left)
        {
            (left, right) = ((left + right) / 2, (left + right) / 2);
        }

        if (top < bottom)
        {
            (bottom, top) = ((bottom + top) / 2, (bottom + top) / 2);
        }

        var content = new StringBuilder();
        content.Append(Rgb(c)).Append(" RG ").Append(Number(line.Width)).Append(" w 0 J 0 j\n");
        if (line.Dashes is { } dashes)
        {
            content.Append('[').Append(string.Join(' ', dashes.Select(Number))).Append("] 0 d\n");
        }

        if (line.Fill is AnnotationColor fill)
        {
            content.Append(Rgb(fill)).Append(" rg\n");
        }

        if (kind == AnnotationKind.Rectangle)
        {
            content.Append($"{Number(left)} {Number(bottom)} {Number(right - left)} {Number(top - bottom)} re\n");
        }
        else
        {
            const double K = 0.5522847498;
            double cx = (left + right) / 2, cy = (bottom + top) / 2, rx = (right - left) / 2, ry = (top - bottom) / 2;
            double kx = rx * K, ky = ry * K;
            content.Append($"{Xy((cx + rx, cy))} m\n");
            content.Append($"{Xy((cx + rx, cy + ky))} {Xy((cx + kx, cy + ry))} {Xy((cx, cy + ry))} c\n");
            content.Append($"{Xy((cx - kx, cy + ry))} {Xy((cx - rx, cy + ky))} {Xy((cx - rx, cy))} c\n");
            content.Append($"{Xy((cx - rx, cy - ky))} {Xy((cx - kx, cy - ry))} {Xy((cx, cy - ry))} c\n");
            content.Append($"{Xy((cx + kx, cy - ry))} {Xy((cx + rx, cy - ky))} {Xy((cx + rx, cy))} c h\n");
        }

        content.Append(line.Fill is null ? "S\n" : (line.Width > 0 ? "B\n" : "f\n"));
        SetAppearance(edit, annotation, rect, content.ToString(), resources: null, matrix: null);
    }

    // A drawing's strokes, each a line through its points with round ends and corners, so a single
    // point is drawn as a dot.
    private static void SetInkAppearance(QpdfEdit edit, QpdfObject annotation, (double X, double Y)[][] strokes, double width, AnnotationColor c, (double Left, double Bottom, double Right, double Top) rect)
    {
        var content = new StringBuilder();
        content.Append(Rgb(c)).Append(" RG ").Append(Number(width)).Append(" w 1 J 1 j\n");
        foreach ((double X, double Y)[] stroke in strokes)
        {
            content.Append(Xy(stroke[0])).Append(" m");
            foreach (var point in stroke.Length == 1 ? stroke : stroke.Skip(1))
            {
                content.Append(' ').Append(Xy(point)).Append(" l");
            }

            content.Append(" S\n");
        }

        SetAppearance(edit, annotation, rect, content.ToString(), resources: null, matrix: null);
    }

    // /InkList as strokes of points: each inner array holds x and y pairs, in PDF space.
    private static (double X, double Y)[][] InkListOf(QpdfEdit edit, QpdfObject value)
    {
        if (!edit.IsArray(value))
        {
            return [];
        }

        var strokes = new List<(double X, double Y)[]>();
        int total = 0;
        foreach (QpdfObject path in edit.Items(value))
        {
            if (!edit.IsArray(path) || total >= AddInk.MaxPoints)
            {
                continue;
            }

            IReadOnlyList<QpdfObject> items = edit.Items(path);
            var points = new List<(double X, double Y)>();
            for (int i = 0; i + 2 <= items.Count && total < AddInk.MaxPoints; i += 2)
            {
                if (!edit.IsNumber(items[i]) || !edit.IsNumber(items[i + 1]))
                {
                    continue;
                }

                double x = edit.NumberValue(items[i]), y = edit.NumberValue(items[i + 1]);
                if (double.IsFinite(x) && double.IsFinite(y))
                {
                    points.Add((x, y));
                    total++;
                }
            }

            if (points.Count > 0)
            {
                strokes.Add([.. points]);
            }
        }

        return [.. strokes];
    }

    // The entries every annotation written here has.
    private static QpdfObject Annotation(QpdfEdit edit, QpdfObject page, string subtype, (double Left, double Bottom, double Right, double Top) rect, AnnotationColor color, string comment, string author, string date)
    {
        QpdfObject annotation = edit.NewDictionary();
        edit.Set(annotation, "/Type", edit.NewName("/Annot"));
        edit.Set(annotation, "/Subtype", edit.NewName(subtype));
        edit.Set(annotation, "/Rect", NumberArray(edit, rect.Left, rect.Bottom, rect.Right, rect.Top));
        edit.Set(annotation, "/C", NumberArray(edit, Unit(color.R), Unit(color.G), Unit(color.B)));

        // Printed with the page, like the rest of what the reader sees (ISO 32000-1 Table 165, bit 3).
        edit.Set(annotation, "/F", edit.NewInteger(4));
        edit.Set(annotation, "/P", page);
        edit.Set(annotation, "/NM", edit.NewText(Guid.NewGuid().ToString("D")));
        edit.Set(annotation, "/CreationDate", edit.NewText(date));
        edit.Set(annotation, "/M", edit.NewText(date));
        if (comment.Length > 0)
        {
            edit.Set(annotation, "/Contents", edit.NewText(Limit(comment)));
        }

        // Only a name the reader chose in Preferences; none is guessed (Q16).
        string name = author.Trim();
        if (name.Length > 0)
        {
            edit.Set(annotation, "/T", edit.NewText(name.Length <= AddNote.MaxAuthorLength ? name : name[..AddNote.MaxAuthorLength]));
        }

        return edit.MakeIndirect(annotation);
    }

    private static void SetAppearance(QpdfEdit edit, QpdfObject annotation, (double Left, double Bottom, double Right, double Top) box, string content, QpdfObject? resources, double[]? matrix)
    {
        QpdfObject stream = edit.NewStream(Encoding.ASCII.GetBytes(content));
        QpdfObject dictionary = edit.StreamDictionary(stream);
        edit.Set(dictionary, "/Type", edit.NewName("/XObject"));
        edit.Set(dictionary, "/Subtype", edit.NewName("/Form"));
        edit.Set(dictionary, "/BBox", NumberArray(edit, box.Left, box.Bottom, box.Right, box.Top));
        if (matrix is not null)
        {
            edit.Set(dictionary, "/Matrix", NumberArray(edit, matrix));
        }

        if (resources is QpdfObject r)
        {
            edit.Set(dictionary, "/Resources", r);
        }

        QpdfObject appearance = edit.NewDictionary();
        edit.Set(appearance, "/N", stream);
        edit.Set(annotation, "/AP", appearance);
    }

    // Replaces the page's /Annots with a new array of its own holding the annotation too. A new
    // array, because one array may be shared by several pages.
    private static void Add(QpdfEdit edit, QpdfObject page, QpdfObject annotation)
    {
        QpdfObject updated = edit.NewArray();
        QpdfObject existing = edit.Get(page, "/Annots");
        if (edit.IsArray(existing))
        {
            foreach (QpdfObject item in edit.Items(existing))
            {
                edit.Append(updated, item);
            }
        }

        edit.Append(updated, annotation);
        edit.Set(page, "/Annots", updated);
    }

    private static void Remove(QpdfEdit edit, QpdfObject page, int pageIndex, int index)
    {
        QpdfObject target = Markup(edit, page, pageIndex, index);
        QpdfObject popup = edit.Get(target, "/Popup");
        int popupId = edit.IsDictionary(popup) ? edit.ObjectId(popup) : 0;

        QpdfObject updated = edit.NewArray();
        IReadOnlyList<QpdfObject> items = edit.Items(edit.Get(page, "/Annots"));
        for (int i = 0; i < items.Count; i++)
        {
            if (i != index && (popupId == 0 || edit.ObjectId(items[i]) != popupId))
            {
                edit.Append(updated, items[i]);
            }
        }

        edit.Set(page, "/Annots", updated);
    }

    // The markup annotation at a place in the page's /Annots: links, form fields and pop-ups cannot be changed here.
    private static QpdfObject Markup(QpdfEdit edit, QpdfObject page, int pageIndex, int index)
    {
        QpdfObject annots = edit.Get(page, "/Annots");
        IReadOnlyList<QpdfObject> items = edit.IsArray(annots) ? edit.Items(annots) : [];
        if (index < 0 || index >= items.Count || !edit.IsDictionary(items[index])
            || edit.NameValue(edit.Get(items[index], "/Subtype")) is not string subtype || !IsMarkup(subtype))
        {
            throw new ArgumentException($"Page {pageIndex + 1} has no comment at place {index + 1}.", nameof(index));
        }

        return items[index];
    }

    private static string Squiggle(Quad q, double height)
    {
        (double X, double Y) along = Minus(q.LowerRight, q.LowerLeft);
        double length = Length(along);
        (double X, double Y) unit = length > 0 ? (along.X / length, along.Y / length) : (1, 0);
        (double X, double Y) up = Minus(q.UpperLeft, q.LowerLeft);
        double upLength = Length(up);
        (double X, double Y) upUnit = upLength > 0 ? (up.X / upLength, up.Y / upLength) : (0, 1);
        double step = Math.Max(1, height / 6), amplitude = height / 14, baseline = height * 0.08;
        var path = new StringBuilder();
        int steps = Math.Min(10_000, (int)Math.Ceiling(length / step));
        for (int s = 0; s <= steps; s++)
        {
            double d = Math.Min(length, s * step);
            double offset = baseline + (s % 2 == 0 ? 0 : amplitude);
            var p = (q.LowerLeft.X + (unit.X * d) + (upUnit.X * offset), q.LowerLeft.Y + (unit.Y * d) + (upUnit.Y * offset));
            path.Append(Xy(p)).Append(s == 0 ? " m " : " l ");
        }

        return path.ToString().TrimEnd();
    }

    private readonly record struct Quad((double X, double Y) UpperLeft, (double X, double Y) UpperRight, (double X, double Y) LowerLeft, (double X, double Y) LowerRight);

    private static (double X, double Y) Point(PageGeometry geometry, double x, double y) => geometry.ToPage(x, y);

    private static (double X, double Y) Minus((double X, double Y) a, (double X, double Y) b) => (a.X - b.X, a.Y - b.Y);

    private static double Length((double X, double Y) v) => Math.Sqrt((v.X * v.X) + (v.Y * v.Y));

    private static (double X, double Y) Along((double X, double Y) from, (double X, double Y) to, double t) =>
        (from.X + ((to.X - from.X) * t), from.Y + ((to.Y - from.Y) * t));

    private static (double Left, double Bottom, double Right, double Top) Bounds(IEnumerable<(double X, double Y)> points)
    {
        (double X, double Y)[] all = [.. points];
        return (all.Min(p => p.X), all.Min(p => p.Y), all.Max(p => p.X), all.Max(p => p.Y));
    }

    private static string Number(double value) => Math.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture);

    private static string Xy((double X, double Y) p) => $"{Number(p.X)} {Number(p.Y)}";

    private static string Rgb(AnnotationColor c) => $"{Number(Unit(c.R))} {Number(Unit(c.G))} {Number(Unit(c.B))}";

    private static double Unit(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private static string Limit(string text) => text.Length <= PageAnnotation.MaxTextLength ? text : text[..PageAnnotation.MaxTextLength];

    private static QpdfObject NumberArray(QpdfEdit edit, params double[] values)
    {
        QpdfObject array = edit.NewArray();
        foreach (double value in values)
        {
            edit.Append(array, edit.NewReal(Math.Round(value, 3)));
        }

        return array;
    }

    private static (double Left, double Bottom, double Right, double Top)? Rect(QpdfEdit edit, QpdfObject value)
    {
        if (!edit.IsArray(value))
        {
            return null;
        }

        IReadOnlyList<QpdfObject> items = edit.Items(value);
        if (items.Count != 4 || items.Any(i => !edit.IsNumber(i)))
        {
            return null;
        }

        double[] n = [.. items.Select(edit.NumberValue)];
        return n.All(double.IsFinite) ? (Math.Min(n[0], n[2]), Math.Min(n[1], n[3]), Math.Max(n[0], n[2]), Math.Max(n[1], n[3])) : null;
    }

    private static IReadOnlyList<(double Left, double Bottom, double Right, double Top)> Quads(QpdfEdit edit, QpdfObject value)
    {
        if (!edit.IsArray(value))
        {
            return [];
        }

        IReadOnlyList<QpdfObject> items = edit.Items(value);
        var quads = new List<(double, double, double, double)>();
        for (int q = 0; q + 8 <= items.Count && quads.Count < MaxQuads; q += 8)
        {
            if (Enumerable.Range(q, 8).Any(i => !edit.IsNumber(items[i])))
            {
                continue;
            }

            double[] n = [.. Enumerable.Range(q, 8).Select(i => edit.NumberValue(items[i]))];
            if (n.All(double.IsFinite))
            {
                double[] xs = [n[0], n[2], n[4], n[6]], ys = [n[1], n[3], n[5], n[7]];
                quads.Add((xs.Min(), ys.Min(), xs.Max(), ys.Max()));
            }
        }

        return quads;
    }

    private static AnnotationColor? Color(QpdfEdit edit, QpdfObject value)
    {
        if (!edit.IsArray(value))
        {
            return null;
        }

        IReadOnlyList<QpdfObject> items = edit.Items(value);
        if (items.Any(i => !edit.IsNumber(i)))
        {
            return null;
        }

        double[] n = [.. items.Select(i => Math.Clamp(edit.NumberValue(i), 0, 1))];
        return n.Length switch
        {
            1 => new AnnotationColor(n[0], n[0], n[0]),
            3 => new AnnotationColor(n[0], n[1], n[2]),
            4 => new AnnotationColor((1 - n[0]) * (1 - n[3]), (1 - n[1]) * (1 - n[3]), (1 - n[2]) * (1 - n[3])),
            _ => null,
        };
    }

    private static string Text(QpdfEdit edit, QpdfObject value)
    {
        if (!edit.IsString(value))
        {
            return string.Empty;
        }

        string text = edit.Text(value);
        return text.Length <= PageAnnotation.MaxTextLength ? text : text[..PageAnnotation.MaxTextLength];
    }
}
