using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Export Pages as Images (File menu; roadmap Milestone 3; decisions for review, Q29): PNG images of
/// all pages, the selected pages or the page in view, at 72, 150 or 300 dpi, saved in a folder the
/// reader chooses. Pages are rendered by the worker, one render each up to 4,096 pixels each way,
/// in tiles beyond that. No file is replaced, and a partial failure says what was saved. Closes with
/// a message for the status bar, or null.
/// </summary>
internal sealed class ExportImagesDialog : Window
{
    private readonly DocumentSession _session;
    private readonly string _stem;
    private readonly IReadOnlyList<int> _all;
    private readonly IReadOnlyList<int> _selected;
    private readonly int _current;
    private readonly RadioButton _allPages;
    private readonly RadioButton _selectedPages;
    private readonly RadioButton _currentPage;
    private readonly ComboBox _resolution;
    private readonly TextBlock _preview;
    private readonly TextBlock _status;
    private readonly Button _export;
    private CancellationTokenSource? _running;

    public ExportImagesDialog(DocumentSession session, string stem, IReadOnlyList<int> selected, int current)
    {
        _session = session;
        _stem = stem;
        _all = [.. Enumerable.Range(0, session.PageSizes.Count)];
        _selected = selected;
        _current = current;
        Title = "Export pages as images";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock { Text = "Export pages as images", FontSize = 16, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new TextBlock
        {
            Text = "Save pages as PNG images in a folder. The document is not changed.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 12),
        });

        _allPages = new RadioButton { Content = $"All pages ({_all.Count:N0})", GroupName = "pages", IsChecked = selected.Count <= 1 };
        _selectedPages = new RadioButton
        {
            Content = selected.Count > 1 ? $"The {selected.Count} selected pages" : "The selected pages (select them in the Pages tab)",
            GroupName = "pages",
            IsEnabled = selected.Count > 1,
            IsChecked = selected.Count > 1,
        };
        _currentPage = new RadioButton { Content = $"The page in view (page {current + 1})", GroupName = "pages" };
        content.Children.Add(_allPages);
        content.Children.Add(_selectedPages);
        content.Children.Add(_currentPage);

        var label = new TextBlock { Text = "Resolution", Margin = new Thickness(0, 12, 0, 4) };
        _resolution = new ComboBox
        {
            ItemsSource = new[] { "72 dpi, for screens", "150 dpi", "300 dpi, for printing" },
            SelectedIndex = 1,
        };
        AutomationProperties.SetLabeledBy(_resolution, label);
        content.Children.Add(label);
        content.Children.Add(_resolution);

        _preview = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        content.Children.Add(_preview);
        content.Children.Add(_status);

        _export = new Button { Content = "Export…", IsDefault = true, Classes = { "accent" } };
        _export.Click += async (_, _) => await ExportAsync();
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) =>
        {
            if (_running is not null)
            {
                _running.Cancel();
            }
            else
            {
                Close(null);
            }
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(_export);
        buttons.Children.Add(cancel);
        content.Children.Add(buttons);
        Content = content;

        foreach (RadioButton option in new[] { _allPages, _selectedPages, _currentPage })
        {
            option.IsCheckedChanged += (_, _) => UpdatePreview();
        }

        _resolution.SelectionChanged += (_, _) => UpdatePreview();
        Closing += (_, _) => _running?.Cancel();
        UpdatePreview();
    }

    private IReadOnlyList<int> Pages() =>
        _selectedPages.IsChecked == true ? _selected : _currentPage.IsChecked == true ? [_current] : _all;

    private int Dpi => PageExport.Resolutions[Math.Clamp(_resolution.SelectedIndex, 0, PageExport.Resolutions.Count - 1)];

    // "This makes 12 PNG images, 1,275 × 1,650 pixels each."
    private void UpdatePreview()
    {
        IReadOnlyList<int> pages = Pages();
        int? tooLarge = pages.Cast<int?>().FirstOrDefault(p => !PageExport.Fits(_session.PageSizes[p!.Value], Dpi));
        _export.IsEnabled = tooLarge is null && pages.Count > 0 && _running is null;
        if (tooLarge is int page)
        {
            _preview.Text = $"Page {page + 1} is too large to export at {Dpi} dpi. Choose a lower resolution.";
            return;
        }

        var sizes = pages.Select(p => PageExport.ImageSize(_session.PageSizes[p], Dpi)).Distinct().ToList();
        string size = sizes.Count == 1
            ? $"{sizes[0].Width:N0} × {sizes[0].Height:N0} pixels each"
            : $"up to {sizes.Max(s => s.Width):N0} × {sizes.Max(s => s.Height):N0} pixels";
        _preview.Text = pages.Count == 1 ? $"This makes 1 PNG image, {size.Replace(" each", string.Empty, StringComparison.Ordinal)}." : $"This makes {pages.Count:N0} PNG images, {size}.";
    }

    private async Task ExportAsync()
    {
        IReadOnlyList<int> pages = Pages();
        int dpi = Dpi;
        if (pages.Count == 0 || _running is not null)
        {
            return;
        }

        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Save the images in", AllowMultiple = false });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not string folder)
        {
            if (folders.Count > 0)
            {
                _status.Text = "We can only save into a folder on this device.";
            }

            return;
        }

        _running = new CancellationTokenSource();
        SetBusy(true);
        int saved = 0;
        string? problem = null;
        try
        {
            foreach (int page in pages)
            {
                _running.Token.ThrowIfCancellationRequested();
                _status.Text = $"Saving image {saved + 1} of {pages.Count}…";
                byte[] png = await RenderPngAsync(page, dpi, _running.Token);
                string path = SplitPlan.FreePath(folder, PageExport.FileName(_stem, page), p => File.Exists(p) || Directory.Exists(p), ".png");
                await SafeFile.WriteReplacingAsync(path, png);
                saved++;
            }
        }
        catch (OperationCanceledException)
        {
            problem = "Exporting was cancelled.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            problem = $"Image {saved + 1} could not be saved. Check the folder and available storage.";
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidOperationException or OutOfMemoryException)
        {
            problem = $"Image {saved + 1} could not be made.";
        }
        finally
        {
            _running.Dispose();
            _running = null;
            SetBusy(false);
        }

        string where = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (problem is null)
        {
            Close(pages.Count == 1 ? $"Saved page {pages[0] + 1} as an image in {where}." : $"Saved {pages.Count:N0} pages as images in {where}.");
            return;
        }

        _status.Text = saved > 0 ? $"Saved {saved} of {pages.Count} images in {where}. {problem} The images already saved are kept." : problem;
    }

    // The page rendered by the worker, tile by tile straight into the image, then encoded as PNG.
    private async Task<byte[]> RenderPngAsync(int page, int dpi, CancellationToken cancellationToken)
    {
        var (width, height) = PageExport.ImageSize(_session.PageSizes[page], dpi);
        using var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(dpi, dpi), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        foreach (PixelRegion tile in PageExport.Tiles(width, height))
        {
            using RenderedTile rendered = await _session.RenderTileAsync(page, dpi / 72.0, tile, cancellationToken);
            Place(bitmap, tile, rendered);
        }

        using var png = new MemoryStream();
        bitmap.Save(png, new PngBitmapEncoderOptions());
        return png.ToArray();
    }

    private static unsafe void Place(WriteableBitmap bitmap, PixelRegion tile, RenderedTile rendered)
    {
        using ILockedFramebuffer frame = bitmap.Lock();
        var image = new Span<byte>((void*)frame.Address, frame.RowBytes * frame.Size.Height);
        PageExport.Place(image, frame.RowBytes, tile, rendered.Pixels);
    }

    private void SetBusy(bool busy)
    {
        _allPages.IsEnabled = !busy;
        _selectedPages.IsEnabled = !busy && _selected.Count > 1;
        _currentPage.IsEnabled = !busy;
        _resolution.IsEnabled = !busy;
        _export.IsEnabled = !busy;
    }
}
