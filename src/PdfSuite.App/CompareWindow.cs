using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// The changes from an older version (decisions for review, Q72; copy rules §5z4), listed in words:
/// choosing one goes to it on the page. It stays open beside the document; closing it clears the
/// marks. Copy List puts the list on the clipboard as text.
/// </summary>
internal sealed class CompareWindow : Window
{
    private readonly IReadOnlyList<DocumentChange> _changes;
    private readonly string _report;

    public CompareWindow(string documentName, string olderName, IReadOnlyList<DocumentChange> changes)
    {
        _changes = changes;
        Title = $"Compare: {documentName}";
        Width = 520;
        Height = 560;
        MinWidth = 360;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        int added = changes.Count(c => c.Kind == ChangeKind.Added), removed = changes.Count(c => c.Kind == ChangeKind.Removed), changed = changes.Count(c => c.Kind == ChangeKind.Changed);
        string summary = changes.Count == 0
            ? $"No differences in the text from {olderName}."
            : $"{Count(changes.Count, "difference")} from {olderName}: {added} added, {removed} removed, {changed} changed. Added words are tinted green on the page, changed words amber, and a red bar marks where words were removed.";
        var heading = new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetLiveSetting(heading, AutomationLiveSetting.Polite);

        var list = new ListBox { SelectionMode = SelectionMode.Single };
        AutomationProperties.SetName(list, "Differences");
        foreach (DocumentChange change in changes)
        {
            string text = Describe(change);
            var item = new ListBoxItem { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } };
            AutomationProperties.SetName(item, text);
            list.Items.Add(item);
        }

        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex >= 0 && list.SelectedIndex < _changes.Count)
            {
                Chosen?.Invoke(_changes[list.SelectedIndex]);
            }
        };

        _report = $"Compared {documentName} with {olderName}.{Environment.NewLine}{summary.Split(" Added words", 2)[0]}{Environment.NewLine}{Environment.NewLine}"
            + string.Join(Environment.NewLine, changes.Select(Describe));
        var copy = new Button { Content = "Copy List", IsEnabled = changes.Count > 0 };
        ToolTip.SetTip(copy, "Copy the list of differences as text");
        copy.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(_report);
                await clipboard.FlushAsync();
                heading.Text = summary + " The list is copied.";
            }
        };
        var close = new Button { Content = "Close", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();

        var layout = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(heading, Dock.Top);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { copy, close } };
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(heading);
        layout.Children.Add(buttons);
        layout.Children.Add(list);
        Content = layout;
    }

    /// <summary>Raised when a difference is chosen in the list.</summary>
    public event Action<DocumentChange>? Chosen;

    /// <summary>"Page 3: “draft” changed to “final”"</summary>
    public static string Describe(DocumentChange change)
    {
        string page = change.PageAfter is int p ? $"Page {p + 1}: " : string.Empty;
        return change.Kind switch
        {
            ChangeKind.Added => $"{page}added “{Short(change.AfterText)}”",
            ChangeKind.Removed => $"{page}removed “{Short(change.BeforeText)}”",
            _ => $"{page}“{Short(change.BeforeText)}” changed to “{Short(change.AfterText)}”",
        };
    }

    private static string Short(string text) => text.Length <= 80 ? text : text[..79] + "…";

    private static string Count(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";
}
