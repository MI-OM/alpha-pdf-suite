using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// The Form panel (decisions for review, Q59; copy rules §5s): every field of the document's form,
/// page by page, each named by its label, with a control of its kind. A change is sent as soon as
/// it is made (a check box or choice) or finished (a text field, on Enter or leaving it); the window
/// makes it a new version with Undo. A new version of the same form updates the values in place, so
/// keyboard focus stays where the reader is.
/// </summary>
internal sealed class FormPanel : DockPanel
{
    private readonly TextBlock _intro = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 8) };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly Dictionary<(int Page, int Annotation), Control> _controls = [];
    private readonly Button _flatten;
    private string _structure = string.Empty;
    private bool _updating;

    public FormPanel()
    {
        SetDock(_intro, Dock.Top);
        Children.Add(_intro);
        _flatten = new Button { Content = "Flatten Form…", Margin = new Thickness(12, 0, 0, 8), HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false };
        ToolTip.SetTip(_flatten, "Make the fields and their values part of the pages");
        _flatten.Click += (_, _) => FlattenRequested?.Invoke();
        SetDock(_flatten, Dock.Top);
        Children.Add(_flatten);
        Children.Add(_scroll);
        AutomationProperties.SetName(_scroll, "Form fields");
        Show(null);
    }

    /// <summary>Raised when the reader changes a field: the change, and the field's label for messages.</summary>
    public event Action<FormEdit, string>? EditRequested;

    /// <summary>Raised to flatten the form.</summary>
    public event Action? FlattenRequested;

    /// <summary>Shows a document's form; null while there is no document or it is being read.</summary>
    public void Show(DocumentForm? form)
    {
        string structure = form is null ? string.Empty : string.Join('|', form.Fields.Select(f => $"{f.Page}/{f.Annotation}/{(int)f.Kind}/{f.Name}/{f.Options.Count}/{f.Flags}"));
        _intro.Text = Intro(form);
        _flatten.IsVisible = form is not null && form.Fields.Any(f => f.Fillable);
        if (form is not null && structure.Length > 0 && structure == _structure)
        {
            Update(form);
            return;
        }

        _structure = structure;
        _controls.Clear();
        var list = new StackPanel { Spacing = 10, Margin = new Thickness(12, 0, 12, 12) };
        if (form is not null)
        {
            int page = -1;
            var radios = form.Fields.Where(f => f.Kind == FormFieldKind.RadioButton).GroupBy(f => f.Name).ToDictionary(g => g.Key, g => g.ToList());
            var shownGroups = new HashSet<string>();
            foreach (FormField field in form.Fields)
            {
                if (field.Kind is FormFieldKind.PushButton or FormFieldKind.Unknown
                    || (field.Kind == FormFieldKind.RadioButton && !shownGroups.Add(field.Name)))
                {
                    continue;
                }

                if (field.Page != page)
                {
                    page = field.Page;
                    var heading = new TextBlock { Text = $"Page {page + 1}", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
                    AutomationProperties.SetHeadingLevel(heading, 3);
                    list.Children.Add(heading);
                }

                list.Children.Add(field.Kind == FormFieldKind.RadioButton ? RadioGroup(radios[field.Name]) : Entry(field));
            }
        }

        _scroll.Content = list;
    }

    /// <summary>Puts keyboard focus on a field's control, scrolled into view.</summary>
    public void FocusField(int page, int annotation)
    {
        if (_controls.TryGetValue((page, annotation), out Control? control))
        {
            control.BringIntoView();
            control.Focus(NavigationMethod.Tab);
            if (control is TextBox box)
            {
                box.SelectAll();
            }
        }
    }

    private static string Intro(DocumentForm? form) => form switch
    {
        null => "Open a PDF to fill in its form.",
        { Type: FormType.XfaFull or FormType.XfaForeground } => "This document contains an XFA form, which this application does not support. The form may not display or work correctly.",
        { Type: FormType.None } => "This document has no form to fill in.",
        _ when !form.Fields.Any(f => f.Fillable) => "This form has no fields you can fill in here.",
        _ => $"Fill in the fields here, or click one on the page. {Shortcuts.Label("Z")} undoes each change."
            + (form.HasScripts ? " This form uses scripts to calculate or check values. This application does not run form scripts, so calculated fields will not update automatically." : string.Empty),
    };

    private static string LabelOf(FormField field) =>
        field.Label + (field.Required ? " (required)" : string.Empty) + (field.ReadOnly ? " (read-only)" : string.Empty);

    private Control Entry(FormField field)
    {
        switch (field.Kind)
        {
            case FormFieldKind.CheckBox:
            {
                var box = new CheckBox { Content = LabelOf(field), IsChecked = field.Checked, IsEnabled = field.Fillable };
                AutomationProperties.SetName(box, LabelOf(field));
                box.IsCheckedChanged += (_, _) =>
                {
                    if (!_updating)
                    {
                        EditRequested?.Invoke(new FormEdit(field.Page, field.Annotation, Checked: box.IsChecked == true), field.Label);
                    }
                };
                _controls[(field.Page, field.Annotation)] = box;
                return box;
            }

            case FormFieldKind.Text:
            {
                var box = new TextBox
                {
                    Text = field.Value,
                    AcceptsReturn = field.Multiline,
                    TextWrapping = field.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    MinHeight = field.Multiline ? 64 : 0,
                    PasswordChar = field.Password ? '●' : default,
                    IsEnabled = field.Fillable,
                    Tag = field.Value,
                };
                AutomationProperties.SetName(box, LabelOf(field));
                void Commit()
                {
                    string text = box.Text ?? string.Empty;
                    if (!_updating && field.Fillable && text != (string?)box.Tag)
                    {
                        box.Tag = text;
                        EditRequested?.Invoke(new FormEdit(field.Page, field.Annotation, Text: text), field.Label);
                    }
                }

                box.LostFocus += (_, _) => Commit();
                box.AddHandler(KeyDownEvent, (_, e) =>
                {
                    if (e.Key == Key.Enter && (!field.Multiline || e.KeyModifiers.HasFlag(KeyModifiers.Control)))
                    {
                        e.Handled = true;
                        Commit();
                    }
                }, RoutingStrategies.Tunnel);
                _controls[(field.Page, field.Annotation)] = box;
                return Labelled(field, box);
            }

            case FormFieldKind.ComboBox:
            {
                var box = new ComboBox { ItemsSource = field.Options, SelectedIndex = field.Selected.Count > 0 ? field.Selected[0] : -1, IsEnabled = field.Fillable, HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetName(box, LabelOf(field));
                box.SelectionChanged += (_, _) =>
                {
                    if (!_updating && box.SelectedIndex >= 0)
                    {
                        EditRequested?.Invoke(new FormEdit(field.Page, field.Annotation, Selected: [box.SelectedIndex]), field.Label);
                    }
                };
                _controls[(field.Page, field.Annotation)] = box;
                return Labelled(field, box);
            }

            case FormFieldKind.ListBox:
            {
                var box = new ListBox
                {
                    ItemsSource = field.Options,
                    SelectionMode = field.MultiSelect ? SelectionMode.Multiple | SelectionMode.Toggle : SelectionMode.Single,
                    IsEnabled = field.Fillable,
                    MaxHeight = 160,
                };
                AutomationProperties.SetName(box, LabelOf(field));
                SelectIndexes(box, field.Selected);
                box.SelectionChanged += (_, _) =>
                {
                    if (!_updating)
                    {
                        EditRequested?.Invoke(new FormEdit(field.Page, field.Annotation, Selected: [.. box.Selection.SelectedIndexes.Order()]), field.Label);
                    }
                };
                _controls[(field.Page, field.Annotation)] = box;
                return Labelled(field, box);
            }

            case FormFieldKind.Signature:
                return new TextBlock
                {
                    Text = $"{LabelOf(field)}: a signature field. Protect, Sign… places a signature you draw or type.",
                    TextWrapping = TextWrapping.Wrap,
                };

            default:
                return new TextBlock { Text = LabelOf(field) };
        }
    }

    private Control RadioGroup(List<FormField> buttons)
    {
        FormField first = buttons[0];
        var panel = new StackPanel { Spacing = 2 };
        var label = new TextBlock { Text = LabelOf(first) };
        panel.Children.Add(label);
        int n = 0;
        foreach (FormField button in buttons)
        {
            n++;
            var radio = new RadioButton
            {
                Content = button.ExportValue.Length > 0 ? button.ExportValue : $"Choice {n}",
                GroupName = "form:" + first.Name,
                IsChecked = button.Checked,
                IsEnabled = button.Fillable,
            };
            AutomationProperties.SetName(radio, $"{first.Label}: {radio.Content}");
            radio.IsCheckedChanged += (_, _) =>
            {
                if (!_updating && radio.IsChecked == true)
                {
                    EditRequested?.Invoke(new FormEdit(button.Page, button.Annotation, Checked: true), first.Label);
                }
            };
            _controls[(button.Page, button.Annotation)] = radio;
            panel.Children.Add(radio);
        }

        return panel;
    }

    private static Control Labelled(FormField field, Control control)
    {
        var label = new TextBlock { Text = LabelOf(field), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        AutomationProperties.SetLabeledBy(control, label);
        return new StackPanel { Children = { label, control } };
    }

    // Values from a new version of the same form; the control being edited keeps what is typed in it.
    private void Update(DocumentForm form)
    {
        _updating = true;
        try
        {
            foreach (FormField field in form.Fields)
            {
                if (!_controls.TryGetValue((field.Page, field.Annotation), out Control? control) || control.IsFocused)
                {
                    continue;
                }

                switch (control)
                {
                    case CheckBox box:
                        box.IsChecked = field.Checked;
                        break;
                    case RadioButton radio:
                        radio.IsChecked = field.Checked;
                        break;
                    case TextBox box:
                        box.Text = field.Value;
                        box.Tag = field.Value;
                        break;
                    case ComboBox box:
                        box.SelectedIndex = field.Selected.Count > 0 ? field.Selected[0] : -1;
                        break;
                    case ListBox box:
                        SelectIndexes(box, field.Selected);
                        break;
                }
            }
        }
        finally
        {
            _updating = false;
        }
    }

    private void SelectIndexes(ListBox box, IReadOnlyList<int> indexes)
    {
        bool was = _updating;
        _updating = true;
        try
        {
            box.Selection.Clear();
            foreach (int index in indexes)
            {
                box.Selection.Select(index);
            }
        }
        finally
        {
            _updating = was;
        }
    }
}
