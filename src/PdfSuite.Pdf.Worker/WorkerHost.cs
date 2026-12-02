using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Redaction;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Pdf.Worker;

/// <summary>
/// Serves requests from the app over stdin/stdout. One thread reads requests; every engine
/// call happens on the thread that calls <see cref="Run"/>, in arrival order, because PDFium
/// is not thread-safe. A cancelled request is skipped if it has not started. The worker exits
/// when stdin closes, so it never outlives the app.
/// </summary>
internal sealed class WorkerHost(Stream input, Stream output, bool allowTestCommands)
{
    private readonly BlockingCollection<Message> _queue = new();
    private readonly ConcurrentDictionary<int, byte> _cancelled = new();
    private readonly Dictionary<int, IPdfDocument> _documents = [];
    private readonly Dictionary<int, string?> _passwords = [];
    private readonly IPdfEngine _engine = new PdfiumEngine();
    private int _nextDocumentId = 1;
    private int _lastStartedRequestId;

    public int Run()
    {
        new Thread(ReadRequests) { IsBackground = true, Name = "Request reader" }.Start();

        foreach (Message request in _queue.GetConsumingEnumerable())
        {
            using (request)
            {
                Volatile.Write(ref _lastStartedRequestId, request.RequestId);
                if (_cancelled.TryRemove(request.RequestId, out _))
                {
                    continue;
                }

                Handle(request);
            }
        }

        foreach (IPdfDocument document in _documents.Values)
        {
            document.Dispose();
        }

        return 0;
    }

    private void ReadRequests()
    {
        try
        {
            while (MessageIO.TryRead(input, out Message message))
            {
                if (message.Kind != MessageKind.Cancel)
                {
                    _queue.Add(message);
                    continue;
                }

                int target = new PayloadReader(message.Payload).ReadInt32();
                message.Dispose();

                // A cancel for a request that has already started is too late; recording it would only leak.
                if (target > Volatile.Read(ref _lastStartedRequestId))
                {
                    _cancelled[target] = 0;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or InvalidDataException)
        {
            Console.Error.WriteLine($"Request stream failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _queue.CompleteAdding();
        }
    }

    private void Handle(in Message request)
    {
        try
        {
            switch (request.Kind)
            {
                case MessageKind.Open:
                    Open(request);
                    break;
                case MessageKind.RenderTile:
                    RenderTile(request);
                    break;
                case MessageKind.Close:
                    Close(request);
                    break;
                case MessageKind.GetTextLines:
                    GetTextLines(request);
                    break;
                case MessageKind.FindText:
                    FindText(request);
                    break;
                case MessageKind.GetDocumentInfo:
                    GetDocumentInfo(request);
                    break;
                case MessageKind.GetCharacters:
                    GetCharacters(request);
                    break;
                case MessageKind.GetLinks:
                    GetLinks(request);
                    break;
                case MessageKind.GetActiveContent:
                    GetActiveContent(request);
                    break;
                case MessageKind.GetAttachments:
                    GetAttachments(request);
                    break;
                case MessageKind.GetAttachmentData:
                    GetAttachmentData(request);
                    break;
                case MessageKind.FlattenComments:
                    FlattenComments(request);
                    break;
                case MessageKind.GetSignatures:
                    GetSignatures(request);
                    break;
                case MessageKind.FindHiddenInformation:
                    FindHiddenInformation(request);
                    break;
                case MessageKind.RemoveHiddenInformation:
                    RemoveHiddenInformation(request);
                    break;
                case MessageKind.Attach:
                    Attach(request);
                    break;
                case MessageKind.Detach:
                    Detach(request);
                    break;
                case MessageKind.ReplaceText:
                    ReplaceText(request);
                    break;
                case MessageKind.GetForm:
                    GetForm(request);
                    break;
                case MessageKind.FillForm:
                    FillForm(request);
                    break;
                case MessageKind.AddPageMarks:
                    AddPageMarks(request);
                    break;
                case MessageKind.ImagesToPdf:
                    ImagesToPdf(request);
                    break;
                case MessageKind.EditOutline:
                    EditOutline(request);
                    break;
                case MessageKind.PrepareSignature:
                    PrepareSignature(request);
                    break;
                case MessageKind.Compress:
                    Compress(request);
                    break;
                case MessageKind.RecognizeText:
                    RecognizeText(request);
                    break;
                case MessageKind.AddTextLayer:
                    AddTextLayer(request);
                    break;
                case MessageKind.ExportWord:
                    ExportWord(request);
                    break;
                case MessageKind.SummarizeComments:
                    SummarizeComments(request);
                    break;
                case MessageKind.EditFormFields:
                    EditFormFields(request);
                    break;
                case MessageKind.GetOutline:
                    GetOutline(request);
                    break;
                case MessageKind.RebuildPages:
                    RebuildPages(request);
                    break;
                case MessageKind.EditAnnotations:
                    EditAnnotations(request);
                    break;
                case MessageKind.GetAnnotations:
                    GetAnnotations(request);
                    break;
                case MessageKind.EditDetails:
                    EditDetails(request);
                    break;
                case MessageKind.Print:
                    Print(request);
                    break;
                case MessageKind.GetEngineInfo:
                    GetEngineInfo(request);
                    break;
                case MessageKind.Redact:
                    Redact(request);
                    break;
                case MessageKind.Transform:
                    Transform(request);
                    break;
                case MessageKind.GetMetadata:
                    GetMetadata(request);
                    break;
                case MessageKind.CountDocumentsForTest when allowTestCommands:
                    Span<byte> count = stackalloc byte[4];
                    new PayloadWriter(count).WriteInt32(_documents.Count);
                    MessageIO.Write(output, MessageKind.Ack, request.RequestId, count);
                    break;
                case MessageKind.AllocateForTest when allowTestCommands:
                    AllocateForTest(request);
                    break;
                default:
                    SendError(request.RequestId, WorkerErrorCode.InvalidRequest, 0, $"Unsupported request {request.Kind}.");
                    break;
            }
        }
        catch (PageAssemblyNotAllowedException ex)
        {
            SendError(request.RequestId, WorkerErrorCode.NotAllowed, ex.SourceIndex, ex.Message);
        }
        catch (AnnotationsNotAllowedException ex)
        {
            SendError(request.RequestId, WorkerErrorCode.AnnotationsNotAllowed, 0, ex.Message);
        }
        catch (DocumentChangeNotAllowedException ex)
        {
            SendError(request.RequestId, WorkerErrorCode.ChangeNotAllowed, 0, ex.Message);
        }
        catch (FormFieldNotFillableException ex)
        {
            SendError(request.RequestId, WorkerErrorCode.FieldNotFillable, 0, ex.Message);
        }
        catch (OcrUnavailableException ex)
        {
            SendError(request.RequestId, WorkerErrorCode.OcrUnavailable, 0, ex.Message);
        }
        catch (FieldNameTakenException ex)
        {
            SendError(request.RequestId, WorkerErrorCode.FieldNameTaken, 0, ex.Name);
        }
        catch (UnreadableMetadataException ex)
        {
            // The message is this codebase's own; the XML parser's, which could quote the document, is not sent.
            SendError(request.RequestId, WorkerErrorCode.UnreadableMetadata, 0, ex.Message);
        }
        catch (PdfOpenException ex)
        {
            SendError(request.RequestId, WorkerErrorCode.OpenFailed, (int)ex.Error, ex.Message);
        }
        catch (QpdfException ex) when (ex.IsPasswordError)
        {
            SendError(request.RequestId, WorkerErrorCode.OpenFailed, (int)PdfOpenError.Password, ex.Message);
        }
        catch (QpdfException ex)
        {
            // qpdf's own message can quote the file's contents, so only its error code is passed on.
            SendError(request.RequestId, WorkerErrorCode.StructureFailed, ex.Code, $"qpdf could not process the document (error {ex.Code}).");
        }
        catch (KeyNotFoundException)
        {
            SendError(request.RequestId, WorkerErrorCode.DocumentNotFound, 0, "No open document has that id.");
        }
        catch (ArgumentOutOfRangeException)
        {
            SendError(request.RequestId, WorkerErrorCode.PageOutOfRange, 0, "The page or region is out of range.");
        }
        catch (OutOfMemoryException)
        {
            SendError(request.RequestId, WorkerErrorCode.OutOfMemory, 0, "The worker ran out of memory.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            SendError(request.RequestId, WorkerErrorCode.PrintFailed, ex.NativeErrorCode, ex.Message);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // Messages here come from this codebase and never include document content.
            SendError(request.RequestId, WorkerErrorCode.Unknown, 0, $"{ex.GetType().Name}: {ex.Message}");
        }
        catch (Exception ex)
        {
            // One bad request must not take the worker down, for example a native function missing
            // from a PDFium build (EntryPointNotFoundException). Report the type only: the message
            // could quote document content.
            Console.Error.WriteLine($"Unexpected {ex.GetType().FullName} handling {request.Kind}.");
            SendError(request.RequestId, WorkerErrorCode.Unknown, 0, $"Unexpected {ex.GetType().Name}.");
        }
    }

    private void Open(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int passwordLength = reader.ReadInt32();
        string? password = passwordLength < 0 ? null : Encoding.UTF8.GetString(reader.ReadBytes(passwordLength));
        IPdfDocument document = _engine.Open(reader.Remaining, password);
        int pageCount = document.PageCount;
        byte[] payload = new byte[8 + (pageCount * 16)];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(_nextDocumentId);
        writer.WriteInt32(pageCount);
        try
        {
            for (int i = 0; i < pageCount; i++)
            {
                PageSize size = document.GetPageSize(i);
                writer.WriteDouble(size.Width);
                writer.WriteDouble(size.Height);
            }
        }
        catch (InvalidOperationException)
        {
            // PDFium loaded the file but cannot read one of its pages, so it is damaged. Found by
            // fuzzing: reported as a generic error, it was one the app did not expect at open.
            document.Dispose();
            throw new PdfOpenException(PdfOpenError.Format);
        }

        if (document is PdfiumDocument pdfium)
        {
            // Asked only when a text line meets a layer, which most documents never do (finding 32).
            pdfium.FindHiddenLayers = pdf => HiddenLayers(pdf, password);
        }

        _passwords[_nextDocumentId] = password;
        _documents[_nextDocumentId++] = document;
        MessageIO.Write(output, MessageKind.Opened, request.RequestId, payload);
    }

    // A file qpdf cannot read may still open in PDFium; its layers then all count as visible.
    private static IReadOnlySet<string> HiddenLayers(ReadOnlySpan<byte> pdf, string? password)
    {
        try
        {
            return QpdfStructure.HiddenLayerNames(pdf, password);
        }
        catch (QpdfException)
        {
            return new HashSet<string>();
        }
    }

    private void RenderTile(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        IPdfDocument document = _documents[reader.ReadInt32()];
        int pageIndex = reader.ReadInt32();
        double pixelsPerPoint = reader.ReadDouble();
        var region = new PixelRegion(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());

        // Optional: [int32 flags], bit 0 leaving comments out (Hide Comments, Q81).
        bool annotations = reader.Remaining.Length < 4 || (reader.ReadInt32() & 1) == 0;

        // Tiles are capped so that one request cannot ask for an enormous allocation.
        if (region.Width is <= 0 or > 4096 || region.Height is <= 0 or > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Tile size out of range.");
        }

        int byteCount = region.Width * region.Height * 4;
        byte[] pixels = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            long started = Stopwatch.GetTimestamp();
            if (document is PdfiumDocument pdfium)
            {
                pdfium.RenderRegion(pageIndex, pixelsPerPoint, region, pixels.AsSpan(0, byteCount), annotations);
            }
            else
            {
                document.RenderRegion(pageIndex, pixelsPerPoint, region, pixels.AsSpan(0, byteCount));
            }

            long microseconds = (long)Stopwatch.GetElapsedTime(started).TotalMicroseconds;

            Span<byte> header = stackalloc byte[16];
            var writer = new PayloadWriter(header);
            writer.WriteInt32(region.Width);
            writer.WriteInt32(region.Height);
            writer.WriteInt64(microseconds);
            MessageIO.Write(output, MessageKind.Tile, request.RequestId, header, pixels.AsSpan(0, byteCount));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    // One page per request, so tile requests can be served between the pages of a long search.
    // Payload: [docId][page][int32 flags: 1 match case, 2 whole word][query].
    // Response: [int32 n] then per match [text][int32 m][m x 4 x double rectangle].
    private void FindText(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        IPdfDocument document = _documents[reader.ReadInt32()];
        int pageIndex = reader.ReadInt32();
        int flags = reader.ReadInt32();
        string query = reader.ReadString() ?? string.Empty;
        IReadOnlyList<TextMatch> matches = document.FindText(pageIndex, query, matchCase: (flags & 1) != 0, wholeWord: (flags & 2) != 0);

        byte[] payload = new byte[4 + matches.Sum(m => PayloadWriter.SizeOf(m.Text) + 4 + (32 * m.Bounds.Count))];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(matches.Count);
        foreach (TextMatch match in matches)
        {
            writer.WriteString(match.Text);
            writer.WriteInt32(match.Bounds.Count);
            foreach (PageRect rect in match.Bounds)
            {
                writer.WriteDouble(rect.Left);
                writer.WriteDouble(rect.Top);
                writer.WriteDouble(rect.Right);
                writer.WriteDouble(rect.Bottom);
            }
        }

        MessageIO.Write(output, MessageKind.TextMatches, request.RequestId, payload);
    }

    // Payload: [int32 sources] then per source [password][int32 length]; [int32 pages] then per page
    // [int32 source][int32 page][int32 quarter turns][double blank width, NaN if not blank][double blank height];
    // then the sources' bytes, one after another. Response: Transformed, with the new document.
    // Each source's permissions are what PDFium says this password gives (all of them with the owner
    // password); qpdf alone cannot tell the owner password from the user's.
    private void RebuildPages(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        var headers = new (string? Password, int Length)[reader.ReadInt32()];
        for (int i = 0; i < headers.Length; i++)
        {
            headers[i] = (reader.ReadString(), reader.ReadInt32());
        }

        var pages = new PageSpec[reader.ReadInt32()];
        for (int i = 0; i < pages.Length; i++)
        {
            int source = reader.ReadInt32(), page = reader.ReadInt32(), turns = reader.ReadInt32();
            double width = reader.ReadDouble(), height = reader.ReadDouble();
            pages[i] = double.IsNaN(width) ? new PageSpec(source, page, turns) : PageSpec.Blank(new PageSize(width, height));
        }

        var sources = new PageSource[headers.Length];
        for (int i = 0; i < headers.Length; i++)
        {
            byte[] pdf = reader.ReadBytes(headers[i].Length).ToArray();
            bool allowed;
            using (IPdfDocument document = _engine.Open(pdf, headers[i].Password))
            {
                allowed = document.GetDocumentInfo().Permissions.Assemble;
            }

            sources[i] = new PageSource(pdf, headers[i].Password, OwnerAccess: allowed);
        }

        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, QpdfPages.Rebuild(sources, pages));
    }

    // Payload: [password] then the changes (AnnotationWire), then the document's bytes.
    // Response: Transformed, with the new document. As for RebuildPages, the permissions are what
    // PDFium says this password gives, because qpdf alone cannot tell the owner password.
    // Text boxes and stamps are measured with Helvetica's widths as PDFium has them, read once.
    private static readonly Lazy<AnnotationFonts> Fonts = new(() => AnnotationFonts.From(PdfiumEngine.StandardFontWidths));

    private void EditAnnotations(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        string? password = reader.ReadString();
        IReadOnlyList<AnnotationEdit> edits = AnnotationWire.ReadEdits(ref reader);
        byte[] pdf = reader.Remaining.ToArray();
        using IPdfDocument document = _engine.Open(pdf, password);
        bool allowed = document.GetDocumentInfo().Permissions.AnnotateAndFillForms;
        byte[] result = QpdfAnnotations.Apply(new PageSource(pdf, password, OwnerAccess: allowed), edits, document.GetPageGeometry, DateTimeOffset.UtcNow, Fonts.Value);
        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, result);
    }

    // Payload: [password][title][author][subject][keywords] then the document's bytes. Response:
    // Transformed, with the new document. Permissions as for EditAnnotations, here bit 4 (modify).
    private void EditDetails(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        string? password = reader.ReadString();
        var details = new DocumentDetails(reader.ReadString() ?? string.Empty, reader.ReadString() ?? string.Empty, reader.ReadString() ?? string.Empty, reader.ReadString() ?? string.Empty);
        byte[] pdf = reader.Remaining.ToArray();
        bool allowed;
        using (IPdfDocument document = _engine.Open(pdf, password))
        {
            allowed = document.GetDocumentInfo().Permissions.Modify;
        }

        byte[] result = QpdfMetadata.EditDetails(new PageSource(pdf, password, OwnerAccess: allowed), details, DateTimeOffset.UtcNow);
        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, result);
    }

    // Payload: [docId]. Response: Annotations (AnnotationWire): the document's markup annotations
    // in page order, read with qpdf, then placed and given their marked text with PDFium.
    private void GetAnnotations(in Message request)
    {
        var query = new PayloadReader(request.Payload);
        int id = query.ReadInt32();
        bool withMarkedText = request.Payload.Length < 8 || (query.ReadInt32() & 1) != 0;
        List<PageAnnotation> result = ListAnnotations(id, withMarkedText);
        byte[] payload = new byte[AnnotationWire.SizeOf(result)];
        var writer = new PayloadWriter(payload);
        AnnotationWire.Write(ref writer, result);
        MessageIO.Write(output, MessageKind.Annotations, request.RequestId, payload);
    }

    // Payload: [int32 document][int32 operation: 1 add, 2 remove][int32 kind][int32 page][4 doubles:
    // the box as shown][name][int32 multiline][int32 n options][options][export value]. Response:
    // Transformed, the document with the field added or removed (Prepare Form, Q82).
    private void EditFormFields(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32(), operation = reader.ReadInt32();
        var kind = (NewFieldKind)reader.ReadInt32();
        int page = reader.ReadInt32();
        var bounds = new PageRect(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
        string name = reader.ReadString() ?? string.Empty;
        bool multiline = reader.ReadInt32() != 0;
        int count = reader.ReadInt32();
        if (count < 0 || count > NewFormField.MaxOptions || !Enum.IsDefined(kind))
        {
            throw new ArgumentException("A form field change that does not hold together.");
        }

        var options = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            options.Add(reader.ReadString() ?? string.Empty);
        }

        string exportValue = reader.ReadString() ?? string.Empty;
        var document = (PdfiumDocument)_documents[id];
        var source = new PageSource(document.Data.ToArray(), _passwords[id], OwnerAccess: document.GetDocumentInfo().Permissions.Modify);
        byte[] result = operation switch
        {
            1 => QpdfFormFields.Add(source, new NewFormField(kind, page, bounds, name, options, exportValue, multiline), document.GetPageGeometry(Math.Clamp(page, 0, Math.Max(0, document.PageCount - 1)))),
            2 => QpdfFormFields.Remove(source, name),
            _ => throw new ArgumentException("Unknown form field change."),
        };
        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, result);
    }

    // Payload: [int32 document][the document's name]. Response: Transformed, a PDF listing its
    // comments page by page (Summarize Comments, Q81).
    private void SummarizeComments(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32();
        string name = reader.ReadString() ?? "this document";
        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, CommentSummary.Build(name, ListAnnotations(id, withMarkedText: true), Fonts.Value, DateTimeOffset.Now));
    }

    // The document's comments as the app lists them: each kind, place, text, author, date, and what
    // it marks, replies to or says of another comment.
    private List<PageAnnotation> ListAnnotations(int id, bool withMarkedText)
    {
        var document = (PdfiumDocument)_documents[id];
        IReadOnlyList<QpdfAnnotation> found = QpdfAnnotations.List(document.Data, _passwords[id]);
        var result = new List<PageAnnotation>(found.Count);
        int page = -1;
        PageGeometry geometry = default;
        PageCharacters? characters = null;
        foreach (QpdfAnnotation a in found)
        {
            if (a.PageIndex != page)
            {
                page = a.PageIndex;
                geometry = document.GetPageGeometry(page);
                characters = null;
            }

            AnnotationKind kind = QpdfAnnotations.KindOf(a.Subtype);
            string marked = string.Empty;
            bool markup = kind is AnnotationKind.Highlight or AnnotationKind.Underline or AnnotationKind.StrikeOut or AnnotationKind.Squiggly;
            if (markup && withMarkedText && a.Quads.Count > 0)
            {
                characters ??= document.GetCharacters(page);
                PageGeometry g = geometry;
                marked = TextSelection.TextIn(characters, a.Quads.Select(q => g.ToDisplay(q.Left, q.Bottom, q.Right, q.Top)));
            }

            // ISO 32000-1 Table 165: Hidden is bit 2, NoView bit 6.
            result.Add(new PageAnnotation(
                page,
                a.Index,
                kind,
                a.Subtype.TrimStart('/'),
                geometry.ToDisplay(a.Rect.Left, a.Rect.Bottom, a.Rect.Right, a.Rect.Top),
                a.Color,
                a.Contents,
                a.Author,
                PdfDate.TryParse(a.Modified, out DateTimeOffset modified) ? modified : null,
                marked,
                (a.Flags & (2 | 32)) != 0,
                a.ReplyTo,
                a.State));
        }

        return result;
    }

    // Payload: [docId]. Response: [int32 n] then n entries in document order, each
    // [int32 depth][title][int32 page, -1 for none][double top, NaN for none].
    private void GetOutline(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        var flat = new List<(int Depth, OutlineItem Item)>();
        void Flatten(IReadOnlyList<OutlineItem> items, int depth)
        {
            foreach (OutlineItem item in items)
            {
                flat.Add((depth, item));
                Flatten(item.Children, depth + 1);
            }
        }

        Flatten(_documents[reader.ReadInt32()].GetOutline(), 0);
        byte[] payload = new byte[4 + flat.Sum(f => 16 + PayloadWriter.SizeOf(f.Item.Title))];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(flat.Count);
        foreach (var (depth, item) in flat)
        {
            writer.WriteInt32(depth);
            writer.WriteString(item.Title);
            writer.WriteInt32(item.PageIndex ?? -1);
            writer.WriteDouble(item.Top ?? double.NaN);
        }

        MessageIO.Write(output, MessageKind.Outline, request.RequestId, payload);
    }

    // Payload: [docId][page]. Response: [text][int32 n] then n x [4 x double box].
    private void GetCharacters(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        IPdfDocument document = _documents[reader.ReadInt32()];
        PageCharacters characters = document.GetCharacters(reader.ReadInt32());

        byte[] payload = new byte[PayloadWriter.SizeOf(characters.Text) + 4 + (32 * characters.Boxes.Count)];
        var writer = new PayloadWriter(payload);
        writer.WriteString(characters.Text);
        writer.WriteInt32(characters.Boxes.Count);
        foreach (PageRect box in characters.Boxes)
        {
            writer.WriteDouble(box.Left);
            writer.WriteDouble(box.Top);
            writer.WriteDouble(box.Right);
            writer.WriteDouble(box.Bottom);
        }

        MessageIO.Write(output, MessageKind.Characters, request.RequestId, payload);
    }

    // Payload: [docId]. Response: [int32 flags: 1 scripts, 2 other files, 4 submits, 8 XFA, 16 media,
    // 32 complete][int32 attached files]. qpdf looks through the document's structure; nothing runs.
    private void GetActiveContent(in Message request)
    {
        int id = new PayloadReader(request.Payload).ReadInt32();
        var document = (PdfiumDocument)_documents[id];
        ActiveContent found = QpdfActiveContent.Scan(document.Data, _passwords[id]);
        byte[] payload = new byte[8];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32((found.Scripts ? 1 : 0) | (found.OpensOtherFiles ? 2 : 0) | (found.SubmitsForms ? 4 : 0)
            | (found.XfaForm ? 8 : 0) | (found.Multimedia ? 16 : 0) | (found.Complete ? 32 : 0));
        writer.WriteInt32(found.AttachedFiles);
        MessageIO.Write(output, MessageKind.ActiveContent, request.RequestId, payload);
    }

    // Payload: [docId]. Response: [int32 n] then per file [int32 index][name][description]
    // [int64 declared size or -1][int32 page or -1]. qpdf reads the list; nothing is opened.
    private void GetAttachments(in Message request)
    {
        int id = new PayloadReader(request.Payload).ReadInt32();
        var document = (PdfiumDocument)_documents[id];
        IReadOnlyList<AttachedFile> files = QpdfAttachments.List(document.Data, _passwords[id]);
        byte[] payload = new byte[4 + files.Sum(f => 4 + PayloadWriter.SizeOf(f.Name) + PayloadWriter.SizeOf(f.Description) + 8 + 4)];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(files.Count);
        foreach (AttachedFile file in files)
        {
            writer.WriteInt32(file.Index);
            writer.WriteString(file.Name);
            writer.WriteString(file.Description);
            writer.WriteInt64(file.Size ?? -1);
            writer.WriteInt32(file.PageIndex ?? -1);
        }

        MessageIO.Write(output, MessageKind.Attachments, request.RequestId, payload);
    }

    // Payload: [docId]. Response: HiddenInformation, [int32 details][int32 attachments][int32 comments][int32 scripts].
    private void FindHiddenInformation(in Message request)
    {
        int id = new PayloadReader(request.Payload).ReadInt32();
        var document = (PdfiumDocument)_documents[id];
        HiddenFindings found = QpdfSanitize.Find(document.Data, _passwords[id]);
        MessageIO.Write(output, MessageKind.HiddenInformation, request.RequestId, Counts(found));
    }

    // Payload: [docId][int32 flags: 1 details, 2 attachments, 4 comments, 8 scripts]. Response: Sanitized,
    // the counts removed then the new document. Permissions as for other changes: modify (bit 4),
    // and comments (bit 6) when comments go.
    private void RemoveHiddenInformation(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32(), flags = reader.ReadInt32();
        var remove = new HiddenInformation((flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, (flags & 8) != 0);
        var document = (PdfiumDocument)_documents[id];
        PdfPermissions permissions = document.GetDocumentInfo().Permissions;
        bool allowed = permissions.Modify && (!remove.Comments || permissions.AnnotateAndFillForms);
        SanitizeResult result = QpdfSanitize.Remove(new PageSource(document.Data.ToArray(), _passwords[id], OwnerAccess: allowed), remove);
        byte[] counts = Counts(result.Removed);
        MessageIO.Write(output, MessageKind.Sanitized, request.RequestId, [.. counts, .. result.Pdf]);
    }

    // Payload: [int32 document][name][description][int32 length][bytes]. Response: Transformed (Q57).
    private void Attach(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32();
        string name = reader.ReadString() ?? "attachment";
        string description = reader.ReadString() ?? string.Empty;
        ReadOnlySpan<byte> data = reader.ReadBytes(reader.ReadInt32());
        var document = (PdfiumDocument)_documents[id];
        bool allowed = document.GetDocumentInfo().Permissions.Modify;
        byte[] result = QpdfAttachments.Attach(new PageSource(document.Data.ToArray(), _passwords[id], OwnerAccess: allowed), name, description, data, DateTimeOffset.UtcNow);
        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, result);
    }

    // Payload: [int32 document][int32 attachment]. Response: Transformed (Q57).
    private void Detach(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32(), index = reader.ReadInt32();
        var document = (PdfiumDocument)_documents[id];
        bool allowed = document.GetDocumentInfo().Permissions.Modify;
        byte[] result = QpdfAttachments.Detach(new PageSource(document.Data.ToArray(), _passwords[id], OwnerAccess: allowed), index);
        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, result);
    }

    // Payload: [int32 document][query][replacement][int32 flags: 1 match case, 2 whole words][int32 page
    // or -1][int32 match on that page or -1]. Response: Replaced, the four counts, then the new document
    // (empty when nothing was replaced). Permissions as for other changes: modify (bit 4). Q58.
    private void ReplaceText(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32();
        string query = reader.ReadString() ?? string.Empty;
        string replacement = reader.ReadString() ?? string.Empty;
        int flags = reader.ReadInt32(), page = reader.ReadInt32(), index = reader.ReadInt32();
        var document = (PdfiumDocument)_documents[id];
        bool allowed = document.GetDocumentInfo().Permissions.Modify;
        var replace = new TextReplaceRequest(query, replacement, (flags & 1) != 0, (flags & 2) != 0, page >= 0 ? page : null, index >= 0 ? index : null);
        TextReplaceResult result = TextReplacer.Replace(document, new PageSource(document.Data.ToArray(), _passwords[id], OwnerAccess: allowed), replace);
        byte[] counts = new byte[20];
        var writer = new PayloadWriter(counts);
        writer.WriteInt32(result.Replaced);
        writer.WriteInt32(result.WithStandardFont);
        writer.WriteInt32(result.InHiddenText);
        writer.WriteInt32(result.NotReplaced);
        writer.WriteInt32(result.PastMargin);
        MessageIO.Write(output, MessageKind.Replaced, request.RequestId, [.. counts, .. result.Pdf ?? []]);
    }

    // Payload: [int32 document]. Response: Form (FormWire): the form's type and its shown widgets,
    // read with PDFium's form engine from a copy of the document, so the one shown is not touched. Q59.
    private void GetForm(in Message request)
    {
        int id = new PayloadReader(request.Payload).ReadInt32();
        var document = (PdfiumDocument)_documents[id];
        DocumentForm form;
        using (var copy = (PdfiumDocument)_engine.Open(document.Data, _passwords[id]))
        {
            form = copy.GetForm();
        }

        byte[] payload = new byte[FormWire.SizeOf(form)];
        var writer = new PayloadWriter(payload);
        FormWire.Write(ref writer, form);
        MessageIO.Write(output, MessageKind.Form, request.RequestId, payload);
    }

    // Payload: [int32 document] then the edits (FormWire). Response: Transformed, the document with
    // the form filled, as an incremental update of the bytes shown. Permissions: fill forms (bit 6). Q59.
    private void FillForm(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32();
        IReadOnlyList<FormEdit> edits = FormWire.ReadEdits(ref reader);
        var document = (PdfiumDocument)_documents[id];
        if (!document.GetDocumentInfo().Permissions.AnnotateAndFillForms)
        {
            throw new DocumentChangeNotAllowedException();
        }

        byte[] result;
        using (var copy = (PdfiumDocument)_engine.Open(document.Data, _passwords[id]))
        {
            result = copy.FillForm(edits);
        }

        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, result);
    }

    // Payload: [int32 document][int32 kind: 1 header and footer, 2 watermark] then its fields
    // (WorkerClient.AddHeaderFooterAsync, AddWatermarkAsync). Response: Transformed. Permissions:
    // modify (bit 4). Q62.
    private void AddPageMarks(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32(), kind = reader.ReadInt32();
        var document = (PdfiumDocument)_documents[id];
        var source = new PageSource(document.Data.ToArray(), _passwords[id], OwnerAccess: document.GetDocumentInfo().Permissions.Modify);
        byte[] result;
        if (kind == 1)
        {
            var spec = new HeaderFooter(
                reader.ReadString() ?? string.Empty, reader.ReadString() ?? string.Empty, reader.ReadString() ?? string.Empty,
                reader.ReadString() ?? string.Empty, reader.ReadString() ?? string.Empty, reader.ReadString() ?? string.Empty,
                reader.ReadDouble(), reader.ReadDouble(), reader.ReadInt32(), reader.ReadString() ?? string.Empty);
            result = QpdfPageMarks.AddHeaderFooter(source, spec, document.GetPageGeometry, Fonts.Value.Regular);
        }
        else if (kind == 2)
        {
            var spec = new Watermark(reader.ReadString() ?? string.Empty, reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(),
                new AnnotationColor(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble()));
            result = QpdfPageMarks.AddWatermark(source, spec, document.GetPageGeometry, Fonts.Value.Bold);
        }
        else
        {
            throw new ArgumentException("Unknown page mark.");
        }

        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, result);
    }

    // Payload: [int32 n] then per image [int32 encoding][int32 width][int32 height][double dpi]
    // [int32 quarter turns][int32 length][bytes]. Response: Transformed, a PDF of one page per image.
    // A JPEG's header is read here, in the worker, and checked against what the app said (Q63).
    private void ImagesToPdf(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int count = reader.ReadInt32();
        if (count is < 1 or > 10_000)
        {
            throw new ArgumentException("Too many images.");
        }

        var images = new List<ImageInput>(count);
        for (int i = 0; i < count; i++)
        {
            var encoding = (ImageEncoding)reader.ReadInt32();
            int width = reader.ReadInt32(), height = reader.ReadInt32();
            double dpi = reader.ReadDouble();
            int turns = reader.ReadInt32();
            images.Add(new ImageInput(reader.ReadBytes(reader.ReadInt32()).ToArray(), encoding, width, height, dpi, turns));
        }

        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, QpdfImages.Build(images));
    }

    // Payload: [int32 document][int32 1 add, 2 rename, 3 delete][int32 bookmark, or -1][int32 page]
    // [title]. Bookmarks are numbered in the order GetOutline lists them, depth first. Response:
    // Transformed. Permissions: modify (bit 4). Q65.
    private void EditOutline(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32(), operation = reader.ReadInt32(), ordinal = reader.ReadInt32(), page = reader.ReadInt32();
        string title = reader.ReadString() ?? string.Empty;
        var document = (PdfiumDocument)_documents[id];
        var source = new PageSource(document.Data.ToArray(), _passwords[id], OwnerAccess: document.GetDocumentInfo().Permissions.Modify);
        byte[] result = operation switch
        {
            1 => QpdfOutline.Add(source, title, page, ordinal >= 0 ? ordinal : null),
            2 => QpdfOutline.Rename(source, ordinal, title),
            3 => QpdfOutline.Delete(source, ordinal),
            _ => throw new ArgumentException("Unknown bookmark change."),
        };
        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, result);
    }

    // Payload: [int32 document][int32 page][language tag, empty for the reader's own]. Response:
    // Recognized, [language used] then the words (OcrWire), in points on the page as shown. The page
    // is drawn at 300 pixels an inch, or less if Windows' recognizer needs. Q71.
    private void RecognizeText(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32(), page = reader.ReadInt32();
        string language = reader.ReadString() ?? string.Empty;
        if (!WindowsOcr.IsSupported)
        {
            throw new OcrUnavailableException("Text recognition needs Windows 10 or later.");
        }

        var document = (PdfiumDocument)_documents[id];
        PageSize size = document.GetPageSize(page);
        double scale = OcrSettings.PixelsPerInch / 72;
        int limit = WindowsOcr.MaxImageDimension();
        scale = Math.Min(scale, (limit - 1) / Math.Max(size.Width, size.Height));
        var (width, height) = size.ToPixels(scale);
        byte[] pixels = new byte[(long)width * height * 4 <= int.MaxValue ? width * height * 4 : throw new ArgumentException("The page is too large to read.")];
        document.RenderRegion(page, scale, new PixelRegion(0, 0, width, height), pixels);
        var (words, used) = WindowsOcr.Recognize(pixels, width, height, width * 4, language.Length > 0 ? language : null);
        List<RecognizedWord> shown = [.. words.Select(w => w with { Left = w.Left / scale, Top = w.Top / scale, Right = w.Right / scale, Bottom = w.Bottom / scale })];
        byte[] payload = new byte[PayloadWriter.SizeOf(used) + OcrWire.SizeOf(shown)];
        var writer = new PayloadWriter(payload);
        writer.WriteString(used);
        OcrWire.Write(ref writer, shown);
        MessageIO.Write(output, MessageKind.Recognized, request.RequestId, payload);
    }

    // Payload: [int32 document][title]. Response: Transformed, a Word document (.docx) of the pages'
    // text and pictures. Q79.
    private void ExportWord(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32();
        string title = reader.ReadString() ?? string.Empty;
        var document = (PdfiumDocument)_documents[id];
        if (!document.GetDocumentInfo().Permissions.CopyText)
        {
            throw new DocumentChangeNotAllowedException();
        }

        var pages = new List<PageContent>(document.PageCount);
        for (int page = 0; page < document.PageCount; page++)
        {
            pages.Add(document.GetPageContent(page));
        }

        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, WordExport.Write(pages, title));
    }

    // Payload: [int32 document][int32 pages] then per page [int32 page] and its words (OcrWire).
    // Response: Transformed, the document with the words as invisible text. Q71.
    private void AddTextLayer(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32(), count = reader.ReadInt32();
        var document = (PdfiumDocument)_documents[id];
        if (count < 0 || count > document.PageCount)
        {
            throw new ArgumentException("Too many pages.");
        }

        var pages = new List<PageWords>(count);
        for (int i = 0; i < count; i++)
        {
            int page = reader.ReadInt32();
            pages.Add(new PageWords(page, OcrWire.Read(ref reader)));
        }

        var source = new PageSource(document.Data.ToArray(), _passwords[id], OwnerAccess: document.GetDocumentInfo().Permissions.Modify);
        byte[] result = QpdfTextLayer.Add(source, pages, document.GetPageGeometry);
        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, result);
    }

    // Payload: [int32 document][int32 strength]. Response: Compressed, [int32 pictures made smaller]
    // [int32 streams packed tighter] then the document. Q70.
    private void Compress(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32();
        var strength = (CompressionStrength)reader.ReadInt32();
        if (!Enum.IsDefined(strength))
        {
            throw new ArgumentException("Unknown compression strength.");
        }

        var document = (PdfiumDocument)_documents[id];
        var source = new PageSource(document.Data.ToArray(), _passwords[id], OwnerAccess: document.GetDocumentInfo().Permissions.Modify);
        CompressionResult result = QpdfCompress.Compress(source, strength, new SkiaPictureRecoder());
        byte[] header = new byte[8];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(result.Pictures);
        writer.WriteInt32(result.Streams);
        MessageIO.Write(output, MessageKind.Compressed, request.RequestId, header, result.Pdf);
    }

    // Payload: [int32 document][int32 page][int32 shown][4 doubles: the box as shown][name][reason]
    // [location][int64 UTC ticks][int32 offset minutes]. Response: PreparedSignature, [int64 contents
    // start][int64 contents end] then the document with the signature's placeholder. The app signs
    // it: the private key never comes here. Q67.
    private void PrepareSignature(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32(), page = reader.ReadInt32();
        bool shown = reader.ReadInt32() != 0;
        var bounds = new PageRect(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
        string name = reader.ReadString() ?? string.Empty, reason = reader.ReadString() ?? string.Empty, location = reader.ReadString() ?? string.Empty;
        long ticks = reader.ReadInt64();
        int offset = reader.ReadInt32();
        var time = new DateTimeOffset(ticks, TimeSpan.Zero).ToOffset(TimeSpan.FromMinutes(offset));
        var document = (PdfiumDocument)_documents[id];
        var signature = new DigitalSignatureRequest(page, shown ? bounds : null, name, reason, location, time);
        PreparedSignature prepared = QpdfSign.Prepare(document.Data.ToArray(), signature, document.GetPageGeometry(page), Fonts.Value.Regular);
        byte[] header = new byte[16];
        var writer = new PayloadWriter(header);
        writer.WriteInt64(prepared.ContentsStart);
        writer.WriteInt64(prepared.ContentsEnd);
        MessageIO.Write(output, MessageKind.PreparedSignature, request.RequestId, header, prepared.Pdf);
    }

    private static byte[] Counts(HiddenFindings found)
    {
        byte[] payload = new byte[16];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(found.Details ? 1 : 0);
        writer.WriteInt32(found.Attachments);
        writer.WriteInt32(found.Comments);
        writer.WriteInt32(found.Scripts);
        return payload;
    }

    // Payload: [docId]. Response: Signatures (SignatureWire): each signature checked here, where the
    // untrusted CMS data is parsed, against the document's bytes.
    private void GetSignatures(in Message request)
    {
        int id = new PayloadReader(request.Payload).ReadInt32();
        var document = (PdfiumDocument)_documents[id];
        IReadOnlyList<RawSignature> raw = document.GetSignatures();
        var checkedSignatures = new List<DocumentSignature>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
        {
            checkedSignatures.Add(PdfSignatures.Check(i, raw[i], document.Data));
        }

        byte[] payload = new byte[SignatureWire.SizeOf(checkedSignatures)];
        var writer = new PayloadWriter(payload);
        SignatureWire.Write(ref writer, checkedSignatures);
        MessageIO.Write(output, MessageKind.Signatures, request.RequestId, payload);
    }

    // Payload: [docId]. Response: Flattened, [int32 flattened][int32 left as they were] then the new
    // document. Permissions as for page changes, here both modify (bit 4) and comments (bit 6).
    // Payload: [int32 document][int32 1 for form fields (Q66); comments without it].
    private void FlattenComments(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32();
        bool forms = request.Payload.Length >= 8 && reader.ReadInt32() == 1;
        var document = (PdfiumDocument)_documents[id];
        PdfPermissions permissions = document.GetDocumentInfo().Permissions;
        bool allowed = permissions.Modify && permissions.AnnotateAndFillForms;
        FlattenResult result;
        if (forms)
        {
            // The form engine gives every field its appearance first, on a copy.
            byte[] drawn;
            using (var copy = (PdfiumDocument)_engine.Open(document.Data, _passwords[id]))
            {
                drawn = copy.SaveWithFieldAppearances();
            }

            result = QpdfFlatten.FlattenFormFields(new PageSource(drawn, _passwords[id], OwnerAccess: allowed));
        }
        else
        {
            result = QpdfFlatten.FlattenComments(new PageSource(document.Data.ToArray(), _passwords[id], OwnerAccess: allowed));
        }

        byte[] payload = new byte[8 + result.Pdf.Length];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(result.Flattened);
        writer.WriteInt32(result.Left);
        writer.WriteBytes(result.Pdf);
        MessageIO.Write(output, MessageKind.Flattened, request.RequestId, payload);
    }

    // Payload: [docId][int32 index]. Response: the attachment's data, decoded, at most AttachedFile.MaxSize.
    private void GetAttachmentData(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32();
        var document = (PdfiumDocument)_documents[id];
        MessageIO.Write(output, MessageKind.AttachmentData, request.RequestId, QpdfAttachments.Data(document.Data, _passwords[id], reader.ReadInt32()));
    }

    // Payload: [docId][page]. Response: Links (LinkWire).
    private void GetLinks(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        IPdfDocument document = _documents[reader.ReadInt32()];
        IReadOnlyList<PageLink> links = document.GetLinks(reader.ReadInt32());
        byte[] payload = new byte[LinkWire.SizeOf(links)];
        var writer = new PayloadWriter(payload);
        LinkWire.Write(ref writer, links);
        MessageIO.Write(output, MessageKind.Links, request.RequestId, payload);
    }

    // Payload: [docId]. Response: [version][int32 flags: 1 encrypted, 2 tagged][int32 permission bits]
    // [int32 n] then n x [key][value].
    private void GetDocumentInfo(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        DocumentInfo info = _documents[reader.ReadInt32()].GetDocumentInfo();

        byte[] payload = new byte[PayloadWriter.SizeOf(info.PdfVersion) + 12
            + info.Metadata.Sum(m => PayloadWriter.SizeOf(m.Key) + PayloadWriter.SizeOf(m.Value))];
        var writer = new PayloadWriter(payload);
        writer.WriteString(info.PdfVersion);
        writer.WriteInt32((info.Encrypted ? 1 : 0) | (info.Tagged ? 2 : 0));
        writer.WriteInt32(PermissionBits.Encode(info.Permissions));
        writer.WriteInt32(info.Metadata.Count);
        foreach (var (key, value) in info.Metadata)
        {
            writer.WriteString(key);
            writer.WriteString(value);
        }

        MessageIO.Write(output, MessageKind.DocumentInfo, request.RequestId, payload);
    }

    // Payload: [int32 count] then per line [4 x double bounds][int32 UTF-8 length][UTF-8 text].
    private void GetTextLines(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        IPdfDocument document = _documents[reader.ReadInt32()];
        IReadOnlyList<TextLine> lines = document.GetTextLines(reader.ReadInt32());

        byte[][] texts = lines.Select(l => Encoding.UTF8.GetBytes(l.Text)).ToArray();
        byte[] payload = new byte[4 + texts.Sum(t => 36 + t.Length)];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            writer.WriteDouble(lines[i].Left);
            writer.WriteDouble(lines[i].Top);
            writer.WriteDouble(lines[i].Right);
            writer.WriteDouble(lines[i].Bottom);
            writer.WriteInt32(texts[i].Length);
            writer.WriteBytes(texts[i]);
        }

        MessageIO.Write(output, MessageKind.TextLines, request.RequestId, payload);
    }

    // Payload: [qpdf version] via WriteString. Loading qpdf here proves its native library is
    // where the worker expects it, which packaging smoke tests rely on (spike S6).
    private void GetEngineInfo(in Message request)
    {
        string qpdfVersion = QpdfStructure.LibraryVersion;
        byte[] payload = new byte[PayloadWriter.SizeOf(qpdfVersion)];
        new PayloadWriter(payload).WriteString(qpdfVersion);
        MessageIO.Write(output, MessageKind.EngineInfo, request.RequestId, payload);
    }

    // Redaction runs here, not in the app, because it parses the untrusted source with both PDFium
    // and qpdf (spike finding 37). Payload: [int32 n][n x (int32 page, 4 x double rect)]
    // [int32 m][m x term] then the source PDF. Response: [int32 passed][int32 n][n x (int32 check,
    // message)][int32 m][m x warning] then the redacted PDF, which is empty if verification failed.
    // Messages and warnings can quote the document's text: they go to the app for the user, and
    // are never logged.
    private void Redact(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        var areas = new RedactionArea[reader.ReadInt32()];
        for (int i = 0; i < areas.Length; i++)
        {
            int page = reader.ReadInt32();
            areas[i] = new RedactionArea(page, new PageRect(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble()));
        }

        var terms = new string[reader.ReadInt32()];
        for (int i = 0; i < terms.Length; i++)
        {
            terms[i] = reader.ReadString() ?? string.Empty;
        }

        byte[] redacted;
        VerificationReport report;
        try
        {
            RedactionResult result = Redactor.Redact(reader.Remaining, areas, terms);
            (redacted, report) = (result.Pdf, result.Report);
        }
        catch (RedactionFailedException ex)
        {
            (redacted, report) = ([], ex.Report);
        }

        byte[] header = new byte[12 + report.Failures.Sum(f => 4 + PayloadWriter.SizeOf(f.Message)) + report.Warnings.Sum(PayloadWriter.SizeOf)];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(report.Passed ? 1 : 0);
        writer.WriteInt32(report.Failures.Count);
        foreach (VerificationFailure failure in report.Failures)
        {
            writer.WriteInt32((int)failure.Check);
            writer.WriteString(failure.Message);
        }

        writer.WriteInt32(report.Warnings.Count);
        foreach (string warning in report.Warnings)
        {
            writer.WriteString(warning);
        }

        MessageIO.Write(output, MessageKind.Redacted, request.RequestId, header, redacted);
    }

    // Whole-file operations through qpdf, which must not run in the app: some qpdf calls throw C++
    // exceptions that end the process on Linux and macOS (spike finding 28).
    // Payload: [int32 operation][password] then the operation's fields, then the PDF:
    //   Encrypt:     [user password][owner password][int32 permission bits]
    //   SetMetadata: [int32 n][n x (key, value or null to remove)]
    //   Decrypt, Rewrite: nothing more
    // Response: the new PDF.
    private void Transform(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        var operation = (TransformOperation)reader.ReadInt32();
        string? password = reader.ReadString();
        byte[] result;
        switch (operation)
        {
            case TransformOperation.Encrypt:
                {
                    string user = reader.ReadString() ?? string.Empty, owner = reader.ReadString() ?? string.Empty;
                    PdfPermissions permissions = PermissionBits.Decode(reader.ReadInt32());
                    result = QpdfStructure.Encrypt(reader.Remaining, user, owner, permissions, password);
                    break;
                }

            case TransformOperation.Decrypt:
                result = QpdfStructure.Decrypt(reader.Remaining, password ?? string.Empty);
                break;
            case TransformOperation.SetMetadata:
                {
                    var values = new Dictionary<string, string?>();
                    for (int count = reader.ReadInt32(); count > 0; count--)
                    {
                        values[reader.ReadString() ?? string.Empty] = reader.ReadString();
                    }

                    result = QpdfStructure.SetMetadata(reader.Remaining, values, password);
                    break;
                }

            case TransformOperation.Rewrite:
                result = QpdfStructure.Rewrite(reader.Remaining, password);
                break;
            default:
                SendError(request.RequestId, WorkerErrorCode.InvalidRequest, 0, $"Unsupported operation {operation}.");
                return;
        }

        MessageIO.Write(output, MessageKind.Transformed, request.RequestId, result);
    }

    // Payload: [password][int32 n][n x key] then the PDF. Response: [int32 n][n x (key, value)],
    // for the requested keys the document has.
    private void GetMetadata(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        string? password = reader.ReadString();
        var keys = new string[reader.ReadInt32()];
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i] = reader.ReadString() ?? string.Empty;
        }

        IReadOnlyDictionary<string, string> values = QpdfStructure.GetMetadata(reader.Remaining, keys, password);
        byte[] payload = new byte[4 + values.Sum(v => PayloadWriter.SizeOf(v.Key) + PayloadWriter.SizeOf(v.Value))];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(values.Count);
        foreach (var (key, value) in values)
        {
            writer.WriteString(key);
            writer.WriteString(value);
        }

        MessageIO.Write(output, MessageKind.Metadata, request.RequestId, payload);
    }

    // Payload: [docId][int32 n][n x int32 page][printer][title][output][int32 length][DEVMODE bytes]; strings via WriteString.
    private void Print(in Message request)
    {
        if (!OperatingSystem.IsWindows())
        {
            SendError(request.RequestId, WorkerErrorCode.NotSupported, 0, "Printing is implemented on Windows only in the spike.");
            return;
        }

        var reader = new PayloadReader(request.Payload);
        int id = reader.ReadInt32();
        var document = (PdfiumDocument)_documents[id];
        var pages = new int[reader.ReadInt32()];
        for (int i = 0; i < pages.Length; i++)
        {
            pages[i] = reader.ReadInt32();
            ArgumentOutOfRangeException.ThrowIfNegative(pages[i]);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pages[i], document.PageCount);
        }

        string printer = reader.ReadString() ?? throw new ArgumentException("No printer named.");
        string title = reader.ReadString() ?? "Document";
        string? outputFile = reader.ReadString();
        ReadOnlySpan<byte> devMode = reader.ReadBytes(reader.ReadInt32());
        var scaling = (PrintScaling)reader.ReadInt32();
        if (!Enum.IsDefined(scaling))
        {
            throw new ArgumentException("Unknown print scaling.");
        }

        bool autoRotate = reader.ReadInt32() != 0;

        // A printer is drawn on without the form, so a copy with the fields merged into the pages is printed (Q59).
        int printed;
        if (document.HasForm)
        {
            using var copy = (PdfiumDocument)_engine.Open(document.Data, _passwords[id]);
            copy.FlattenForPrinting();
            printed = GdiPrinter.Print(copy, printer, devMode, pages, title, outputFile, scaling, autoRotate);
        }
        else
        {
            printed = GdiPrinter.Print(document, printer, devMode, pages, title, outputFile, scaling, autoRotate);
        }

        Span<byte> payload = stackalloc byte[4];
        new PayloadWriter(payload).WriteInt32(printed);
        MessageIO.Write(output, MessageKind.Printed, request.RequestId, payload);
    }

    private void Close(in Message request)
    {
        int id = new PayloadReader(request.Payload).ReadInt32();
        if (_documents.Remove(id, out IPdfDocument? document))
        {
            document.Dispose();
        }

        _passwords.Remove(id);

        MessageIO.Write(output, MessageKind.Ack, request.RequestId, []);
    }

    // Test command: commits the requested memory page by page, so a memory limit is hit for real,
    // then holds it for the given time, so a limit that is checked by polling can see it.
    private unsafe void AllocateForTest(in Message request)
    {
        var reader = new PayloadReader(request.Payload);
        int megabytes = reader.ReadInt32();
        int holdMilliseconds = reader.ReadInt32();
        nuint bytes = (nuint)megabytes * 1024 * 1024;
        byte* memory = (byte*)NativeMemory.Alloc(bytes);
        try
        {
            for (nuint offset = 0; offset < bytes; offset += 4096)
            {
                memory[offset] = 1;
            }

            Thread.Sleep(holdMilliseconds);
        }
        finally
        {
            NativeMemory.Free(memory);
        }

        MessageIO.Write(output, MessageKind.Ack, request.RequestId, []);
    }

    private void SendError(int requestId, WorkerErrorCode code, int detail, string message)
    {
        byte[] text = Encoding.UTF8.GetBytes(message);
        byte[] payload = new byte[8 + text.Length];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32((int)code);
        writer.WriteInt32(detail);
        writer.WriteBytes(text);
        MessageIO.Write(output, MessageKind.Error, requestId, payload);
    }
}
