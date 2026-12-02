using System.ComponentModel;
using Avalonia.Platform.Storage;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Compare with Older Version (decisions for review, Q72; copy rules §5z4): the document shown is
/// compared word by word with an older version the reader chooses, which is opened on its own and
/// closed again; the differences are marked on the pages and listed in the Compare window.
/// </summary>
internal sealed partial class MainWindow
{
    private CompareWindow? _compareWindow;
    private (DocumentSession Session, IReadOnlyList<DocumentChange> Changes)? _comparison;

    /// <summary>File, Compare with Older Version….</summary>
    private async Task CompareAsync()
    {
        await FinishDrawingAsync();
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        // Test switch, as FIYPDF_SETTINGS_DIR: the older version to compare with, without the picker,
        // so UI Automation checks need not drive Windows' open dialog.
        if (Environment.GetEnvironmentVariable("FIYPDF_TEST_COMPARE_FILE") is { Length: > 0 } test && File.Exists(test))
        {
            await CompareWithAsync(session, test);
            return;
        }

        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose the older version to compare with",
            FileTypeFilter = [PdfFiles],
            AllowMultiple = false,
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not string path)
        {
            return;
        }

        await CompareWithAsync(session, path);
    }

    private async Task CompareWithAsync(DocumentSession session, string path)
    {
        string name = Path.GetFileName(path);
        byte[] data;
        try
        {
            data = await File.ReadAllBytesAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowBriefly($"We couldn't open {name}.");
            return;
        }

        DocumentSession? older;
        try
        {
            try
            {
                older = await DocumentSession.OpenAsync(StartWorker, data, password: null);
            }
            catch (PdfOpenException ex) when (ex.Error == PdfOpenError.Password)
            {
                older = await AskPasswordAsync(data, name);
            }
        }
        catch (Exception ex) when (ex is PdfOpenException or WorkerException or WorkerExitedException or Win32Exception or InvalidOperationException)
        {
            ShowBriefly($"We couldn't open {name}. {Unreadable}");
            return;
        }

        if (older is null)
        {
            ShowMessage(null);
            return;
        }

        IReadOnlyList<DocumentChange> changes;
        using (older)
        {
            try
            {
                List<IReadOnlyList<ComparedWord>> before = await ReadWordsAsync(older, name);
                List<IReadOnlyList<ComparedWord>> after = await ReadWordsAsync(session, _documentName);
                if (before.Count == 0 || after.Count == 0)
                {
                    ShowBriefly("One of the documents has no text to compare. If it is scanned, use Recognize Text on it first.");
                    return;
                }

                ShowMessage("Comparing…");
                changes = await Task.Run(() => DocumentComparison.Compare(before, after));
            }
            catch (DocumentsTooDifferentException)
            {
                ShowBriefly($"{name} and this document are too different to compare word by word.");
                return;
            }
            catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
            {
                ShowBriefly("We couldn't compare these documents.");
                return;
            }
        }

        if (_view.Session != session)
        {
            ShowMessage(null);
            return;
        }

        _compareWindow?.Close();
        _comparison = (session, changes);
        _view.ShowDifferences(changes);
        var window = new CompareWindow(_documentName, name, changes);
        window.Chosen += change => ShowChange(session, change);
        window.Closed += (_, _) =>
        {
            if (_compareWindow == window)
            {
                _compareWindow = null;
                _comparison = null;
                _view.ShowDifferences([]);
            }
        };
        _compareWindow = window;
        window.Show(this);
        ShowBriefly(changes.Count switch
        {
            0 => $"No differences in the text from {name}.",
            1 => $"1 difference from {name}, marked on the page and listed in the Compare window.",
            int n => $"{n} differences from {name}, marked on the pages and listed in the Compare window.",
        });
    }

    // Every page's words, line by line.
    private async Task<List<IReadOnlyList<ComparedWord>>> ReadWordsAsync(DocumentSession session, string name)
    {
        var lines = new List<IReadOnlyList<ComparedWord>>();
        int count = session.PageSizes.Count;
        for (int page = 0; page < count; page++)
        {
            if (page % 10 == 0)
            {
                ShowMessage($"Reading {name}: page {page + 1} of {count}…");
            }

            lines.AddRange(DocumentComparison.Lines(page, await session.GetCharactersAsync(page)));
        }

        return lines;
    }

    // Goes to a difference chosen in the Compare window and outlines it.
    private void ShowChange(DocumentSession session, DocumentChange change)
    {
        if (_view.Session != session)
        {
            ShowBriefly("This difference is in the version that was compared. Go back to it, or compare again.");
            return;
        }

        if (_comparison is { } comparison && comparison.Session == session)
        {
            _view.ShowDifferences(comparison.Changes);
        }

        IReadOnlyList<ComparedWord> words = change.After.Count > 0 ? change.After : change.AnchorAfter is { } anchor ? [anchor] : [];
        List<ComparedWord> shown = [.. words.Where(w => w.Page == words[0].Page && w.Box.Right > w.Box.Left)];
        if (shown.Count == 0)
        {
            if (change.PageAfter is int page)
            {
                _view.ScrollToPage(page);
            }

            return;
        }

        _view.ShowComment(shown[0].Page, new PageRect(shown.Min(w => w.Box.Left), shown.Min(w => w.Box.Top), shown.Max(w => w.Box.Right), shown.Max(w => w.Box.Bottom)));
    }
}
