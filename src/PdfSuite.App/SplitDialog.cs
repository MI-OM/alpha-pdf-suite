using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Split PDF (docs/04-UI-COPY-AND-PRODUCT-RULES.md §8; roadmap Milestone 3): divides the document,
/// as shown, into new files every so many pages or at each top-level bookmark, in a folder the
/// reader chooses. The document itself is not changed, and no existing file is replaced. If a part
/// fails, the parts already saved stay and the dialog says which (the roadmap's "partial failures
/// are recoverable and reported"). Closes with a message for the status bar, or null.
/// </summary>
internal sealed class SplitDialog : Window
{
    private const int PreviewParts = 4;

    private readonly int _pageCount;
    private readonly IReadOnlyList<OutlineItem> _outline;
    private readonly string _stem;
    private readonly Func<SplitPart, CancellationToken, Task<byte[]>> _build;
    private readonly RadioButton _everyN;
    private readonly RadioButton _byBookmarks;
    private readonly NumericUpDown _size;
    private readonly TextBlock _preview;
    private readonly TextBlock _status;
    private readonly Button _split;
    private readonly Button _cancel;
    private CancellationTokenSource? _running;

    /// <param name="build">Builds one part's document.</param>
    public SplitDialog(int pageCount, IReadOnlyList<OutlineItem> outline, string stem, bool passwordProtected, Func<SplitPart, CancellationToken, Task<byte[]>> build)
    {
        _pageCount = pageCount;
        _outline = outline;
        _stem = stem;
        _build = build;
        Title = "Split document";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock { Text = "Split document", FontSize = 16, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new TextBlock
        {
            Text = "Choose how to divide this document. The application will create new files and keep the original unchanged.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 12),
        });

        _everyN = new RadioButton { Content = "Every", GroupName = "split", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        _size = new NumericUpDown { Minimum = 1, Maximum = Math.Max(1, pageCount), Value = Math.Min(10, Math.Max(1, pageCount / 2)), Increment = 1, FormatString = "0", Width = 120, Margin = new Thickness(8, 0) };
        AutomationProperties.SetName(_size, "Pages in each file");
        var pagesLabel = new TextBlock { Text = "pages", VerticalAlignment = VerticalAlignment.Center };
        var everyRow = new StackPanel { Orientation = Orientation.Horizontal };
        everyRow.Children.Add(_everyN);
        everyRow.Children.Add(_size);
        everyRow.Children.Add(pagesLabel);
        content.Children.Add(everyRow);

        bool hasBookmarks = outline.Any(o => o.PageIndex is int p && p >= 0 && p < pageCount);
        _byBookmarks = new RadioButton
        {
            Content = hasBookmarks ? "At each top-level bookmark" : "At each top-level bookmark (this document has none)",
            GroupName = "split",
            IsEnabled = hasBookmarks,
            Margin = new Thickness(0, 8, 0, 0),
        };
        content.Children.Add(_byBookmarks);

        _preview = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        content.Children.Add(_preview);
        if (passwordProtected)
        {
            content.Children.Add(new TextBlock
            {
                Text = "Each new file will need this document's password to open.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
            });
        }

        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        content.Children.Add(_status);

        _split = new Button { Content = "Split and Save…", IsDefault = true, Classes = { "accent" } };
        _split.Click += async (_, _) => await SplitAsync();
        _cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        _cancel.Click += (_, _) =>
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
        buttons.Children.Add(_split);
        buttons.Children.Add(_cancel);
        content.Children.Add(buttons);
        Content = content;

        _everyN.IsCheckedChanged += (_, _) => UpdatePreview();
        _size.ValueChanged += (_, _) =>
        {
            pagesLabel.Text = _size.Value == 1 ? "page" : "pages";
            UpdatePreview();
        };
        pagesLabel.Text = _size.Value == 1 ? "page" : "pages";
        Closing += (_, _) => _running?.Cancel();
        UpdatePreview();
        Opened += (_, _) => _size.Focus();
    }

    private IReadOnlyList<SplitPart> Plan() => _byBookmarks.IsChecked == true
        ? SplitPlan.ByBookmarks(_pageCount, _outline)
        : SplitPlan.EveryN(_pageCount, (int)Math.Clamp(_size.Value ?? 1, 1, Math.Max(1, _pageCount)));

    // "This makes 3 files: pages 1-10, 11-20 and 21-25."
    private void UpdatePreview()
    {
        IReadOnlyList<SplitPart> parts = Plan();
        _split.IsEnabled = parts.Count > 1 && _running is null;
        if (parts.Count <= 1)
        {
            _preview.Text = "That keeps the whole document in one file. Choose fewer pages for each file.";
            return;
        }

        string Range(SplitPart p) => p.PageCount == 1 ? $"page {p.First + 1}" : $"pages {p.First + 1}-{p.Last + 1}";
        IEnumerable<string> shown = parts.Take(PreviewParts).Select(p => p.Title is { } t ? $"{Range(p)} ({t})" : Range(p));
        string more = parts.Count > PreviewParts ? $", and {parts.Count - PreviewParts} more" : string.Empty;
        _preview.Text = $"This makes {parts.Count} files: {string.Join(", ", shown)}{more}.";
    }

    private async Task SplitAsync()
    {
        IReadOnlyList<SplitPart> parts = Plan();
        if (parts.Count <= 1 || _running is not null)
        {
            return;
        }

        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Save the files in", AllowMultiple = false });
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
            foreach (SplitPart part in parts)
            {
                _running.Token.ThrowIfCancellationRequested();
                _status.Text = $"Saving file {saved + 1} of {parts.Count}…";
                byte[] pdf = await _build(part, _running.Token);
                string path = SplitPlan.FreePath(folder, SplitPlan.PartName(_stem, part), p => File.Exists(p) || Directory.Exists(p));
                await SafeFile.WriteReplacingAsync(path, pdf);
                saved++;
            }
        }
        catch (OperationCanceledException)
        {
            problem = "Splitting was cancelled.";
        }
        catch (PageAssemblyNotAllowedException)
        {
            problem = "This document does not allow its pages to be copied into new files.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            problem = $"File {saved + 1} could not be saved. Check the folder and available storage.";
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidOperationException)
        {
            problem = $"File {saved + 1} could not be made.";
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
            Close($"Split into {parts.Count} files in {where}. The original document is unchanged.");
            return;
        }

        // A partial result is reported, never hidden: what was saved stays where it is.
        _status.Text = saved > 0
            ? $"Saved {saved} of {parts.Count} files in {where}. {problem} The files already saved are kept."
            : problem;
    }

    private void SetBusy(bool busy)
    {
        _everyN.IsEnabled = !busy;
        _byBookmarks.IsEnabled = !busy && _outline.Any(o => o.PageIndex is int p && p >= 0 && p < _pageCount);
        _size.IsEnabled = !busy;
        _split.IsEnabled = !busy;
    }
}
