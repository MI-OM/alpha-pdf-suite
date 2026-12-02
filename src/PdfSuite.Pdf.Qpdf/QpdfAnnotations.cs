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
    int Flags,
    int ReplyTo = -1,
    string State = "");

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
        "/Redact" => AnnotationKind.Redact,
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

            // Where each indirect annotation is on the page, for replies' /IRT (Q81).
            var places = new Dictionary<int, int>();
            for (int i = 0; i < items.Count; i++)
            {
                if (edit.IsIndirect(items[i]))
                {
                    places.TryAdd(edit.ObjectId(items[i]), i);
                }
            }

            for (int i = 0; i < items.Count && result.Count < PageAnnotation.MaxListed; i++)
            {
                QpdfObject annotation = items[i];
                if (!edit.IsDictionary(annotation) || edit.NameValue(edit.Get(annotation, "/Subtype")) is not string subtype || !IsMarkup(subtype)
                    || Rect(edit, edit.Get(annotation, "/Rect")) is not { } rect)
                {
                    continue;
                }

                QpdfObject inReplyTo = edit.Get(annotation, "/IRT");
                int replyTo = edit.IsIndirect(inReplyTo) && places.TryGetValue(edit.ObjectId(inReplyTo), out int parent) && parent != i ? parent : -1;
                QpdfObject state = edit.Get(annotation, "/State");
                string stateText = replyTo >= 0 && edit.IsString(state) ? Text(edit, state) : string.Empty;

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
                    edit.IsNumber(edit.Get(annotation, "/F")) ? (int)edit.NumberValue(edit.Get(annotation, "/F")) : 0,
                    replyTo,
                    stateText));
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
    /// <param name="fonts">The standard fonts' widths, to lay out text boxes and stamps; needed only for edits that draw text.</param>
    public static byte[] Apply(PageSource source, IReadOnlyList<AnnotationEdit> edits, Func<int, PageGeometry> geometry, DateTimeOffset now, AnnotationFonts? fonts = null)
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
                case AddTextBox box:
                    QpdfObject textBox = TextBox(edit, page, geometry(change.PageIndex), box, FontsFor(fonts).Regular, date);
                    if (box.Pointer is PagePoint pointer)
                    {
                        if (!double.IsFinite(pointer.X) || !double.IsFinite(pointer.Y))
                        {
                            throw new ArgumentException("A callout needs a point on the page.", nameof(edits));
                        }

                        PageSize shown = geometry(change.PageIndex).DisplaySize;
                        MakeCallout(edit, textBox, geometry(change.PageIndex).ToPage(Math.Clamp(pointer.X, 0, shown.Width), Math.Clamp(pointer.Y, 0, shown.Height)));
                    }

                    Add(edit, page, textBox);
                    break;
                case AddStamp stamp:
                    Add(edit, page, Stamp(edit, page, geometry(change.PageIndex), stamp, FontsFor(fonts).Bold, date));
                    break;
                case AddSignature signature:
                    Add(edit, page, Signature(edit, page, geometry(change.PageIndex), signature, fonts, date));
                    break;
                case AddLine line:
                    Add(edit, page, Line(edit, page, geometry(change.PageIndex), line, date));
                    break;
                case AddReply reply:
                    Add(edit, page, Reply(edit, page, reply.PageIndex, reply.Index, reply.Text, null, reply.Author, date));
                    break;
                case SetReviewState review:
                    Add(edit, page, Reply(edit, page, review.PageIndex, review.Index, $"{review.State} set by {(review.Author.Length > 0 ? review.Author : "a reviewer")}", review.State, review.Author, date));
                    break;
                case AddPicture picture:
                    Add(edit, page, PictureStamp(edit, page, geometry(change.PageIndex), picture, date));
                    break;
                case AddRedactionMark mark:
                    Add(edit, page, RedactionMark(edit, page, geometry(change.PageIndex), mark, date));
                    break;
                case SetAnnotationComment comment:
                    QpdfObject target = Markup(edit, page, comment.PageIndex, comment.Index);

                    // A text box shows its text, so it is drawn again with the new one.
                    if (edit.NameValue(edit.Get(target, "/Subtype")) == "/FreeText")
                    {
                        RedrawTextBox(edit, target, geometry(comment.PageIndex), comment, FontsFor(fonts).Regular);
                    }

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
                case MoveAnnotation move:
                    Move(edit, page, geometry(move.PageIndex), move, date);
                    break;
                case ResizeAnnotation resize:
                    Resize(edit, page, geometry(resize.PageIndex), resize, fonts, date);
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
                SetShapeAppearance(edit, target, kind, rect, ShapeStyle(edit, target, recolor.PageIndex, recolor.Index), c);
                break;
            case AnnotationKind.Drawing:
                (double X, double Y)[][] strokes = InkListOf(edit, edit.Get(target, "/InkList"));
                if (strokes.Length == 0)
                {
                    throw new ArgumentException($"Comment {recolor.Index + 1} on page {recolor.PageIndex + 1} has no strokes to redraw.", nameof(recolor));
                }

                SetInkAppearance(edit, target, strokes, BorderWidth(edit, target), c, rect);
                break;
            case AnnotationKind.Line when LineEnds(edit, target) is var (from, to, arrow):
                SetLineAppearance(edit, target, from, to, BorderWidth(edit, target), arrow, c);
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
        SetAppearance(edit, annotation, (0, 0, NoteSize, NoteSize), icon, resources: null, RotationMatrix(geometry));
    }

    // Turns a form drawn as the reader sees the page back against the page's rotation.
    private static double[] RotationMatrix(PageGeometry geometry) => (((geometry.QuarterTurns % 4) + 4) % 4) switch
    {
        1 => [0, 1, -1, 0, 0, 0],
        2 => [-1, 0, 0, -1, 0, 0],
        3 => [0, -1, 1, 0, 0, 0],
        _ => [1, 0, 0, 1, 0, 0],
    };

    // A picture placed on the page (Q78): a stamp whose appearance is the picture, fitted to the page.
    private static QpdfObject PictureStamp(QpdfEdit edit, QpdfObject page, PageGeometry geometry, AddPicture add, string date)
    {
        PlacedPicture picture = add.Picture;
        if (!picture.IsValid || !double.IsFinite(add.X) || !double.IsFinite(add.Y) || !double.IsFinite(add.Width) || add.Width < AddPicture.MinWidth)
        {
            throw new ArgumentException("A picture needs a place on the page, a width, and pixels that hold together.", nameof(add));
        }

        PageSize shown = geometry.DisplaySize;
        double width = Math.Min(add.Width, shown.Width), height = width * picture.Height / picture.Width;
        if (height > shown.Height)
        {
            height = shown.Height;
            width = height * picture.Width / picture.Height;
        }

        double x = Math.Clamp(add.X, 0, Math.Max(0, shown.Width - width)), y = Math.Clamp(add.Y, 0, Math.Max(0, shown.Height - height));
        var bounds = geometry.ToPage(new PageRect(x, y, x + width, y + height));
        QpdfObject annotation = Annotation(edit, page, "/Stamp", bounds, new AnnotationColor(0, 0, 0), AddPicture.Comment, add.Author, date);
        edit.Set(annotation, "/Name", edit.NewName("/Image"));
        QpdfObject pictures = edit.NewDictionary();
        edit.Set(pictures, "/FiyPicture", PictureObject(edit, picture));
        QpdfObject resources = edit.NewDictionary();
        edit.Set(resources, "/XObject", pictures);
        SetAppearance(edit, annotation, (0, 0, width, height), $"q {Number(width)} 0 0 {Number(height)} 0 0 cm /FiyPicture Do Q", resources, RotationMatrix(geometry));
        return annotation;
    }

    // An image XObject of RGB samples with a soft mask of its opacity; qpdf compresses both when it
    // writes the file (Q77).
    private static QpdfObject PictureObject(QpdfEdit edit, PlacedPicture picture)
    {
        QpdfObject mask = edit.MakeIndirect(edit.NewStream(picture.Alpha));
        QpdfObject maskDictionary = edit.StreamDictionary(mask);
        edit.Set(maskDictionary, "/Type", edit.NewName("/XObject"));
        edit.Set(maskDictionary, "/Subtype", edit.NewName("/Image"));
        edit.Set(maskDictionary, "/Width", edit.NewInteger(picture.Width));
        edit.Set(maskDictionary, "/Height", edit.NewInteger(picture.Height));
        edit.Set(maskDictionary, "/ColorSpace", edit.NewName("/DeviceGray"));
        edit.Set(maskDictionary, "/BitsPerComponent", edit.NewInteger(8));

        QpdfObject image = edit.MakeIndirect(edit.NewStream(picture.Rgb));
        QpdfObject dictionary = edit.StreamDictionary(image);
        edit.Set(dictionary, "/Type", edit.NewName("/XObject"));
        edit.Set(dictionary, "/Subtype", edit.NewName("/Image"));
        edit.Set(dictionary, "/Width", edit.NewInteger(picture.Width));
        edit.Set(dictionary, "/Height", edit.NewInteger(picture.Height));
        edit.Set(dictionary, "/ColorSpace", edit.NewName("/DeviceRGB"));
        edit.Set(dictionary, "/BitsPerComponent", edit.NewInteger(8));
        edit.Set(dictionary, "/SMask", mask);
        edit.Set(dictionary, "/Interpolate", edit.NewBoolean(true));
        return image;
    }

    // A line or an arrow (Q80): /Line from one end to the other, an open arrowhead at the second end
    // for an arrow, with an appearance drawn in page space.
    private static QpdfObject Line(QpdfEdit edit, QpdfObject page, PageGeometry geometry, AddLine line, string date)
    {
        double width = LineWidth(line.Width);
        PageSize shown = geometry.DisplaySize;
        (double X, double Y) Kept(PagePoint p) => (Math.Clamp(p.X, 0, shown.Width), Math.Clamp(p.Y, 0, shown.Height));
        if (!double.IsFinite(line.From.X + line.From.Y + line.To.X + line.To.Y))
        {
            throw new ArgumentException("A line needs two ends on the page.", nameof(line));
        }

        var (fx, fy) = Kept(line.From);
        var (tx, ty) = Kept(line.To);
        if (Math.Sqrt(((tx - fx) * (tx - fx)) + ((ty - fy) * (ty - fy))) < AddLine.MinLength)
        {
            throw new ArgumentException($"A line needs to be at least {AddLine.MinLength} points long.", nameof(line));
        }

        (double X, double Y) from = geometry.ToPage(fx, fy), to = geometry.ToPage(tx, ty);
        double reach = ArrowLength(width) + width;
        var bounds = (Math.Min(from.X, to.X) - reach, Math.Min(from.Y, to.Y) - reach, Math.Max(from.X, to.X) + reach, Math.Max(from.Y, to.Y) + reach);
        QpdfObject annotation = Annotation(edit, page, "/Line", bounds, line.Color, line.Comment, line.Author, date);
        edit.Set(annotation, "/L", NumberArray(edit, from.X, from.Y, to.X, to.Y));
        edit.Set(annotation, "/BS", BorderStyle(edit, width));
        if (line.Arrow)
        {
            QpdfObject ends = edit.NewArray();
            edit.Append(ends, edit.NewName("/None"));
            edit.Append(ends, edit.NewName("/OpenArrow"));
            edit.Set(annotation, "/LE", ends);
        }

        SetLineAppearance(edit, annotation, from, to, width, line.Arrow, line.Color);
        return annotation;
    }

    private static double ArrowLength(double width) => Math.Max(8, width * 4);

    // A line's ends from /L, and whether it ends in an arrow (/LE's second end is not /None).
    private static ((double X, double Y) From, (double X, double Y) To, bool Arrow)? LineEnds(QpdfEdit edit, QpdfObject target)
    {
        QpdfObject ends = edit.Get(target, "/L");
        if (!edit.IsArray(ends) || edit.Items(ends) is not { Count: 4 } numbers || !numbers.All(edit.IsNumber))
        {
            return null;
        }

        QpdfObject styles = edit.Get(target, "/LE");
        bool arrow = edit.IsArray(styles) && edit.Items(styles) is { Count: 2 } pair && edit.NameValue(pair[1]) is string last && last != "/None";
        return ((edit.NumberValue(numbers[0]), edit.NumberValue(numbers[1])), (edit.NumberValue(numbers[2]), edit.NumberValue(numbers[3])), arrow);
    }

    // Drawn in page space over the annotation's rectangle: the line, and the arrowhead's two
    // strokes 30 degrees either side of it at the second end.
    private static void SetLineAppearance(QpdfEdit edit, QpdfObject annotation, (double X, double Y) from, (double X, double Y) to, double width, bool arrow, AnnotationColor color)
    {
        var content = new StringBuilder();
        content.Append(Rgb(color)).Append(" RG ").Append(Number(width)).Append(" w 1 J 1 j\n");
        content.Append(Xy(from)).Append(" m ").Append(Xy(to)).Append(" l S\n");
        if (arrow)
        {
            double angle = Math.Atan2(to.Y - from.Y, to.X - from.X), length = ArrowLength(width);
            foreach (double side in new[] { -Math.PI / 6, Math.PI / 6 })
            {
                double a = angle + Math.PI + side;
                content.Append(Xy((to.X + (length * Math.Cos(a)), to.Y + (length * Math.Sin(a))))).Append(" m ").Append(Xy(to)).Append(" l S\n");
            }
        }

        double reach = ArrowLength(width) + width;
        var box = (Math.Min(from.X, to.X) - reach, Math.Min(from.Y, to.Y) - reach, Math.Max(from.X, to.X) + reach, Math.Max(from.Y, to.Y) + reach);
        edit.Set(annotation, "/Rect", NumberArray(edit, box.Item1, box.Item2, box.Item3, box.Item4));
        SetAppearance(edit, annotation, box, content.ToString(), null, null);
    }

    // A text box made a callout (Q80): its rectangle grows to take in a leader line from the middle
    // of its nearest side to the pointed-at spot, with an open arrow there; /RD says where the box is
    // within it, and the new appearance draws the box's own appearance there, then the leader.
    private static void MakeCallout(QpdfEdit edit, QpdfObject annotation, (double X, double Y) pointer)
    {
        var box = Rect(edit, edit.Get(annotation, "/Rect")) ?? throw new ArgumentException("A callout needs its box.", nameof(annotation));
        QpdfObject normal = edit.Get(edit.Get(annotation, "/AP"), "/N");
        if (!edit.IsStream(normal))
        {
            throw new ArgumentException("A callout needs its box's appearance.", nameof(annotation));
        }

        double cx = (box.Left + box.Right) / 2, cy = (box.Bottom + box.Top) / 2;
        (double X, double Y) end = pointer.X < box.Left ? (box.Left, cy) : pointer.X > box.Right ? (box.Right, cy) : pointer.Y > box.Top ? (cx, box.Top) : (cx, box.Bottom);
        double reach = ArrowLength(1) + 1;
        var whole = (Left: Math.Min(box.Left, pointer.X - reach), Bottom: Math.Min(box.Bottom, pointer.Y - reach), Right: Math.Max(box.Right, pointer.X + reach), Top: Math.Max(box.Top, pointer.Y + reach));

        // Where the box's own appearance lands: its BBox through its Matrix, onto the box.
        QpdfObject form = edit.StreamDictionary(normal);
        double[] bbox = Numbers(edit, edit.Get(form, "/BBox"), 4) ?? [0, 0, box.Right - box.Left, box.Top - box.Bottom];
        double[] m = Numbers(edit, edit.Get(form, "/Matrix"), 6) ?? [1, 0, 0, 1, 0, 0];
        (double X, double Y)[] corners = [.. new[] { (bbox[0], bbox[1]), (bbox[2], bbox[1]), (bbox[0], bbox[3]), (bbox[2], bbox[3]) }
            .Select(p => ((m[0] * p.Item1) + (m[2] * p.Item2) + m[4], (m[1] * p.Item1) + (m[3] * p.Item2) + m[5]))];
        double fx0 = corners.Min(p => p.X), fy0 = corners.Min(p => p.Y), fx1 = corners.Max(p => p.X), fy1 = corners.Max(p => p.Y);
        double a = (box.Right - box.Left) / Math.Max(1e-6, fx1 - fx0), d = (box.Top - box.Bottom) / Math.Max(1e-6, fy1 - fy0);
        double e = box.Left - (fx0 * a), f = box.Bottom - (fy0 * d);

        AnnotationColor color = Color(edit, edit.Get(annotation, "/C")) ?? new AnnotationColor(0, 0, 0);
        var content = new StringBuilder();
        content.Append(CultureInfo.InvariantCulture, $"q {Number(a)} 0 0 {Number(d)} {Number(e)} {Number(f)} cm /FiyBox Do Q\n");
        content.Append(Rgb(color)).Append(" RG 1 w 1 J 1 j\n").Append(Xy(end)).Append(" m ").Append(Xy(pointer)).Append(" l S\n");
        double angle = Math.Atan2(pointer.Y - end.Y, pointer.X - end.X), length = ArrowLength(1);
        foreach (double side in new[] { -Math.PI / 6, Math.PI / 6 })
        {
            double turned = angle + Math.PI + side;
            content.Append(Xy((pointer.X + (length * Math.Cos(turned)), pointer.Y + (length * Math.Sin(turned))))).Append(" m ").Append(Xy(pointer)).Append(" l S\n");
        }

        QpdfObject forms = edit.NewDictionary();
        edit.Set(forms, "/FiyBox", normal);
        QpdfObject resources = edit.NewDictionary();
        edit.Set(resources, "/XObject", forms);
        edit.Set(annotation, "/Rect", NumberArray(edit, whole.Left, whole.Bottom, whole.Right, whole.Top));
        edit.Set(annotation, "/RD", NumberArray(edit, box.Left - whole.Left, box.Bottom - whole.Bottom, whole.Right - box.Right, whole.Top - box.Top));
        edit.Set(annotation, "/IT", edit.NewName("/FreeTextCallout"));
        edit.Set(annotation, "/CL", NumberArray(edit, pointer.X, pointer.Y, end.X, end.Y));
        edit.Set(annotation, "/LE", edit.NewName("/OpenArrow"));
        SetAppearance(edit, annotation, (whole.Left, whole.Bottom, whole.Right, whole.Top), content.ToString(), resources, null);
    }

    // A callout made by fiypdf back to its plain box (its rectangle less /RD), the pointed-at spot
    // returned; null for anything else, including callouts made elsewhere without /RD.
    private static (double X, double Y)? UnwrapCallout(QpdfEdit edit, QpdfObject annotation)
    {
        if (!edit.IsName(edit.Get(annotation, "/IT"), "/FreeTextCallout") || Numbers(edit, edit.Get(annotation, "/CL"), 4) is not double[] leader
            || Numbers(edit, edit.Get(annotation, "/RD"), 4) is not double[] rd || Rect(edit, edit.Get(annotation, "/Rect")) is not { } whole)
        {
            return null;
        }

        edit.Set(annotation, "/Rect", NumberArray(edit, whole.Left + rd[0], whole.Bottom + rd[1], whole.Right - rd[2], whole.Top - rd[3]));
        foreach (string key in new[] { "/RD", "/IT", "/CL", "/LE" })
        {
            edit.Remove(annotation, key);
        }

        return (leader[0], leader[1]);
    }

    // An array of at least so many numbers, or null.
    private static double[]? Numbers(QpdfEdit edit, QpdfObject value, int count)
    {
        if (!edit.IsArray(value) || edit.Items(value) is not { } items || items.Count < count || !items.Take(count).All(edit.IsNumber))
        {
            return null;
        }

        return [.. items.Take(count).Select(edit.NumberValue)];
    }

    // A redaction mark (Q75): /Redact over the area, black once applied (/IC), not printed, with an
    // appearance that stays inside its rectangle, so applying the mark's black fill covers it all.
    private static QpdfObject RedactionMark(QpdfEdit edit, QpdfObject page, PageGeometry geometry, AddRedactionMark mark, string date)
    {
        PageSize shown = geometry.DisplaySize;
        PageRect b = mark.Bounds;
        double left = Math.Clamp(Math.Min(b.Left, b.Right), 0, shown.Width), right = Math.Clamp(Math.Max(b.Left, b.Right), 0, shown.Width);
        double top = Math.Clamp(Math.Min(b.Top, b.Bottom), 0, shown.Height), bottom = Math.Clamp(Math.Max(b.Top, b.Bottom), 0, shown.Height);
        if (!double.IsFinite(left + top + right + bottom) || right - left < 1 || bottom - top < 1)
        {
            throw new ArgumentException("A redaction mark needs an area on the page.", nameof(mark));
        }

        var bounds = geometry.ToPage(new PageRect(left, top, right, bottom));
        QpdfObject annotation = Annotation(edit, page, "/Redact", bounds, RedactionOutline, string.Empty, mark.Author, date);
        edit.Set(annotation, "/F", edit.NewInteger(0));
        edit.Set(annotation, "/IC", NumberArray(edit, 0, 0, 0));
        edit.Set(annotation, "/OC", NumberArray(edit, Unit(RedactionOutline.R), Unit(RedactionOutline.G), Unit(RedactionOutline.B)));
        SetRedactionAppearance(edit, annotation, bounds);
        return annotation;
    }

    private static readonly AnnotationColor RedactionOutline = new(0.77, 0.12, 0.12);

    private static void SetRedactionAppearance(QpdfEdit edit, QpdfObject annotation, (double Left, double Bottom, double Right, double Top) bounds)
    {
        double width = bounds.Right - bounds.Left, height = bounds.Top - bounds.Bottom;
        double line = Math.Min(2, Math.Min(width, height) / 4), half = line / 2;
        string content = $"q /FiyMark gs 0.82 0.1 0.1 rg {Number(bounds.Left)} {Number(bounds.Bottom)} {Number(width)} {Number(height)} re f Q\n"
            + $"q {Rgb(RedactionOutline)} RG {Number(line)} w {Number(bounds.Left + half)} {Number(bounds.Bottom + half)} {Number(width - line)} {Number(height - line)} re S Q\n";
        QpdfObject state = edit.NewDictionary();
        edit.Set(state, "/Type", edit.NewName("/ExtGState"));
        edit.Set(state, "/ca", edit.NewReal(0.25));
        QpdfObject states = edit.NewDictionary();
        edit.Set(states, "/FiyMark", state);
        QpdfObject resources = edit.NewDictionary();
        edit.Set(resources, "/ExtGState", states);
        SetAppearance(edit, annotation, bounds, content, resources, null);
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

    private static ShapeLine ShapeStyle(QpdfEdit edit, QpdfObject target, int pageIndex, int index)
    {
        QpdfObject effect = edit.Get(target, "/BE");
        if (edit.IsDictionary(effect) && edit.NameValue(edit.Get(effect, "/S")) == "/C")
        {
            throw new ArgumentException($"Comment {index + 1} on page {pageIndex + 1} has a cloud border, which cannot be redrawn here.", nameof(target));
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

    // Moves a comment's rectangle and every position it holds by the same amount in PDF space, so
    // its appearance, drawn in its rectangle, moves with it. Kept within the page's box; a pop-up
    // moves with its comment.
    private static void Move(QpdfEdit edit, QpdfObject page, PageGeometry geometry, MoveAnnotation move, string date)
    {
        if (!double.IsFinite(move.Dx) || !double.IsFinite(move.Dy) || Math.Abs(move.Dx) > 14_400 || Math.Abs(move.Dy) > 14_400)
        {
            throw new ArgumentException("A comment needs a distance to move by.", nameof(move));
        }

        QpdfObject target = Markup(edit, page, move.PageIndex, move.Index);
        AnnotationKind kind = KindOf(edit.NameValue(edit.Get(target, "/Subtype")) ?? string.Empty);
        if (!MoveAnnotation.CanMove(kind))
        {
            throw new ArgumentException("Highlights, underlines and strikethroughs mark text, so they cannot be moved.", nameof(move));
        }

        var rect = Rect(edit, edit.Get(target, "/Rect"))
            ?? throw new ArgumentException($"Comment {move.Index + 1} on page {move.PageIndex + 1} has no usable rectangle.", nameof(move));

        // The distance as shown, turned into PDF space, then shortened to keep the comment on the page.
        var (x0, y0) = geometry.ToPage(0, 0);
        var (x1, y1) = geometry.ToPage(move.Dx, move.Dy);
        double dx = Within(x1 - x0, geometry.Left - rect.Left, geometry.Right - rect.Right);
        double dy = Within(y1 - y0, geometry.Bottom - rect.Bottom, geometry.Top - rect.Top);

        foreach (string key in new[] { "/Rect", "/QuadPoints", "/Vertices", "/L", "/CL" })
        {
            Shift(edit, target, key, dx, dy);
        }

        QpdfObject ink = edit.Get(target, "/InkList");
        if (edit.IsArray(ink))
        {
            QpdfObject moved = edit.NewArray();
            foreach (QpdfObject stroke in edit.Items(ink))
            {
                edit.Append(moved, edit.IsArray(stroke) ? Shifted(edit, stroke, dx, dy) : stroke);
            }

            edit.Set(target, "/InkList", moved);
        }

        QpdfObject popup = edit.Get(target, "/Popup");
        if (edit.IsDictionary(popup))
        {
            Shift(edit, popup, "/Rect", dx, dy);
        }

        edit.Set(target, "/M", edit.NewText(date));
    }

    // A comment given a new rectangle as shown (Q54), kept on the page and redrawn to fill it.
    private static void Resize(QpdfEdit edit, QpdfObject page, PageGeometry geometry, ResizeAnnotation resize, AnnotationFonts? fonts, string date)
    {
        PageRect b = resize.Bounds;
        if (!double.IsFinite(b.Left + b.Top + b.Right + b.Bottom))
        {
            throw new ArgumentException("A comment needs a size and a place on the page.", nameof(resize));
        }

        QpdfObject target = Markup(edit, page, resize.PageIndex, resize.Index);
        AnnotationKind kind = KindOf(edit.NameValue(edit.Get(target, "/Subtype")) ?? string.Empty);
        if (!ResizeAnnotation.CanResize(kind))
        {
            throw new ArgumentException("Only rectangles, ellipses, drawings, text boxes, stamps and redaction marks can be resized.", nameof(resize));
        }

        var old = Rect(edit, edit.Get(target, "/Rect"))
            ?? throw new ArgumentException($"Comment {resize.Index + 1} on page {resize.PageIndex + 1} has no usable rectangle.", nameof(resize));

        // The new rectangle as shown, its corners in order, kept on the page.
        PageSize shown = geometry.DisplaySize;
        double left = Math.Clamp(Math.Min(b.Left, b.Right), 0, shown.Width), right = Math.Clamp(Math.Max(b.Left, b.Right), 0, shown.Width);
        double top = Math.Clamp(Math.Min(b.Top, b.Bottom), 0, shown.Height), bottom = Math.Clamp(Math.Max(b.Top, b.Bottom), 0, shown.Height);

        // A text box's height follows its text, and a stamp's its width, so only their width is checked here.
        bool ownHeight = kind is AnnotationKind.TextBox or AnnotationKind.Stamp;
        if (right - left < ResizeAnnotation.MinSize || (!ownHeight && bottom - top < ResizeAnnotation.MinSize))
        {
            throw new ArgumentException($"A comment needs to be at least {ResizeAnnotation.MinSize} points wide and high.", nameof(resize));
        }

        AnnotationColor color = Color(edit, edit.Get(target, "/C")) ?? new AnnotationColor(0, 0, 0);
        switch (kind)
        {
            case AnnotationKind.Rectangle or AnnotationKind.Ellipse:
            {
                ShapeLine line = ShapeStyle(edit, target, resize.PageIndex, resize.Index);
                if (right - left < line.Width + 1 || bottom - top < line.Width + 1)
                {
                    throw new ArgumentException("A rectangle or an ellipse needs to be larger than its line.", nameof(resize));
                }

                var bounds = geometry.ToPage(new PageRect(left, top, right, bottom));
                edit.Set(target, "/Rect", NumberArray(edit, bounds.Left, bounds.Bottom, bounds.Right, bounds.Top));
                SetShapeAppearance(edit, target, kind, bounds, line, color);
                break;
            }

            case AnnotationKind.Redact:
            {
                var bounds = geometry.ToPage(new PageRect(left, top, right, bottom));
                edit.Set(target, "/Rect", NumberArray(edit, bounds.Left, bounds.Bottom, bounds.Right, bounds.Top));
                SetRedactionAppearance(edit, target, bounds);
                break;
            }

            case AnnotationKind.Drawing:
            {
                (double X, double Y)[][] strokes = InkListOf(edit, edit.Get(target, "/InkList"));
                if (strokes.Length == 0)
                {
                    throw new ArgumentException($"Comment {resize.Index + 1} on page {resize.PageIndex + 1} has no strokes to redraw.", nameof(resize));
                }

                // Every point keeps its place within the drawing: the strokes' old extent is stretched
                // to the new rectangle, inside its line's half width.
                double width = BorderWidth(edit, target), half = width / 2;
                var bounds = geometry.ToPage(new PageRect(left, top, right, bottom));
                var from = Bounds(strokes.SelectMany(s => s));
                double toLeft = bounds.Left + half, toRight = Math.Max(toLeft, bounds.Right - half);
                double toBottom = bounds.Bottom + half, toTop = Math.Max(toBottom, bounds.Top - half);
                (double X, double Y)[][] stretched = [.. strokes.Select(s => s.Select(p => (
                    Stretch(p.X, from.Left, from.Right, toLeft, toRight),
                    Stretch(p.Y, from.Bottom, from.Top, toBottom, toTop))).ToArray())];

                QpdfObject list = edit.NewArray();
                foreach ((double X, double Y)[] stroke in stretched)
                {
                    QpdfObject points = edit.NewArray();
                    foreach (var (x, y) in stroke)
                    {
                        edit.Append(points, edit.NewReal(Math.Round(x, 3)));
                        edit.Append(points, edit.NewReal(Math.Round(y, 3)));
                    }

                    edit.Append(list, points);
                }

                edit.Set(target, "/InkList", list);
                edit.Set(target, "/Rect", NumberArray(edit, bounds.Left, bounds.Bottom, bounds.Right, bounds.Top));
                SetInkAppearance(edit, target, stretched, width, color, bounds);
                break;
            }

            case AnnotationKind.TextBox:
            {
                // A callout: its box keeps its place within the whole, stretched with it; the
                // pointed-at spot stays where it is (Q80).
                (double X, double Y)? pointer = UnwrapCallout(edit, target);
                if (pointer is null && edit.Has(target, "/CL"))
                {
                    throw new ArgumentException($"Comment {resize.Index + 1} on page {resize.PageIndex + 1} is a callout, which cannot be redrawn here.", nameof(resize));
                }

                if (pointer is not null && Rect(edit, edit.Get(target, "/Rect")) is { } inner)
                {
                    PageRect whole = geometry.ToDisplay(old.Left, old.Bottom, old.Right, old.Top), box = geometry.ToDisplay(inner.Left, inner.Bottom, inner.Right, inner.Top);
                    double sx = (right - left) / Math.Max(1e-6, whole.Right - whole.Left), sy = (bottom - top) / Math.Max(1e-6, whole.Bottom - whole.Top);
                    double newLeft = left + ((box.Left - whole.Left) * sx), newTop = top + ((box.Top - whole.Top) * sy);
                    (left, top, right, bottom) = (newLeft, newTop, newLeft + ((box.Right - box.Left) * sx), newTop + ((box.Bottom - box.Top) * sy));
                }

                TextBoxFont font = FontsFor(fonts).Regular;
                string text = TextBoxFont.Normalize(Text(edit, edit.Get(target, "/Contents")));
                if (TextBoxFont.Unsupported(text).Count > 0)
                {
                    throw new ArgumentException("A text box needs text the font can draw.", nameof(resize));
                }

                // The text wrapped to the new width; the box as tall as asked, or as its text needs.
                double size = FontSizeOf(edit, target);
                double width = Math.Max(right - left, (2 * AddTextBox.Padding) + size);
                IReadOnlyList<string> lines = font.Wrap(text, size, width - (2 * AddTextBox.Padding));
                double height = Math.Min(shown.Height, Math.Max(bottom - top, TextHeight(lines.Count, size)));
                double boxLeft = Math.Clamp(left, 0, Math.Max(0, shown.Width - width));
                double boxTop = Math.Clamp(top, 0, Math.Max(0, shown.Height - height));
                var bounds = geometry.ToPage(new PageRect(boxLeft, boxTop, boxLeft + width, boxTop + height));
                edit.Set(target, "/Rect", NumberArray(edit, bounds.Left, bounds.Bottom, bounds.Right, bounds.Top));
                edit.Remove(target, "/RC");
                edit.Remove(target, "/DS");
                SetTextBoxEntries(edit, target, size);
                AnnotationColor? border = Color(edit, edit.Get(target, "/C"));
                SetTextBoxAppearance(edit, target, geometry, lines, size, width, height, border ?? new AnnotationColor(0, 0, 0), border is null ? 0 : BorderWidth(edit, target), font);
                if (pointer is { } at)
                {
                    MakeCallout(edit, target, at);
                }

                break;
            }

            case AnnotationKind.Stamp:
            {
                // A stamp's appearance is fitted to its rectangle, so a new rectangle of the same
                // proportions draws it larger or smaller, text included.
                PageRect was = geometry.ToDisplay(old.Left, old.Bottom, old.Right, old.Top);
                double aspect = (was.Bottom - was.Top) / Math.Max(1e-6, was.Right - was.Left);
                double width = right - left, height = width * aspect;
                if (top + height > shown.Height)
                {
                    height = shown.Height - top;
                    width = height / Math.Max(1e-6, aspect);
                }

                if (width < ResizeAnnotation.MinSize || height < ResizeAnnotation.MinSize)
                {
                    throw new ArgumentException($"A comment needs to be at least {ResizeAnnotation.MinSize} points wide and high.", nameof(resize));
                }

                var bounds = geometry.ToPage(new PageRect(left, top, left + width, top + height));
                edit.Set(target, "/Rect", NumberArray(edit, bounds.Left, bounds.Bottom, bounds.Right, bounds.Top));
                break;
            }
        }

        edit.Set(target, "/M", edit.NewText(date));
    }

    // A coordinate's place between from and to, kept at the same share of the way between the new
    // ends; a stroke with no extent that way stays at the middle.
    private static double Stretch(double value, double from, double to, double newFrom, double newTo) =>
        to - from < 1e-6 ? (newFrom + newTo) / 2 : newFrom + ((value - from) / (to - from) * (newTo - newFrom));

    // A distance shortened to lie between low and high; none when they leave no room.
    private static double Within(double distance, double low, double high) =>
        low > high ? 0 : Math.Clamp(distance, low, high);

    private static void Shift(QpdfEdit edit, QpdfObject dictionary, string key, double dx, double dy)
    {
        QpdfObject value = edit.Get(dictionary, key);
        if (edit.IsArray(value))
        {
            edit.Set(dictionary, key, Shifted(edit, value, dx, dy));
        }
    }

    // A new array of x, y pairs, each moved; anything that is not a number is kept as it was.
    private static QpdfObject Shifted(QpdfEdit edit, QpdfObject array, double dx, double dy)
    {
        QpdfObject moved = edit.NewArray();
        IReadOnlyList<QpdfObject> items = edit.Items(array);
        for (int i = 0; i < items.Count; i++)
        {
            edit.Append(moved, edit.IsNumber(items[i]) && double.IsFinite(edit.NumberValue(items[i]))
                ? edit.NewReal(Math.Round(edit.NumberValue(items[i]) + (i % 2 == 0 ? dx : dy), 3))
                : items[i]);
        }

        return moved;
    }

    private static AnnotationFonts FontsFor(AnnotationFonts? fonts) =>
        fonts ?? throw new ArgumentException("Text boxes and stamps need the fonts' widths to be laid out.", nameof(fonts));

    private static QpdfObject Stamp(QpdfEdit edit, QpdfObject page, PageGeometry geometry, AddStamp stamp, TextBoxFont bold, string date)
    {
        if (!Enum.IsDefined(stamp.Kind) || !double.IsFinite(stamp.X) || !double.IsFinite(stamp.Y))
        {
            throw new ArgumentException("A stamp needs one of the stamps offered, and a place on the page.", nameof(stamp));
        }

        string label = Stamps.Label(stamp.Kind);
        PageSize size = Stamps.SizeFor(bold.Measure(label, Stamps.FontSize));
        PageSize shown = geometry.DisplaySize;
        if (size.Width > shown.Width || size.Height > shown.Height)
        {
            throw new ArgumentException("The page is too small for a stamp.", nameof(stamp));
        }

        double x = Math.Clamp(stamp.X, 0, shown.Width - size.Width), y = Math.Clamp(stamp.Y, 0, shown.Height - size.Height);
        var bounds = geometry.ToPage(new PageRect(x, y, x + size.Width, y + size.Height));
        AnnotationColor color = Stamps.Color(stamp.Kind);

        // Its title is its text for assistive technology and the Comments list (PDF/UA-1 §7.18.1).
        QpdfObject annotation = Annotation(edit, page, "/Stamp", bounds, color, Stamps.Title(stamp.Kind), stamp.Author, date);
        edit.Set(annotation, "/Name", edit.NewName("/" + Stamps.Name(stamp.Kind)));

        // A rounded border inside the edge, and the label in capitals on the padding's baseline.
        double w = size.Width, h = size.Height, inset = Stamps.BorderWidth / 2, r = Stamps.CornerRadius, k = r * 0.5522847498;
        double x0 = inset, y0 = inset, x1 = w - inset, y1 = h - inset;
        var content = new StringBuilder();
        content.Append(Rgb(color)).Append(" RG ").Append(Rgb(color)).Append(" rg ").Append(Number(Stamps.BorderWidth)).Append(" w\n");
        content.Append($"{Xy((x0 + r, y0))} m {Xy((x1 - r, y0))} l {Xy((x1 - r + k, y0))} {Xy((x1, y0 + r - k))} {Xy((x1, y0 + r))} c\n");
        content.Append($"{Xy((x1, y1 - r))} l {Xy((x1, y1 - r + k))} {Xy((x1 - r + k, y1))} {Xy((x1 - r, y1))} c\n");
        content.Append($"{Xy((x0 + r, y1))} l {Xy((x0 + r - k, y1))} {Xy((x0, y1 - r + k))} {Xy((x0, y1 - r))} c\n");
        content.Append($"{Xy((x0, y0 + r))} l {Xy((x0, y0 + r - k))} {Xy((x0 + r - k, y0))} {Xy((x0 + r, y0))} c h S\n");
        content.Append($"BT /HelvB {Number(Stamps.FontSize)} Tf {Number(Stamps.PaddingX)} {Number(Stamps.PaddingY)} Td {PdfString(TextBoxFont.Encode(label))} Tj ET\n");

        QpdfObject fonts = edit.NewDictionary();
        edit.Set(fonts, "/HelvB", StandardFont(edit, bold));
        QpdfObject resources = edit.NewDictionary();
        edit.Set(resources, "/Font", fonts);
        SetAppearance(edit, annotation, (0, 0, w, h), content.ToString(), resources, RotationMatrix(geometry));
        return annotation;
    }

    // A signature drawn or typed by the reader (Q56): a stamp whose appearance is the strokes, fitted to
    // its width, or the name in Times Italic, in a pen's dark blue, upright as the reader sees the page.
    private static QpdfObject Signature(QpdfEdit edit, QpdfObject page, PageGeometry geometry, AddSignature signature, AnnotationFonts? fonts, string date)
    {
        if (!double.IsFinite(signature.X) || !double.IsFinite(signature.Y) || !double.IsFinite(signature.Width) || signature.Width < AddSignature.MinWidth)
        {
            throw new ArgumentException($"A signature needs a place on the page, and to be at least {AddSignature.MinWidth} points wide.", nameof(signature));
        }

        PageSize shown = geometry.DisplaySize;
        double width = Math.Min(signature.Width, shown.Width), height;
        string text = string.Join(' ', TextBoxFont.Normalize(signature.Text).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        (double X, double Y)[][] strokes = [.. signature.Strokes
            .Select(s => s.Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y)).Select(p => (p.X, p.Y)).ToArray())
            .Where(s => s.Length > 0)];
        var content = new StringBuilder();
        QpdfObject? resources = null;
        if (signature.Picture is PlacedPicture picture)
        {
            // A picture of the signature (Q77): its own proportions, drawn through its soft mask.
            if (!picture.IsValid)
            {
                throw new ArgumentException("A signature's picture does not hold together.", nameof(signature));
            }

            height = Math.Min(shown.Height, width * picture.Height / picture.Width);
            width = height * picture.Width / picture.Height;
            content.Append($"q {Number(width)} 0 0 {Number(height)} 0 0 cm /SigPicture Do Q\n");
            QpdfObject pictures = edit.NewDictionary();
            edit.Set(pictures, "/SigPicture", PictureObject(edit, picture));
            QpdfObject pictureResources = edit.NewDictionary();
            edit.Set(pictureResources, "/XObject", pictures);
            resources = pictureResources;
        }
        else if (strokes.Length > 0)
        {
            if (strokes.Sum(s => s.Length) > AddInk.MaxPoints)
            {
                throw new ArgumentException("A signature can have at most 10,000 points.", nameof(signature));
            }

            // The strokes fitted to the width, a pen's line around them; shrunk to the page's height if need be.
            double minX = strokes.Min(s => s.Min(p => p.X)), maxX = strokes.Max(s => s.Max(p => p.X));
            double minY = strokes.Min(s => s.Min(p => p.Y)), maxY = strokes.Max(s => s.Max(p => p.Y));
            double spanX = Math.Max(maxX - minX, 1), spanY = Math.Max(maxY - minY, 1);
            double line = Math.Clamp(width / 120, 0.75, 4), pad = line;
            double scale = (width - (2 * pad)) / spanX;
            height = (spanY * scale) + (2 * pad);
            if (height > shown.Height)
            {
                scale = (shown.Height - (2 * pad)) / spanY;
                height = shown.Height;
                width = (spanX * scale) + (2 * pad);
            }

            content.Append(Rgb(AddSignature.Ink)).Append(" RG ").Append(Number(line)).Append(" w 1 J 1 j\n");
            foreach ((double X, double Y)[] stroke in strokes)
            {
                (double X, double Y) At((double X, double Y) p) => (pad + ((p.X - minX) * scale), height - pad - ((p.Y - minY) * scale));
                content.Append(Xy(At(stroke[0]))).Append(" m");
                foreach (var point in stroke.Length == 1 ? stroke : stroke.Skip(1))
                {
                    content.Append(' ').Append(Xy(At(point))).Append(" l");
                }

                content.Append(" S\n");
            }
        }
        else if (text.Length > 0)
        {
            TextBoxFont font = fonts?.Script ?? throw new ArgumentException("A typed signature needs the fonts' widths to be laid out.", nameof(fonts));
            if (text.Length > AddSignature.MaxTextLength || TextBoxFont.Unsupported(text).Count > 0)
            {
                throw new ArgumentException("A typed signature needs a name of at most 100 characters the font can draw.", nameof(signature));
            }

            // As large as fits the width, up to 48 points, with room below the baseline for descenders.
            double size = Math.Min(48, (width - 8) / Math.Max(font.Measure(text, 1), 0.01));
            height = Math.Min(shown.Height, size * 1.35);
            content.Append(Rgb(AddSignature.Ink)).Append(" rg\n");
            content.Append($"BT /Sig {Number(size)} Tf 4 {Number(size * 0.3)} Td {PdfString(TextBoxFont.Encode(text))} Tj ET\n");
            QpdfObject fontsUsed = edit.NewDictionary();
            edit.Set(fontsUsed, "/Sig", StandardFont(edit, font));
            QpdfObject signatureResources = edit.NewDictionary();
            edit.Set(signatureResources, "/Font", fontsUsed);
            resources = signatureResources;
        }
        else
        {
            throw new ArgumentException("A signature needs to be drawn or typed.", nameof(signature));
        }

        double x = Math.Clamp(signature.X, 0, Math.Max(0, shown.Width - width)), y = Math.Clamp(signature.Y, 0, Math.Max(0, shown.Height - height));
        var bounds = geometry.ToPage(new PageRect(x, y, x + width, y + height));
        string comment = text.Length > 0 && strokes.Length == 0 && signature.Picture is null ? $"Signature: {text}" : "Signature";
        QpdfObject annotation = Annotation(edit, page, "/Stamp", bounds, AddSignature.Ink, comment, signature.Author, date);
        edit.Set(annotation, "/Name", edit.NewName("/Signature"));
        SetAppearance(edit, annotation, (0, 0, width, height), content.ToString(), resources, RotationMatrix(geometry));
        return annotation;
    }

    private static QpdfObject TextBox(QpdfEdit edit, QpdfObject page, PageGeometry geometry, AddTextBox box, TextBoxFont font, string date)
    {
        PageRect b = box.Bounds;
        if (!double.IsFinite(b.Left + b.Top + b.Right + b.Bottom))
        {
            throw new ArgumentException("A text box needs a place on the page.", nameof(box));
        }

        double size = box.FontSize is >= AddTextBox.MinFontSize and <= AddTextBox.MaxFontSize
            ? box.FontSize
            : throw new ArgumentException($"A text box's font size must be from {AddTextBox.MinFontSize} to {AddTextBox.MaxFontSize} points.", nameof(box));
        string text = TextBoxFont.Normalize(box.Text);
        if (text.Trim().Length == 0 || text.Length > PageAnnotation.MaxTextLength || TextBoxFont.Unsupported(text).Count > 0)
        {
            throw new ArgumentException("A text box needs text the font can draw.", nameof(box));
        }

        // As wide as asked, within the page and wide enough for a few characters; as tall as its text.
        PageSize shown = geometry.DisplaySize;
        double width = Math.Clamp(Math.Abs(b.Right - b.Left), Math.Min(shown.Width, (2 * AddTextBox.Padding) + (4 * size)), shown.Width);
        IReadOnlyList<string> lines = font.Wrap(text, size, width - (2 * AddTextBox.Padding));
        double height = Math.Max(TextHeight(lines.Count, size), Math.Abs(b.Bottom - b.Top));
        if (height > shown.Height)
        {
            throw new ArgumentException("The text is too long for a text box on this page.", nameof(box));
        }

        double left = Math.Clamp(Math.Min(b.Left, b.Right), 0, shown.Width - width);
        double top = Math.Clamp(Math.Min(b.Top, b.Bottom), 0, shown.Height - height);
        var bounds = geometry.ToPage(new PageRect(left, top, left + width, top + height));
        QpdfObject annotation = Annotation(edit, page, "/FreeText", bounds, box.Color, text, box.Author, date);
        SetTextBoxEntries(edit, annotation, size);
        SetTextBoxAppearance(edit, annotation, geometry, lines, size, width, height, box.Color, 1, font);
        return annotation;
    }

    // A text box's text changed: its appearance is drawn again in Helvetica, at the size its /DA
    // gives, keeping its top-left corner and width as shown, and growing down if the text needs it.
    private static void RedrawTextBox(QpdfEdit edit, QpdfObject target, PageGeometry geometry, SetAnnotationComment comment, TextBoxFont font)
    {
        // A callout's box is redrawn on its own and its leader put back (Q80).
        (double X, double Y)? pointer = UnwrapCallout(edit, target);
        if (pointer is null && edit.Has(target, "/CL"))
        {
            throw new ArgumentException($"Comment {comment.Index + 1} on page {comment.PageIndex + 1} is a callout, which cannot be redrawn here.", nameof(comment));
        }

        RedrawTextBoxOnly(edit, target, geometry, comment, font);
        if (pointer is { } at)
        {
            MakeCallout(edit, target, at);
        }
    }

    private static void RedrawTextBoxOnly(QpdfEdit edit, QpdfObject target, PageGeometry geometry, SetAnnotationComment comment, TextBoxFont font)
    {

        string text = TextBoxFont.Normalize(comment.Comment);
        if (TextBoxFont.Unsupported(text).Count > 0)
        {
            throw new ArgumentException("A text box needs text the font can draw.", nameof(comment));
        }

        var rect = Rect(edit, edit.Get(target, "/Rect"))
            ?? throw new ArgumentException($"Comment {comment.Index + 1} on page {comment.PageIndex + 1} has no usable rectangle.", nameof(comment));
        double size = FontSizeOf(edit, target);
        PageRect shown = geometry.ToDisplay(rect.Left, rect.Bottom, rect.Right, rect.Top);
        double width = Math.Max(shown.Right - shown.Left, (2 * AddTextBox.Padding) + size);
        IReadOnlyList<string> lines = font.Wrap(text, size, width - (2 * AddTextBox.Padding));
        PageSize page = geometry.DisplaySize;
        double height = Math.Min(page.Height, Math.Max(shown.Bottom - shown.Top, TextHeight(lines.Count, size)));
        double top = Math.Clamp(shown.Top, 0, Math.Max(0, page.Height - height));
        var bounds = geometry.ToPage(new PageRect(shown.Left, top, shown.Left + width, top + height));
        edit.Set(target, "/Rect", NumberArray(edit, bounds.Left, bounds.Bottom, bounds.Right, bounds.Top));

        // Rich text and a default style would still describe the old text to viewers that use them.
        edit.Remove(target, "/RC");
        edit.Remove(target, "/DS");
        SetTextBoxEntries(edit, target, size);
        AnnotationColor? border = Color(edit, edit.Get(target, "/C"));
        SetTextBoxAppearance(edit, target, geometry, lines, size, width, height, border ?? new AnnotationColor(0, 0, 0), border is null ? 0 : BorderWidth(edit, target), font);
    }

    // Lines are 1.2 times the font size apart, with the padding above and below.
    private static double TextHeight(int lines, double size) => (2 * AddTextBox.Padding) + (Math.Max(1, lines) * size * 1.2);

    // The size in a /DA string ("/Helv 12 Tf 0 g"), or the default when it has none to use.
    private static double FontSizeOf(QpdfEdit edit, QpdfObject target)
    {
        QpdfObject da = edit.Get(target, "/DA");
        if (edit.IsString(da)
            && System.Text.RegularExpressions.Regex.Match(edit.Text(da), @"([0-9]+(?:\.[0-9]+)?)\s+Tf") is { Success: true } match
            && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double size)
            && size is >= AddTextBox.MinFontSize and <= AddTextBox.MaxFontSize)
        {
            return size;
        }

        return AddTextBox.DefaultFontSize;
    }

    // What viewers need to edit the text box themselves: its font and size (/DA), alignment and border.
    private static void SetTextBoxEntries(QpdfEdit edit, QpdfObject annotation, double size)
    {
        edit.Set(annotation, "/DA", edit.NewText($"/Helv {Number(size)} Tf 0 g"));
        edit.Set(annotation, "/Q", edit.NewInteger(0));
        if (!edit.Has(annotation, "/BS"))
        {
            edit.Set(annotation, "/BS", BorderStyle(edit, 1));
        }
    }

    // The text box drawn in its own space as the reader sees it, turned back against the page's
    // rotation like a note, so it reads upright: the border inside its edge, then the lines, black.
    private static void SetTextBoxAppearance(QpdfEdit edit, QpdfObject annotation, PageGeometry geometry, IReadOnlyList<string> lines, double size, double width, double height, AnnotationColor border, double borderWidth, TextBoxFont font)
    {
        var content = new StringBuilder();
        if (borderWidth > 0)
        {
            double half = borderWidth / 2;
            content.Append(Rgb(border)).Append(" RG ").Append(Number(borderWidth)).Append(" w\n");
            content.Append($"{Number(half)} {Number(half)} {Number(width - borderWidth)} {Number(height - borderWidth)} re S\n");
        }

        double lineHeight = size * 1.2;
        content.Append($"BT /Helv {Number(size)} Tf 0 g\n");
        content.Append($"{Number(AddTextBox.Padding)} {Number(height - AddTextBox.Padding - (size * 0.95))} Td\n");
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                content.Append($"0 {Number(-lineHeight)} Td\n");
            }

            content.Append(PdfString(TextBoxFont.Encode(lines[i]))).Append(" Tj\n");
        }

        content.Append("ET\n");

        QpdfObject fonts = edit.NewDictionary();
        edit.Set(fonts, "/Helv", StandardFont(edit, font));
        QpdfObject resources = edit.NewDictionary();
        edit.Set(resources, "/Font", fonts);
        SetAppearance(edit, annotation, (0, 0, width, height), content.ToString(), resources, RotationMatrix(geometry));
    }

    // Helvetica or Helvetica-Bold, not embedded, with WinAnsiEncoding and its widths written out, so
    // every viewer spaces the text as it was laid out.
    private static QpdfObject StandardFont(QpdfEdit edit, TextBoxFont font)
    {
        QpdfObject helvetica = edit.NewDictionary();
        edit.Set(helvetica, "/Type", edit.NewName("/Font"));
        edit.Set(helvetica, "/Subtype", edit.NewName("/Type1"));
        edit.Set(helvetica, "/BaseFont", edit.NewName("/" + font.Name));
        edit.Set(helvetica, "/Encoding", edit.NewName("/WinAnsiEncoding"));
        edit.Set(helvetica, "/FirstChar", edit.NewInteger(TextBoxFont.FirstCode));
        edit.Set(helvetica, "/LastChar", edit.NewInteger(TextBoxFont.LastCode));
        edit.Set(helvetica, "/Widths", NumberArray(edit, [.. Enumerable.Range(TextBoxFont.FirstCode, TextBoxFont.LastCode - TextBoxFont.FirstCode + 1).Select(c => font.WidthOf((byte)c))]));
        return edit.MakeIndirect(helvetica);
    }

    // A PDF literal string of codes, ASCII only: brackets and backslashes escaped, others in octal.
    private static string PdfString(byte[] codes)
    {
        var text = new StringBuilder("(");
        foreach (byte code in codes)
        {
            if (code is (byte)'(' or (byte)')' or (byte)'\\')
            {
                text.Append('\\').Append((char)code);
            }
            else if (code is >= 32 and < 127)
            {
                text.Append((char)code);
            }
            else
            {
                text.Append('\\').Append(Convert.ToString(code, 8).PadLeft(3, '0'));
            }
        }

        return text.Append(')').ToString();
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
        int targetId = edit.IsIndirect(target) ? edit.ObjectId(target) : 0;

        // The comment's replies and review states go with it, as in Acrobat (Q81), and their pop-ups.
        IReadOnlyList<QpdfObject> items = edit.Items(edit.Get(page, "/Annots"));
        var gone = new HashSet<int> { index };
        var goneIds = new HashSet<int>();
        if (popupId != 0)
        {
            goneIds.Add(popupId);
        }

        for (int i = 0; i < items.Count && targetId != 0; i++)
        {
            QpdfObject inReplyTo = edit.IsDictionary(items[i]) ? edit.Get(items[i], "/IRT") : default;
            if (i != index && edit.IsIndirect(inReplyTo) && edit.ObjectId(inReplyTo) == targetId)
            {
                gone.Add(i);
                if (edit.IsDictionary(edit.Get(items[i], "/Popup")))
                {
                    goneIds.Add(edit.ObjectId(edit.Get(items[i], "/Popup")));
                }
            }
        }

        QpdfObject updated = edit.NewArray();
        for (int i = 0; i < items.Count; i++)
        {
            if (!gone.Contains(i) && (goneIds.Count == 0 || !goneIds.Contains(edit.ObjectId(items[i]))))
            {
                edit.Append(updated, items[i]);
            }
        }

        edit.Set(page, "/Annots", updated);
    }

    // A reply, or a review state with <paramref name="state"/>, to the comment at a place on the
    // page (Q81): a /Text note in reply to it (/IRT, /RT /R), over its rectangle, with an appearance
    // that draws nothing, so the comment's thread holds it and the page does not show it. The comment
    // is made an indirect object first if it was not, as /IRT must refer to it.
    private static QpdfObject Reply(QpdfEdit edit, QpdfObject page, int pageIndex, int index, string text, ReviewState? state, string author, string date)
    {
        QpdfObject parent = Markup(edit, page, pageIndex, index);
        if (!edit.IsIndirect(parent))
        {
            parent = edit.MakeIndirect(parent);
            IReadOnlyList<QpdfObject> items = edit.Items(edit.Get(page, "/Annots"));
            QpdfObject updated = edit.NewArray();
            for (int i = 0; i < items.Count; i++)
            {
                edit.Append(updated, i == index ? parent : items[i]);
            }

            edit.Set(page, "/Annots", updated);
        }

        string trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("A reply needs some text.", nameof(text));
        }

        var rect = Rect(edit, edit.Get(parent, "/Rect")) ?? throw new ArgumentException($"Comment {index + 1} on page {pageIndex + 1} has no usable rectangle.", nameof(index));
        QpdfObject reply = Annotation(edit, page, "/Text", rect, Color(edit, edit.Get(parent, "/C")) ?? AnnotationColor.Yellow, Limit(trimmed), author, date);
        edit.Set(reply, "/IRT", parent);
        edit.Set(reply, "/RT", edit.NewName("/R"));
        edit.Set(reply, "/Name", edit.NewName("/Comment"));
        if (state is ReviewState s)
        {
            edit.Set(reply, "/State", edit.NewText(s.ToString()));
            edit.Set(reply, "/StateModel", edit.NewText("Review"));
        }

        SetAppearance(edit, reply, rect, string.Empty, null, null);
        return edit.MakeIndirect(reply);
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
