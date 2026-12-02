using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PdfSuite.App;

/// <summary>
/// What the window shows with no document open (docs/04-UI-COPY-AND-PRODUCT-RULES.md §2, "Empty
/// workspace"; docs/fiypdf-plan.md §3, "The start screen"; decisions for review, Q51): the mark, a way
/// to open a PDF, the recent documents with a way to remove them, and the privacy promise. No
/// pictures of documents are kept for the list.
/// </summary>
internal sealed class EmptyWorkspace : Border
{
    private readonly StackPanel _recent = new() { Spacing = 2 };
    private readonly Button _clear;

    public EmptyWorkspace(Func<Task> open)
    {
        this.UseBrush(BackgroundProperty, Appearance.Canvas);
        var content = new StackPanel
        {
            MaxWidth = 560,
            Margin = new Thickness(32),
            Spacing = 20,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var heading = new TextBlock { Text = "Open a PDF to get started", FontSize = 26, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetHeadingLevel(heading, 1);
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { new Mark { Width = 44, Height = 44 }, heading } });

        var shortcut = new TextBlock { Text = Shortcuts.Label("O"), FontSize = 12, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center };
        var openButton = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Ui.Icon(FluentIcons.FolderOpen), new TextBlock { Text = "Open PDF…", VerticalAlignment = VerticalAlignment.Center }, shortcut } },
            Padding = new Thickness(18, 10),
        };
        openButton.Classes.Add("accent");
        AutomationProperties.SetName(openButton, "Open PDF…");
        ToolTip.SetTip(openButton, $"Open a PDF from your device ({Shortcuts.Label("O")})");
        openButton.Click += async (_, _) => await open();
        var drop = new TextBlock { Text = "or drop a PDF anywhere in this window", VerticalAlignment = VerticalAlignment.Center };
        drop.UseBrush(TextBlock.ForegroundProperty, Appearance.TextSecondary);
        content.Children.Add(new WrapPanel { Children = { openButton, new Border { Width = 14 }, drop } });

        // The recent documents, in a card.
        var recentHeading = new TextBlock { Text = "Recent", FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetHeadingLevel(recentHeading, 2);
        _clear = new Button { Content = "Clear list", Padding = new Thickness(8, 2) };
        _clear.Classes.Add("command");
        _clear.UseBrush(Button.ForegroundProperty, Appearance.Accent);
        ToolTip.SetTip(_clear, "Forget every document in this list. The documents themselves are not touched.");
        _clear.Click += (_, _) => ClearRequested?.Invoke();
        var header = new DockPanel { Margin = new Thickness(10, 6, 4, 6) };
        DockPanel.SetDock(_clear, Dock.Right);
        header.Children.Add(_clear);
        header.Children.Add(recentHeading);
        var card = new Border
        {
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Children = { header, _recent } },
        };
        card.UseBrush(BackgroundProperty, Appearance.Surface);
        card.UseBrush(BorderBrushProperty, Appearance.Stroke);
        content.Children.Add(card);

        var privacy = new TextBlock
        {
            Text = "Your documents stay on this device. No account is needed, and nothing is sent anywhere. This list keeps only names and locations, never pictures of your documents.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
        };
        privacy.UseBrush(TextBlock.ForegroundProperty, Appearance.TextSecondary);
        content.Children.Add(privacy);
        Child = new ScrollViewer { Content = content };
    }

    /// <summary>Raised to take one document off the list.</summary>
    public event Action<string>? RemoveRequested;

    /// <summary>Raised to clear the list.</summary>
    public event Action? ClearRequested;

    /// <summary>Lists the recent documents, newest first; each opens when chosen.</summary>
    public void ShowRecent(IReadOnlyList<string> paths, Func<string, Task> openPath)
    {
        _recent.Children.Clear();
        _clear.IsVisible = paths.Count > 0;
        foreach (string path in paths)
        {
            string name = System.IO.Path.GetFileName(path);
            string folder = System.IO.Path.GetDirectoryName(path) ?? string.Empty;
            var folderText = new TextBlock { Text = folder, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            folderText.UseBrush(TextBlock.ForegroundProperty, Appearance.TextSecondary);
            var item = new Button
            {
                Content = new DockPanel
                {
                    Children =
                    {
                        Docked(Ui.Icon(FluentIcons.DocumentPdf), Dock.Left, new Thickness(0, 0, 12, 0)),
                        new StackPanel
                        {
                            Children =
                            {
                                new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                                folderText,
                            },
                        },
                    },
                },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 6),
            };
            item.Classes.Add("command");
            AutomationProperties.SetName(item, name);
            AutomationProperties.SetHelpText(item, path);
            ToolTip.SetTip(item, path);
            item.Click += async (_, _) => await openPath(path);

            Button remove = new Button().WithIcon($"Remove {name} from the list", FluentIcons.Dismiss, "Remove from the list. The document itself is not touched.", iconSize: 14);
            Ui.ShowLabel(remove, false);
            remove.Click += (_, _) => RemoveRequested?.Invoke(path);
            var row = new DockPanel();
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(item);
            _recent.Children.Add(row);
        }

        // Copy rules §2: with no recent documents, say so rather than show an empty list.
        if (paths.Count == 0)
        {
            var none = new TextBlock { Text = "Documents you open will be listed here.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 0, 10, 10) };
            none.UseBrush(TextBlock.ForegroundProperty, Appearance.TextSecondary);
            _recent.Children.Add(none);
        }
    }

    private static Control Docked(Control control, Dock dock, Thickness margin)
    {
        DockPanel.SetDock(control, dock);
        control.Margin = margin;
        control.VerticalAlignment = VerticalAlignment.Center;
        return control;
    }
}

/// <summary>The fiypdf mark (assets/brand/fiypdf-mark.svg), drawn at any size.</summary>
internal sealed class Mark : Viewbox
{
    public Mark()
    {
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        Child = new Canvas
        {
            Width = 40,
            Height = 40,
            Children =
            {
                new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M11 2h18a9 9 0 0 1 9 9v18a9 9 0 0 1-9 9H11a9 9 0 0 1-9-9V11a9 9 0 0 1 9-9z"), Fill = new SolidColorBrush(Color.FromRgb(0x0F, 0x6E, 0x62)) },
                new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M28 2h1a9 9 0 0 1 9 9v1H31a3 3 0 0 1-3-3z"), Fill = new SolidColorBrush(Color.FromRgb(0x4C, 0xC2, 0xAE)) },
                new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse("M15 31V16.5A5.5 5.5 0 0 1 20.5 11H23M11.5 19.5h11"),
                    Stroke = Brushes.White,
                    StrokeThickness = 3.6,
                    StrokeLineCap = PenLineCap.Round,
                    StrokeJoin = PenLineJoin.Round,
                },
            },
        };
    }
}
