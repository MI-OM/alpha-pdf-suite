using System.Diagnostics;
using Avalonia.Platform.Storage;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Export to Word (decisions for review, Q79; copy rules §5z8): the document as a Word document to
/// edit, saved under a name the reader chooses and then opened in their word processor. LibreOffice
/// makes it when installed; otherwise fiypdf's engine does, with the text in paragraphs, its sizes,
/// bold and italic, and the pictures. Microsoft Word is not used to convert: it asks before
/// converting a PDF, which an unseen Word cannot show.
/// </summary>
internal sealed partial class MainWindow
{
    private static readonly FilePickerFileType WordFiles = new("Word documents")
    {
        Patterns = ["*.docx"],
        MimeTypes = ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"],
    };

    /// <summary>File, Export to Word….</summary>
    private async Task ExportToWordAsync()
    {
        await FinishDrawingAsync();
        if (_view.Session is not DocumentSession session || _currentData is not byte[] data)
        {
            return;
        }

        string stem = Path.GetFileNameWithoutExtension(_documentPath ?? _documentName);
        stem = stem.Length > 0 ? stem : "Document";
        DocumentInfo info;
        try
        {
            info = await session.GetDocumentInfoAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException)
        {
            ShowBriefly("We couldn't export this document.");
            return;
        }

        if (!info.Permissions.CopyText)
        {
            ShowBriefly("This document's permissions do not allow copying its text, so it can't be exported to Word.");
            return;
        }

        byte[] word;
        string by;
        OfficeConverter? converter = info.Encrypted ? null : OfficeConversion.ForPdfToWord();
        try
        {
            if (converter is not null)
            {
                ShowMessage($"Making a Word document with {converter.Name}…");
                word = await WithTemporaryPdfAsync(data, stem, path => OfficeConversion.PdfToWordAsync(path, converter));
                by = $" with {converter.Name}";
            }
            else
            {
                ShowMessage("Making a Word document…");
                word = await session.ExportWordAsync(stem);
                by = string.Empty;
            }
        }
        catch (OfficeConversionException ex)
        {
            ShowBriefly(ex.Message);
            return;
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            ShowBriefly("We couldn't export this document to Word.");
            return;
        }

        _lastSavedPath = null;
        if (await SaveFileAsync(word, stem + ".docx", WordFiles, "docx", null, "Export to Word", remember: false) is not string saved)
        {
            ShowBriefly("The Word document was not saved.");
            return;
        }

        bool opened = _lastSavedPath is string path && OpenInDefaultApp(path);
        ShowBriefly($"Exported to {saved}{by}." + (opened ? " It opens in your word processor, to edit." : " Open it in your word processor to edit it.")
            + (converter is null ? " Text, its sizes, bold and italic, and pictures are kept; columns, tables and exact layout are not." : string.Empty));
    }

    private static async Task<byte[]> WithTemporaryPdfAsync(byte[] pdf, string stem, Func<string, Task<byte[]>> convert)
    {
        string folder = Path.Combine(Path.GetTempPath(), "fiypdf-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, stem + ".pdf");
            await File.WriteAllBytesAsync(path, pdf);
            return await convert(path);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    // The file in the program the system opens its kind with. Test runs leave it closed.
    private static bool OpenInDefaultApp(string path)
    {
        if (Environment.GetEnvironmentVariable("FIYPDF_TEST_SAVE_DIR") is { Length: > 0 })
        {
            return false;
        }

        try
        {
            using Process? started = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return started is not null || OperatingSystem.IsWindows();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return false;
        }
    }
}
