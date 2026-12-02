using Avalonia.Platform.Storage;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Word, Excel and PowerPoint files opened as new PDFs (decisions for review, Q73; copy rules §5z5),
/// made by Microsoft Office or LibreOffice if one is installed; the new PDF is not saved until the
/// reader saves it, as with pictures (Q63).
/// </summary>
internal sealed partial class MainWindow
{
    private static readonly FilePickerFileType OfficeFiles = new("Word, Excel and PowerPoint files")
    {
        Patterns = [.. OfficeConversion.Extensions.Select(e => "*" + e)],
    };

    /// <summary>File, Create PDF from Office File….</summary>
    private async Task CreatePdfFromOfficeAsync()
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Create a PDF from a Word, Excel or PowerPoint file",
            AllowMultiple = false,
            FileTypeFilter = [OfficeFiles],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is string path)
        {
            await OpenOfficeAsPdfAsync(path);
        }
    }

    private async Task OpenOfficeAsPdfAsync(string path)
    {
        string name = Path.GetFileName(path);
        if (OfficeConversion.For(path) is not OfficeConverter converter)
        {
            ShowBriefly($"To open {name}, fiypdf uses Microsoft Office or LibreOffice, and neither is installed. Save it as PDF from the program that made it, then open that.");
            return;
        }

        ShowMessage($"Making a PDF of {name} with {converter.Name}…");
        byte[] pdf;
        try
        {
            pdf = await OfficeConversion.ConvertAsync(path, converter);
        }
        catch (OfficeConversionException ex)
        {
            ShowBriefly(ex.Message);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowBriefly($"{converter.Name} could not make a PDF of {name}.");
            return;
        }

        if (await OpenAsync(pdf, Path.GetFileNameWithoutExtension(path) + ".pdf", path: null))
        {
            ShowBriefly($"Made a PDF of {name} with {converter.Name}. Save a copy to keep it.");
        }
    }
}
