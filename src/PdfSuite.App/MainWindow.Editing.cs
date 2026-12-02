using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Page editing and saving (roadmap Milestones 2 and 3).
/// - Each edit builds a new document in the worker (qpdf) and shows it; the file on disk is not
///   touched until the reader saves.
/// - Operations act on the pages selected in the sidebar's Pages tab, or else on the page in view.
/// - Undo and Redo keep up to <see cref="UndoDepth"/> earlier versions.
/// - Saving writes a temporary file, checks it, then replaces the target (<see cref="SafeFile"/>).
/// - Closing, opening another document or quitting with unsaved changes asks "Save your changes?".
/// </summary>
internal sealed partial class MainWindow
{
    private const int UndoDepth = 20;
    private const string SaveFailed =
        "We couldn't save the document. Your original file has not been intentionally replaced. Check the destination and available storage, then try again.";

    private static readonly FilePickerFileType PdfFiles = new("PDF documents")
    {
        Patterns = ["*.pdf"],
        MimeTypes = ["application/pdf"],
        AppleUniformTypeIdentifiers = ["com.adobe.pdf"],
    };

    private readonly List<byte[]> _undo = [];
    private readonly List<byte[]> _redo = [];
    private readonly List<Button> _editButtons = [];
    private Button? _undoButton;
    private Button? _redoButton;
    private byte[]? _currentData;
    private byte[]? _savedData;
    private string? _documentPath;
    private bool _closeConfirmed;

    /// <summary>Whether the document shown differs from the file it was opened from or last saved to.</summary>
    private bool HasUnsavedChanges => _currentData is not null && !ReferenceEquals(_currentData, _savedData);

    private Button EditButton(string content, string tip, Func<Task> action, bool needsHistory = false)
    {
        var button = new Button { Content = content, Margin = new Thickness(4, 0, 0, 0) };
        ToolTip.SetTip(button, tip);
        button.Click += async (_, _) => await action();
        if (!needsHistory)
        {
            _editButtons.Add(button);
        }

        return button;
    }

    /// <summary>The Pages tab's own tools: they act on the selected pages, or else the page in view.</summary>
    private IReadOnlyList<Control> BuildPageTools() =>
    [
        PanelCommand("Rotate Left", FluentIcons.ArrowRotateCounterclockwise, "Turn the selected pages a quarter turn to the left", () => RotateAsync(-1)),
        PanelCommand("Rotate Right", FluentIcons.ArrowRotateClockwise, "Turn the selected pages a quarter turn to the right", () => RotateAsync(1)),
        PanelCommand("Move Up", FluentIcons.ArrowUp, "Move the selected pages one place earlier", () => MovePagesAsync(-1)),
        PanelCommand("Move Down", FluentIcons.ArrowDown, "Move the selected pages one place later", () => MovePagesAsync(1)),
        PanelCommand("Duplicate", FluentIcons.DocumentCopy, "Add a copy of the selected pages after them", DuplicatePagesAsync),
        PanelCommand("Insert Blank Page", FluentIcons.Document, "Add a blank page after the selected pages, the size of the last one", InsertBlankPageAsync),
        PanelCommand("Insert…", FluentIcons.DocumentAdd, "Insert the pages of another PDF after the selected pages", InsertPagesAsync),
        PanelCommand("Extract…", FluentIcons.DocumentArrowRight, "Save the selected pages as a new PDF; this document is not changed", ExtractPagesAsync),
        PanelCommand("Delete", FluentIcons.Delete, $"Delete the selected pages ({Shortcuts.Label("Z")} undoes it)", DeletePagesAsync),
    ];

    // A panel's command: an icon with its name for screen readers and in its tooltip (Q51).
    private Button PanelCommand(string label, string icon, string tip, Func<Task> action)
    {
        Button button = Command(label, icon, tip, action);
        Ui.ShowLabel(button, false);
        return button;
    }

    /// <summary>Called when a document has been opened from a file: it is the saved version, with no history.</summary>
    private void StartEditing(byte[] data, string? path)
    {
        _currentData = data;
        _savedData = data;
        _documentPath = path;
        _undo.Clear();
        _redo.Clear();
        UpdateEditButtons();
    }

    private void StopEditing()
    {
        _currentData = null;
        _savedData = null;
        _documentPath = null;
        _undo.Clear();
        _redo.Clear();
        UpdateEditButtons();
    }

    private void UpdateEditButtons()
    {
        bool open = _view.Session is not null;
        foreach (Button button in _editButtons)
        {
            button.IsEnabled = open;
        }

        _undoButton?.SetValue(IsEnabledProperty, open && _undo.Count > 0);
        _redoButton?.SetValue(IsEnabledProperty, open && _redo.Count > 0);
        UpdateStatus();
        RefreshTabs();
    }

    /// <summary>The pages selected in the sidebar's Pages tab, if it is showing; otherwise the page in view.</summary>
    private IReadOnlyList<int> TargetPages() =>
        _sidebar.IsVisible && _sidebar.SelectedIndex == 0 && _pages.SelectedPages is { Count: > 0 } selected
            ? selected
            : [_view.CurrentPage];

    private static string PagesText(IReadOnlyList<int> pages) =>
        pages.Count == 1 ? $"page {pages[0] + 1}" : $"{pages.Count} pages";

    private Task RotateAsync(int quarterTurns)
    {
        if (_view.Session is not DocumentSession session)
        {
            return Task.CompletedTask;
        }

        var targets = TargetPages().ToHashSet();
        PageSpec[] pages = [.. Enumerable.Range(0, session.PageSizes.Count).Select(i => new PageSpec(0, i, targets.Contains(i) ? quarterTurns : 0))];
        string side = quarterTurns < 0 ? "left" : "right";
        return EditAsync(pages, [.. targets.Order()], $"Turned {PagesText([.. targets.Order()])} to the {side}.");
    }

    private Task DeletePagesAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            return Task.CompletedTask;
        }

        int count = session.PageSizes.Count;
        IReadOnlyList<int> targets = TargetPages();
        if (targets.Count >= count)
        {
            ShowBriefly("A document needs at least one page.");
            return Task.CompletedTask;
        }

        var removed = targets.ToHashSet();
        PageSpec[] pages = [.. Enumerable.Range(0, count).Where(i => !removed.Contains(i)).Select(i => new PageSpec(0, i))];
        int after = Math.Min(targets[0], pages.Length - 1);
        return EditAsync(pages, [after], $"Deleted {PagesText(targets)}. {Shortcuts.Label("Z")} undoes it.");
    }

    /// <summary>Moves the selected pages one place earlier (-1) or later (+1), keeping their order.</summary>
    private Task MovePagesAsync(int direction)
    {
        if (_view.Session is not DocumentSession session)
        {
            return Task.CompletedTask;
        }

        int count = session.PageSizes.Count;
        var selected = TargetPages().ToHashSet();
        int[] order = [.. Enumerable.Range(0, count)];
        IEnumerable<int> positions = direction < 0 ? Enumerable.Range(1, count - 1) : Enumerable.Range(0, count - 1).Reverse();
        bool moved = false;
        foreach (int position in positions)
        {
            int neighbour = position + direction;
            if (selected.Contains(order[position]) && !selected.Contains(order[neighbour]))
            {
                (order[position], order[neighbour]) = (order[neighbour], order[position]);
                moved = true;
            }
        }

        if (!moved)
        {
            ShowBriefly(direction < 0 ? "The selected pages are already first." : "The selected pages are already last.");
            return Task.CompletedTask;
        }

        int[] newPlaces = [.. Enumerable.Range(0, count).Where(i => selected.Contains(order[i]))];
        return EditAsync([.. order.Select(page => new PageSpec(0, page))], newPlaces,
            $"Moved {PagesText([.. selected.Order()])} {(direction < 0 ? "earlier" : "later")}.");
    }

    /// <summary>Adds copies of the selected pages (or the page in view) after the last of them, in order (decisions for review, Q20).</summary>
    private Task DuplicatePagesAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            return Task.CompletedTask;
        }

        int count = session.PageSizes.Count;
        IReadOnlyList<int> targets = TargetPages();
        int after = targets.Max();
        PageSpec[] pages =
        [
            .. Enumerable.Range(0, after + 1).Select(i => new PageSpec(0, i)),
            .. targets.Select(i => new PageSpec(0, i)),
            .. Enumerable.Range(after + 1, count - after - 1).Select(i => new PageSpec(0, i)),
        ];
        return EditAsync(pages, [.. Enumerable.Range(after + 1, targets.Count)],
            $"Added a copy of {PagesText(targets)}. {Shortcuts.Label("Z")} undoes it.");
    }

    /// <summary>Adds a blank page after the selected pages (or the page in view), the size of the last of them as shown.</summary>
    private Task InsertBlankPageAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            return Task.CompletedTask;
        }

        int count = session.PageSizes.Count;
        int after = TargetPages().Max();
        PageSpec[] pages =
        [
            .. Enumerable.Range(0, after + 1).Select(i => new PageSpec(0, i)),
            PageSpec.Blank(session.PageSizes[after]),
            .. Enumerable.Range(after + 1, count - after - 1).Select(i => new PageSpec(0, i)),
        ];
        return EditAsync(pages, [after + 1], $"Added a blank page after page {after + 1}. {Shortcuts.Label("Z")} undoes it.");
    }

    /// <summary>Inserts another PDF's pages after the selected pages (or the page in view), asking for its password if it has one.</summary>
    private async Task InsertPagesAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Insert pages from",
            AllowMultiple = true,
            FileTypeFilter = [PdfAndImageFiles, PdfFiles, ImageLoader.ImageFiles],
        });
        if (files.Count > 0 && await ReadFilesAsync(files) is { } read)
        {
            await InsertFilesAsync(read);
        }
    }

    private static readonly FilePickerFileType PdfAndImageFiles = new("PDFs and images")
    {
        Patterns = ["*.pdf", .. ImageLoader.ImageFiles.Patterns!],
        MimeTypes = ["application/pdf", .. ImageLoader.ImageFiles.MimeTypes!],
        AppleUniformTypeIdentifiers = ["com.adobe.pdf", "public.image"],
    };

    /// <summary>
    /// Inserts after the selected pages (or the page in view) either one PDF's pages or one page for
    /// each image (Q63); from Insert Pages… or files dropped on the Pages panel.
    /// </summary>
    private async Task InsertFilesAsync(IReadOnlyList<(string Name, byte[] Data)> files)
    {
        if (_view.Session is null || files.Count == 0)
        {
            return;
        }

        bool images = files.All(f => ImageLoader.IsImageName(f.Name));
        if (!images && files.Count > 1)
        {
            ShowBriefly("Insert one PDF at a time, or one or more images.");
            return;
        }

        string what = images ? (files.Count == 1 ? files[0].Name : $"{files.Count} images") : files[0].Name;
        byte[]? other = images ? await ImagesToPdfAsync(files) : files[0].Data;
        if (other is not null)
        {
            await InsertDocumentAsync(other, files[0].Name, what);
        }
    }

    private async Task InsertDocumentAsync(byte[] other, string name, string what)
    {
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        // Its page count, and its password if it needs one: a short-lived session finds out, as opening it would.
        var (found, problem) = await ProbeAsync(other, name);
        if (found is not var (otherCount, otherPassword))
        {
            if (problem is not null)
            {
                ShowBriefly(problem);
            }

            return;
        }

        int count = session.PageSizes.Count;
        int after = TargetPages().Max();
        PageSpec[] pages =
        [
            .. Enumerable.Range(0, after + 1).Select(i => new PageSpec(0, i)),
            .. Enumerable.Range(0, otherCount).Select(i => new PageSpec(1, i)),
            .. Enumerable.Range(after + 1, count - after - 1).Select(i => new PageSpec(0, i)),
        ];
        await EditAsync(pages, [.. Enumerable.Range(after + 1, otherCount)],
            $"Inserted {otherCount} {(otherCount == 1 ? "page" : "pages")} from {what}.",
            [new PageSource(other, otherPassword)]);
    }

    /// <summary>Saves the selected pages (or the page in view) as a new PDF. The document shown is not changed.</summary>
    private async Task ExtractPagesAsync()
    {
        await SettleAsync();
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        IReadOnlyList<int> targets = TargetPages();
        byte[] extracted;
        try
        {
            extracted = await session.RebuildPagesAsync([.. targets.Select(i => new PageSpec(0, i))]);
        }
        catch (PageAssemblyNotAllowedException)
        {
            ShowBriefly("This document does not allow changing its pages.");
            return;
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException)
        {
            ShowBriefly("We couldn't change the pages of this document.");
            return;
        }

        string name = Path.GetFileNameWithoutExtension(_documentPath ?? _documentName);
        string range = targets.Count == 1 ? $"page {targets[0] + 1}" : $"pages {targets[0] + 1}-{targets[^1] + 1}";
        if (await SaveBytesAsync(extracted, $"{(name.Length > 0 ? name : "Document")} ({range}).pdf") is string saved)
        {
            ShowBriefly($"Saved {PagesText(targets)} as {saved}.");
        }
    }

    private async Task EditAsync(IReadOnlyList<PageSpec> pages, IReadOnlyList<int> selectAfter, string done, IReadOnlyList<PageSource>? others = null)
    {
        await FinishDrawingAsync();
        if (!await ConfirmChangeToSignedAsync())
        {
            return;
        }

        await _versionGate.WaitAsync();
        try
        {
            await EditPagesAsync(pages, selectAfter, done, others);
        }
        finally
        {
            _versionGate.Release();
        }
    }

    private async Task EditPagesAsync(IReadOnlyList<PageSpec> pages, IReadOnlyList<int> selectAfter, string done, IReadOnlyList<PageSource>? others)
    {
        if (_view.Session is not DocumentSession session || _currentData is not byte[] before)
        {
            return;
        }

        byte[] after;
        try
        {
            after = await session.RebuildPagesAsync(pages, others);
        }
        catch (PageAssemblyNotAllowedException)
        {
            ShowBriefly("This document does not allow changing its pages.");
            return;
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException)
        {
            ShowBriefly("We couldn't change the pages of this document.");
            return;
        }

        if (await ShowVersionAsync(after, session.Password, selectAfter))
        {
            Push(_undo, before);
            _redo.Clear();
            UpdateEditButtons();
            ShowBriefly(done);

            // Pages from another PDF may bring content that does not run here (Q36).
            if (others is { Count: > 0 } && _activeTab is DocumentTab tab)
            {
                _ = LookForActiveContentAsync(tab);
            }
        }
    }

    /// <summary>
    /// Makes a change that leaves the pages as they are (comments, details) in a new version of the
    /// document, shown in place, with Undo. <paramref name="explain"/> gives the message for a refusal
    /// it recognises; any other failure shows <paramref name="failed"/>.
    /// </summary>
    private async Task ApplyVersionAsync(Func<DocumentSession, Task<byte[]>> change, string done, string failed, Func<Exception, string?> explain, bool finishDrawing = true, Func<string>? describe = null)
    {
        if (finishDrawing)
        {
            await FinishDrawingAsync();
        }

        if (!await ConfirmChangeToSignedAsync())
        {
            return;
        }

        await _versionGate.WaitAsync();
        try
        {
            await ApplyVersionNowAsync(change, done, failed, explain, describe);
        }
        finally
        {
            _versionGate.Release();
        }
    }

    private async Task ApplyVersionNowAsync(Func<DocumentSession, Task<byte[]>> change, string done, string failed, Func<Exception, string?> explain, Func<string>? describe = null)
    {
        if (_view.Session is not DocumentSession session || _currentData is not byte[] before)
        {
            return;
        }

        byte[] after;
        try
        {
            after = await change(session);
        }
        catch (Exception ex) when (explain(ex) is string reason)
        {
            ShowBriefly(reason);
            return;
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException)
        {
            ShowBriefly(failed);
            return;
        }

        if (await ShowVersionAsync(after, session.Password, _pages.SelectedPages, keepOffset: _view.Offset))
        {
            Push(_undo, before);
            _redo.Clear();
            UpdateEditButtons();
            ShowBriefly(describe?.Invoke() ?? done);
        }
    }

    /// <summary>
    /// Removes what the reader chooses of the document's hidden information (decisions for review, Q43;
    /// copy rules §5n), as a new version with Undo.
    /// </summary>
    private async Task RemoveHiddenInformationAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        await SettleAsync();
        HiddenFindings found;
        try
        {
            found = await session.FindHiddenInformationAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            ShowBriefly("We couldn't look through this document.");
            return;
        }

        if (!found.Any)
        {
            ShowBriefly("This document has no hidden information to remove.");
            return;
        }

        if (await HiddenInformationDialog.AskAsync(this, found) is not HiddenInformation remove)
        {
            return;
        }

        HiddenFindings removed = new(false, 0, 0, 0);
        await ApplyVersionAsync(
            async s =>
            {
                var result = await s.RemoveHiddenInformationAsync(remove);
                removed = result.Removed;
                return result.Pdf;
            },
            string.Empty,
            "We couldn't remove this document's hidden information.",
            ex => ex is DocumentChangeNotAllowedException ? "This document's permissions do not allow removing its hidden information." : null,
            describe: () => $"Removed {RemovedText(remove, removed)}. {Shortcuts.Label("Z")} undoes it.");

        // What runs or opens here may have gone with it.
        if (_activeTab is DocumentTab tab)
        {
            _ = LookForActiveContentAsync(tab);
        }
    }

    // "the document's details, 3 attached files and 4 scripts or actions"
    private static string RemovedText(HiddenInformation chosen, HiddenFindings counts)
    {
        var parts = new List<string>();
        if (chosen.Details && counts.Details)
        {
            parts.Add("the document's details and private data");
        }

        if (chosen.Attachments && counts.Attachments > 0)
        {
            parts.Add(counts.Attachments == 1 ? "1 attached file" : $"{counts.Attachments} attached files");
        }

        if (chosen.Comments && counts.Comments > 0)
        {
            parts.Add(counts.Comments == 1 ? "1 comment" : $"{counts.Comments} comments");
        }

        if (chosen.Scripts && counts.Scripts > 0)
        {
            parts.Add(counts.Scripts == 1 ? "1 script or action" : $"{counts.Scripts} scripts or actions");
        }

        return parts.Count switch
        {
            0 => "nothing",
            1 => parts[0],
            _ => string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1],
        };
    }

    /// <summary>
    /// Makes the comments part of the pages (decisions for review, Q39; copy rules §5g), after asking,
    /// as a new version with Undo.
    /// </summary>
    private async Task FlattenCommentsAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        await SettleAsync();
        IReadOnlyList<PageAnnotation> comments;
        try
        {
            comments = await session.GetAnnotationPlacesAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            ShowBriefly("We couldn't read this document's comments.");
            return;
        }

        if (comments.Count == 0)
        {
            ShowBriefly("There are no comments to flatten.");
            return;
        }

        if (await ChoiceDialog.AskAsync(this, "Flatten comments?",
                "Comments become part of the pages. They can no longer be edited, moved or deleted, and other apps no longer list them as comments. Links and form fields are not changed. Undo takes it back until you close the document.",
                ["Flatten", "Cancel"], defaultIndex: 1, cancelIndex: 1) != 0)
        {
            return;
        }

        int flattened = 0, left = 0;
        await ApplyVersionAsync(
            async s =>
            {
                var result = await s.FlattenCommentsAsync();
                (flattened, left) = (result.Flattened, result.Left);
                return result.Pdf;
            },
            string.Empty,
            "We couldn't flatten this document's comments.",
            ex => ex is DocumentChangeNotAllowedException ? "This document's permissions do not allow flattening its comments." : null,
            describe: () =>
            {
                string count = flattened == 1 ? "1 comment" : $"{flattened} comments";
                string kept = left == 0 ? string.Empty : left == 1 ? "; 1 hidden or without a drawing was left as it was" : $"; {left} hidden or without a drawing were left as they were";
                return $"Flattened {count} into the pages{kept}. {Shortcuts.Label("Z")} undoes it.";
            });
    }

    /// <summary>Asks for the document's new title, author, subject and keywords, and sets them (copy rules §5h).</summary>
    private async Task EditDetailsAsync(DocumentInfo info)
    {
        if (await DetailsDialog.AskAsync(this, DocumentDetails.From(info)) is not DocumentDetails details)
        {
            return;
        }

        await ApplyVersionAsync(
            session => session.EditDetailsAsync(details),
            $"Updated the document's details. {Shortcuts.Label("Z")} undoes it.",
            "We couldn't change this document's details.",
            ex => ex switch
            {
                DocumentChangeNotAllowedException => "This document's permissions do not allow changing its details.",
                UnreadableMetadataException => "We couldn't change this document's details, because its metadata could not be read. Nothing was changed.",
                _ => null,
            });
    }

    private async Task UndoAsync()
    {
        // While drawing freehand, Undo takes back the last stroke.
        if (_view.UndoStroke())
        {
            ShowBriefly("Took back the last stroke.");
            return;
        }

        await _versionGate.WaitAsync();
        try
        {
            await UndoNowAsync();
        }
        finally
        {
            _versionGate.Release();
        }
    }

    private async Task UndoNowAsync()
    {
        if (_undo.Count > 0 && _currentData is byte[] current && _view.Session is DocumentSession session
            && await ShowVersionAsync(_undo[^1], session.Password, [_view.CurrentPage], keepOffset: _view.Offset))
        {
            _undo.RemoveAt(_undo.Count - 1);
            Push(_redo, current);
            UpdateEditButtons();

            // The version shown may hold different content that does not run here (Q36, Q43).
            if (_activeTab is DocumentTab tab)
            {
                _ = LookForActiveContentAsync(tab);
            }
        }
    }

    private async Task RedoAsync()
    {
        await FinishDrawingAsync();
        await _versionGate.WaitAsync();
        try
        {
            await RedoNowAsync();
        }
        finally
        {
            _versionGate.Release();
        }
    }

    private async Task RedoNowAsync()
    {
        if (_redo.Count > 0 && _currentData is byte[] current && _view.Session is DocumentSession session
            && await ShowVersionAsync(_redo[^1], session.Password, [_view.CurrentPage], keepOffset: _view.Offset))
        {
            _redo.RemoveAt(_redo.Count - 1);
            Push(_undo, current);
            UpdateEditButtons();

            // The version shown may hold different content that does not run here (Q36, Q43).
            if (_activeTab is DocumentTab tab)
            {
                _ = LookForActiveContentAsync(tab);
            }
        }
    }

    private static void Push(List<byte[]> stack, byte[] version)
    {
        stack.Add(version);
        if (stack.Count > UndoDepth)
        {
            stack.RemoveAt(0);
        }
    }

    /// <summary>
    /// Opens a version of the document in a new worker and shows it, keeping the zoom. The first of
    /// <paramref name="pages"/> is brought into view, and in the Pages tab they are selected. With
    /// <paramref name="keepOffset"/>, a version whose pages are all the same size as before stays
    /// where it was instead, as after a comment is added.
    /// </summary>
    private async Task<bool> ShowVersionAsync(byte[] data, string? password, IReadOnlyList<int> pages, Avalonia.Vector? keepOffset = null)
    {
        DocumentSession next;
        try
        {
            next = await DocumentSession.OpenAsync(StartWorker, data, password);
        }
        catch (Exception ex) when (ex is PdfOpenException or WorkerException or WorkerExitedException or Win32Exception or InvalidOperationException)
        {
            ShowBriefly("We couldn't change the pages of this document.");
            return false;
        }

        int count = next.PageSizes.Count;
        int[] shown = [.. pages.Where(p => p >= 0 && p < count)];
        DocumentSession? previous = _view.Session;
        next.HideComments = previous?.HideComments ?? false;
        bool sameLayout = previous is not null && previous.PageSizes.SequenceEqual(next.PageSizes);
        ClearSearch();
        _searchPanel.Status = string.Empty;
        _view.SetDocument(next, keepPicture: keepOffset is not null && sameLayout);
        if (keepOffset is Avalonia.Vector offset && sameLayout)
        {
            _view.ScrollTo(offset);
        }
        else
        {
            _view.ScrollToPage(shown.Length > 0 ? shown[0] : 0);
        }

        _pages.Show(next);
        _pages.Select(shown);
        _ = LoadOutlineAsync(next);
        _ = LoadCommentsAsync(next, _comments.Selected);
        previous?.Dispose();
        _currentData = data;
        _documentSize = data.LongLength;
        return true;
    }

    /// <summary>
    /// Saves the document shown to a file the reader chooses, by default a new one (copy rules §7:
    /// "The original file will remain unchanged"). Returns false if cancelled or failed.
    /// </summary>
    private async Task<bool> SaveCopyAsync()
    {
        await SettleAsync();
        if (_currentData is not byte[] data)
        {
            ShowBriefly("Open a PDF to save a copy of it.");
            return false;
        }

        string name = Path.GetFileNameWithoutExtension(_documentPath ?? _documentName);
        if (await SaveBytesAsync(data, $"{(name.Length > 0 ? name : "Document")} (edited).pdf") is not string saved)
        {
            return false;
        }

        _savedData = data;
        _documentName = saved;
        UpdateEditButtons();
        ShowBriefly($"Saved a copy as {saved}.");
        return true;
    }

    /// <summary>
    /// Asks where to save, then writes through <see cref="SafeFile"/>. Returns the file's name, or null
    /// if cancelled or failed (after showing the copy rules' "Save failed" message).
    /// </summary>
    private Task<string?> SaveBytesAsync(byte[] data, string suggestedName, TopLevel? owner = null, string title = "Save a copy") =>
        SaveFileAsync(data, suggestedName, PdfFiles, "pdf", owner, title, remember: true);

    // Saves bytes through the save window, as a file of the given type; a PDF goes on the recent list.
    private async Task<string?> SaveFileAsync(byte[] data, string suggestedName, FilePickerFileType type, string extension, TopLevel? owner, string title, bool remember)
    {
        // Test switch, as FIYPDF_SETTINGS_DIR: save under the suggested name in this folder without
        // asking, so UI Automation checks need not drive Windows' save dialog.
        if (Environment.GetEnvironmentVariable("FIYPDF_TEST_SAVE_DIR") is { Length: > 0 } testFolder && Directory.Exists(testFolder))
        {
            string testPath = Path.Combine(testFolder, Path.GetFileName(suggestedName));
            await SafeFile.WriteReplacingAsync(testPath, data);
            _lastSavedPath = testPath;
            return Path.GetFileName(testPath);
        }

        IStorageFile? file = await (owner ?? this).StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            ShowOverwritePrompt = true,
            FileTypeChoices = [type],
        });
        if (file is null)
        {
            return null;
        }

        string? path = file.TryGetLocalPath();
        try
        {
            if (path is not null)
            {
                await SafeFile.WriteReplacingAsync(path, data);
            }
            else
            {
                // No local path (some sandboxed pickers): the file is written in place.
                await using Stream stream = await file.OpenWriteAsync();
                stream.SetLength(0);
                await stream.WriteAsync(data);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowMessage(SaveFailed);
            return null;
        }

        if (remember && path is not null && _preferences.RememberRecent)
        {
            _recent.Add(path);
            FillRecentMenu();
        }

        _lastSavedPath = path;
        return file.Name;
    }

    /// <summary>With unsaved changes, asks "Save your changes?" (copy rules §7). True when it is safe to go on.</summary>
    private async Task<bool> ConfirmDiscardAsync()
    {
        if (!HasUnsavedChanges)
        {
            return true;
        }

        int choice = await ChoiceDialog.AskAsync(this, "Save your changes?", "You have changes that have not been saved.",
            ["Save", "Discard Changes", "Cancel"], defaultIndex: 0, cancelIndex: 2);
        return choice switch
        {
            0 => await SaveCopyAsync(),
            1 => true,
            _ => false,
        };
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (AnyUnsavedChanges && !_closeConfirmed)
        {
            e.Cancel = true;
            _ = ConfirmThenCloseAsync();
        }
    }

    private async Task ConfirmThenCloseAsync()
    {
        if (await ConfirmAllAsync())
        {
            _closeConfirmed = true;
            Close();
        }
    }
}
