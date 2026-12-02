using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Move Comment (decisions for review, Q38; copy rules §5g): where a comment's top-left corner is, from
/// the page's left and top edges, in millimetres or inches as the region uses, to type new values.
/// It moves comments without dragging (WCAG 2.5.7) and from the keyboard (2.1.1). Returns the distance
/// to move, in points, right and down, or null if cancelled.
/// </summary>
internal sealed class MoveCommentDialog : Window
{
    private readonly bool _metric = RegionInfo.CurrentRegion.IsMetric;
    private readonly NumericUpDown _left;
    private readonly NumericUpDown _top;
    private readonly PageAnnotation _comment;

    private MoveCommentDialog(PageAnnotation comment, PageSize page)
    {
        _comment = comment;
        Title = "Move Comment";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        string unit = _metric ? "mm" : "in";
        var content = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        content.Children.Add(new TextBlock { Text = "Move Comment", FontSize = 16, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new TextBlock
        {
            Text = $"Where its top-left corner is on page {comment.PageIndex + 1}, in {(_metric ? "millimetres" : "inches")}. It stays on the page.",
            TextWrapping = TextWrapping.Wrap,
        });

        PageRect b = comment.Bounds;
        _left = Field(content, $"From the left edge ({unit})", b.Left, page.Width - (b.Right - b.Left));
        _top = Field(content, $"From the top edge ({unit})", b.Top, page.Height - (b.Bottom - b.Top));

        var move = new Button { Content = "Move", IsDefault = true, Classes = { "accent" } };
        move.Click += (_, _) => Close(Distance());
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(move);
        buttons.Children.Add(cancel);
        content.Children.Add(buttons);
        Content = content;
        Opened += (_, _) => _left.Focus();
    }

    public static Task<(double Dx, double Dy)?> AskAsync(Window owner, PageAnnotation comment, PageSize page) =>
        new MoveCommentDialog(comment, page).ShowDialog<(double, double)?>(owner);

    private double ToUnit(double points) => _metric ? points * 25.4 / 72 : points / 72;

    private double ToPoints(double value) => _metric ? value * 72 / 25.4 : value * 72;

    private NumericUpDown Field(Panel content, string label, double points, double maxPoints)
    {
        var text = new TextBlock { Text = label, Margin = new Thickness(0, 4, 0, 0) };
        var field = new NumericUpDown
        {
            Minimum = 0,
            Maximum = (decimal)Math.Round(ToUnit(Math.Max(0, maxPoints)), 2),
            Value = (decimal)Math.Round(ToUnit(Math.Max(0, points)), 2),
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

    // From where the corner is to where the fields put it, in points.
    private (double Dx, double Dy) Distance()
    {
        double left = ToPoints((double)(_left.Value ?? 0)), top = ToPoints((double)(_top.Value ?? 0));
        return (left - _comment.Bounds.Left, top - _comment.Bounds.Top);
    }
}
