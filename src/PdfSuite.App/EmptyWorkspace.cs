using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PdfSuite.App;

/// <summary>
/// What the window shows with no document open (docs/04-UI-COPY-AND-PRODUCT-RULES.md §2, "Empty
/// workspace"): a way to open a PDF, the recent documents, and the privacy promise. The welcome
/// screen's privacy note is kept here, so a first launch says it too.
/// </summary>
internal sealed class EmptyWorkspace : Border
{
    private readonly StackPanel _recent = new() { Spacing = 4 };
    private readonly TextBlock _recentHeading;

    public EmptyWorkspace(Func<Task> open)
    {
        this.UseBrush(BackgroundProperty, Appearance.Canvas);
        var content = new StackPanel { MaxWidth = 520, Margin = new Thickness(32), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var heading = new TextBlock { Text = "Start with a document", FontSize = 24, FontWeight = FontWeight.SemiBold };
        AutomationProperties.SetHeadingLevel(heading, 1);
        content.Children.Add(heading);
        content.Children.Add(new TextBlock
        {
            Text = "Open a PDF from your device to begin reading, searching, annotating, or organizing its pages.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
        });

        var openButton = new Button { Content = "Open PDF…", Margin = new Thickness(0, 16, 0, 0), Padding = new Thickness(16, 6) };
        openButton.Classes.Add("accent");
        openButton.Click += async (_, _) => await open();
        content.Children.Add(openButton);

        _recentHeading = new TextBlock { Text = "Recent documents", FontSize = 16, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 24, 0, 6) };
        AutomationProperties.SetHeadingLevel(_recentHeading, 2);
        content.Children.Add(_recentHeading);
        content.Children.Add(_recent);

        content.Children.Add(new TextBlock
        {
            Text = "Your documents stay on this device. No account is needed, and nothing is sent anywhere.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 24, 0, 0),
        });
        Child = content;
    }

    /// <summary>Lists the recent documents, newest first; each opens when chosen.</summary>
    public void ShowRecent(IReadOnlyList<string> paths, Func<string, Task> openPath)
    {
        _recent.Children.Clear();
        foreach (string path in paths)
        {
            string name = Path.GetFileName(path);
            var item = new Button
            {
                Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetName(item, name);
            AutomationProperties.SetHelpText(item, path);
            ToolTip.SetTip(item, path);
            item.Click += async (_, _) => await openPath(path);
            _recent.Children.Add(item);
        }

        // Copy rules §2: with no recent documents, say so rather than show an empty list.
        if (paths.Count == 0)
        {
            _recent.Children.Add(new TextBlock { Text = "Documents you open will be listed here.", TextWrapping = TextWrapping.Wrap });
        }
    }
}
