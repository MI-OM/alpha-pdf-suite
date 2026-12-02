using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PdfSuite.App;

/// <summary>
/// Help, Keyboard Shortcuts (docs/04-UI-COPY-AND-PRODUCT-RULES.md §3): every shortcut the app has, in
/// groups, written for this platform ("Ctrl+O", or "⌘O" on macOS). Each shortcut is labelled by what
/// it does, so a screen reader reads the pair.
/// </summary>
internal sealed class ShortcutsDialog : Window
{
    public ShortcutsDialog()
    {
        Title = "Keyboard Shortcuts";
        Width = 520;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        static string C(string key) => Shortcuts.Label(key);
        (string Group, (string Action, string Keys)[] Items)[] groups =
        [
            ("Documents", [
                ("Open a PDF", C("O")),
                ("Save a copy", C("Shift+S")),
                ("Print", C("P")),
                ("Document properties", C("D")),
                ("Close the document", C("W")),
            ]),
            ("Editing", [
                ("Undo", C("Z")),
                ("Redo", $"{C("Y")} or {C("Shift+Z")}"),
                ("Copy the selected text, or the line being read", C("C")),
                ("Select the text of the page in view", C("A")),
                ("Delete the comment selected in the Comments panel", "Delete"),
                ("With a drawing tool: add the freehand drawing, or place a rectangle or an ellipse", "Enter"),
                ("With a drawing tool: finish, keeping a freehand drawing", "Escape"),
            ]),
            ("Finding", [
                ("Find", C("F")),
                ("Find and replace", C("H")),
                ("Edit the selected text, or the line being read", C("E")),
                ("In the replacement box: replace the match shown", "Enter"),
                ("Next match", "Enter or F3"),
                ("Previous match", "Shift+Enter or Shift+F3"),
                ("Close the find box", "Escape"),
            ]),
            ("Moving through the document", [
                ("Scroll down or up", "Down arrow, Up arrow, or the wheel"),
                ("Scroll down or up a screen", "Page Down, Page Up, Space, Shift+Space"),
                ("Previous or next page, when the page fits across", "Left arrow, Right arrow"),
                ("Top or end of the document", "Home, End"),
                ("Read line by line with the arrow keys, or scroll again", "F7"),
                ("Delete the signature, stamp or comment chosen on the page", "Delete or Backspace"),
                ("When reading line by line: next or previous page, first or last page", $"Page Down, Page Up, {C("Home")}, {C("End")}"),
                ("Go to a page", C("G")),
            ]),
            ("Zoom", [
                ("Zoom in or out", $"{C("+")}, {C("-")}, or {C("wheel")}"),
                ("Fit the page", C("0")),
                ("Actual size", C("1")),
                ("Fit the width", C("2")),
                ("Full screen; again, or Escape, to leave", "F11"),
                ("In full screen: next or previous page", "Right or Left arrow, Space, Page Down or Page Up"),
            ]),
            ("Menus and the window", [
                ("Open the menu bar", OperatingSystem.IsMacOS() ? "The menu bar at the top of the screen" : "Alt, or Alt with a menu's underlined letter"),
                ("Next or previous part of the window: tabs, command bar, panels, page, find box", "F6, Shift+F6"),
                ("Next or previous document", "Ctrl+Tab, Ctrl+Shift+Tab"),
            ]),
        ];

        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock { Text = "Keyboard Shortcuts", FontSize = 16, FontWeight = FontWeight.SemiBold });
        foreach (var (group, items) in groups)
        {
            var heading = new TextBlock { Text = group, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 16, 0, 4) };
            AutomationProperties.SetHeadingLevel(heading, 2);
            content.Children.Add(heading);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            for (int i = 0; i < items.Length; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var action = new TextBlock { Text = items[i].Action, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 16, 2) };
                var keys = new SelectableTextBlock { Text = items[i].Keys, Margin = new Thickness(0, 2), FontWeight = FontWeight.SemiBold };
                AutomationProperties.SetLabeledBy(keys, action);
                Grid.SetRow(action, i);
                Grid.SetRow(keys, i);
                Grid.SetColumn(keys, 1);
                grid.Children.Add(action);
                grid.Children.Add(keys);
            }

            content.Children.Add(grid);
        }

        var close = new Button { Content = "Close", IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20) };
        close.Click += (_, _) => Close();
        var layout = new DockPanel();
        DockPanel.SetDock(close, Dock.Bottom);
        layout.Children.Add(close);
        layout.Children.Add(new ScrollViewer { Content = content });
        Content = layout;
        Opened += (_, _) => close.Focus();
    }
}
