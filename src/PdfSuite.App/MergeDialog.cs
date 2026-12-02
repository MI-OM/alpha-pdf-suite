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
/// Merge PDF files (docs/04-UI-COPY-AND-PRODUCT-RULES.md §8): the reader adds files, puts them in
/// order and saves them as one new file. The originals are not changed. The open document, as shown,
/// starts the list. Closes with the saved file's name, or null.
/// </summary>
internal sealed class MergeDialog : Window
{
    private readonly List<Entry> _entries;
    private readonly Func<byte[], string, Window, Task<(Entry? Found, string? Problem)>> _probe;
    private readonly Func<IReadOnlyList<Entry>, CancellationToken, Task<byte[]>> _merge;
    private readonly Func<byte[], string, Window, Task<string?>> _save;
    private readonly ContentControl _listHost = new() { Height = 220 };
    private readonly TextBlock _status;
    private readonly Button _add;
    private readonly Button _remove;
    private readonly Button _up;
    private readonly Button _down;
    private readonly Button _mergeButton;
    private readonly Button _cancel;
    private ListBox _list = new();
    private CancellationTokenSource? _running;

    /// <param name="probe">Reads a file's page count, asking for its password: an entry, or a problem to show, or neither if cancelled.</param>
    /// <param name="merge">Builds the merged document from the entries, in order.</param>
    /// <param name="save">Asks where to save and saves; the file's name, or null if not saved.</param>
    public MergeDialog(
        IEnumerable<Entry> start,
        Func<byte[], string, Window, Task<(Entry? Found, string? Problem)>> probe,
        Func<IReadOnlyList<Entry>, CancellationToken, Task<byte[]>> merge,
        Func<byte[], string, Window, Task<string?>> save)
    {
        _entries = [.. start];
        _probe = probe;
        _merge = merge;
        _save = save;
        Title = "Merge PDF files";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _add = new Button { Content = "Add Files…" };
        _add.Click += async (_, _) => await AddFilesAsync();
        _remove = new Button { Content = "Remove" };
        _remove.Click += (_, _) => Change(i => _entries.RemoveAt(i), i => Math.Min(i, _entries.Count - 1));
        _up = new Button { Content = "Move Up" };
        _up.Click += (_, _) => Change(i => (_entries[i - 1], _entries[i]) = (_entries[i], _entries[i - 1]), i => i - 1);
        _down = new Button { Content = "Move Down" };
        _down.Click += (_, _) => Change(i => (_entries[i + 1], _entries[i]) = (_entries[i], _entries[i + 1]), i => i + 1);
        var tools = new WrapPanel { Margin = new Thickness(0, 12, 0, 8) };
        foreach (Button button in new[] { _add, _remove, _up, _down })
        {
            button.Margin = new Thickness(0, 0, 6, 0);
            tools.Children.Add(button);
        }

        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        _mergeButton = new Button { Content = "Merge and Save", IsDefault = true, Classes = { "accent" } };
        _mergeButton.Click += async (_, _) => await MergeAndSaveAsync();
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
        buttons.Children.Add(_mergeButton);
        buttons.Children.Add(_cancel);

        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock { Text = "Merge PDF files", FontSize = 16, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new TextBlock
        {
            Text = "Add PDF files and arrange them in the order you want. The originals will not be changed.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
        });
        content.Children.Add(tools);
        content.Children.Add(_listHost);
        content.Children.Add(_status);
        content.Children.Add(buttons);
        Content = content;

        ShowList(_entries.Count > 0 ? 0 : -1);
        Opened += (_, _) => _add.Focus();

        // Closing the window during a merge stops it, as Cancel does.
        Closing += (_, _) => _running?.Cancel();
    }

    /// <summary>One file to merge: its name, bytes, password if it needs one, and page count.</summary>
    internal sealed record Entry(string Name, byte[] Data, string? Password, int Pages);

    private async Task AddFilesAsync()
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add PDF files",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("PDF documents") { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"], AppleUniformTypeIdentifiers = ["com.adobe.pdf"] }],
        });

        var problems = new List<string>();
        foreach (IStorageFile file in files)
        {
            byte[] data;
            try
            {
                await using Stream stream = await file.OpenReadAsync();
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer);
                data = buffer.ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"We couldn't open {file.Name}. The file may be damaged, unsupported, or inaccessible.");
                continue;
            }

            var (found, problem) = await _probe(data, file.Name, this);
            if (found is not null)
            {
                _entries.Add(found);
            }
            else if (problem is not null)
            {
                problems.Add(problem);
            }
        }

        ShowList(_entries.Count - 1);
        if (problems.Count > 0)
        {
            _status.Text = string.Join(" ", problems);
        }
    }

    private async Task MergeAndSaveAsync()
    {
        if (_entries.Count < 2 || _running is not null)
        {
            return;
        }

        Entry[] entries = [.. _entries];
        int pages = entries.Sum(e => e.Pages);
        _running = new CancellationTokenSource();
        SetBusy(true);
        _status.Text = $"Merging {entries.Length} files…";
        byte[] merged;
        try
        {
            merged = await _merge(entries, _running.Token);
        }
        catch (OperationCanceledException)
        {
            Done("Merging was cancelled. Nothing was saved.");
            return;
        }
        catch (PageAssemblyNotAllowedException ex) when (ex.SourceIndex >= 0 && ex.SourceIndex < entries.Length)
        {
            Done($"{entries[ex.SourceIndex].Name} does not allow its pages to be copied, so it cannot be merged.");
            return;
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Done("We couldn't merge these files. One of them may be damaged or unsupported.");
            return;
        }

        if (_running.IsCancellationRequested)
        {
            Done("Merging was cancelled. Nothing was saved.");
            return;
        }

        string first = Path.GetFileNameWithoutExtension(entries[0].Name);
        string? saved = await _save(merged, $"{(first.Length > 0 ? first : "Document")} (merged).pdf", this);
        if (saved is null)
        {
            Done("The merged file was not saved.");
            return;
        }

        Done(string.Empty);
        Close($"Merged {entries.Length} files ({pages:N0} pages) into {saved}.");
    }

    private void Done(string message)
    {
        _running?.Dispose();
        _running = null;
        SetBusy(false);
        _status.Text = message;
    }

    private void SetBusy(bool busy)
    {
        _add.IsEnabled = !busy;
        _list.IsEnabled = !busy;
        UpdateButtons(busy);
    }

    // Applies a change at the selected entry, then selects where it went.
    private void Change(Action<int> change, Func<int, int> selectAfter)
    {
        int index = _list.SelectedIndex;
        if (index < 0 || index >= _entries.Count)
        {
            return;
        }

        change(index);
        ShowList(_entries.Count == 0 ? -1 : selectAfter(index));
        _status.Text = Summary();
    }

    // A new list each time: replacing a list's items kept an old entry alive (spike results, finding 56).
    private void ShowList(int select)
    {
        bool focused = _list.IsKeyboardFocusWithin;
        _list = new ListBox
        {
            SelectionMode = SelectionMode.Single,
            ItemsSource = _entries.Select((e, i) => $"{e.Name} · {Pages(e.Pages)}").ToList(),
        };
        AutomationProperties.SetName(_list, "Files to merge");
        _list.ContainerPrepared += (_, e) =>
            AutomationProperties.SetName(e.Container, $"{_entries[e.Index].Name}, {Pages(_entries[e.Index].Pages)}, file {e.Index + 1} of {_entries.Count}");
        _list.SelectionChanged += (_, _) => UpdateButtons(busy: false);
        if (select >= 0 && select < _entries.Count)
        {
            _list.SelectedIndex = select;
        }

        _listHost.Content = _list;
        if (focused)
        {
            _list.Focus();
        }

        _status.Text = Summary();
        UpdateButtons(busy: false);
    }

    private void UpdateButtons(bool busy)
    {
        int index = _list.SelectedIndex;
        _remove.IsEnabled = !busy && index >= 0;
        _up.IsEnabled = !busy && index > 0;
        _down.IsEnabled = !busy && index >= 0 && index < _entries.Count - 1;
        _mergeButton.IsEnabled = !busy && _entries.Count >= 2;
    }

    private string Summary() => _entries.Count switch
    {
        0 => "Add the PDF files to merge.",
        1 => "Add at least one more PDF file to merge.",
        _ => $"{_entries.Count} files, {Pages(_entries.Sum(e => e.Pages))} in all.{Protection()}",
    };

    // The merged file is protected as the first file is (decisions for review, Q21), which the reader
    // should know before a protected file's pages leave its protection.
    private string Protection()
    {
        bool first = _entries[0].Password is not null;
        bool others = _entries.Skip(1).Any(e => e.Password is not null);
        return first ? $" The merged file will need {_entries[0].Name}'s password to open."
            : others ? " The merged file will not be password-protected, because the first file is not."
            : string.Empty;
    }

    private static string Pages(int count) => count == 1 ? "1 page" : $"{count:N0} pages";
}
