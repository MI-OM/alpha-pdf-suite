namespace PdfSuite.Pdf.Abstractions;

/// <summary>A kind of form field to add (decisions for review, Q82).</summary>
public enum NewFieldKind
{
    Text,
    CheckBox,
    Radio,
    Dropdown,
    Signature,
}

/// <summary>
/// A form field to add (decisions for review, Q82): its kind, page and box on the page as shown, and
/// its name, unique in the form, except a radio button, which joins the group of that name with
/// <paramref name="ExportValue"/> as its choice. A dropdown lists <paramref name="Options"/>; a text
/// field may take several lines.
/// </summary>
public sealed record NewFormField(NewFieldKind Kind, int Page, PageRect Bounds, string Name, IReadOnlyList<string> Options, string ExportValue = "", bool Multiline = false)
{
    public const int MaxNameLength = 100;
    public const int MaxOptions = 200;

    /// <summary>The size a field takes when placed with a click, in points.</summary>
    public static (double Width, double Height) ClickSize(NewFieldKind kind) => kind switch
    {
        NewFieldKind.CheckBox or NewFieldKind.Radio => (14, 14),
        NewFieldKind.Dropdown => (160, 22),
        NewFieldKind.Signature => (200, 50),
        _ => (200, 22),
    };

    /// <summary>Why a name cannot be used, or null if it can: not empty, at most 100 characters, and without the full stop that joins names in a form.</summary>
    public static string? NameProblem(string name) =>
        name.Trim().Length == 0 ? "Give the field a name."
        : name.Length > MaxNameLength ? $"A field's name can be at most {MaxNameLength} characters."
        : name.Contains('.', StringComparison.Ordinal) ? "A field's name cannot have a full stop in it."
        : null;
}

/// <summary>A field of that name is already in the form.</summary>
public sealed class FieldNameTakenException(string name) : Exception($"A field named “{name}” is already in the form.")
{
    public string Name { get; } = name;
}
