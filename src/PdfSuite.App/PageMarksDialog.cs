using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Header &amp; Footer…, Add Page Numbers… and Watermark… (decisions for review, Q62; copy rules §5u).
/// Each asks for its text and a few choices, refuses text the font cannot draw, and returns what to add.
/// </summary>
internal sealed class PageMarksDialog : Window
{
    private static readonly (string Name, double Points)[] Distances = [("0.25 in (6 mm)", 18), ("0.5 in (13 mm)", 36), ("0.75 in (19 mm)", 54), ("1 in (25 mm)", 72)];
    private static readonly double[] TextSizes = [8, 9, 10, 11, 12, 14, 16];

    private readonly TextBlock _trouble = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), IsVisible = false };
    private readonly Button _add = new() { Content = "Add", IsDefault = true, Classes = { "accent" } };

    private PageMarksDialog(string heading, string intro, Control body)
    {
        Title = heading;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AutomationProperties.SetLiveSetting(_trouble, AutomationLiveSetting.Polite);

        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), Children = { _add, cancel } };
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children =
            {
                new TextBlock { Text = heading, FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = intro, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12) },
                body,
                _trouble,
                buttons,
            },
        };
    }

    /// <summary>Asks for a header and footer; with page numbers, the footer's centre starts with them.</summary>
    public static Task<HeaderFooter?> AskHeaderFooterAsync(Window owner, bool pageNumbers)
    {
        var boxes = new TextBox[6];
        string[] names = ["Header, left", "Header, centre", "Header, right", "Footer, left", "Footer, centre", "Footer, right"];
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,*,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto"), ColumnSpacing = 8, RowSpacing = 6 };
        string[] columns = ["Left", "Centre", "Right"];
        for (int c = 0; c < 3; c++)
        {
            var label = new TextBlock { Text = columns[c] };
            Grid.SetRow(label, 0);
            Grid.SetColumn(label, c + 1);
            grid.Children.Add(label);
        }

        for (int r = 0; r < 2; r++)
        {
            var label = new TextBlock { Text = r == 0 ? "Header" : "Footer", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(label, r + 1);
            grid.Children.Add(label);
            for (int c = 0; c < 3; c++)
            {
                var box = new TextBox { MaxLength = HeaderFooter.MaxLength };
                AutomationProperties.SetName(box, names[(r * 3) + c]);
                Grid.SetRow(box, r + 1);
                Grid.SetColumn(box, c + 1);
                grid.Children.Add(box);
                boxes[(r * 3) + c] = box;
            }
        }

        if (pageNumbers)
        {
            boxes[4].Text = $"Page {HeaderFooter.PageToken} of {HeaderFooter.PagesToken}";
        }

        var size = Choice("Text size", TextSizes.Select(s => $"{s:0} points").ToArray(), 2);
        var distance = Choice("Distance from the edges", Distances.Select(d => d.Name).ToArray(), 1);
        var first = new NumericUpDown { Minimum = 1, Maximum = 100_000, Value = 1, Increment = 1, FormatString = "0", Width = 140 };
        AutomationProperties.SetName(first, "Start numbering at");
        var options = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                Row("Text size", size.Box),
                Row("Distance from the edges", distance.Box),
                Row("Start numbering at", first),
                new TextBlock
                {
                    Text = $"{HeaderFooter.PageToken} is the page number, {HeaderFooter.PagesToken} the number of pages, {HeaderFooter.DateToken} today's date. Text is Helvetica, black; it goes on every page, over its content.",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                },
            },
        };
        var dialog = new PageMarksDialog(
            pageNumbers ? "Add Page Numbers" : "Header & Footer",
            "Type what goes at the top and bottom of every page. Leave a box empty for nothing there.",
            new StackPanel { Children = { grid, options } });

        HeaderFooter Build() => new(
            boxes[0].Text ?? string.Empty, boxes[1].Text ?? string.Empty, boxes[2].Text ?? string.Empty,
            boxes[3].Text ?? string.Empty, boxes[4].Text ?? string.Empty, boxes[5].Text ?? string.Empty,
            TextSizes[Math.Max(0, size.Box.SelectedIndex)], Distances[Math.Max(0, distance.Box.SelectedIndex)].Points,
            (int)(first.Value ?? 1), DateTime.Now.ToString("d", System.Globalization.CultureInfo.CurrentCulture));

        void Check()
        {
            HeaderFooter spec = Build();
            string? problem = spec.IsEmpty ? null : Problem(string.Concat(spec.Texts));
            dialog.Show(problem);
            dialog._add.IsEnabled = !spec.IsEmpty && problem is null;
        }

        foreach (TextBox box in boxes)
        {
            box.TextChanged += (_, _) => Check();
        }

        Check();
        dialog._add.Click += (_, _) => dialog.Close(Build());
        return dialog.ShowDialog<HeaderFooter?>(owner);
    }

    /// <summary>Asks for a watermark.</summary>
    public static Task<Watermark?> AskWatermarkAsync(Window owner)
    {
        var text = new TextBox { Text = "CONFIDENTIAL", MaxLength = Watermark.MaxLength };
        AutomationProperties.SetName(text, "Watermark text");
        var size = Choice("Size", ["Small", "Medium", "Large"], 1);
        var opacity = Choice("Opacity", ["Light (25%)", "Strong (50%)"], 0);
        var angle = Choice("Direction", ["Diagonal", "Across"], 0);
        var colour = Choice("Colour", ["Grey", "Red", "Blue"], 0);
        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Row("Text", text),
                Row("Size", size.Box),
                Row("Opacity", opacity.Box),
                Row("Direction", angle.Box),
                Row("Colour", colour.Box),
                new TextBlock { Text = "The watermark goes across the middle of every page, over its content, in Helvetica Bold.", TextWrapping = TextWrapping.Wrap, FontSize = 12 },
            },
        };
        var dialog = new PageMarksDialog("Watermark", "Type the watermark's text, such as CONFIDENTIAL or DRAFT.", body);

        Watermark Build() => new(
            (text.Text ?? string.Empty).Trim(),
            size.Box.SelectedIndex switch { 0 => 48, 2 => 96, _ => 72 },
            opacity.Box.SelectedIndex == 1 ? 0.5 : 0.25,
            angle.Box.SelectedIndex == 1 ? 0 : 45,
            colour.Box.SelectedIndex switch { 1 => AnnotationColor.Red, 2 => AnnotationColor.Blue, _ => new AnnotationColor(0.5, 0.5, 0.5) });

        void Check()
        {
            Watermark spec = Build();
            string? problem = spec.Text.Length == 0 ? null : Problem(spec.Text);
            dialog.Show(problem);
            dialog._add.IsEnabled = spec.Text.Length > 0 && problem is null;
        }

        text.TextChanged += (_, _) => Check();
        Check();
        dialog._add.Click += (_, _) => dialog.Close(Build());
        return dialog.ShowDialog<Watermark?>(owner);
    }

    private void Show(string? problem)
    {
        _trouble.Text = problem ?? string.Empty;
        _trouble.IsVisible = problem is not null;
    }

    private static string? Problem(string text)
    {
        IReadOnlyList<string> missing = TextBoxFont.Unsupported(text);
        return missing.Count == 0 ? null : $"These characters can't be drawn in Helvetica: {string.Join(" ", missing.Take(10))}. Remove them to add the text.";
    }

    private static (ComboBox Box, string Name) Choice(string name, string[] items, int selected)
    {
        var box = new ComboBox { ItemsSource = items, SelectedIndex = selected, Width = 200 };
        AutomationProperties.SetName(box, name);
        return (box, name);
    }

    private static Control Row(string label, Control control)
    {
        var text = new TextBlock { Text = label, Width = 170, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLabeledBy(control, text);
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { text, control } };
    }
}
