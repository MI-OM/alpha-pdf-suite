using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// The Attachments panel (decisions for review, Q37 and Q53; copy rules §5k): the files attached to
/// the document shown, with what it says about each, and Save Attachment… for the one chosen. Nothing
/// is opened.
/// </summary>
internal sealed class AttachmentsPanel : DockPanel
{
    private readonly TextBlock _intro = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 8) };
    private readonly Button _add;
    private readonly Button _save;
    private readonly Button _remove;
    private ListBox _list;
    private Func<AttachedFile, Task>? _saveFile;

    public AttachmentsPanel()
    {
        // Attach File…, Save Attachment… and Remove (Q57).
        _add = new Button { IsEnabled = false }.WithIcon("Attach File…", FluentIcons.Add, "Attach a file from your device to this document");
        _add.Click += (_, _) => AddRequested?.Invoke();
        _save = new Button { IsEnabled = false }.WithIcon("Save Attachment…", FluentIcons.SaveCopy, "Save the chosen file. It is not opened.");
        _save.Click += async (_, _) => await SaveChosenAsync();
        _remove = new Button { IsEnabled = false }.WithIcon("Remove", FluentIcons.Delete, "Remove the chosen file from this document. A file in a comment goes with its comment.");
        _remove.Click += (_, _) =>
        {
            if (_list?.SelectedItem is AttachedFile file)
            {
                RemoveRequested?.Invoke(file);
            }
        };
        foreach (Button button in new[] { _add, _save, _remove })
        {
            Ui.ShowLabel(button, false);
        }

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(8, 0, 0, 8), Children = { _add, _save, _remove } };
        SetDock(_intro, Dock.Top);
        SetDock(tools, Dock.Top);
        Children.Add(_intro);
        Children.Add(tools);
        _list = NewList([]);
        Children.Add(_list);
        Show(null, null);
    }

    // A new list for each document: a list given new items kept drawing an old row over the new one
    // (Avalonia 12.1.4).
    private ListBox NewList(IReadOnlyList<AttachedFile> files)
    {
        var list = new ListBox
        {
            SelectionMode = SelectionMode.Single,
            ItemsSource = files,
            IsVisible = files.Count > 0,
            ItemTemplate = new FuncDataTemplate<AttachedFile>((file, _) => Entry(file), supportsRecycling: false),
        };
        AutomationProperties.SetName(list, "Attached files");
        list.ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is AttachedFile file)
            {
                AutomationProperties.SetName(e.Container, Describe(file));
            }
        };
        list.SelectionChanged += (_, _) =>
        {
            _save.IsEnabled = _saveFile is not null && list.SelectedItem is AttachedFile;
            _remove.IsEnabled = _saveFile is not null && list.SelectedItem is AttachedFile { PageIndex: null };
        };
        list.DoubleTapped += async (_, _) => await SaveChosenAsync();
        return list;
    }

    /// <summary>Shows a document's attached files, or null while there is no document or they are being read.</summary>
    public void Show(IReadOnlyList<AttachedFile>? files, Func<AttachedFile, Task>? save)
    {
        _saveFile = save;
        _intro.Text = files switch
        {
            null => "Open a document to see its attached files.",
            { Count: 0 } => "This document has no attached files.",
            _ => "Attached files are never opened here. You can save one, and open it yourself if you trust whoever sent you the document.",
        };
        Children.Remove(_list);
        _list = NewList(files ?? []);
        Children.Add(_list);
        _add.IsEnabled = files is not null && save is not null;
        _save.IsEnabled = false;
        _remove.IsEnabled = false;
        if (files is { Count: > 0 })
        {
            _list.SelectedIndex = 0;
        }
    }

    /// <summary>Raised to attach a file.</summary>
    public event Action? AddRequested;

    /// <summary>Raised to remove a file the document holds itself.</summary>
    public event Action<AttachedFile>? RemoveRequested;

    private async Task SaveChosenAsync()
    {
        if (_saveFile is not null && _list.SelectedItem is AttachedFile file)
        {
            await _saveFile(file);
        }
    }

    /// <summary>"factur-x.xml, 21 bytes, attached to the document. The invoice's data"</summary>
    public static string Describe(AttachedFile file)
    {
        string size = file.Size is long bytes ? ", " + SizeText(bytes) : string.Empty;
        string where = file.PageIndex is int page ? $"in a comment on page {page + 1}" : "attached to the document";
        string description = file.Description.Trim().Length > 0 ? ". " + file.Description.Trim() : string.Empty;
        return $"{file.Name}{size}, {where}{description}";
    }

    public static string SizeText(long bytes) => bytes switch
    {
        < 1024 => bytes == 1 ? "1 byte" : $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };

    internal static Control Entry(AttachedFile file)
    {
        var panel = new StackPanel { Margin = new Thickness(2, 4) };
        panel.Children.Add(new TextBlock { Text = file.Name.Length > 0 ? file.Name : "(no name)", FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        string size = file.Size is long bytes ? SizeText(bytes) + " · " : string.Empty;
        string where = file.PageIndex is int page ? $"In a comment on page {page + 1}" : "Attached to the document";
        panel.Children.Add(new TextBlock { Text = size + where, FontSize = 12 });
        if (file.Description.Trim().Length > 0)
        {
            panel.Children.Add(new TextBlock { Text = file.Description.Trim(), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        }

        return panel;
    }
}
