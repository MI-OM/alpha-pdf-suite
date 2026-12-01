using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Asks for a comment's text: a new note's, or an existing comment's when it is edited
/// (docs/04-UI-COPY-AND-PRODUCT-RULES.md §5g). Returns the text, or null if cancelled.
/// </summary>
internal sealed class CommentDialog : Window
{
    private readonly TextBox _text;

    private CommentDialog(string heading, string confirm, string initial, bool allowEmpty)
    {
        Title = heading;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var title = new TextBlock { Text = heading, FontSize = 16, FontWeight = FontWeight.SemiBold };
        var label = new TextBlock { Text = "Comment", Margin = new Thickness(0, 12, 0, 4) };
        _text = new TextBox
        {
            Text = initial,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 120,
            MaxLength = PageAnnotation.MaxTextLength,
        };
        AutomationProperties.SetLabeledBy(_text, label);

        var ok = new Button { Content = confirm, IsDefault = false };
        ok.Click += (_, _) => Close(_text.Text ?? string.Empty);
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(null);

        // A note needs some text; an existing comment can be emptied, which removes it.
        if (!allowEmpty)
        {
            ok.IsEnabled = initial.Trim().Length > 0;
            _text.TextChanged += (_, _) => ok.IsEnabled = (_text.Text ?? string.Empty).Trim().Length > 0;
        }

        var hint = new TextBlock
        {
            Text = "Press Enter for a new line. Comments are saved with the document and can be read by anyone you share it with.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var content = new StackPanel { Margin = new Thickness(20) };
        foreach (Control control in new Control[] { title, label, _text, hint, buttons })
        {
            content.Children.Add(control);
        }

        Content = content;
        Opened += (_, _) =>
        {
            _text.Focus();
            _text.CaretIndex = _text.Text?.Length ?? 0;
        };
    }

    public static Task<string?> AskAsync(Window owner, string heading, string confirm, string initial = "", bool allowEmpty = false) =>
        new CommentDialog(heading, confirm, initial, allowEmpty).ShowDialog<string?>(owner);
}
