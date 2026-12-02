using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Saving attached files (decisions for review, Q37; copy rules §5k). Nothing attached is ever
/// opened. A program or script is saved only after a warning. On Windows a saved file is marked as
/// coming from the internet, as browsers and mail programs mark downloads, so Windows checks it
/// (SmartScreen) and Office opens it in Protected View.
/// </summary>
internal sealed partial class MainWindow
{
    private const int AttachmentsTab = 3;
    private readonly AttachmentsPanel _attachmentsPanel = new();
    private DocumentSession? _attachmentsFor;

    /// <summary>Protect, Attachments…: shows the Attachments panel (Q53).</summary>
    private Task ShowAttachmentsAsync()
    {
        ShowPanel(AttachmentsTab);
        return Task.CompletedTask;
    }

    /// <summary>Reads the attached files of the document shown into the panel; a later document wins.</summary>
    private async Task LoadAttachmentsPanelAsync(DocumentSession? session)
    {
        _attachmentsFor = session;
        if (session is null)
        {
            _attachmentsPanel.Show(null, null);
            return;
        }

        await SettleAsync();
        IReadOnlyList<AttachedFile> files;
        try
        {
            files = await session.GetAttachmentsAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            if (_attachmentsFor == session)
            {
                _attachmentsPanel.Show([], null);
                ShowBriefly("We couldn't read this document's attachments.");
            }

            return;
        }

        if (_attachmentsFor == session)
        {
            _attachmentsPanel.Show(files, file => SaveAttachmentAsync(session, file, this));
        }
    }

    private async Task SaveAttachmentAsync(DocumentSession session, AttachedFile file, Window owner)
    {
        string name = AttachmentName.Safe(file.Name);
        if (file.Size > AttachedFile.MaxSize)
        {
            ShowBriefly($"“{name}” is too large to save here (over {AttachedFile.MaxSize / (1024 * 1024)} MB).");
            return;
        }

        if (AttachmentName.IsRunnable(name)
            && await ChoiceDialog.AskAsync(owner, "Save a program or script?",
                $"“{name}” is a program, a script, or a file that can run one. Attached programs are a common way to spread harmful software. Save it only if you trust whoever sent you this document. It will not be opened.",
                ["Save Anyway", "Cancel"], defaultIndex: 1, cancelIndex: 1) != 0)
        {
            return;
        }

        IStorageFile? target = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save attachment",
            SuggestedFileName = name,
            ShowOverwritePrompt = true,
        });
        if (target is null)
        {
            return;
        }

        byte[] data;
        try
        {
            data = await session.GetAttachmentDataAsync(file.Index);
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            ShowBriefly($"We couldn't read “{name}” from the document. Nothing was saved.");
            return;
        }

        string? path = target.TryGetLocalPath();
        try
        {
            if (path is not null)
            {
                await SafeFile.WriteReplacingAsync(path, data);
                MarkAsFromTheInternet(path);
            }
            else
            {
                await using Stream stream = await target.OpenWriteAsync();
                stream.SetLength(0);
                await stream.WriteAsync(data);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowMessage(SaveFailed);
            return;
        }

        ShowBriefly($"Saved {target.Name}. It was not opened.");
    }

    // The Windows "mark of the web": a Zone.Identifier stream saying the file came from the internet
    // (zone 3). Where the disk cannot hold one (FAT, some network drives), the file is saved without it.
    private static void MarkAsFromTheInternet(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // The file is saved; it just carries no mark.
        }
    }
}
