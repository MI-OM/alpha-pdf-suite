using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Compress PDF (decisions for review, Q70; copy rules §5z2): how hard to work, each choice saying
/// what it does to pictures. Closes with the strength chosen, or null.
/// </summary>
internal sealed class CompressDialog : Window
{
    private static readonly (CompressionStrength Strength, string Title, string Detail)[] Choices =
    [
        (CompressionStrength.KeepQuality, "Keep picture quality", "Packs the file tighter without changing any picture. Saves the least."),
        (CompressionStrength.Balanced, "Balanced (recommended)", "Pictures sharper than 150 pixels an inch are made 150. Good on screen and for most printing."),
        (CompressionStrength.Smallest, "Smallest file", "Pictures down to 96 pixels an inch, and photos compressed further. Good for email; printed pictures look softer."),
    ];

    private CompressDialog(long size)
    {
        Title = "Compress PDF";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var buttons = new List<RadioButton>();
        var options = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var (strength, title, detail) in Choices)
        {
            var button = new RadioButton
            {
                GroupName = "strength",
                IsChecked = strength == CompressionStrength.Balanced,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = title, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Opacity = 0.8, MaxWidth = 420 },
                    },
                },
                Tag = strength,
            };
            AutomationProperties.SetName(button, $"{title}. {detail}");
            buttons.Add(button);
            options.Children.Add(button);
        }

        var compress = new Button { Content = "Save Compressed Copy…", IsDefault = true, Classes = { "accent" } };
        compress.Click += (_, _) => Close(buttons.FirstOrDefault(b => b.IsChecked == true)?.Tag as CompressionStrength?);
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(null);

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Compress PDF", FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = $"Makes a smaller copy of this document ({AttachmentsPanel.SizeText(size)}), saved under a name you choose. Text, links and comments stay as they are, and this document is not changed.",
                    TextWrapping = TextWrapping.Wrap,
                },
                options,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { compress, cancel } },
            },
        };
    }

    public static Task<CompressionStrength?> AskAsync(Window owner, long size) => new CompressDialog(size).ShowDialog<CompressionStrength?>(owner);
}
