using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Remote;

/// <summary>
/// How annotation edits and lists travel between the app and the worker. Both sides use this, so
/// the formats cannot drift apart. Everything read is checked: the worker's replies come from a
/// process that parses untrusted documents.
/// </summary>
public static class AnnotationWire
{
    private const int AddTextMarkupTag = 1, AddNoteTag = 2, SetCommentTag = 3, RemoveTag = 4, SetColorTag = 5, AddShapeTag = 6, AddInkTag = 7, AddTextBoxTag = 8, AddStampTag = 9, MoveTag = 10, ResizeTag = 11, AddSignatureTag = 12, AddRedactionMarkTag = 13, AddPictureTag = 14, AddLineTag = 15, AddReplyTag = 16, SetReviewStateTag = 17;
    private const int MaxLines = 1_000;

    public static int SizeOf(IReadOnlyList<AnnotationEdit> edits) => 4 + edits.Sum(e => 8 + e switch
    {
        AddTextMarkup m => 4 + 24 + PayloadWriter.SizeOf(m.Comment) + PayloadWriter.SizeOf(m.Author) + 4 + (32 * m.Lines.Count),
        AddNote n => 16 + 24 + PayloadWriter.SizeOf(n.Comment) + PayloadWriter.SizeOf(n.Author),
        SetAnnotationComment c => 4 + PayloadWriter.SizeOf(c.Comment),
        RemoveAnnotation => 4,
        SetAnnotationColor => 4 + 24,
        AddShape s => 4 + 32 + 24 + 8 + PayloadWriter.SizeOf(s.Comment) + PayloadWriter.SizeOf(s.Author),
        AddInk k => 24 + 8 + PayloadWriter.SizeOf(k.Comment) + PayloadWriter.SizeOf(k.Author) + 4 + k.Strokes.Sum(s => 4 + (16 * s.Count)),
        AddTextBox t => 32 + PayloadWriter.SizeOf(t.Text) + 24 + 8 + PayloadWriter.SizeOf(t.Author) + 4 + 16,
        AddStamp s => 4 + 16 + PayloadWriter.SizeOf(s.Author),
        MoveAnnotation => 4 + 16,
        ResizeAnnotation => 4 + 32,
        AddSignature g => 24 + PayloadWriter.SizeOf(g.Text) + PayloadWriter.SizeOf(g.Author) + 4 + g.Strokes.Sum(s => 4 + (16 * s.Count))
            + 4 + (g.Picture is PlacedPicture p ? 8 + p.Rgb.Length + p.Alpha.Length : 0),
        AddRedactionMark r => 32 + PayloadWriter.SizeOf(r.Author),
        AddLine l => 32 + 24 + 8 + 4 + PayloadWriter.SizeOf(l.Comment) + PayloadWriter.SizeOf(l.Author),
        AddReply r => 4 + PayloadWriter.SizeOf(r.Text) + PayloadWriter.SizeOf(r.Author),
        SetReviewState s => 8 + PayloadWriter.SizeOf(s.Author),
        AddPicture p => 24 + PayloadWriter.SizeOf(p.Author) + 8 + p.Picture.Rgb.Length + p.Picture.Alpha.Length,
        _ => throw new ArgumentException($"Unknown annotation change {e.GetType().Name}.", nameof(edits)),
    });

    // [int32 n] then per edit [int32 tag][int32 page] and the edit's own fields.
    public static void Write(ref PayloadWriter writer, IReadOnlyList<AnnotationEdit> edits)
    {
        writer.WriteInt32(edits.Count);
        foreach (AnnotationEdit edit in edits)
        {
            switch (edit)
            {
                case AddTextMarkup m:
                    writer.WriteInt32(AddTextMarkupTag);
                    writer.WriteInt32(m.PageIndex);
                    writer.WriteInt32((int)m.Kind);
                    WriteColor(ref writer, m.Color);
                    writer.WriteString(m.Comment);
                    writer.WriteString(m.Author);
                    writer.WriteInt32(m.Lines.Count);
                    foreach (PageRect r in m.Lines)
                    {
                        WriteRect(ref writer, r);
                    }

                    break;
                case AddNote n:
                    writer.WriteInt32(AddNoteTag);
                    writer.WriteInt32(n.PageIndex);
                    writer.WriteDouble(n.X);
                    writer.WriteDouble(n.Y);
                    WriteColor(ref writer, n.Color);
                    writer.WriteString(n.Comment);
                    writer.WriteString(n.Author);
                    break;
                case SetAnnotationComment c:
                    writer.WriteInt32(SetCommentTag);
                    writer.WriteInt32(c.PageIndex);
                    writer.WriteInt32(c.Index);
                    writer.WriteString(c.Comment);
                    break;
                case RemoveAnnotation r:
                    writer.WriteInt32(RemoveTag);
                    writer.WriteInt32(r.PageIndex);
                    writer.WriteInt32(r.Index);
                    break;
                case AddShape s:
                    writer.WriteInt32(AddShapeTag);
                    writer.WriteInt32(s.PageIndex);
                    writer.WriteInt32((int)s.Kind);
                    WriteRect(ref writer, s.Bounds);
                    WriteColor(ref writer, s.Color);
                    writer.WriteDouble(s.Width);
                    writer.WriteString(s.Comment);
                    writer.WriteString(s.Author);
                    break;
                case AddInk k:
                    writer.WriteInt32(AddInkTag);
                    writer.WriteInt32(k.PageIndex);
                    WriteColor(ref writer, k.Color);
                    writer.WriteDouble(k.Width);
                    writer.WriteString(k.Comment);
                    writer.WriteString(k.Author);
                    writer.WriteInt32(k.Strokes.Count);
                    foreach (IReadOnlyList<PagePoint> stroke in k.Strokes)
                    {
                        writer.WriteInt32(stroke.Count);
                        foreach (PagePoint point in stroke)
                        {
                            writer.WriteDouble(point.X);
                            writer.WriteDouble(point.Y);
                        }
                    }

                    break;
                case AddTextBox t:
                    writer.WriteInt32(AddTextBoxTag);
                    writer.WriteInt32(t.PageIndex);
                    WriteRect(ref writer, t.Bounds);
                    writer.WriteString(t.Text);
                    WriteColor(ref writer, t.Color);
                    writer.WriteDouble(t.FontSize);
                    writer.WriteString(t.Author);
                    writer.WriteInt32(t.Pointer is null ? 0 : 1);
                    writer.WriteDouble(t.Pointer?.X ?? 0);
                    writer.WriteDouble(t.Pointer?.Y ?? 0);
                    break;
                case AddStamp s:
                    writer.WriteInt32(AddStampTag);
                    writer.WriteInt32(s.PageIndex);
                    writer.WriteInt32((int)s.Kind);
                    writer.WriteDouble(s.X);
                    writer.WriteDouble(s.Y);
                    writer.WriteString(s.Author);
                    break;
                case MoveAnnotation m:
                    writer.WriteInt32(MoveTag);
                    writer.WriteInt32(m.PageIndex);
                    writer.WriteInt32(m.Index);
                    writer.WriteDouble(m.Dx);
                    writer.WriteDouble(m.Dy);
                    break;
                case AddSignature g:
                    writer.WriteInt32(AddSignatureTag);
                    writer.WriteInt32(g.PageIndex);
                    writer.WriteDouble(g.X);
                    writer.WriteDouble(g.Y);
                    writer.WriteDouble(g.Width);
                    writer.WriteString(g.Text);
                    writer.WriteString(g.Author);
                    WriteStrokes(ref writer, g.Strokes);
                    writer.WriteInt32(g.Picture is null ? 0 : 1);
                    if (g.Picture is PlacedPicture picture)
                    {
                        writer.WriteInt32(picture.Width);
                        writer.WriteInt32(picture.Height);
                        writer.WriteBytes(picture.Rgb);
                        writer.WriteBytes(picture.Alpha);
                    }

                    break;
                case AddReply reply:
                    writer.WriteInt32(AddReplyTag);
                    writer.WriteInt32(reply.PageIndex);
                    writer.WriteInt32(reply.Index);
                    writer.WriteString(reply.Text);
                    writer.WriteString(reply.Author);
                    break;
                case SetReviewState review:
                    writer.WriteInt32(SetReviewStateTag);
                    writer.WriteInt32(review.PageIndex);
                    writer.WriteInt32(review.Index);
                    writer.WriteInt32((int)review.State);
                    writer.WriteString(review.Author);
                    break;
                case AddLine line:
                    writer.WriteInt32(AddLineTag);
                    writer.WriteInt32(line.PageIndex);
                    writer.WriteDouble(line.From.X);
                    writer.WriteDouble(line.From.Y);
                    writer.WriteDouble(line.To.X);
                    writer.WriteDouble(line.To.Y);
                    WriteColor(ref writer, line.Color);
                    writer.WriteDouble(line.Width);
                    writer.WriteInt32(line.Arrow ? 1 : 0);
                    writer.WriteString(line.Comment);
                    writer.WriteString(line.Author);
                    break;
                case AddPicture placed:
                    writer.WriteInt32(AddPictureTag);
                    writer.WriteInt32(placed.PageIndex);
                    writer.WriteDouble(placed.X);
                    writer.WriteDouble(placed.Y);
                    writer.WriteDouble(placed.Width);
                    writer.WriteString(placed.Author);
                    writer.WriteInt32(placed.Picture.Width);
                    writer.WriteInt32(placed.Picture.Height);
                    writer.WriteBytes(placed.Picture.Rgb);
                    writer.WriteBytes(placed.Picture.Alpha);
                    break;
                case AddRedactionMark mark:
                    writer.WriteInt32(AddRedactionMarkTag);
                    writer.WriteInt32(mark.PageIndex);
                    writer.WriteDouble(mark.Bounds.Left);
                    writer.WriteDouble(mark.Bounds.Top);
                    writer.WriteDouble(mark.Bounds.Right);
                    writer.WriteDouble(mark.Bounds.Bottom);
                    writer.WriteString(mark.Author);
                    break;
                case ResizeAnnotation r:
                    writer.WriteInt32(ResizeTag);
                    writer.WriteInt32(r.PageIndex);
                    writer.WriteInt32(r.Index);
                    WriteRect(ref writer, r.Bounds);
                    break;
                case SetAnnotationColor c:
                    writer.WriteInt32(SetColorTag);
                    writer.WriteInt32(c.PageIndex);
                    writer.WriteInt32(c.Index);
                    WriteColor(ref writer, c.Color);
                    break;
            }
        }
    }

    public static IReadOnlyList<AnnotationEdit> ReadEdits(ref PayloadReader reader)
    {
        int count = reader.ReadInt32();
        if (count is < 0 or > MaxLines)
        {
            throw new InvalidDataException("Too many annotation changes in one request.");
        }

        var edits = new List<AnnotationEdit>(count);
        for (int i = 0; i < count; i++)
        {
            int tag = reader.ReadInt32(), page = reader.ReadInt32();
            switch (tag)
            {
                case AddTextMarkupTag:
                    var kind = (AnnotationKind)reader.ReadInt32();
                    AnnotationColor color = ReadColor(ref reader);
                    string comment = reader.ReadString() ?? string.Empty;
                    string author = reader.ReadString() ?? string.Empty;
                    int lines = reader.ReadInt32();
                    if (lines is < 0 or > MaxLines)
                    {
                        throw new InvalidDataException("Too many lines in one annotation.");
                    }

                    var rects = new PageRect[lines];
                    for (int l = 0; l < lines; l++)
                    {
                        rects[l] = ReadRect(ref reader);
                    }

                    edits.Add(new AddTextMarkup(page, kind, rects, color, comment, author));
                    break;
                case AddNoteTag:
                    double x = reader.ReadDouble(), y = reader.ReadDouble();
                    AnnotationColor noteColor = ReadColor(ref reader);
                    string noteComment = reader.ReadString() ?? string.Empty;
                    edits.Add(new AddNote(page, x, y, noteColor, noteComment, reader.ReadString() ?? string.Empty));
                    break;
                case SetCommentTag:
                    int index = reader.ReadInt32();
                    edits.Add(new SetAnnotationComment(page, index, reader.ReadString() ?? string.Empty));
                    break;
                case RemoveTag:
                    edits.Add(new RemoveAnnotation(page, reader.ReadInt32()));
                    break;
                case AddShapeTag:
                    var shapeKind = (AnnotationKind)reader.ReadInt32();
                    PageRect bounds = ReadRect(ref reader);
                    AnnotationColor shapeColor = ReadColor(ref reader);
                    double shapeWidth = reader.ReadDouble();
                    string shapeComment = reader.ReadString() ?? string.Empty;
                    edits.Add(new AddShape(page, shapeKind, bounds, shapeColor, shapeWidth, shapeComment, reader.ReadString() ?? string.Empty));
                    break;
                case AddInkTag:
                    AnnotationColor inkColor = ReadColor(ref reader);
                    double inkWidth = reader.ReadDouble();
                    string inkComment = reader.ReadString() ?? string.Empty;
                    string inkAuthor = reader.ReadString() ?? string.Empty;
                    int strokeCount = reader.ReadInt32();
                    if (strokeCount is < 0 or > AddInk.MaxPoints)
                    {
                        throw new InvalidDataException("Too many strokes in one drawing.");
                    }

                    var strokes = new List<IReadOnlyList<PagePoint>>(strokeCount);
                    int total = 0;
                    for (int s = 0; s < strokeCount; s++)
                    {
                        int points = reader.ReadInt32();
                        total += points;
                        if (points is < 0 || total > AddInk.MaxPoints)
                        {
                            throw new InvalidDataException("Too many points in one drawing.");
                        }

                        var stroke = new PagePoint[points];
                        for (int p = 0; p < points; p++)
                        {
                            stroke[p] = new PagePoint(reader.ReadDouble(), reader.ReadDouble());
                        }

                        strokes.Add(stroke);
                    }

                    edits.Add(new AddInk(page, strokes, inkColor, inkWidth, inkComment, inkAuthor));
                    break;
                case AddTextBoxTag:
                    PageRect box = ReadRect(ref reader);
                    string text = reader.ReadString() ?? string.Empty;
                    AnnotationColor boxColor = ReadColor(ref reader);
                    double fontSize = reader.ReadDouble();
                    string boxAuthor = reader.ReadString() ?? string.Empty;
                    bool callout = reader.ReadInt32() != 0;
                    var pointer = new PagePoint(reader.ReadDouble(), reader.ReadDouble());
                    edits.Add(new AddTextBox(page, box, text, boxColor, fontSize, boxAuthor, callout ? pointer : null));
                    break;
                case AddStampTag:
                    var stampKind = (StampKind)reader.ReadInt32();
                    double stampX = reader.ReadDouble(), stampY = reader.ReadDouble();
                    edits.Add(new AddStamp(page, stampKind, stampX, stampY, reader.ReadString() ?? string.Empty));
                    break;
                case MoveTag:
                    int moved = reader.ReadInt32();
                    double dx = reader.ReadDouble(), dy = reader.ReadDouble();
                    edits.Add(new MoveAnnotation(page, moved, dx, dy));
                    break;
                case AddSignatureTag:
                    double signX = reader.ReadDouble(), signY = reader.ReadDouble(), signWidth = reader.ReadDouble();
                    string signText = reader.ReadString() ?? string.Empty;
                    string signAuthor = reader.ReadString() ?? string.Empty;
                    IReadOnlyList<IReadOnlyList<PagePoint>> signStrokes = ReadStrokes(ref reader);
                    PlacedPicture? signPicture = null;
                    if (reader.ReadInt32() != 0)
                    {
                        int pictureWidth = reader.ReadInt32(), pictureHeight = reader.ReadInt32();
                        if (pictureWidth is <= 0 or > PlacedPicture.MaxSide || pictureHeight is <= 0 or > PlacedPicture.MaxSide)
                        {
                            throw new InvalidDataException("A signature's picture is too large.");
                        }

                        int pixels = pictureWidth * pictureHeight;
                        byte[] rgb = reader.ReadBytes(pixels * 3).ToArray();
                        signPicture = new PlacedPicture(pictureWidth, pictureHeight, rgb, reader.ReadBytes(pixels).ToArray());
                    }

                    edits.Add(new AddSignature(page, signX, signY, signWidth, signStrokes, signText, signAuthor, signPicture));
                    break;
                case AddReplyTag:
                    int repliedTo = reader.ReadInt32();
                    string replyText = reader.ReadString() ?? string.Empty;
                    edits.Add(new AddReply(page, repliedTo, replyText, reader.ReadString() ?? string.Empty));
                    break;
                case SetReviewStateTag:
                    int reviewed = reader.ReadInt32();
                    var state = (ReviewState)reader.ReadInt32();
                    if (!Enum.IsDefined(state))
                    {
                        throw new InvalidDataException("Unknown review state.");
                    }

                    edits.Add(new SetReviewState(page, reviewed, state, reader.ReadString() ?? string.Empty));
                    break;
                case AddLineTag:
                    var lineFrom = new PagePoint(reader.ReadDouble(), reader.ReadDouble());
                    var lineTo = new PagePoint(reader.ReadDouble(), reader.ReadDouble());
                    AnnotationColor lineColor = ReadColor(ref reader);
                    double lineWidth = reader.ReadDouble();
                    bool lineArrow = reader.ReadInt32() != 0;
                    string lineComment = reader.ReadString() ?? string.Empty;
                    edits.Add(new AddLine(page, lineFrom, lineTo, lineColor, lineWidth, lineArrow, lineComment, reader.ReadString() ?? string.Empty));
                    break;
                case AddPictureTag:
                    double placedX = reader.ReadDouble(), placedY = reader.ReadDouble(), placedWidth = reader.ReadDouble();
                    string placedAuthor = reader.ReadString() ?? string.Empty;
                    edits.Add(new AddPicture(page, placedX, placedY, placedWidth, ReadPicture(ref reader), placedAuthor));
                    break;
                case AddRedactionMarkTag:
                    PageRect marked = ReadRect(ref reader);
                    edits.Add(new AddRedactionMark(page, marked, reader.ReadString() ?? string.Empty));
                    break;
                case ResizeTag:
                    int resized = reader.ReadInt32();
                    edits.Add(new ResizeAnnotation(page, resized, ReadRect(ref reader)));
                    break;
                case SetColorTag:
                    int colored = reader.ReadInt32();
                    edits.Add(new SetAnnotationColor(page, colored, ReadColor(ref reader)));
                    break;
                default:
                    throw new InvalidDataException($"Unknown annotation change {tag}.");
            }
        }

        return edits;
    }

    public static int SizeOf(IReadOnlyList<PageAnnotation> annotations) => 4 + annotations.Sum(a =>
        12 + PayloadWriter.SizeOf(a.Subtype) + 32 + 4 + 24 + PayloadWriter.SizeOf(a.Contents) + PayloadWriter.SizeOf(a.Author)
        + PayloadWriter.SizeOf(a.Modified?.ToString("o", System.Globalization.CultureInfo.InvariantCulture)) + PayloadWriter.SizeOf(a.MarkedText) + 4
        + 4 + PayloadWriter.SizeOf(a.State));

    // [int32 n] then per annotation [page][index][kind][subtype][bounds][has colour][colour][contents][author][modified, ISO 8601 or null][marked text][hidden].
    public static void Write(ref PayloadWriter writer, IReadOnlyList<PageAnnotation> annotations)
    {
        writer.WriteInt32(annotations.Count);
        foreach (PageAnnotation a in annotations)
        {
            writer.WriteInt32(a.PageIndex);
            writer.WriteInt32(a.Index);
            writer.WriteInt32((int)a.Kind);
            writer.WriteString(a.Subtype);
            WriteRect(ref writer, a.Bounds);
            writer.WriteInt32(a.Color is null ? 0 : 1);
            WriteColor(ref writer, a.Color ?? default);
            writer.WriteString(a.Contents);
            writer.WriteString(a.Author);
            writer.WriteString(a.Modified?.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteString(a.MarkedText);
            writer.WriteInt32(a.Hidden ? 1 : 0);
            writer.WriteInt32(a.ReplyTo);
            writer.WriteString(a.State);
        }
    }

    public static IReadOnlyList<PageAnnotation> ReadAnnotations(ref PayloadReader reader, int pageCount)
    {
        int count = reader.ReadInt32();
        if (count is < 0 or > PageAnnotation.MaxListed)
        {
            throw new InvalidDataException("The worker sent an impossible number of annotations.");
        }

        var result = new List<PageAnnotation>(count);
        for (int i = 0; i < count; i++)
        {
            int page = reader.ReadInt32(), index = reader.ReadInt32(), kind = reader.ReadInt32();
            string subtype = reader.ReadString() ?? string.Empty;
            PageRect bounds = ReadRect(ref reader);
            bool hasColor = reader.ReadInt32() != 0;
            AnnotationColor color = ReadColor(ref reader);
            string contents = reader.ReadString() ?? string.Empty, author = reader.ReadString() ?? string.Empty;
            string? modified = reader.ReadString();
            string marked = reader.ReadString() ?? string.Empty;
            bool hidden = reader.ReadInt32() != 0;
            int replyTo = reader.ReadInt32();
            string state = reader.ReadString() ?? string.Empty;
            if (page < 0 || page >= pageCount || index < 0 || replyTo < -1 || !Enum.IsDefined((AnnotationKind)kind))
            {
                throw new InvalidDataException("The worker sent an annotation that is not in the document.");
            }

            DateTimeOffset? when = modified is not null && DateTimeOffset.TryParse(modified, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out DateTimeOffset parsed)
                ? parsed
                : null;
            result.Add(new PageAnnotation(page, index, (AnnotationKind)kind, subtype, bounds, hasColor ? color : null,
                Limit(contents), Limit(author), when, Limit(marked), hidden, replyTo, state.Length <= 32 ? state : state[..32]));
        }

        return result;
    }

    private static string Limit(string text) => text.Length <= PageAnnotation.MaxTextLength ? text : text[..PageAnnotation.MaxTextLength];

    private static void WriteRect(ref PayloadWriter writer, PageRect r)
    {
        writer.WriteDouble(r.Left);
        writer.WriteDouble(r.Top);
        writer.WriteDouble(r.Right);
        writer.WriteDouble(r.Bottom);
    }

    private static void WriteStrokes(ref PayloadWriter writer, IReadOnlyList<IReadOnlyList<PagePoint>> strokes)
    {
        writer.WriteInt32(strokes.Count);
        foreach (IReadOnlyList<PagePoint> stroke in strokes)
        {
            writer.WriteInt32(stroke.Count);
            foreach (PagePoint point in stroke)
            {
                writer.WriteDouble(point.X);
                writer.WriteDouble(point.Y);
            }
        }
    }

    // Strokes, refused when they hold more points than a drawing may.
    private static List<IReadOnlyList<PagePoint>> ReadStrokes(ref PayloadReader reader)
    {
        int count = reader.ReadInt32();
        if (count is < 0 or > AddInk.MaxPoints)
        {
            throw new InvalidDataException("Too many strokes.");
        }

        var strokes = new List<IReadOnlyList<PagePoint>>(count);
        int total = 0;
        for (int s = 0; s < count; s++)
        {
            int points = reader.ReadInt32();
            total += points;
            if (points < 0 || total > AddInk.MaxPoints)
            {
                throw new InvalidDataException("Too many points.");
            }

            var stroke = new PagePoint[points];
            for (int p = 0; p < points; p++)
            {
                stroke[p] = new PagePoint(reader.ReadDouble(), reader.ReadDouble());
            }

            strokes.Add(stroke);
        }

        return strokes;
    }

    private static PlacedPicture ReadPicture(ref PayloadReader reader)
    {
        int width = reader.ReadInt32(), height = reader.ReadInt32();
        if (width is <= 0 or > PlacedPicture.MaxSide || height is <= 0 or > PlacedPicture.MaxSide)
        {
            throw new InvalidDataException("A picture is too large.");
        }

        int pixels = width * height;
        byte[] rgb = reader.ReadBytes(pixels * 3).ToArray();
        return new PlacedPicture(width, height, rgb, reader.ReadBytes(pixels).ToArray());
    }

    private static PageRect ReadRect(ref PayloadReader reader) => new(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());

    private static void WriteColor(ref PayloadWriter writer, AnnotationColor c)
    {
        writer.WriteDouble(c.R);
        writer.WriteDouble(c.G);
        writer.WriteDouble(c.B);
    }

    private static AnnotationColor ReadColor(ref PayloadReader reader) =>
        new(Math.Clamp(reader.ReadDouble(), 0, 1), Math.Clamp(reader.ReadDouble(), 0, 1), Math.Clamp(reader.ReadDouble(), 0, 1));
}
