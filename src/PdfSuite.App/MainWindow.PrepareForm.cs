using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Prepare Form (decisions for review, Q82; copy rules §5z11): text fields, check boxes, radio
/// buttons, dropdowns and signature fields placed on the page with a drag or a click, then named;
/// and fields removed by name. Each change is a new version with Undo; the new field is filled in the
/// Form panel or on the page as any other.
/// </summary>
internal sealed partial class MainWindow
{
    private static readonly (NewFieldKind Kind, string Name, string What)[] FieldKinds =
    [
        (NewFieldKind.Text, "Text Field", "text field"),
        (NewFieldKind.CheckBox, "Check Box", "check box"),
        (NewFieldKind.Radio, "Radio Button", "radio button"),
        (NewFieldKind.Dropdown, "Dropdown", "dropdown"),
        (NewFieldKind.Signature, "Signature Field", "signature field"),
    ];

    private NewFieldKind? _placingField;

    /// <summary>The Edit tool set's Add Form Field button: a menu of the kinds, and Remove Field….</summary>
    private Button BuildFieldButton()
    {
        var button = new Button().WithIcon("Add Form Field", FluentIcons.Textbox, "Add a text field, check box, radio button, dropdown or signature field to the page");
        button.Flyout = new MenuFlyout { ItemsSource = FieldItems() };
        return button;
    }

    /// <summary>Edit, Prepare Form: the same kinds, and Remove Field….</summary>
    private MenuItem PrepareFormMenu(Func<bool> enabled)
    {
        var menu = new MenuItem { Header = "Prepare _Form", ItemsSource = FieldItems() };
        _menuStates.Add((menu, enabled));
        return menu;
    }

    private List<Control> FieldItems()
    {
        List<Control> items = [.. FieldKinds.Select(k =>
        {
            var item = new MenuItem { Header = "Add " + k.Name };
            item.Click += async (_, _) => await StartFieldAsync(k.Kind);
            return (Control)item;
        })];
        var remove = new MenuItem { Header = "Remove Field…" };
        remove.Click += async (_, _) => await RemoveFieldAsync();
        items.Add(new Separator());
        items.Add(remove);
        return items;
    }

    private async Task StartFieldAsync(NewFieldKind kind)
    {
        await FinishDrawingAsync();
        if (_view.Session is null)
        {
            return;
        }

        SetEditing(false);
        _placingField = kind;
        _view.ClickSize = NewFormField.ClickSize(kind);
        _view.StartTool(DrawTool.Rectangle, AnnotationColor.Blue, 1);
        string what = FieldKinds.First(k => k.Kind == kind).What;
        ShowBriefly($"Drag where the {what} goes, or click to place one. Enter places one at the top left of the page in view. Escape cancels.");
        _view.Focus();
    }

    // A box drawn while placing a field becomes the field, once it has a name.
    private bool TakeFieldDrawing(Drawing drawing)
    {
        if (_placingField is not NewFieldKind kind || drawing.Kind != AnnotationKind.Rectangle)
        {
            return false;
        }

        _placingField = null;
        _view.ClickSize = null;
        _view.ReleaseDrawing(drawing);
        _ = AddFieldAsync(kind, drawing.Page, drawing.Bounds);
        return true;
    }

    private async Task AddFieldAsync(NewFieldKind kind, int page, PageRect bounds)
    {
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        IReadOnlyList<string> names;
        try
        {
            names = [.. (await session.GetFormAsync()).Fields.Select(f => f.Name).Distinct()];
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException)
        {
            names = [];
        }

        if (await FormFieldDialog.AskAsync(this, kind, names) is not NewFormField details)
        {
            return;
        }

        var field = details with { Page = page, Bounds = bounds };
        string what = FieldKinds.First(k => k.Kind == kind).What;
        await ApplyVersionAsync(
            s => s.AddFormFieldAsync(field),
            $"Added the {what} “{field.Name}” on page {page + 1}. Fill it in the Form panel or on the page; {Shortcuts.Label("Z")} undoes it.",
            $"We couldn't add the {what}.",
            ex => ex switch
            {
                FieldNameTakenException taken => $"A field named “{taken.Name}” is already in the form. Choose another name.",
                DocumentChangeNotAllowedException => "This document's permissions do not allow changing it.",
                _ => null,
            });
    }

    private async Task RemoveFieldAsync()
    {
        await FinishDrawingAsync();
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        IReadOnlyList<string> names;
        try
        {
            names = [.. (await session.GetFormAsync()).Fields.Select(f => f.Name).Where(n => n.Length > 0).Distinct()];
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException)
        {
            ShowBriefly("We couldn't read this document's form.");
            return;
        }

        if (names.Count == 0)
        {
            ShowBriefly("This document has no form fields to remove.");
            return;
        }

        if (await RemoveFieldDialog.AskAsync(this, names) is not string name)
        {
            return;
        }

        await ApplyVersionAsync(
            s => s.RemoveFormFieldAsync(name),
            $"Removed the field “{name}”. {Shortcuts.Label("Z")} undoes it.",
            "We couldn't remove that field.",
            ex => ex is DocumentChangeNotAllowedException ? "This document's permissions do not allow changing it." : null);
    }
}

/// <summary>A new field's name, and for a dropdown its choices, a radio button its choice, a text field whether it takes several lines (Q82).</summary>
internal sealed class FormFieldDialog : Window
{
    private FormFieldDialog(NewFieldKind kind, IReadOnlyList<string> names)
    {
        string title = kind switch
        {
            NewFieldKind.CheckBox => "Add Check Box",
            NewFieldKind.Radio => "Add Radio Button",
            NewFieldKind.Dropdown => "Add Dropdown",
            NewFieldKind.Signature => "Add Signature Field",
            _ => "Add Text Field",
        };
        Title = title;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        string stem = kind switch
        {
            NewFieldKind.CheckBox => "Check Box",
            NewFieldKind.Radio => "Group",
            NewFieldKind.Dropdown => "Dropdown",
            NewFieldKind.Signature => "Signature",
            _ => "Text",
        };
        string suggested = kind == NewFieldKind.Radio && names.Contains("Group1") ? "Group1"
            : Enumerable.Range(1, 999).Select(i => $"{stem}{i}").First(n => !names.Contains(n));
        var nameLabel = new TextBlock { Text = kind == NewFieldKind.Radio ? "Group name (buttons with the same group name are one choice)" : "Name", TextWrapping = TextWrapping.Wrap };
        var name = new TextBox { Text = suggested };
        AutomationProperties.SetLabeledBy(name, nameLabel);
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        problem.UseBrush(TextBlock.ForegroundProperty, Appearance.Error);
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Assertive);

        var content = new StackPanel { Margin = new Thickness(20), Spacing = 6 };
        content.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold });
        content.Children.Add(nameLabel);
        content.Children.Add(name);
        TextBox? options = null, choice = null;
        CheckBox? multiline = null;
        if (kind == NewFieldKind.Dropdown)
        {
            var label = new TextBlock { Text = "Choices, one on each line", Margin = new Thickness(0, 6, 0, 0) };
            options = new TextBox { AcceptsReturn = true, Height = 110, TextWrapping = TextWrapping.NoWrap, Text = "Choice 1\nChoice 2" };
            AutomationProperties.SetLabeledBy(options, label);
            content.Children.Add(label);
            content.Children.Add(options);
        }
        else if (kind == NewFieldKind.Radio)
        {
            var label = new TextBlock { Text = "This button's choice", Margin = new Thickness(0, 6, 0, 0) };
            choice = new TextBox { Text = "Choice" + (names.Count(n => n == suggested) + 1) };
            AutomationProperties.SetLabeledBy(choice, label);
            content.Children.Add(label);
            content.Children.Add(choice);
        }
        else if (kind == NewFieldKind.Text)
        {
            multiline = new CheckBox { Content = "Several lines" };
            content.Children.Add(multiline);
        }

        content.Children.Add(problem);
        var add = new Button { Content = "Add", IsDefault = true, Classes = { "accent" } };
        add.Click += (_, _) =>
        {
            string text = (name.Text ?? string.Empty).Trim();
            string? why = NewFormField.NameProblem(text)
                ?? (kind != NewFieldKind.Radio && names.Contains(text) ? $"A field named “{text}” is already in the form." : null)
                ?? (options is not null && SplitOptions(options.Text).Count == 0 ? "Give the dropdown at least one choice." : null);
            if (why is not null)
            {
                problem.Text = why;
                problem.IsVisible = true;
                return;
            }

            Close(new NewFormField(kind, 0, default, text, options is null ? [] : SplitOptions(options.Text), choice?.Text ?? string.Empty, multiline?.IsChecked == true));
        };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(null);
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), Children = { add, cancel } });
        Content = content;
        Opened += (_, _) =>
        {
            name.Focus();
            name.SelectAll();
        };
    }

    public static Task<NewFormField?> AskAsync(Window owner, NewFieldKind kind, IReadOnlyList<string> names) =>
        new FormFieldDialog(kind, names).ShowDialog<NewFormField?>(owner);

    private static List<string> SplitOptions(string? text) =>
        [.. (text ?? string.Empty).Split('\n').Select(o => o.Trim()).Where(o => o.Length > 0).Distinct().Take(NewFormField.MaxOptions)];
}

/// <summary>Remove Field…: the form's fields by name, one to remove (Q82).</summary>
internal sealed class RemoveFieldDialog : Window
{
    private RemoveFieldDialog(IReadOnlyList<string> names)
    {
        Title = "Remove Field";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var list = new ListBox { ItemsSource = names, MaxHeight = 260, SelectedIndex = 0 };
        AutomationProperties.SetName(list, "Fields");
        var remove = new Button { Content = "Remove", IsDefault = true, Classes = { "accent" } };
        remove.Click += (_, _) => Close(list.SelectedItem as string);
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(null);
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Remove Field", FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "Choose the field to remove. What was filled in it goes with it; Ctrl+Z undoes it.", TextWrapping = TextWrapping.Wrap },
                list,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { remove, cancel } },
            },
        };
    }

    public static Task<string?> AskAsync(Window owner, IReadOnlyList<string> names) => new RemoveFieldDialog(names).ShowDialog<string?>(owner);
}
