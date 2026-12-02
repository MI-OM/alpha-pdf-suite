using Avalonia.Controls.Primitives;
using Avalonia.Platform.Storage;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// The Edit tool set (decisions for review, Q78; copy rules §5z7), as Acrobat's Edit PDF: while
/// Edit Text is on, a click on a line of text edits it in place (Edit Text, Q61); Add Text places a
/// text box; Add Image… places a picture that is then moved, resized and deleted like a comment;
/// Recognize Text… reads scanned pages. Words that are part of a picture cannot be edited as text,
/// and a click on such a page says so.
/// </summary>
internal sealed partial class MainWindow
{
    private readonly ToggleButton _editTextButton = new();
    private PlacedPicture? _pendingPicture;

    private void InstallEditing()
    {
        _editTextButton.WithIcon("Edit Text", FluentIcons.DocumentEdit, "Click a line of text to change it, in the document's own font (Escape stops)");
        _editTextButton.IsCheckedChanged += (_, _) => SetEditing(_editTextButton.IsChecked == true, announce: true);
        _view.LineClicked += (page, line) => _ = EditClickedLineAsync(page, line);
        _view.ClickToEditEnded += () =>
        {
            _editTextButton.IsChecked = false;
            ShowBriefly("Stopped editing text.");
        };
    }

    // Turns click-to-edit on or off, keeping the button in step.
    private void SetEditing(bool on, bool announce = false)
    {
        bool was = _view.ClickToEdit;
        if (on && _view.Session is null)
        {
            on = false;
        }

        _view.ClickToEdit = on;
        if (_editTextButton.IsChecked != on)
        {
            _editTextButton.IsChecked = on;
        }

        if (on && (!was || announce))
        {
            ShowBriefly("Click a line of text to edit it. Escape, or another tool set, stops editing.");
        }
    }

    private async Task EditClickedLineAsync(int page, TextLine? line)
    {
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        if (line is null)
        {
            bool pictureOnly;
            try
            {
                pictureOnly = (await session.GetTextLinesAsync(page)).All(l => string.IsNullOrWhiteSpace(l.Text));
            }
            catch (Exception ex) when (ex is WorkerException or WorkerExitedException)
            {
                return;
            }

            ShowBriefly(pictureOnly
                ? "The words on this page are part of a picture, so they can't be edited as text. Recognize Text makes them searchable and copyable; to change them, edit the original document."
                : "There is no text there. Click a line of text to edit it.");
            return;
        }

        string text = line.Text.Trim();
        if (text.Length > TextReplaceRequest.MaxLength)
        {
            text = text[..TextReplaceRequest.MaxLength];
        }

        await EditTextAtAsync(session, page, text, new PageRect(line.Left, line.Top, line.Left + 1, line.Bottom));
    }

    /// <summary>Edit, Add Image…: a picture to place on the page with the next click.</summary>
    private async Task AddImageAsync()
    {
        await FinishDrawingAsync();
        if (_view.Session is null)
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add an image to the page",
            AllowMultiple = false,
            FileTypeFilter = [ImageLoader.ImageFiles],
        });
        if (files.Count == 0)
        {
            return;
        }

        byte[] data;
        try
        {
            await using Stream stream = await files[0].OpenReadAsync();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            data = buffer.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowBriefly($"We couldn't read {files[0].Name}.");
            return;
        }

        await PlacePictureAsync(data, files[0].Name);
    }

    private async Task PlacePictureAsync(byte[] data, string name)
    {
        if (PictureLoader.Load(data, removePaper: false) is not PlacedPicture picture)
        {
            ShowBriefly($"We couldn't read the image \u201c{name}\u201d. It may be damaged, too large, or of a kind fiypdf does not read.");
            return;
        }

        SetEditing(false);
        _pendingSignature = null;
        _pendingPicture = picture;
        await ChooseToolAsync(DrawTool.Stamp);
    }
}
