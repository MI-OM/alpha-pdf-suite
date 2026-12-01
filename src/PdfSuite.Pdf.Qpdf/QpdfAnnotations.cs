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
            default:
                throw new ArgumentException("Only highlights, underlines, strikethroughs and notes can change colour here.", nameof(recolor));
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
