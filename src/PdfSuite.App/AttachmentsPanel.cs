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
    private readonly Button _save;
    private ListBox _list;
    private Func<AttachedFile, Task>? _saveFile;

    public AttachmentsPanel()
    {
        _save = new Button { IsEnabled = false, Margin = new Thickness(8, 0, 0, 8) }.WithIcon("Save Attachment…", FluentIcons.SaveCopy, "Save the chosen file. It is not opened.");
        _save.Click += async (_, _) => await SaveChosenAsync();
        SetDock(_intro, Dock.Top);
        SetDock(_save, Dock.Top);
        Children.Add(_intro);
        Children.Add(_save);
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
        list.SelectionChanged += (_, _) => _save.IsEnabled = _saveFile is not null && list.SelectedItem is AttachedFile;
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
        _save.IsVisible = files is { Count: > 0 };
        _save.IsEnabled = false;
        if (files is { Count: > 0 })
        {
            _list.SelectedIndex = 0;
        }
    }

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
