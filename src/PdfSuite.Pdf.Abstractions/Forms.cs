namespace PdfSuite.Pdf.Abstractions;

/// <summary>What kind of form a document has (ISO 32000-2 §12.7). XFA is not supported (PRD §4.12).</summary>
public enum FormType
{
    None = 0,
    AcroForm = 1,
    XfaFull = 2,
    XfaForeground = 3,
}

/// <summary>A form field's type, as PDFium reports it.</summary>
public enum FormFieldKind
{
    Unknown = 0,
    PushButton = 1,
    CheckBox = 2,
    RadioButton = 3,
    ComboBox = 4,
    ListBox = 5,
    Text = 6,
    Signature = 7,
}

/// <summary>
/// One widget of a form field (decisions for review, Q59): the field's name and label (its tooltip,
/// /TU, when it has one), where the widget is on the page as shown (points from the top-left), and
/// its value. A radio group has one entry per button, sharing the field's name; each has its own
/// <see cref="ExportValue"/> and <see cref="Checked"/> state.
/// </summary>
public sealed record FormField(
    int Page,
    int Annotation,
    string Name,
    string Label,
    FormFieldKind Kind,
    PageRect Bounds,
    string Value,
    bool Checked,
    string ExportValue,
    IReadOnlyList<string> Options,
    IReadOnlyList<int> Selected,
    int Flags,
    bool HasScripts)
{
    /// <summary>Most fields and options read; a hostile form cannot exhaust memory.</summary>
    public const int MaxFields = 5_000;

    public const int MaxOptions = 1_000;

    public const int MaxText = 10_000;

    // Field flags, ISO 32000-2 Tables 226, 229 and 231.
    public bool ReadOnly => (Flags & 1) != 0;

    public bool Required => (Flags & 2) != 0;

    public bool Multiline => Kind == FormFieldKind.Text && (Flags & (1 << 12)) != 0;

    public bool Password => Kind == FormFieldKind.Text && (Flags & (1 << 13)) != 0;

    public bool Editable => Kind == FormFieldKind.ComboBox && (Flags & (1 << 18)) != 0;

    public bool MultiSelect => Kind == FormFieldKind.ListBox && (Flags & (1 << 21)) != 0;

    /// <summary>Whether fiypdf lets the reader change it here: not read-only, and a kind it fills.</summary>
    public bool Fillable => !ReadOnly && Kind is FormFieldKind.Text or FormFieldKind.CheckBox or FormFieldKind.RadioButton or FormFieldKind.ComboBox or FormFieldKind.ListBox;
}

/// <summary>A document's form: its type and its fields' widgets, page by page.</summary>
public sealed record DocumentForm(FormType Type, IReadOnlyList<FormField> Fields)
{
    public static DocumentForm None { get; } = new(FormType.None, []);

    /// <summary>Whether a field calculates, formats or checks its value with a script, which fiypdf does not run.</summary>
    public bool HasScripts => Fields.Any(f => f.HasScripts);
}

/// <summary>
/// A change to one widget: new text for a text field, checked or not for a check box or radio
/// button, or the options chosen in a combo box or list box (by index).
/// </summary>
public sealed record FormEdit(int Page, int Annotation, string? Text = null, bool? Checked = null, IReadOnlyList<int>? Selected = null);

/// <summary>A form field could not be changed: it is read-only, or of a kind not filled here, or not there.</summary>
public sealed class FormFieldNotFillableException(string message) : Exception(message);
