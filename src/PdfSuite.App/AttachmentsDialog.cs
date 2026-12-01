using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Document, Attachments… (decisions for review, Q37; copy rules §5k): the files attached to the
/// document, with what it says about each, and Save Attachment… for the one chosen. Nothing is opened.
/// </summary>
internal sealed class AttachmentsDialog : Window
{
    public AttachmentsDialog(IReadOnlyList<AttachedFile> files, Func<AttachedFile, Window, Task> save)
    {
        Title = "Attachments";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var content = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        content.Children.Add(new TextBlock { Text = "Attachments", FontSize = 16, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new TextBlock
        {
            Text = files.Count == 0
                ? "This document has no attached files."
                : "Attached files are never opened here. You can save one, and open it yourself if you trust whoever sent you the document.",
            TextWrapping = TextWrapping.Wrap,
        });

        var list = new ListBox
        {
            ItemsSource = files,
            SelectionMode = SelectionMode.Single,
            MaxHeight = 320,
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
        content.Children.Add(list);

        var saveButton = new Button { Content = "Save Attachment…", IsEnabled = false };
        saveButton.Click += async (_, _) =>
        {
            if (list.SelectedItem is AttachedFile file)
            {
                await save(file, this);
            }
        };
        list.SelectionChanged += (_, _) => saveButton.IsEnabled = list.SelectedItem is AttachedFile;
        list.DoubleTapped += async (_, _) =>
        {
            if (list.SelectedItem is AttachedFile file)
            {
                await save(file, this);
            }
        };

        var close = new Button { Content = "Close", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        if (files.Count > 0)
        {
            buttons.Children.Add(saveButton);
        }

        buttons.Children.Add(close);
        content.Children.Add(buttons);
        Content = content;
        Opened += (_, _) =>
        {
            if (files.Count > 0)
            {
                list.SelectedIndex = 0;
                list.Focus();
            }
            else
            {
                close.Focus();
            }
        };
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

    private static Control Entry(AttachedFile file)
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
