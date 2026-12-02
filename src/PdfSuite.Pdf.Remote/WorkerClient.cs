using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Remote;

public sealed record WorkerOptions(string WorkerPath)
{
    /// <summary>
    /// Memory cap for the worker. Windows and Linux refuse allocations over it, and the worker keeps
    /// serving. macOS enforces no such limit, so there the worker is stopped if its footprint goes over.
    /// </summary>
    public long? MemoryLimitBytes { get; init; } = 1536L * 1024 * 1024;

    /// <summary>A request older than this is treated as a hung worker, which is then killed.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public bool EnableTestCommands { get; init; }

    /// <summary>Receives the worker's stderr lines. The worker never writes document content there.</summary>
    public Action<string>? Log { get; init; }

    public static string DefaultWorkerPath() =>
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "fiypdf-engine.exe" : "fiypdf-engine");
}

public sealed record RemoteDocument(int Id, IReadOnlyList<PageSize> PageSizes);

/// <summary>
/// A print job (Windows only in the spike). <paramref name="DevMode"/> holds the printer settings
/// from the Print dialog, or is empty for the printer's defaults. <paramref name="OutputFile"/>
/// is for print-to-file drivers such as Microsoft Print to PDF.
/// </summary>
/// <summary>
/// A print: the printer and its settings (a DEVMODE, which carries copies, collation, paper and
/// orientation), the pages in order, and how each is sized and turned on the paper (Q55).
/// </summary>
public sealed record PrintJob(
    string PrinterName,
    byte[] DevMode,
    IReadOnlyList<int> Pages,
    string Title,
    string? OutputFile = null,
    PrintScaling Scaling = PrintScaling.ShrinkOversized,
    bool AutoRotate = true);

public sealed record WorkerExit(int? ExitCode);

public class WorkerException(WorkerErrorCode code, string message) : Exception(message)
{
    public WorkerErrorCode Code { get; } = code;
}

public sealed class WorkerExitedException()
    : Exception("The rendering process stopped.");

/// <summary>A rendered tile. Its pixels live in a pooled buffer; dispose to return it.</summary>
public sealed class RenderedTile : IDisposable
{
    private byte[]? _buffer;
    private readonly int _offset;

    internal RenderedTile(byte[] buffer, int offset, int width, int height, TimeSpan renderTime)
    {
        _buffer = buffer;
        _offset = offset;
        Width = width;
        Height = height;
        RenderTime = renderTime;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Time the worker spent rendering, excluding queueing and transfer.</summary>
    public TimeSpan RenderTime { get; }

    public ReadOnlySpan<byte> Pixels
    {
        get
        {
            ObjectDisposedException.ThrowIf(_buffer is null, this);
            return _buffer.AsSpan(_offset, Width * Height * 4);
        }
    }

    public void Dispose()
    {
        byte[]? buffer = Interlocked.Exchange(ref _buffer, null);
        if (buffer is not null)
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}

/// <summary>
/// Starts a worker process and talks to it. Requests may be sent from any thread; results
/// complete on the thread pool. When the worker exits unexpectedly, every pending request
/// fails with <see cref="WorkerExitedException"/> and <see cref="Exited"/> is raised.
/// </summary>
public sealed class WorkerClient : IDisposable
{
    private readonly Process _process;
    private readonly IDisposable? _job;
    private readonly Stream _toWorker;
    private readonly Stream _fromWorker;
    private readonly WorkerOptions _options;
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<int, Pending> _pending = new();
    private readonly Timer _watchdog;
    private readonly Timer? _memoryWatch;
    private int _nextRequestId;
    private volatile bool _disposed;
    private volatile bool _exited;

    private WorkerClient(Process process, IDisposable? job, WorkerOptions options)
    {
        _process = process;
        _job = job;
        _options = options;
        _toWorker = process.StandardInput.BaseStream;
        _fromWorker = new BufferedStream(process.StandardOutput.BaseStream, 1 << 16);
        new Thread(ReadResponses) { IsBackground = true, Name = "Worker response reader" }.Start();
        _watchdog = new Timer(_ => CheckForHungRequests(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        if (OperatingSystem.IsMacOS() && options.MemoryLimitBytes is not null)
        {
            _memoryWatch = new Timer(_ => CheckMemory(), null, TimeSpan.Zero, TimeSpan.FromMilliseconds(250));
        }
    }

    public event Action<WorkerClient, WorkerExit>? Exited;

    public int ProcessId => _process.Id;

    public bool HasExited => _exited;

    public static WorkerClient Start(WorkerOptions options)
    {
        var startInfo = new ProcessStartInfo(options.WorkerPath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("--serve");
        if (options.EnableTestCommands)
        {
            startInfo.ArgumentList.Add("--test-commands");
        }

        // Linux: the worker caps its own memory before it reads any request. Windows: the Job
        // Object below. macOS: the client watches the worker's footprint (CheckMemory).
        if (OperatingSystem.IsLinux() && options.MemoryLimitBytes is long limit)
        {
            startInfo.ArgumentList.Add("--memory-limit");
            startInfo.ArgumentList.Add(limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start the worker '{options.WorkerPath}'.");

        IDisposable? job = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var windowsJob = WindowsJobObject.Create(options.MemoryLimitBytes);
                job = windowsJob;
                windowsJob.Assign(process);
            }
        }
        catch
        {
            job?.Dispose();
            process.Kill();
            process.Dispose();
            throw;
        }

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                options.Log?.Invoke(e.Data);
            }
        };
        process.BeginErrorReadLine();
        return new WorkerClient(process, job, options);
    }

    /// <exception cref="PdfOpenException">The worker could not open the document.</exception>
    public async Task<RemoteDocument> OpenAsync(ReadOnlyMemory<byte> data, string? password, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int id = NextRequestId();

        // Opening parses the whole file and scans its layers with qpdf, and the clock starts before a new
        // worker is ready. On a busy machine a large document took longer than the 15-second hang limit,
        // so a healthy worker was stopped and a valid file reported as unreadable. Like other whole-file
        // operations, opening gets a limit that grows with the file.
        Pending pending = Register(id, StructureTimeout(data));

        // Cancelling unregisters the request, so the watchdog does not mistake it for a hang.
        // If the worker had already started opening, the late answer closes the document (Discard).
        Message response;
        using (cancellationToken.Register(() => CancelRequest(id)))
        {
            // A large document takes a moment to write, so it is sent off the caller's thread.
            await Task.Run(() => SendOpen(id, data, password), CancellationToken.None).ConfigureAwait(false);
            response = await pending.Completion.Task.ConfigureAwait(false);
        }

        using var owned = response;
        ThrowIfError(response);
        Expect(response, MessageKind.Opened);

        var reader = new PayloadReader(response.Payload);
        int documentId = reader.ReadInt32();
        int pageCount = reader.ReadInt32();
        var sizes = new PageSize[pageCount];
        for (int i = 0; i < pageCount; i++)
        {
            sizes[i] = new PageSize(reader.ReadDouble(), reader.ReadDouble());
        }

        return new RemoteDocument(documentId, sizes);
    }

    public async Task<RenderedTile> RenderTileAsync(
        int documentId, int pageIndex, double pixelsPerPoint, PixelRegion region, CancellationToken cancellationToken = default, bool hideComments = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int id = NextRequestId();
        Pending pending = Register(id);
        SendRenderTile(id, documentId, pageIndex, pixelsPerPoint, region, hideComments);

        Message response;
        using (cancellationToken.Register(() => CancelRequest(id)))
        {
            response = await pending.Completion.Task.ConfigureAwait(false);
        }

        try
        {
            ThrowIfError(response);
            Expect(response, MessageKind.Tile);
            var reader = new PayloadReader(response.Payload);
            int width = reader.ReadInt32();
            int height = reader.ReadInt32();
            long renderMicroseconds = reader.ReadInt64();
            if (width * height * 4 != reader.Remaining.Length)
            {
                throw new InvalidDataException("The tile size does not match its pixel data.");
            }

            // The tile takes over the pooled buffer, so the pixels are not copied again.
            return new RenderedTile(response.DetachBuffer(), 16, width, height, TimeSpan.FromMicroseconds(renderMicroseconds));
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public async Task<IReadOnlyList<TextLine>> GetTextLinesAsync(int documentId, int pageIndex, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int id = NextRequestId();
        Pending pending = Register(id);
        SendPageRequest(MessageKind.GetTextLines, id, documentId, pageIndex);

        Message response;
        using (cancellationToken.Register(() => CancelRequest(id)))
        {
            response = await pending.Completion.Task.ConfigureAwait(false);
        }

        using var owned = response;
        ThrowIfError(response);
        Expect(response, MessageKind.TextLines);

        var reader = new PayloadReader(response.Payload);
        var lines = new TextLine[reader.ReadInt32()];
        for (int i = 0; i < lines.Length; i++)
        {
            double left = reader.ReadDouble(), top = reader.ReadDouble(), right = reader.ReadDouble(), bottom = reader.ReadDouble();
            string text = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
            lines[i] = new TextLine(text, left, top, right, bottom);
        }

        return lines;
    }

    /// <summary>Returns the qpdf version the worker loaded. The worker loads qpdf to answer.</summary>
    public async Task<string> GetQpdfVersionAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int id = NextRequestId();
        Pending pending = Register(id);
        Send(MessageKind.GetEngineInfo, id, []);

        Message response;
        using (cancellationToken.Register(() => CancelRequest(id)))
        {
            response = await pending.Completion.Task.ConfigureAwait(false);
        }

        using var owned = response;
        ThrowIfError(response);
        Expect(response, MessageKind.EngineInfo);
        return new PayloadReader(response.Payload).ReadString() ?? string.Empty;
    }

    /// <summary>The document's information, version, encryption, permissions and tagging; see <see cref="IPdfDocument.GetDocumentInfo"/>.</summary>
    public async Task<DocumentInfo> GetDocumentInfoAsync(int documentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int id = NextRequestId();
        Pending pending = Register(id);
        byte[] payload = new byte[4];
        new PayloadWriter(payload).WriteInt32(documentId);
        Send(MessageKind.GetDocumentInfo, id, payload);

        Message response;
        using (cancellationToken.Register(() => CancelRequest(id)))
        {
            response = await pending.Completion.Task.ConfigureAwait(false);
        }

        using var owned = response;
        ThrowIfError(response);
        Expect(response, MessageKind.DocumentInfo);

        var reader = new PayloadReader(response.Payload);
        string? version = reader.ReadString();
        int flags = reader.ReadInt32();
        PdfPermissions permissions = PermissionBits.Decode(reader.ReadInt32());
        var metadata = new Dictionary<string, string>();
        for (int count = reader.ReadInt32(); count > 0; count--)
        {
            metadata[reader.ReadString() ?? string.Empty] = reader.ReadString() ?? string.Empty;
        }

        return new DocumentInfo(metadata, version, Encrypted: (flags & 1) != 0, permissions, Tagged: (flags & 2) != 0);
    }

    /// <summary>
    /// Builds a new document from pages of the sources, in the worker with qpdf: see
    /// <c>QpdfPages.Rebuild</c>. The first source's document-level content and encryption are kept.
    /// </summary>
    /// <exception cref="PageAssemblyNotAllowedException">A source's permissions forbid changing its pages.</exception>
    public async Task<byte[]> RebuildPagesAsync(IReadOnlyList<PageSource> sources, IReadOnlyList<PageSpec> pages, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[4 + sources.Sum(s => PayloadWriter.SizeOf(s.Password) + 4) + 4 + (pages.Count * 28)];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(sources.Count);
        foreach (PageSource source in sources)
        {
            writer.WriteString(source.Password);
            writer.WriteInt32(source.Pdf.Length);
        }

        writer.WriteInt32(pages.Count);
        foreach (PageSpec page in pages)
        {
            writer.WriteInt32(page.Source);
            writer.WriteInt32(page.PageIndex);
            writer.WriteInt32(page.QuarterTurns);
            writer.WriteDouble(page.BlankSize?.Width ?? double.NaN);
            writer.WriteDouble(page.BlankSize?.Height ?? double.NaN);
        }

        byte[] data = new byte[sources.Sum(s => (long)s.Pdf.Length)];
        int offset = 0;
        foreach (PageSource source in sources)
        {
            source.Pdf.CopyTo(data, offset);
            offset += source.Pdf.Length;
        }

        using Message response = await RequestAsync(MessageKind.RebuildPages, header, data, StructureTimeout(data), cancellationToken).ConfigureAwait(false);
        if (response.Kind == MessageKind.Error)
        {
            var reader = new PayloadReader(response.Payload);
            if ((WorkerErrorCode)reader.ReadInt32() == WorkerErrorCode.NotAllowed)
            {
                throw new PageAssemblyNotAllowedException(reader.ReadInt32());
            }
        }

        ThrowIfError(response);
        Expect(response, MessageKind.Transformed);
        return response.Payload.ToArray();
    }

    /// <summary>The document's outline; see <see cref="IPdfDocument.GetOutline"/>.</summary>
    public async Task<IReadOnlyList<OutlineItem>> GetOutlineAsync(int documentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int id = NextRequestId();
        Pending pending = Register(id);
        byte[] payload = new byte[4];
        new PayloadWriter(payload).WriteInt32(documentId);
        Send(MessageKind.GetOutline, id, payload);

        Message response;
        using (cancellationToken.Register(() => CancelRequest(id)))
        {
            response = await pending.Completion.Task.ConfigureAwait(false);
        }

        using var owned = response;
        ThrowIfError(response);
        Expect(response, MessageKind.Outline);

        // Rebuild the tree from the entries' depths, in document order.
        var reader = new PayloadReader(response.Payload);
        var roots = new List<OutlineItem>();
        var open = new List<List<OutlineItem>> { roots };
        int count = reader.ReadInt32();
        if (count is < 0 or > OutlineItem.MaxItems)
        {
            throw new InvalidDataException("The worker sent an outline of an impossible size.");
        }

        for (int i = 0; i < count; i++)
        {
            int depth = reader.ReadInt32();
            string title = reader.ReadString() ?? string.Empty;
            int page = reader.ReadInt32();
            double top = reader.ReadDouble();
            if (depth < 0 || depth >= open.Count)
            {
                throw new InvalidDataException("The worker sent an outline entry out of order.");
            }

            var children = new List<OutlineItem>();
            open[depth].Add(new OutlineItem(title, page >= 0 ? page : null, double.IsNaN(top) ? null : top, children));
            open.RemoveRange(depth + 1, open.Count - depth - 1);
            open.Add(children);
        }

        return roots;
    }

    /// <summary>A page's visible characters and their boxes; see <see cref="IPdfDocument.GetCharacters"/>.</summary>
    public async Task<PageCharacters> GetCharactersAsync(int documentId, int pageIndex, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int id = NextRequestId();
        Pending pending = Register(id);
        byte[] payload = new byte[8];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(documentId);
        writer.WriteInt32(pageIndex);
        Send(MessageKind.GetCharacters, id, payload);

        Message response;
        using (cancellationToken.Register(() => CancelRequest(id)))
        {
            response = await pending.Completion.Task.ConfigureAwait(false);
        }

        using var owned = response;
        ThrowIfError(response);
        Expect(response, MessageKind.Characters);

        var reader = new PayloadReader(response.Payload);
        string text = reader.ReadString() ?? string.Empty;
        var boxes = new PageRect[reader.ReadInt32()];
        for (int i = 0; i < boxes.Length; i++)
        {
            boxes[i] = new PageRect(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
        }

        if (boxes.Length != text.Length)
        {
            throw new InvalidDataException("The worker sent a different number of characters and boxes.");
        }

        return new PageCharacters(text, boxes);
    }

    /// <summary>A page's links; see <see cref="IPdfDocument.GetLinks"/>. Each is checked against the document's <paramref name="pageCount"/>.</summary>
    public async Task<IReadOnlyList<PageLink>> GetLinksAsync(int documentId, int pageIndex, int pageCount, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int id = NextRequestId();
        Pending pending = Register(id);
        byte[] payload = new byte[8];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(documentId);
        writer.WriteInt32(pageIndex);
        Send(MessageKind.GetLinks, id, payload);

        Message response;
        using (cancellationToken.Register(() => CancelRequest(id)))
        {
            response = await pending.Completion.Task.ConfigureAwait(false);
        }

        using var owned = response;
        ThrowIfError(response);
        Expect(response, MessageKind.Links);
        var reader = new PayloadReader(response.Payload);
        return LinkWire.Read(ref reader, pageCount);
    }

    /// <summary>Finds text on one page; see <see cref="IPdfDocument.FindText"/>.</summary>
    public async Task<IReadOnlyList<TextMatch>> FindTextAsync(
        int documentId, int pageIndex, string query, bool matchCase = false, bool wholeWord = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(query);
        cancellationToken.ThrowIfCancellationRequested();
        int id = NextRequestId();
        Pending pending = Register(id);
        byte[] payload = new byte[12 + PayloadWriter.SizeOf(query)];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(documentId);
        writer.WriteInt32(pageIndex);
        writer.WriteInt32((matchCase ? 1 : 0) | (wholeWord ? 2 : 0));
        writer.WriteString(query);
        Send(MessageKind.FindText, id, payload);

        Message response;
        using (cancellationToken.Register(() => CancelRequest(id)))
        {
            response = await pending.Completion.Task.ConfigureAwait(false);
        }

        using var owned = response;
        ThrowIfError(response);
        Expect(response, MessageKind.TextMatches);

        var reader = new PayloadReader(response.Payload);
        var matches = new TextMatch[reader.ReadInt32()];
        for (int i = 0; i < matches.Length; i++)
        {
            string text = reader.ReadString() ?? string.Empty;
            var bounds = new PageRect[reader.ReadInt32()];
            for (int r = 0; r < bounds.Length; r++)
            {
                bounds[r] = new PageRect(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
            }

            matches[i] = new TextMatch(text, bounds);
        }

        return matches;
    }

    /// <summary>
    /// Prints pages through the worker. Returns the number of pages sent to the printer, or 0 if
    /// the user cancelled when the job started (for example in a print-to-file Save dialog).
    /// </summary>
    public async Task<int> PrintAsync(int documentId, PrintJob job, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int id = NextRequestId();

        // Printing takes much longer than one tile, so the hang watchdog gets a matching allowance.
        Pending pending = Register(id, TimeSpan.FromSeconds(30 + (10 * job.Pages.Count)));

        byte[] payload = new byte[8 + (4 * job.Pages.Count) + PayloadWriter.SizeOf(job.PrinterName)
            + PayloadWriter.SizeOf(job.Title) + PayloadWriter.SizeOf(job.OutputFile) + 4 + job.DevMode.Length + 8];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(documentId);
        writer.WriteInt32(job.Pages.Count);
        foreach (int page in job.Pages)
        {
            writer.WriteInt32(page);
        }

        writer.WriteString(job.PrinterName);
        writer.WriteString(job.Title);
        writer.WriteString(job.OutputFile);
        writer.WriteInt32(job.DevMode.Length);
        writer.WriteBytes(job.DevMode);
        writer.WriteInt32((int)job.Scaling);
        writer.WriteInt32(job.AutoRotate ? 1 : 0);
        Send(MessageKind.Print, id, payload);

        Message response;
        using (cancellationToken.Register(() => CancelRequest(id)))
        {
            response = await pending.Completion.Task.ConfigureAwait(false);
        }

        using var owned = response;
        ThrowIfError(response);
        Expect(response, MessageKind.Printed);
        return new PayloadReader(response.Payload).ReadInt32();
    }

    public async Task CloseDocumentAsync(int documentId)
    {
        int id = NextRequestId();
        Pending pending = Register(id);
        Span<byte> payload = stackalloc byte[4];
        new PayloadWriter(payload).WriteInt32(documentId);
        Send(MessageKind.Close, id, payload);
        using Message response = await pending.Completion.Task.ConfigureAwait(false);
        ThrowIfError(response);
    }

    /// <summary>
    /// Redacts a document by rebuilding it, and verifies the result (ADR-0006). The worker handles
    /// one request at a time, and this one can take seconds on a long document, so it holds up
    /// rendering for any document open in the same worker.
    /// </summary>
    /// <param name="extraTerms">Text the verifier must also find nowhere in the output.</param>
    /// <exception cref="RedactionFailedException">The rebuilt file failed verification, so none was returned.</exception>
    /// <exception cref="PdfOpenException">The source could not be opened, for example because it is encrypted.</exception>
    public async Task<RedactionResult> RedactAsync(
        ReadOnlyMemory<byte> pdf, IReadOnlyList<RedactionArea> areas, IReadOnlyList<string>? extraTerms = null, CancellationToken cancellationToken = default)
    {
        extraTerms ??= [];
        byte[] header = new byte[8 + (36 * areas.Count) + extraTerms.Sum(PayloadWriter.SizeOf)];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(areas.Count);
        foreach (RedactionArea area in areas)
        {
            writer.WriteInt32(area.PageIndex);
            writer.WriteDouble(area.Rect.Left);
            writer.WriteDouble(area.Rect.Top);
            writer.WriteDouble(area.Rect.Right);
            writer.WriteDouble(area.Rect.Bottom);
        }

        writer.WriteInt32(extraTerms.Count);
        foreach (string term in extraTerms)
        {
            writer.WriteString(term);
        }

        // Rendering, rebuilding and verifying: 5.5 s for 2 pages of a 2,000-page, 4.9 MB file (spike S5).
        int pages = areas.Select(a => a.PageIndex).Distinct().Count();
        TimeSpan timeout = TimeSpan.FromSeconds(60 + (10 * pages) + (pdf.Length / (1024 * 1024)));
        using Message response = await RequestAsync(MessageKind.Redact, header, pdf, timeout, cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        Expect(response, MessageKind.Redacted);

        var reader = new PayloadReader(response.Payload);
        bool passed = reader.ReadInt32() != 0;
        var failures = new VerificationFailure[reader.ReadInt32()];
        for (int i = 0; i < failures.Length; i++)
        {
            failures[i] = new VerificationFailure((RedactionCheck)reader.ReadInt32(), reader.ReadString() ?? string.Empty);
        }

        var warnings = new string[reader.ReadInt32()];
        for (int i = 0; i < warnings.Length; i++)
        {
            warnings[i] = reader.ReadString() ?? string.Empty;
        }

        var report = new VerificationReport(failures, warnings);
        return passed ? new RedactionResult(reader.Remaining.ToArray(), report) : throw new RedactionFailedException(report);
    }

    /// <summary>Encrypts with AES-256 through qpdf in the worker.</summary>
    /// <param name="password">The input's password, if it is already encrypted.</param>
    /// <exception cref="PdfOpenException">The input needs a password, or the one given is wrong.</exception>
    /// <exception cref="WorkerException">qpdf could not process the document (<see cref="WorkerErrorCode.StructureFailed"/>).</exception>
    public Task<byte[]> EncryptAsync(
        ReadOnlyMemory<byte> pdf, string userPassword, string ownerPassword, PdfPermissions permissions, string? password = null, CancellationToken cancellationToken = default)
    {
        byte[] header = TransformHeader(TransformOperation.Encrypt, password, PayloadWriter.SizeOf(userPassword) + PayloadWriter.SizeOf(ownerPassword) + 4, out int offset);
        var writer = new PayloadWriter(header.AsSpan(offset));
        writer.WriteString(userPassword);
        writer.WriteString(ownerPassword);
        writer.WriteInt32(PermissionBits.Encode(permissions));
        return TransformAsync(header, pdf, cancellationToken);
    }

    /// <inheritdoc cref="EncryptAsync"/>
    /// <summary>Removes encryption through qpdf in the worker.</summary>
    public Task<byte[]> DecryptAsync(ReadOnlyMemory<byte> pdf, string password, CancellationToken cancellationToken = default) =>
        TransformAsync(TransformHeader(TransformOperation.Decrypt, password, 0, out _), pdf, cancellationToken);

    /// <inheritdoc cref="EncryptAsync"/>
    /// <summary>Sets document information keys ("/Title" and so on) through qpdf in the worker; a null value removes the key.</summary>
    public Task<byte[]> SetMetadataAsync(
        ReadOnlyMemory<byte> pdf, IReadOnlyDictionary<string, string?> values, string? password = null, CancellationToken cancellationToken = default)
    {
        int size = 4 + values.Sum(v => PayloadWriter.SizeOf(v.Key) + PayloadWriter.SizeOf(v.Value));
        byte[] header = TransformHeader(TransformOperation.SetMetadata, password, size, out int offset);
        var writer = new PayloadWriter(header.AsSpan(offset));
        writer.WriteInt32(values.Count);
        foreach (var (key, value) in values)
        {
            writer.WriteString(key);
            writer.WriteString(value);
        }

        return TransformAsync(header, pdf, cancellationToken);
    }

    /// <inheritdoc cref="EncryptAsync"/>
    /// <summary>Rewrites the whole file through qpdf in the worker, dropping earlier revisions and unreferenced objects.</summary>
    public Task<byte[]> RewriteAsync(ReadOnlyMemory<byte> pdf, string? password = null, CancellationToken cancellationToken = default) =>
        TransformAsync(TransformHeader(TransformOperation.Rewrite, password, 0, out _), pdf, cancellationToken);

    /// <inheritdoc cref="EncryptAsync"/>
    /// <summary>Reads document information keys through qpdf in the worker. Keys the document does not have are left out.</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetMetadataAsync(
        ReadOnlyMemory<byte> pdf, IReadOnlyList<string> keys, string? password = null, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[PayloadWriter.SizeOf(password) + 4 + keys.Sum(PayloadWriter.SizeOf)];
        var writer = new PayloadWriter(header);
        writer.WriteString(password);
        writer.WriteInt32(keys.Count);
        foreach (string key in keys)
        {
            writer.WriteString(key);
        }

        using Message response = await RequestAsync(MessageKind.GetMetadata, header, pdf, StructureTimeout(pdf), cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        Expect(response, MessageKind.Metadata);

        var reader = new PayloadReader(response.Payload);
        var values = new Dictionary<string, string>();
        for (int count = reader.ReadInt32(); count > 0; count--)
        {
            values[reader.ReadString() ?? string.Empty] = reader.ReadString() ?? string.Empty;
        }

        return values;
    }

    /// <summary>Test command: how many documents the worker has open.</summary>
    public async Task<int> CountDocumentsForTestAsync()
    {
        int id = NextRequestId();
        Pending pending = Register(id);
        Send(MessageKind.CountDocumentsForTest, id, []);
        using Message response = await pending.Completion.Task.ConfigureAwait(false);
        ThrowIfError(response);
        return new PayloadReader(response.Payload).ReadInt32();
    }

    /// <summary>Test command: asks the worker to commit this much memory, hold it for a time, then free it.</summary>
    public async Task AllocateForTestAsync(int megabytes, int holdMilliseconds = 0)
    {
        int id = NextRequestId();
        Pending pending = Register(id);
        Span<byte> payload = stackalloc byte[8];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(megabytes);
        writer.WriteInt32(holdMilliseconds);
        Send(MessageKind.AllocateForTest, id, payload);
        using Message response = await pending.Completion.Task.ConfigureAwait(false);
        ThrowIfError(response);
    }

    /// <summary>Kills the worker. Pending requests fail and <see cref="Exited"/> is raised.</summary>
    public void Kill()
    {
        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _watchdog.Dispose();
        _memoryWatch?.Dispose();
        try
        {
            // Closing stdin tells the worker to finish and exit.
            _toWorker.Dispose();
            if (!_process.WaitForExit(TimeSpan.FromSeconds(2)))
            {
                Kill();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            Kill();
        }

        _job?.Dispose();
        _process.Dispose();
    }

    private void SendOpen(int id, ReadOnlyMemory<byte> data, string? password)
    {
        byte[]? passwordBytes = password is null ? null : Encoding.UTF8.GetBytes(password);
        byte[] header = new byte[4 + (passwordBytes?.Length ?? 0)];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(passwordBytes?.Length ?? -1);
        writer.WriteBytes(passwordBytes);
        Send(MessageKind.Open, id, header, data.Span);
    }

    /// <summary>Sends a request whose payload is a header and then a document, and waits for the answer.</summary>
    /// <summary>
    /// Changes the document's annotations in the worker with qpdf (<c>QpdfAnnotations.Apply</c>) and
    /// returns the new document. Its encryption is kept.
    /// </summary>
    /// <exception cref="AnnotationsNotAllowedException">The document's permissions forbid changing comments.</exception>
    public async Task<byte[]> EditAnnotationsAsync(ReadOnlyMemory<byte> pdf, string? password, IReadOnlyList<AnnotationEdit> edits, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[PayloadWriter.SizeOf(password) + AnnotationWire.SizeOf(edits)];
        var writer = new PayloadWriter(header);
        writer.WriteString(password);
        AnnotationWire.Write(ref writer, edits);

        using Message response = await RequestAsync(MessageKind.EditAnnotations, header, pdf, StructureTimeout(pdf), cancellationToken).ConfigureAwait(false);
        if (response.Kind == MessageKind.Error && (WorkerErrorCode)new PayloadReader(response.Payload).ReadInt32() == WorkerErrorCode.AnnotationsNotAllowed)
        {
            throw new AnnotationsNotAllowedException();
        }

        ThrowIfError(response);
        Expect(response, MessageKind.Transformed);
        return response.Payload.ToArray();
    }

    /// <summary>
    /// Sets the document's title, author, subject and keywords in the worker with qpdf
    /// (<c>QpdfMetadata.EditDetails</c>) and returns the new document. Its encryption is kept.
    /// </summary>
    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions forbid changing it.</exception>
    /// <exception cref="UnreadableMetadataException">Its XMP metadata could not be read; nothing was changed.</exception>
    public async Task<byte[]> EditDetailsAsync(ReadOnlyMemory<byte> pdf, string? password, DocumentDetails details, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[PayloadWriter.SizeOf(password) + PayloadWriter.SizeOf(details.Title) + PayloadWriter.SizeOf(details.Author)
            + PayloadWriter.SizeOf(details.Subject) + PayloadWriter.SizeOf(details.Keywords)];
        var writer = new PayloadWriter(header);
        writer.WriteString(password);
        writer.WriteString(details.Title);
        writer.WriteString(details.Author);
        writer.WriteString(details.Subject);
        writer.WriteString(details.Keywords);

        using Message response = await RequestAsync(MessageKind.EditDetails, header, pdf, StructureTimeout(pdf), cancellationToken).ConfigureAwait(false);
        if (response.Kind == MessageKind.Error)
        {
            var reader = new PayloadReader(response.Payload);
            WorkerErrorCode code = (WorkerErrorCode)reader.ReadInt32();
            reader.ReadInt32();
            if (code == WorkerErrorCode.ChangeNotAllowed)
            {
                throw new DocumentChangeNotAllowedException();
            }

            if (code == WorkerErrorCode.UnreadableMetadata)
            {
                throw new UnreadableMetadataException(Encoding.UTF8.GetString(reader.Remaining));
            }
        }

        ThrowIfError(response);
        Expect(response, MessageKind.Transformed);
        return response.Payload.ToArray();
    }

    /// <summary>The document's comments (markup annotations), in page order; see <see cref="PageAnnotation"/>.</summary>
    public async Task<IReadOnlyList<PageAnnotation>> GetAnnotationsAsync(int documentId, int pageCount, TimeSpan timeout, CancellationToken cancellationToken = default, bool withMarkedText = true)
    {
        byte[] header = new byte[8];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteInt32(withMarkedText ? 1 : 0);
        using Message response = await RequestAsync(MessageKind.GetAnnotations, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        Expect(response, MessageKind.Annotations);
        var reader = new PayloadReader(response.Payload);
        return AnnotationWire.ReadAnnotations(ref reader, pageCount);
    }

    /// <summary>What hidden information the document holds; see <c>QpdfSanitize.Find</c>.</summary>
    public async Task<HiddenFindings> FindHiddenInformationAsync(int documentId, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[4];
        new PayloadWriter(header).WriteInt32(documentId);
        using Message response = await RequestAsync(MessageKind.FindHiddenInformation, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        Expect(response, MessageKind.HiddenInformation);
        var reader = new PayloadReader(response.Payload);
        return ReadFindings(ref reader);
    }

    /// <summary>A new version without the hidden information asked for; see <c>QpdfSanitize.Remove</c>.</summary>
    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions forbid it.</exception>
    public async Task<(byte[] Pdf, HiddenFindings Removed)> RemoveHiddenInformationAsync(int documentId, HiddenInformation remove, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[8];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteInt32((remove.Details ? 1 : 0) | (remove.Attachments ? 2 : 0) | (remove.Comments ? 4 : 0) | (remove.Scripts ? 8 : 0));
        using Message response = await RequestAsync(MessageKind.RemoveHiddenInformation, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        if (response.Kind == MessageKind.Error && (WorkerErrorCode)new PayloadReader(response.Payload).ReadInt32() == WorkerErrorCode.ChangeNotAllowed)
        {
            throw new DocumentChangeNotAllowedException();
        }

        ThrowIfError(response);
        Expect(response, MessageKind.Sanitized);
        var reader = new PayloadReader(response.Payload);
        HiddenFindings removed = ReadFindings(ref reader);
        return (reader.Remaining.ToArray(), removed);
    }

    /// <summary>The document with a file attached (Q57).</summary>
    public async Task<byte[]> AttachAsync(int documentId, string name, string description, byte[] data, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[4 + PayloadWriter.SizeOf(name) + PayloadWriter.SizeOf(description) + 4];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteString(name);
        writer.WriteString(description);
        writer.WriteInt32(data.Length);
        return await ChangeAsync(MessageKind.Attach, header, data, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The document without one of its attached files (Q57).</summary>
    public async Task<byte[]> DetachAsync(int documentId, int index, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[8];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteInt32(index);
        return await ChangeAsync(MessageKind.Detach, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The document with a bookmark added (1), renamed (2) or deleted (3), the bookmark numbered as
    /// <see cref="GetOutlineAsync"/> lists them, depth first (Q65).
    /// </summary>
    public async Task<byte[]> EditOutlineAsync(int documentId, int operation, int? bookmark, int page, string title, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[16 + PayloadWriter.SizeOf(title)];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteInt32(operation);
        writer.WriteInt32(bookmark ?? -1);
        writer.WriteInt32(page);
        writer.WriteString(title);
        return await ChangeAsync(MessageKind.EditOutline, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The words Windows recognizes on a page, in points on the page as shown, and the language used (Q71).</summary>
    /// <exception cref="OcrUnavailableException">Text recognition is not available, or not for the language.</exception>
    public async Task<RecognizedPage> RecognizeTextAsync(int documentId, int page, string? language, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[8 + PayloadWriter.SizeOf(language ?? string.Empty)];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteInt32(page);
        writer.WriteString(language ?? string.Empty);
        using Message response = await RequestAsync(MessageKind.RecognizeText, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        if (response.Kind == MessageKind.Error)
        {
            var error = new PayloadReader(response.Payload);
            if ((WorkerErrorCode)error.ReadInt32() == WorkerErrorCode.OcrUnavailable)
            {
                error.ReadInt32();
                throw new OcrUnavailableException(System.Text.Encoding.UTF8.GetString(error.Remaining));
            }
        }

        ThrowIfError(response);
        Expect(response, MessageKind.Recognized);
        var reader = new PayloadReader(response.Payload);
        string used = reader.ReadString() ?? string.Empty;
        return new RecognizedPage(OcrWire.Read(ref reader), used);
    }

    /// <summary>The document with a form field added (Q82), or, with <paramref name="remove"/>, the field of that name removed.</summary>
    /// <exception cref="FieldNameTakenException">A field of that name is already in the form.</exception>
    public async Task<byte[]> EditFormFieldsAsync(int documentId, NewFormField field, bool remove, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[16 + 32 + PayloadWriter.SizeOf(field.Name) + 8 + field.Options.Sum(PayloadWriter.SizeOf) + PayloadWriter.SizeOf(field.ExportValue)];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteInt32(remove ? 2 : 1);
        writer.WriteInt32((int)field.Kind);
        writer.WriteInt32(field.Page);
        writer.WriteDouble(field.Bounds.Left);
        writer.WriteDouble(field.Bounds.Top);
        writer.WriteDouble(field.Bounds.Right);
        writer.WriteDouble(field.Bounds.Bottom);
        writer.WriteString(field.Name);
        writer.WriteInt32(field.Multiline ? 1 : 0);
        writer.WriteInt32(field.Options.Count);
        foreach (string option in field.Options)
        {
            writer.WriteString(option);
        }

        writer.WriteString(field.ExportValue);
        using Message response = await RequestAsync(MessageKind.EditFormFields, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        if (response.Kind == MessageKind.Error && (WorkerErrorCode)new PayloadReader(response.Payload).ReadInt32() == WorkerErrorCode.FieldNameTaken)
        {
            throw new FieldNameTakenException(field.Name);
        }

        return ExpectChange(response);
    }

    /// <summary>A PDF listing the document's comments page by page (Q81).</summary>
    public async Task<byte[]> SummarizeCommentsAsync(int documentId, string name, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[4 + PayloadWriter.SizeOf(name)];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteString(name);
        return await ChangeAsync(MessageKind.SummarizeComments, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A Word document (.docx) of the document's text and pictures (Q79).</summary>
    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions do not allow copying its text.</exception>
    public async Task<byte[]> ExportWordAsync(int documentId, string title, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[4 + PayloadWriter.SizeOf(title)];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteString(title);
        return await ChangeAsync(MessageKind.ExportWord, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The document with recognized words added to their pages as invisible text (Q71).</summary>
    public async Task<byte[]> AddTextLayerAsync(int documentId, IReadOnlyList<PageWords> pages, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[8 + pages.Sum(p => 4 + OcrWire.SizeOf(p.Words))];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteInt32(pages.Count);
        foreach (PageWords page in pages)
        {
            writer.WriteInt32(page.PageIndex);
            OcrWire.Write(ref writer, page.Words);
        }

        return await ChangeAsync(MessageKind.AddTextLayer, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The document compressed: streams packed tighter and, with a strength that allows it, pictures made smaller (Q70).</summary>
    public async Task<CompressionResult> CompressAsync(int documentId, CompressionStrength strength, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[8];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteInt32((int)strength);
        using Message response = await RequestAsync(MessageKind.Compress, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        if (response.Kind == MessageKind.Error && (WorkerErrorCode)new PayloadReader(response.Payload).ReadInt32() == WorkerErrorCode.ChangeNotAllowed)
        {
            throw new DocumentChangeNotAllowedException();
        }

        ThrowIfError(response);
        Expect(response, MessageKind.Compressed);
        var reader = new PayloadReader(response.Payload);
        int pictures = reader.ReadInt32(), streams = reader.ReadInt32();
        return new CompressionResult(reader.Remaining.ToArray(), pictures, streams);
    }

    /// <summary>How long compressing may take: a minute, and three seconds a megabyte.</summary>
    public static TimeSpan CompressTimeout(long length) => TimeSpan.FromSeconds(60 + (3 * (length / (1024 * 1024))));

    /// <summary>The document with an unsigned signature in an incremental update, ready to sign (Q67).</summary>
    public async Task<PreparedSignature> PrepareSignatureAsync(int documentId, DigitalSignatureRequest signature, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[12 + 32 + PayloadWriter.SizeOf(signature.SignerName) + PayloadWriter.SizeOf(signature.Reason) + PayloadWriter.SizeOf(signature.Location) + 12];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteInt32(signature.Page);
        writer.WriteInt32(signature.Bounds is null ? 0 : 1);
        PageRect bounds = signature.Bounds ?? default;
        writer.WriteDouble(bounds.Left);
        writer.WriteDouble(bounds.Top);
        writer.WriteDouble(bounds.Right);
        writer.WriteDouble(bounds.Bottom);
        writer.WriteString(signature.SignerName);
        writer.WriteString(signature.Reason);
        writer.WriteString(signature.Location);
        writer.WriteInt64(signature.Time.UtcTicks);
        writer.WriteInt32((int)signature.Time.Offset.TotalMinutes);
        using Message response = await RequestAsync(MessageKind.PrepareSignature, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        Expect(response, MessageKind.PreparedSignature);
        var reader = new PayloadReader(response.Payload);
        long start = reader.ReadInt64(), end = reader.ReadInt64();
        byte[] pdf = reader.Remaining.ToArray();
        if (start <= 0 || end <= start || end > pdf.Length || pdf[start] != (byte)'<' || pdf[end - 1] != (byte)'>')
        {
            throw new InvalidDataException("The worker's signature placeholder is not where it says.");
        }

        return new PreparedSignature(pdf, start, end);
    }

    /// <summary>A PDF of one page for each image (Q63).</summary>
    public async Task<byte[]> ImagesToPdfAsync(IReadOnlyList<ImageInput> images, CancellationToken cancellationToken = default)
    {
        // [int32 n] then each image's fixed fields followed by its bytes.
        long total = images.Sum(i => (long)i.Data.Length);
        byte[] payload = new byte[4 + (images.Count * 28) + total];
        new PayloadWriter(payload).WriteInt32(images.Count);
        int at = 4;
        foreach (ImageInput image in images)
        {
            var fields = new PayloadWriter(payload.AsSpan(at, 28));
            fields.WriteInt32((int)image.Encoding);
            fields.WriteInt32(image.Width);
            fields.WriteInt32(image.Height);
            fields.WriteDouble(image.Dpi);
            fields.WriteInt32(image.QuarterTurns);
            fields.WriteInt32(image.Data.Length);
            at += 28;
            image.Data.CopyTo(payload.AsSpan(at));
            at += image.Data.Length;
        }

        TimeSpan timeout = TimeSpan.FromSeconds(60 + (total / (4 * 1024 * 1024)));
        using Message response = await RequestAsync(MessageKind.ImagesToPdf, payload, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        Expect(response, MessageKind.Transformed);
        return response.Payload.ToArray();
    }

    /// <summary>The document with a header and footer on every page (Q62).</summary>
    public async Task<byte[]> AddHeaderFooterAsync(int documentId, HeaderFooter spec, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[8 + spec.Texts.Sum(PayloadWriter.SizeOf) + 16 + 4 + PayloadWriter.SizeOf(spec.Date)];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteInt32(1);
        foreach (string text in spec.Texts)
        {
            writer.WriteString(text);
        }

        writer.WriteDouble(spec.FontSize);
        writer.WriteDouble(spec.Margin);
        writer.WriteInt32(spec.FirstNumber);
        writer.WriteString(spec.Date);
        return await ChangeAsync(MessageKind.AddPageMarks, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The document with a watermark on every page (Q62).</summary>
    public async Task<byte[]> AddWatermarkAsync(int documentId, Watermark spec, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[8 + PayloadWriter.SizeOf(spec.Text) + 24 + 24];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteInt32(2);
        writer.WriteString(spec.Text);
        writer.WriteDouble(spec.FontSize);
        writer.WriteDouble(spec.Opacity);
        writer.WriteDouble(spec.Angle);
        writer.WriteDouble(spec.Color.R);
        writer.WriteDouble(spec.Color.G);
        writer.WriteDouble(spec.Color.B);
        return await ChangeAsync(MessageKind.AddPageMarks, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The document's form and its fields' widgets (Q59).</summary>
    public async Task<DocumentForm> GetFormAsync(int documentId, int pageCount, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[4];
        new PayloadWriter(header).WriteInt32(documentId);
        using Message response = await RequestAsync(MessageKind.GetForm, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        Expect(response, MessageKind.Form);
        var reader = new PayloadReader(response.Payload);
        return FormWire.ReadForm(ref reader, pageCount);
    }

    /// <summary>The document with its form filled in, as an incremental update (Q59).</summary>
    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions forbid filling in its form.</exception>
    /// <exception cref="FormFieldNotFillableException">A field is read-only or cannot be filled here.</exception>
    public async Task<byte[]> FillFormAsync(int documentId, IReadOnlyList<FormEdit> edits, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[4 + FormWire.SizeOf(edits)];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        FormWire.Write(ref writer, edits);
        using Message response = await RequestAsync(MessageKind.FillForm, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        if (response.Kind == MessageKind.Error && (WorkerErrorCode)new PayloadReader(response.Payload).ReadInt32() is WorkerErrorCode.FieldNotFillable)
        {
            throw new FormFieldNotFillableException("A form field could not be filled in.");
        }

        return ExpectChange(response);
    }

    /// <summary>The document with text replaced, and what was replaced (Q58). <see cref="TextReplaceResult.Pdf"/> is null when nothing was.</summary>
    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions forbid it.</exception>
    public async Task<TextReplaceResult> ReplaceTextAsync(int documentId, TextReplaceRequest replace, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[4 + PayloadWriter.SizeOf(replace.Query) + PayloadWriter.SizeOf(replace.Replacement) + 12];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteString(replace.Query);
        writer.WriteString(replace.Replacement);
        writer.WriteInt32((replace.MatchCase ? 1 : 0) | (replace.WholeWords ? 2 : 0));
        writer.WriteInt32(replace.Page ?? -1);
        writer.WriteInt32(replace.Index ?? -1);
        using Message response = await RequestAsync(MessageKind.ReplaceText, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        if (response.Kind == MessageKind.Error && (WorkerErrorCode)new PayloadReader(response.Payload).ReadInt32() == WorkerErrorCode.ChangeNotAllowed)
        {
            throw new DocumentChangeNotAllowedException();
        }

        ThrowIfError(response);
        Expect(response, MessageKind.Replaced);
        var reader = new PayloadReader(response.Payload);
        int replaced = reader.ReadInt32(), standard = reader.ReadInt32(), hidden = reader.ReadInt32(), notReplaced = reader.ReadInt32(), pastMargin = reader.ReadInt32();
        if (replaced < 0 || standard < 0 || standard > replaced || hidden < 0 || notReplaced < 0 || pastMargin < 0)
        {
            throw new InvalidDataException("The worker sent impossible counts.");
        }

        byte[] pdf = reader.Remaining.ToArray();
        if ((replaced > 0) != (pdf.Length > 0))
        {
            throw new InvalidDataException("The worker's answer does not match its counts.");
        }

        return new TextReplaceResult(pdf.Length > 0 ? pdf : null, replaced, standard, hidden, notReplaced, pastMargin);
    }

    private async Task<byte[]> ChangeAsync(MessageKind kind, byte[] header, ReadOnlyMemory<byte> body, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using Message response = await RequestAsync(kind, header, body, timeout, cancellationToken).ConfigureAwait(false);
        return ExpectChange(response);
    }

    private static byte[] ExpectChange(Message response)
    {
        if (response.Kind == MessageKind.Error && (WorkerErrorCode)new PayloadReader(response.Payload).ReadInt32() == WorkerErrorCode.ChangeNotAllowed)
        {
            throw new DocumentChangeNotAllowedException();
        }

        ThrowIfError(response);
        Expect(response, MessageKind.Transformed);
        return response.Payload.ToArray();
    }

    private static HiddenFindings ReadFindings(ref PayloadReader reader)
    {
        int details = reader.ReadInt32(), attachments = reader.ReadInt32(), comments = reader.ReadInt32(), scripts = reader.ReadInt32();
        if (attachments < 0 || comments < 0 || scripts < 0)
        {
            throw new InvalidDataException("The worker sent impossible counts.");
        }

        return new HiddenFindings(details != 0, attachments, comments, scripts);
    }

    /// <summary>The document's signatures, checked in the worker; see <see cref="PdfSignatures.Check"/>.</summary>
    public async Task<IReadOnlyList<DocumentSignature>> GetSignaturesAsync(int documentId, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[4];
        new PayloadWriter(header).WriteInt32(documentId);
        using Message response = await RequestAsync(MessageKind.GetSignatures, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        Expect(response, MessageKind.Signatures);
        var reader = new PayloadReader(response.Payload);
        return SignatureWire.Read(ref reader);
    }

    /// <summary>Makes the document's comments part of its pages; see <c>QpdfFlatten.FlattenComments</c>.</summary>
    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions forbid it.</exception>
    public async Task<(byte[] Pdf, int Flattened, int Left)> FlattenCommentsAsync(int documentId, TimeSpan timeout, CancellationToken cancellationToken = default, bool formFields = false)
    {
        byte[] header = new byte[formFields ? 8 : 4];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        if (formFields)
        {
            writer.WriteInt32(1);
        }

        using Message response = await RequestAsync(MessageKind.FlattenComments, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        if (response.Kind == MessageKind.Error && (WorkerErrorCode)new PayloadReader(response.Payload).ReadInt32() == WorkerErrorCode.ChangeNotAllowed)
        {
            throw new DocumentChangeNotAllowedException();
        }

        ThrowIfError(response);
        Expect(response, MessageKind.Flattened);
        var reader = new PayloadReader(response.Payload);
        int flattened = reader.ReadInt32(), left = reader.ReadInt32();
        if (flattened < 0 || left < 0)
        {
            throw new InvalidDataException("The worker sent impossible counts.");
        }

        return (reader.Remaining.ToArray(), flattened, left);
    }

    /// <summary>The document's attached files; see <c>QpdfAttachments.List</c>. Everything read is checked.</summary>
    public async Task<IReadOnlyList<AttachedFile>> GetAttachmentsAsync(int documentId, int pageCount, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[4];
        new PayloadWriter(header).WriteInt32(documentId);
        using Message response = await RequestAsync(MessageKind.GetAttachments, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        Expect(response, MessageKind.Attachments);
        var reader = new PayloadReader(response.Payload);
        int count = reader.ReadInt32();
        if (count is < 0 or > AttachedFile.MaxListed)
        {
            throw new InvalidDataException("The worker sent an impossible number of attachments.");
        }

        var files = new List<AttachedFile>(count);
        for (int i = 0; i < count; i++)
        {
            int index = reader.ReadInt32();
            string name = reader.ReadString() ?? string.Empty, description = reader.ReadString() ?? string.Empty;
            long size = reader.ReadInt64();
            int page = reader.ReadInt32();
            if (index != i)
            {
                throw new InvalidDataException("The worker sent attachments out of order.");
            }

            files.Add(new AttachedFile(i, Limit(name), Limit(description), size >= 0 ? size : null, page >= 0 && page < pageCount ? page : null));
        }

        return files;

        static string Limit(string text) => text.Length <= 1_000 ? text : text[..1_000];
    }

    /// <summary>An attachment's data, decoded; refused if larger than <see cref="AttachedFile.MaxSize"/>.</summary>
    public async Task<byte[]> GetAttachmentDataAsync(int documentId, int index, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[8];
        var writer = new PayloadWriter(header);
        writer.WriteInt32(documentId);
        writer.WriteInt32(index);
        using Message response = await RequestAsync(MessageKind.GetAttachmentData, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        Expect(response, MessageKind.AttachmentData);
        return response.Payload.Length <= AttachedFile.MaxSize ? response.Payload.ToArray() : throw new InvalidDataException("The worker sent an attachment larger than allowed.");
    }

    /// <summary>What the document holds that this app never runs or opens; see <c>QpdfActiveContent.Scan</c>.</summary>
    public async Task<ActiveContent> GetActiveContentAsync(int documentId, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[4];
        new PayloadWriter(header).WriteInt32(documentId);
        using Message response = await RequestAsync(MessageKind.GetActiveContent, header, ReadOnlyMemory<byte>.Empty, timeout, cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        Expect(response, MessageKind.ActiveContent);
        var reader = new PayloadReader(response.Payload);
        int flags = reader.ReadInt32(), attached = reader.ReadInt32();
        return new ActiveContent((flags & 1) != 0, Math.Clamp(attached, 0, ActiveContent.MaxObjects), (flags & 2) != 0, (flags & 4) != 0, (flags & 8) != 0, (flags & 16) != 0, (flags & 32) != 0);
    }

    private async Task<Message> RequestAsync(
        MessageKind kind, byte[] header, ReadOnlyMemory<byte> body, TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int id = NextRequestId();
        Pending pending = Register(id, timeout);
        using (cancellationToken.Register(() => CancelRequest(id)))
        {
            // A large document takes a moment to write, so it is sent off the caller's thread.
            await Task.Run(() => Send(kind, id, header, body.Span), CancellationToken.None).ConfigureAwait(false);
            return await pending.Completion.Task.ConfigureAwait(false);
        }
    }

    // [int32 operation][password], then room for the operation's own fields, which start at offset.
    private static byte[] TransformHeader(TransformOperation operation, string? password, int fieldsSize, out int offset)
    {
        offset = 4 + PayloadWriter.SizeOf(password);
        byte[] header = new byte[offset + fieldsSize];
        var writer = new PayloadWriter(header);
        writer.WriteInt32((int)operation);
        writer.WriteString(password);
        return header;
    }

    private async Task<byte[]> TransformAsync(byte[] header, ReadOnlyMemory<byte> pdf, CancellationToken cancellationToken)
    {
        using Message response = await RequestAsync(MessageKind.Transform, header, pdf, StructureTimeout(pdf), cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        Expect(response, MessageKind.Transformed);
        return response.Payload.ToArray();
    }

    // qpdf reads and writes the whole file; allow for large ones.
    private static TimeSpan StructureTimeout(ReadOnlyMemory<byte> pdf) => StructureTimeout(pdf.Length);

    /// <summary>How long qpdf may take over a document of this many bytes.</summary>
    public static TimeSpan StructureTimeout(long length) => TimeSpan.FromSeconds(30 + (length / (1024 * 1024)));

    // A late answer to a cancelled request. An open that completed anyway would leave its document
    // open in the worker until the worker exits (spike finding 13), so it is closed here.
    private void Discard(Message message)
    {
        try
        {
            if (message.Kind == MessageKind.Opened)
            {
                Span<byte> payload = stackalloc byte[4];
                new PayloadWriter(payload).WriteInt32(new PayloadReader(message.Payload).ReadInt32());
                Send(MessageKind.Close, 0, payload);
            }
        }
        catch (WorkerExitedException)
        {
            // The worker has gone, and the document with it.
        }
        finally
        {
            message.Dispose();
        }
    }

    private void SendRenderTile(int id, int documentId, int pageIndex, double pixelsPerPoint, PixelRegion region, bool hideComments = false)
    {
        Span<byte> payload = stackalloc byte[36];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(documentId);
        writer.WriteInt32(pageIndex);
        writer.WriteDouble(pixelsPerPoint);
        writer.WriteInt32(region.Left);
        writer.WriteInt32(region.Top);
        writer.WriteInt32(region.Width);
        writer.WriteInt32(region.Height);
        writer.WriteInt32(hideComments ? 1 : 0);
        Send(MessageKind.RenderTile, id, writer.Written);
    }

    private void SendPageRequest(MessageKind kind, int id, int documentId, int pageIndex)
    {
        Span<byte> payload = stackalloc byte[8];
        var writer = new PayloadWriter(payload);
        writer.WriteInt32(documentId);
        writer.WriteInt32(pageIndex);
        Send(kind, id, writer.Written);
    }

    private void CancelRequest(int id)
    {
        if (!_pending.TryRemove(id, out Pending? pending))
        {
            return;
        }

        pending.Completion.TrySetCanceled();
        try
        {
            Span<byte> payload = stackalloc byte[4];
            new PayloadWriter(payload).WriteInt32(id);
            Send(MessageKind.Cancel, 0, payload);
        }
        catch (WorkerExitedException)
        {
            // Nothing to cancel in a worker that has gone.
        }
    }

    private void Send(MessageKind kind, int id, ReadOnlySpan<byte> first, ReadOnlySpan<byte> second = default)
    {
        if (_exited || _disposed)
        {
            Fail(id);
            throw new WorkerExitedException();
        }

        try
        {
            lock (_writeLock)
            {
                MessageIO.Write(_toWorker, kind, id, first, second);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            Fail(id);
            throw new WorkerExitedException();
        }
    }

    private void ReadResponses()
    {
        try
        {
            while (MessageIO.TryRead(_fromWorker, out Message message))
            {
                if (_pending.TryRemove(message.RequestId, out Pending? pending))
                {
                    if (!pending.Completion.TrySetResult(message))
                    {
                        Discard(message);
                    }
                }
                else
                {
                    // The request was cancelled after the worker had started it, or needs no answer.
                    Discard(message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or InvalidDataException or ObjectDisposedException)
        {
            _options.Log?.Invoke($"Worker connection ended: {ex.GetType().Name}");
        }
        finally
        {
            OnWorkerGone();
        }
    }

    private void OnWorkerGone()
    {
        _exited = true;
        foreach (int id in _pending.Keys)
        {
            Fail(id);
        }

        if (_disposed)
        {
            return;
        }

        int? exitCode = null;
        try
        {
            if (_process.WaitForExit(TimeSpan.FromSeconds(2)))
            {
                exitCode = _process.ExitCode;
            }
        }
        catch (Exception ex)
        {
            // This runs on the reader thread, where an escaping exception would crash the app.
            // Reading the exit code can race with Dispose (seen as UnauthorizedAccessException);
            // the exit code is only diagnostic, so report it as unknown.
            _options.Log?.Invoke($"Could not read the worker's exit code: {ex.GetType().Name}");
        }

        Exited?.Invoke(this, new WorkerExit(exitCode));
    }

    // macOS enforces neither RLIMIT_DATA nor RLIMIT_AS for mapped memory, so the cap there is a
    // check of the worker's footprint every 250 ms. It is softer than the Windows and Linux
    // limits: the worker is stopped rather than refused one allocation, and it can overshoot
    // between checks. A stopped worker is restarted by its session like any crash.
    private void CheckMemory()
    {
        if (!OperatingSystem.IsMacOS() || _exited || _disposed || _options.MemoryLimitBytes is not long limit)
        {
            return;
        }

        try
        {
            if (MacMemoryFootprint.Of(_process.Id) is long footprint && footprint > limit)
            {
                _options.Log?.Invoke($"The worker used {footprint / (1024 * 1024)} MB, over its {limit / (1024 * 1024)} MB limit; stopping it.");
                Kill();
            }
        }
        catch (InvalidOperationException)
        {
            // The process object was disposed between the check above and reading its id.
        }
    }

    private void CheckForHungRequests()
    {
        long now = Stopwatch.GetTimestamp();
        foreach (Pending pending in _pending.Values)
        {
            TimeSpan timeout = pending.Timeout ?? _options.RequestTimeout;
            if (Stopwatch.GetElapsedTime(pending.StartedAt, now) > timeout)
            {
                _options.Log?.Invoke($"A request took longer than {timeout.TotalSeconds:0} s; stopping the worker.");
                Kill();
                return;
            }
        }
    }

    private int NextRequestId() => Interlocked.Increment(ref _nextRequestId);

    private Pending Register(int id, TimeSpan? timeout = null)
    {
        var pending = new Pending(Stopwatch.GetTimestamp(), timeout);
        _pending[id] = pending;
        return pending;
    }

    private void Fail(int id)
    {
        if (_pending.TryRemove(id, out Pending? pending))
        {
            pending.Completion.TrySetException(new WorkerExitedException());
        }
    }

    private static void ThrowIfError(in Message response)
    {
        if (response.Kind != MessageKind.Error)
        {
            return;
        }

        var reader = new PayloadReader(response.Payload);
        var code = (WorkerErrorCode)reader.ReadInt32();
        int detail = reader.ReadInt32();
        string message = Encoding.UTF8.GetString(reader.Remaining);
        if (code == WorkerErrorCode.OpenFailed)
        {
            throw new PdfOpenException((PdfOpenError)detail);
        }

        throw new WorkerException(code, message);
    }

    private static void Expect(in Message response, MessageKind kind)
    {
        if (response.Kind != kind)
        {
            throw new InvalidDataException($"Expected a {kind} response but received {response.Kind}.");
        }
    }

    private sealed class Pending(long startedAt, TimeSpan? timeout)
    {
        public long StartedAt { get; } = startedAt;

        /// <summary>Overrides the default hang timeout for slow requests such as printing.</summary>
        public TimeSpan? Timeout { get; } = timeout;

        public TaskCompletionSource<Message> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
