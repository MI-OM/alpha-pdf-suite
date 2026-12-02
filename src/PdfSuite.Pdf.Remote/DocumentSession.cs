using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Remote;

public enum SessionState
{
    Ready,
    Restarting,
    Failed,
}

/// <summary>
/// One open document backed by a worker process. If the worker exits unexpectedly, the
/// session starts a new one and reopens the document; requests made meanwhile wait for it.
/// Repeated crashes in a short time end the session in <see cref="SessionState.Failed"/>,
/// so a document that crashes the engine cannot keep restarting it.
/// </summary>
public sealed class DocumentSession : IDisposable
{
    private const int MaxRestarts = 3;
    private static readonly TimeSpan RestartWindow = TimeSpan.FromSeconds(30);

    private readonly Func<WorkerClient> _startWorker;
    private readonly byte[] _data;
    private readonly string? _password;
    private readonly object _gate = new();
    private readonly Queue<DateTime> _recentRestarts = new();
    private WorkerClient _client;
    private RemoteDocument _remote;
    private Task _ready = Task.CompletedTask;

    // Completed once the session has dealt with the current worker's exit: a restart has begun,
    // or the session has failed. A request that saw the worker go waits for it before asking again.
    private TaskCompletionSource _exitHandled = NewExitSignal();
    private bool _disposed;

    private DocumentSession(Func<WorkerClient> startWorker, byte[] data, string? password, WorkerClient client, RemoteDocument remote)
    {
        _startWorker = startWorker;
        _data = data;
        _password = password;
        _client = client;
        _remote = remote;
        PageSizes = remote.PageSizes;
        client.Exited += OnWorkerExited;
    }

    /// <summary>Raised on a background thread when the session's state changes.</summary>
    public event Action<SessionState>? StateChanged;

    public IReadOnlyList<PageSize> PageSizes { get; }

    public SessionState State { get; private set; } = SessionState.Ready;

    public int WorkerProcessId
    {
        get
        {
            lock (_gate)
            {
                return _client.ProcessId;
            }
        }
    }

    /// <exception cref="PdfOpenException">The document could not be opened.</exception>
    public static async Task<DocumentSession> OpenAsync(
        Func<WorkerClient> startWorker, byte[] data, string? password, CancellationToken cancellationToken = default)
    {
        WorkerClient client = startWorker();
        try
        {
            RemoteDocument remote = await client.OpenAsync(data, password, cancellationToken).ConfigureAwait(false);
            return new DocumentSession(startWorker, data, password, client, remote);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>Whether pages are drawn without their comments (View, Hide Comments; Q81). Form fields still show.</summary>
    public bool HideComments { get; set; }

    public async Task<RenderedTile> RenderTileAsync(
        int pageIndex, double pixelsPerPoint, PixelRegion region, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.RenderTileAsync(documentId, pageIndex, pixelsPerPoint, region, cancellationToken, HideComments).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TextLine>> GetTextLinesAsync(int pageIndex, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.GetTextLinesAsync(documentId, pageIndex, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Finds text on one page. If the worker stops during the request, this waits for the session
    /// to restart it and asks once more, so a search can carry on past a crash. A page that stops
    /// the worker twice ends in <see cref="WorkerExitedException"/>.
    /// </summary>
    public async Task<IReadOnlyList<TextMatch>> FindTextAsync(
        int pageIndex, string query, bool matchCase = false, bool wholeWord = false, CancellationToken cancellationToken = default)
    {
        var (client, documentId, exitHandled) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await client.FindTextAsync(documentId, pageIndex, query, matchCase, wholeWord, cancellationToken).ConfigureAwait(false);
        }
        catch (WorkerExitedException)
        {
            // The client fails its requests before it raises Exited, so the session may not know yet
            // that the worker has gone. Asking again now would reach the same, dead worker.
            await exitHandled.WaitAsync(cancellationToken).ConfigureAwait(false);
            (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
            return await client.FindTextAsync(documentId, pageIndex, query, matchCase, wholeWord, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The document's bytes as opened, for saving a copy or for page operations.</summary>
    public ReadOnlyMemory<byte> Data => _data;

    /// <summary>
    /// A new document from this one's pages (source 0) and any others', built in the worker; this
    /// session's document is not changed. Its password is used, and its encryption kept.
    /// </summary>
    public async Task<byte[]> RebuildPagesAsync(IReadOnlyList<PageSpec> pages, IReadOnlyList<PageSource>? others = null, CancellationToken cancellationToken = default)
    {
        var (client, _, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        List<PageSource> sources = [new PageSource(_data, _password), .. others ?? []];
        return await client.RebuildPagesAsync(sources, pages, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The document with <paramref name="edits"/> applied, as a new file; this session's document is not changed.</summary>
    /// <exception cref="AnnotationsNotAllowedException">The document's permissions forbid changing comments.</exception>
    public async Task<byte[]> EditAnnotationsAsync(IReadOnlyList<AnnotationEdit> edits, CancellationToken cancellationToken = default)
    {
        var (client, _, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.EditAnnotationsAsync(_data, _password, edits, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The document with new details, as a new file; this session's document is not changed.</summary>
    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions forbid changing it.</exception>
    /// <exception cref="UnreadableMetadataException">Its XMP metadata could not be read; nothing was changed.</exception>
    public async Task<byte[]> EditDetailsAsync(DocumentDetails details, CancellationToken cancellationToken = default)
    {
        var (client, _, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.EditDetailsAsync(_data, _password, details, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The document's comments, in page order.</summary>
    public async Task<IReadOnlyList<PageAnnotation>> GetAnnotationsAsync(CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.GetAnnotationsAsync(documentId, PageSizes.Count, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The password the document was opened with, to reopen an edited copy; null if none.</summary>
    public string? Password => _password;

    public async Task<IReadOnlyList<OutlineItem>> GetOutlineAsync(CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.GetOutlineAsync(documentId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageCharacters> GetCharactersAsync(int pageIndex, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.GetCharactersAsync(documentId, pageIndex, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The comments with where they are, without the text they mark: quicker, for finding them on the page.</summary>
    public async Task<IReadOnlyList<PageAnnotation>> GetAnnotationPlacesAsync(CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.GetAnnotationsAsync(documentId, PageSizes.Count, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken, withMarkedText: false).ConfigureAwait(false);
    }

    /// <summary>What the document holds that this app never runs or opens (decisions for review, Q36).</summary>
    public async Task<ActiveContent> GetActiveContentAsync(CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.GetActiveContentAsync(documentId, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A new version with the comments made part of the pages (decisions for review, Q39), and how many were.</summary>
    /// <summary>This version with its form fields made part of the pages, signature fields aside (Q66).</summary>
    public async Task<(byte[] Pdf, int Flattened, int Left)> FlattenFormAsync(CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.FlattenCommentsAsync(documentId, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken, formFields: true).ConfigureAwait(false);
    }

    public async Task<(byte[] Pdf, int Flattened, int Left)> FlattenCommentsAsync(CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.FlattenCommentsAsync(documentId, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What hidden information the document holds (decisions for review, Q43).</summary>
    public async Task<HiddenFindings> FindHiddenInformationAsync(CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.FindHiddenInformationAsync(documentId, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A new version without the hidden information asked for, and what was removed.</summary>
    public async Task<(byte[] Pdf, HiddenFindings Removed)> RemoveHiddenInformationAsync(HiddenInformation remove, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.RemoveHiddenInformationAsync(documentId, remove, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The document's signatures, their integrity checked (decisions for review, Q42).</summary>
    public async Task<IReadOnlyList<DocumentSignature>> GetSignaturesAsync(CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.GetSignaturesAsync(documentId, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The document's attached files (decisions for review, Q37).</summary>
    public async Task<IReadOnlyList<AttachedFile>> GetAttachmentsAsync(CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.GetAttachmentsAsync(documentId, PageSizes.Count, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version of the document with a file attached (Q57).</summary>
    public async Task<byte[]> AttachAsync(string name, string description, byte[] data, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.AttachAsync(documentId, name, description, data, WorkerClient.StructureTimeout(_data.LongLength + data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// This version redacted (Q60): the marked areas removed and the file checked (spike S5). An
    /// encrypted version is decrypted with its password first; the redacted document has none.
    /// </summary>
    /// <exception cref="RedactionFailedException">The check found something left; nothing is returned.</exception>
    public async Task<RedactionResult> RedactAsync(IReadOnlyList<RedactionArea> areas, bool encrypted, CancellationToken cancellationToken = default)
    {
        var (client, _, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        ReadOnlyMemory<byte> data = encrypted ? await client.DecryptAsync(_data, _password ?? string.Empty, cancellationToken).ConfigureAwait(false) : _data;
        return await client.RedactAsync(data, areas, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version with a form field added (Q82).</summary>
    public async Task<byte[]> AddFormFieldAsync(NewFormField field, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.EditFormFieldsAsync(documentId, field, remove: false, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version without the form field of that name (Q82).</summary>
    public async Task<byte[]> RemoveFormFieldAsync(string name, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        var field = new NewFormField(NewFieldKind.Text, 0, default, name, []);
        return await client.EditFormFieldsAsync(documentId, field, remove: true, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A PDF listing this version's comments page by page (Q81).</summary>
    public async Task<byte[]> SummarizeCommentsAsync(string name, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.SummarizeCommentsAsync(documentId, name, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version as a Word document (.docx) of its text and pictures (Q79).</summary>
    public async Task<byte[]> ExportWordAsync(string title, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.ExportWordAsync(documentId, title, WorkerClient.CompressTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The words Windows recognizes on a page of this version (Q71).</summary>
    public async Task<RecognizedPage> RecognizeTextAsync(int page, string? language, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.RecognizeTextAsync(documentId, page, language, TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version with recognized words added as invisible text (Q71).</summary>
    public async Task<byte[]> AddTextLayerAsync(IReadOnlyList<PageWords> pages, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.AddTextLayerAsync(documentId, pages, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version compressed (Q70).</summary>
    public async Task<CompressionResult> CompressAsync(CompressionStrength strength, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.CompressAsync(documentId, strength, WorkerClient.CompressTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version with an unsigned signature, ready for the signer's key (Q67).</summary>
    public async Task<PreparedSignature> PrepareSignatureAsync(DigitalSignatureRequest signature, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.PrepareSignatureAsync(documentId, signature, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version with a bookmark added after another (or at the end), to a page (Q65).</summary>
    public async Task<byte[]> AddBookmarkAsync(string title, int page, int? after, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.EditOutlineAsync(documentId, 1, after, page, title, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version with a bookmark renamed (Q65).</summary>
    public async Task<byte[]> RenameBookmarkAsync(int bookmark, string title, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.EditOutlineAsync(documentId, 2, bookmark, 0, title, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version without a bookmark and those under it (Q65).</summary>
    public async Task<byte[]> DeleteBookmarkAsync(int bookmark, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.EditOutlineAsync(documentId, 3, bookmark, 0, string.Empty, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version with a header and footer on every page (Q62).</summary>
    public async Task<byte[]> AddHeaderFooterAsync(HeaderFooter spec, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.AddHeaderFooterAsync(documentId, spec, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version with a watermark on every page (Q62).</summary>
    public async Task<byte[]> AddWatermarkAsync(Watermark spec, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.AddWatermarkAsync(documentId, spec, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version's form: its type and its fields' widgets (Q59).</summary>
    public async Task<DocumentForm> GetFormAsync(CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.GetFormAsync(documentId, PageSizes.Count, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version of the document with its form filled in (Q59).</summary>
    public async Task<byte[]> FillFormAsync(IReadOnlyList<FormEdit> edits, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.FillFormAsync(documentId, edits, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version of the document with text replaced, and what was replaced (Q58).</summary>
    public async Task<TextReplaceResult> ReplaceTextAsync(TextReplaceRequest replace, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.ReplaceTextAsync(documentId, replace, WorkerClient.StructureTimeout(_data.LongLength) * 2, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This version of the document without one of its attached files (Q57).</summary>
    public async Task<byte[]> DetachAsync(int index, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.DetachAsync(documentId, index, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>An attached file's data, to save; never opened.</summary>
    public async Task<byte[]> GetAttachmentDataAsync(int index, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.GetAttachmentDataAsync(documentId, index, WorkerClient.StructureTimeout(_data.LongLength), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A page's links, checked against this document's pages.</summary>
    public async Task<IReadOnlyList<PageLink>> GetLinksAsync(int pageIndex, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.GetLinksAsync(documentId, pageIndex, PageSizes.Count, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DocumentInfo> GetDocumentInfoAsync(CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.GetDocumentInfoAsync(documentId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> GetQpdfVersionAsync(CancellationToken cancellationToken = default)
    {
        var (client, _, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.GetQpdfVersionAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> PrintAsync(PrintJob job, CancellationToken cancellationToken = default)
    {
        var (client, documentId, _) = await ReadyClientAsync(cancellationToken).ConfigureAwait(false);
        return await client.PrintAsync(documentId, job, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits out any restart, then returns the current worker, its id for the document, and a task
    /// that completes once the session has dealt with that worker's exit.
    /// </summary>
    private async Task<(WorkerClient Client, int DocumentId, Task ExitHandled)> ReadyClientAsync(CancellationToken cancellationToken)
    {
        Task ready;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ready = _ready;
        }

        await ready.WaitAsync(cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            if (State == SessionState.Failed)
            {
                throw new WorkerExitedException();
            }

            return (_client, _remote.Id, _exitHandled.Task);
        }
    }

    /// <summary>Kills the current worker, as a crash would. For tests and the S1 benchmark.</summary>
    public void KillWorker()
    {
        lock (_gate)
        {
            _client.Kill();
        }
    }

    public void Dispose()
    {
        WorkerClient client;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            client = _client;

            // Requests waiting to ask again wake up, and then find the session disposed.
            _exitHandled.TrySetResult();
        }

        client.Dispose();
    }

    private void OnWorkerExited(WorkerClient client, WorkerExit exit)
    {
        lock (_gate)
        {
            if (_disposed || client != _client)
            {
                return;
            }

            DateTime now = DateTime.UtcNow;
            while (_recentRestarts.Count > 0 && now - _recentRestarts.Peek() > RestartWindow)
            {
                _recentRestarts.Dequeue();
            }

            if (_recentRestarts.Count >= MaxRestarts)
            {
                SetState(SessionState.Failed);
                _exitHandled.TrySetResult();
                return;
            }

            _recentRestarts.Enqueue(now);
            SetState(SessionState.Restarting);

            // Starting a process takes a moment; do it off this lock so callers are not blocked.
            _ready = Task.Run(RestartAsync);
            _exitHandled.TrySetResult();
        }
    }

    private async Task RestartAsync()
    {
        WorkerClient? client = null;
        try
        {
            client = _startWorker();
            RemoteDocument remote = await client.OpenAsync(_data, _password).ConfigureAwait(false);
            WorkerClient old;
            lock (_gate)
            {
                if (_disposed)
                {
                    client.Dispose();
                    return;
                }

                old = _client;
                _client = client;
                _remote = remote;
                _exitHandled = NewExitSignal();
                client.Exited += OnWorkerExited;
            }

            old.Dispose();
            SetState(SessionState.Ready);
        }
        catch (Exception ex) when (ex is WorkerExitedException or WorkerException or PdfOpenException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            client?.Dispose();
            SetState(SessionState.Failed);
        }
    }

    private void SetState(SessionState state)
    {
        State = state;
        StateChanged?.Invoke(state);
    }

    private static TaskCompletionSource NewExitSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
