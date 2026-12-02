using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Resize Comment (decisions for review, Q54): a rectangle's, ellipse's, drawing's, text box's or
/// stamp's width and height, in millimetres or inches as the region uses, to type new values; its
/// top-left corner stays where it is. It resizes without dragging (WCAG 2.5.7) and from the keyboard
/// (2.1.1). A stamp keeps its proportions, so only its width is asked; a text box grows down if its
/// text needs more room. Returns the new rectangle, in points, or null if cancelled.
/// </summary>
internal sealed class ResizeCommentDialog : Window
{
    private readonly bool _metric = RegionInfo.CurrentRegion.IsMetric;
    private readonly NumericUpDown _width;
    private readonly NumericUpDown? _height;
    private readonly PageAnnotation _comment;

    private ResizeCommentDialog(PageAnnotation comment, PageSize page)
    {
        _comment = comment;
        Title = "Resize Comment";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        string unit = _metric ? "mm" : "in";
        bool stamp = comment.Kind == AnnotationKind.Stamp;
        var content = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        content.Children.Add(new TextBlock { Text = "Resize Comment", FontSize = 16, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new TextBlock
        {
            Text = stamp
                ? $"The stamp's width, in {(_metric ? "millimetres" : "inches")}. Its height follows, to keep its shape, and its top-left corner stays where it is."
                : $"Its size, in {(_metric ? "millimetres" : "inches")}. Its top-left corner stays where it is, and it stays on the page.",
            TextWrapping = TextWrapping.Wrap,
        });

        PageRect b = comment.Bounds;
        _width = Field(content, $"Width ({unit})", b.Right - b.Left, page.Width - b.Left);
        if (!stamp)
        {
            _height = Field(content, $"Height ({unit})", b.Bottom - b.Top, page.Height - b.Top);
        }

        var resize = new Button { Content = "Resize", IsDefault = true, Classes = { "accent" } };
        resize.Click += (_, _) => Close(NewBounds());
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(resize);
        buttons.Children.Add(cancel);
        content.Children.Add(buttons);
        Content = content;
        Opened += (_, _) => _width.Focus();
    }

    public static Task<PageRect?> AskAsync(Window owner, PageAnnotation comment, PageSize page) =>
        new ResizeCommentDialog(comment, page).ShowDialog<PageRect?>(owner);

    private double ToUnit(double points) => _metric ? points * 25.4 / 72 : points / 72;

    private double ToPoints(double value) => _metric ? value * 72 / 25.4 : value * 72;

    private NumericUpDown Field(Panel content, string label, double points, double maxPoints)
    {
        var text = new TextBlock { Text = label, Margin = new Thickness(0, 4, 0, 0) };
        var field = new NumericUpDown
        {
            Minimum = (decimal)Math.Round(ToUnit(ResizeAnnotation.MinSize), 2),
            Maximum = (decimal)Math.Round(ToUnit(Math.Max(ResizeAnnotation.MinSize, maxPoints)), 2),
            Value = (decimal)Math.Round(ToUnit(Math.Max(ResizeAnnotation.MinSize, points)), 2),
            Increment = _metric ? 1m : 0.1m,
            FormatString = _metric ? "0.#" : "0.##",
        };
        AutomationProperties.SetLabeledBy(field, text);
        AutomationProperties.SetName(field, label);

        // Screen readers reach the text field inside, which takes its name from here.
        field.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<TextBox>("PART_TextBox") is TextBox box)
            {
                AutomationProperties.SetName(box, label);
            }
        };
        content.Children.Add(text);
        content.Children.Add(field);
        return field;
    }

    // The new rectangle, from the same top-left corner; a stamp's height is worked out by the document.
    private PageRect NewBounds()
    {
        PageRect b = _comment.Bounds;
        double width = ToPoints((double)(_width.Value ?? 0));
        double height = _height is null ? b.Bottom - b.Top : ToPoints((double)(_height.Value ?? 0));
        return new PageRect(b.Left, b.Top, b.Left + width, b.Top + height);
    }
}
