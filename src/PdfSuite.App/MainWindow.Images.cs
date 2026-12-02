using Avalonia.Platform.Storage;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>Images into PDFs (decisions for review, Q63; copy rules §5v).</summary>
internal sealed partial class MainWindow
{
    /// <summary>Pages, Create PDF from Images…: one page for each image chosen, opened as a new document.</summary>
    private async Task CreatePdfFromImagesAsync()
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Create a PDF from images",
            AllowMultiple = true,
            FileTypeFilter = [ImageLoader.ImageFiles],
        });
        if (files.Count > 0 && await ReadFilesAsync(files) is { } read)
        {
            await OpenImagesAsPdfAsync(read);
        }
    }

    private async Task OpenImagesAsPdfAsync(IReadOnlyList<(string Name, byte[] Data)> images)
    {
        if (await ImagesToPdfAsync(images) is byte[] pdf)
        {
            string name = images.Count == 1 ? Path.GetFileNameWithoutExtension(images[0].Name) + ".pdf" : "Images.pdf";
            if (await OpenAsync(pdf, name, path: null))
            {
                ShowBriefly($"Made a PDF of {Count(images.Count, "image", "images")}, one to a page. Save a copy to keep it.");
            }
        }
    }

    /// <summary>A PDF of one page for each image, made in a worker; null, with a message, if one cannot be read.</summary>
    private async Task<byte[]?> ImagesToPdfAsync(IReadOnlyList<(string Name, byte[] Data)> files)
    {
        var images = new List<ImageInput>(files.Count);
        foreach ((string name, byte[] data) in files)
        {
            if (ImageLoader.Load(data) is not ImageInput image)
            {
                ShowBriefly($"We couldn't read the image “{name}”. It may be damaged, too large, or of a kind fiypdf does not read.");
                return null;
            }

            images.Add(image);
        }

        if (images.Sum(i => (long)i.Data.Length) > ImageInput.MaxBytes)
        {
            ShowBriefly("These images are too large to put in one PDF here (over 256 MB). Try fewer at a time.");
            return null;
        }

        try
        {
            using WorkerClient client = StartWorker();
            return await client.ImagesToPdfAsync(images);
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException)
        {
            ShowBriefly("We couldn't make a PDF of these images.");
            return null;
        }
    }

    private async Task<IReadOnlyList<(string Name, byte[] Data)>?> ReadFilesAsync(IReadOnlyList<IStorageFile> files)
    {
        var read = new List<(string, byte[])>(files.Count);
        foreach (IStorageFile file in files)
        {
            try
            {
                await using Stream stream = await file.OpenReadAsync();
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer);
                read.Add((file.Name, buffer.ToArray()));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowBriefly($"We couldn't read “{file.Name}”.");
                return null;
            }
        }

        return read;
    }

    private async Task<IReadOnlyList<(string Name, byte[] Data)>?> ReadPathsAsync(IReadOnlyList<string> paths)
    {
        var read = new List<(string, byte[])>(paths.Count);
        foreach (string path in paths)
        {
            try
            {
                read.Add((Path.GetFileName(path), await File.ReadAllBytesAsync(path)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowBriefly($"We couldn't read “{Path.GetFileName(path)}”.");
                return null;
            }
        }

        return read;
    }
}
