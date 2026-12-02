using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Remove Hidden Information (decisions for review, Q43; copy rules §5n): what the document holds of
/// each kind, to tick for removal. Comments start unticked, as they are usually the reader's own
/// work; the other kinds found start ticked. Returns the choice, or null if cancelled.
/// </summary>
internal sealed class HiddenInformationDialog : Window
{
    private readonly CheckBox _details;
    private readonly CheckBox _attachments;
    private readonly CheckBox _comments;
    private readonly CheckBox _scripts;

    private HiddenInformationDialog(HiddenFindings found)
    {
        Title = "Remove Hidden Information";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var content = new StackPanel { Margin = new Thickness(20), Spacing = 6 };
        content.Children.Add(new TextBlock { Text = "Remove Hidden Information", FontSize = 16, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new TextBlock
        {
            Text = "Choose what to remove before you share this document. Undo takes it back until you close the document.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        });

        _details = Choice(content, "Document details and private data", found.Details ? null : 0,
            "The title, author and other details, metadata, private data from the applications that made it, and page thumbnails.", found.Details);
        _attachments = Choice(content, "Attached files", found.Attachments,
            "Files attached to the document or to its comments.", found.Attachments > 0);
        _comments = Choice(content, "Comments", found.Comments,
            "Highlights, notes, drawings, text boxes, stamps and other comments. Links and form fields stay.", initial: false);
        _scripts = Choice(content, "Scripts and actions", found.Scripts,
            "Scripts, and actions that open programs or other files, send data or play media. Links to pages and websites stay.", found.Scripts > 0);

        var remove = new Button { Content = "Remove", IsDefault = true };
        void Update() => remove.IsEnabled = new[] { _details, _attachments, _comments, _scripts }.Any(c => c.IsChecked == true);
        foreach (CheckBox box in new[] { _details, _attachments, _comments, _scripts })
        {
            box.IsCheckedChanged += (_, _) => Update();
        }

        Update();
        remove.Click += (_, _) => Close(new HiddenInformation(_details.IsChecked == true, _attachments.IsChecked == true, _comments.IsChecked == true, _scripts.IsChecked == true));
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(remove);
        buttons.Children.Add(cancel);
        content.Children.Add(buttons);
        Content = content;
        Opened += (_, _) => (new[] { _details, _attachments, _comments, _scripts }.FirstOrDefault(c => c.IsEnabled) ?? (Control)cancel).Focus();
    }

    public static Task<HiddenInformation?> AskAsync(Window owner, HiddenFindings found) =>
        new HiddenInformationDialog(found).ShowDialog<HiddenInformation?>(owner);

    // A tick box named with what was found ("Comments (7)", or "none found"), and what it removes below it.
    private static CheckBox Choice(Panel content, string name, int? count, string explanation, bool initial)
    {
        bool present = count is null || count > 0;
        string label = !present ? $"{name} (none found)" : count is int n ? $"{name} ({n})" : name;
        var box = new CheckBox { Content = label, IsChecked = present && initial, IsEnabled = present, Margin = new Thickness(0, 6, 0, 0) };
        Avalonia.Automation.AutomationProperties.SetHelpText(box, explanation);
        content.Children.Add(box);
        content.Children.Add(new TextBlock { Text = explanation, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(28, 0, 0, 0) });
        return box;
    }
}
