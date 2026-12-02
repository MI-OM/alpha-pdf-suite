using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Edits a document's title, author, subject and keywords (docs/04-UI-COPY-AND-PRODUCT-RULES.md §5h).
/// Returns the new details, or null if cancelled or nothing changed.
/// </summary>
internal sealed class DetailsDialog : Window
{
    private readonly TextBox _title;
    private readonly TextBox _author;
    private readonly TextBox _subject;
    private readonly TextBox _keywords;

    private DetailsDialog(DocumentDetails current)
    {
        Title = "Edit Document Details";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock { Text = "Edit Document Details", FontSize = 16, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new TextBlock
        {
            Text = "These details are saved in the document. Other applications show them, and anyone you share the document with can read them.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
        });

        _title = Field(content, "Title", current.Title);
        _author = Field(content, "Author", current.Author);
        _subject = Field(content, "Subject", current.Subject);
        _keywords = Field(content, "Keywords", current.Keywords);
        var hint = new TextBlock { Text = "Separate keywords with commas.", FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetHelpText(_keywords, hint.Text);
        content.Children.Add(hint);

        var update = new Button { Content = "Update Details", IsDefault = true, Classes = { "accent" } };
        update.Click += (_, _) =>
        {
            DocumentDetails edited = new DocumentDetails(_title.Text ?? string.Empty, _author.Text ?? string.Empty, _subject.Text ?? string.Empty, _keywords.Text ?? string.Empty).Normalized();
            Close(edited == current.Normalized() ? null : edited);
        };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(null);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(update);
        buttons.Children.Add(cancel);
        content.Children.Add(buttons);

        Content = content;
        Opened += (_, _) => _title.Focus();
    }

    public static Task<DocumentDetails?> AskAsync(Window owner, DocumentDetails current) =>
        new DetailsDialog(current).ShowDialog<DocumentDetails?>(owner);

    private static TextBox Field(StackPanel content, string name, string value)
    {
        var label = new TextBlock { Text = name, Margin = new Thickness(0, 12, 0, 4) };
        var box = new TextBox { Text = value, MaxLength = DocumentDetails.MaxLength };
        AutomationProperties.SetLabeledBy(box, label);
        content.Children.Add(label);
        content.Children.Add(box);
        return box;
    }
}
