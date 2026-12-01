using System.ComponentModel;
using Avalonia.Controls;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Merge PDFs… (copy rules §8; roadmap Milestone 3). Files are merged in a worker of their own, so
/// the open document is untouched, and saved as a new file through <see cref="SafeFile"/>
/// (decisions for review, Q21).
/// </summary>
internal sealed partial class MainWindow
{
    private const string Unreadable = "The file may be damaged, unsupported, or inaccessible.";

    private async Task MergeFilesAsync()
    {
        await SettleAsync();
        // The open document starts the list, as shown, with any changes not yet saved.
        var start = new List<MergeDialog.Entry>();
        if (_view.Session is DocumentSession session && _currentData is byte[] data)
        {
            start.Add(new MergeDialog.Entry(_documentName.Length > 0 ? _documentName : "This document", data, session.Password, session.PageSizes.Count));
        }

        var dialog = new MergeDialog(start, ProbeEntryAsync, MergeAsync, (bytes, name, owner) => SaveBytesAsync(bytes, name, owner, "Save merged PDF"));
        if (await dialog.ShowDialog<string?>(this) is string done)
        {
            ShowBriefly(done);
        }
    }

    /// <summary>Export Pages as Images… (Q29): the selected pages in the Pages tab, if any, are offered.</summary>
    private async Task ExportImagesAsync()
    {
        await SettleAsync();
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        string stem = Path.GetFileNameWithoutExtension(_documentPath ?? _documentName);
        IReadOnlyList<int> selected = _sidebar.IsVisible && _sidebar.SelectedIndex == 0 ? _pages.SelectedPages : [];
        var dialog = new ExportImagesDialog(session, stem, selected, _view.CurrentPage);
        if (await dialog.ShowDialog<string?>(this) is string done)
        {
            ShowBriefly(done);
        }
    }

    /// <summary>Split PDF… (copy rules §8): the document as shown, divided into new files (Q28).</summary>
    private async Task SplitDocumentAsync()
    {
        await SettleAsync();
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        IReadOnlyList<OutlineItem> outline;
        try
        {
            outline = await session.GetOutlineAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException)
        {
            outline = [];
        }

        string stem = Path.GetFileNameWithoutExtension(_documentPath ?? _documentName);
        var dialog = new SplitDialog(session.PageSizes.Count, outline, stem, session.Password is not null,
            (part, token) => session.RebuildPagesAsync([.. Enumerable.Range(part.First, part.PageCount).Select(p => new PageSpec(0, p))], cancellationToken: token));
        if (await dialog.ShowDialog<string?>(this) is string done)
        {
            ShowBriefly(done);
        }
    }

    private async Task<(MergeDialog.Entry? Found, string? Problem)> ProbeEntryAsync(byte[] data, string name, Window owner)
    {
        var (found, problem) = await ProbeAsync(data, name, owner);
        return (found is var (pages, password) ? new MergeDialog.Entry(name, data, password, pages) : null, problem);
    }

    /// <summary>
    /// A PDF's page count and password, learnt by opening it briefly, asking for its password if it
    /// has one. Problem says why it cannot be used; both are null if the reader cancelled.
    /// </summary>
    private async Task<((int Pages, string? Password)? Found, string? Problem)> ProbeAsync(byte[] data, string name, Window? owner = null)
    {
        DocumentSession? probe;
        try
        {
            try
            {
                probe = await DocumentSession.OpenAsync(StartWorker, data, password: null);
            }
            catch (PdfOpenException ex) when (ex.Error == PdfOpenError.Password)
            {
                probe = await AskPasswordAsync(data, name, owner);
            }
        }
        catch (Exception ex) when (ex is PdfOpenException or WorkerException or WorkerExitedException or Win32Exception or InvalidOperationException)
        {
            ShowMessage(null);
            return (null, $"We couldn't open {name}. {Unreadable}");
        }

        ShowMessage(null);
        if (probe is null)
        {
            return (null, null);
        }

        using (probe)
        {
            return ((probe.PageSizes.Count, probe.Password), null);
        }
    }

    // Each file's pages in turn, built in a worker of its own. The first file's document-level
    // content and encryption are kept (QpdfPages.Rebuild).
    private static async Task<byte[]> MergeAsync(IReadOnlyList<MergeDialog.Entry> entries, CancellationToken cancellationToken)
    {
        using WorkerClient client = StartWorker();
        PageSource[] sources = [.. entries.Select(e => new PageSource(e.Data, e.Password))];
        PageSpec[] pages = [.. entries.SelectMany((e, i) => Enumerable.Range(0, e.Pages).Select(p => new PageSpec(i, p)))];
        return await client.RebuildPagesAsync(sources, pages, cancellationToken);
    }
}
