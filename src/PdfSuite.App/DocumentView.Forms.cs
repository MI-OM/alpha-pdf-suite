using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Form fields on the page (decisions for review, Q59): fields the reader can fill in are tinted
/// light blue, as readers expect, and the pointer is a hand over them. A click on one, without a
/// drag, asks the window to act on it; the window toggles a check box or radio button and takes a
/// text or choice field to the Form panel. The tint is drawn over the page, never into it.
/// </summary>
internal sealed partial class DocumentView
{
    private static readonly IBrush FieldBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x38, 0x4C, 0x8B, 0xF5));
    private static readonly IPen FieldPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0x66, 0x4C, 0x8B, 0xF5)), 1);

    private IReadOnlyList<FormField> _formFields = [];
    private FormField? _pressedField;

    /// <summary>Raised when a fillable field is clicked on the page.</summary>
    public event Action<FormField>? FieldActivated;

    /// <summary>The fields of the document shown, as its Form panel has them.</summary>
    public void SetFormFields(IReadOnlyList<FormField> fields)
    {
        _formFields = fields;
        _pressedField = null;
        InvalidateVisual();
    }

    private void ClearFormFields()
    {
        _formFields = [];
        _pressedField = null;
    }

    // The fillable field under a point on a page; the last drawn is on top.
    private FormField? FieldAt(int page, Point at)
    {
        for (int i = _formFields.Count - 1; i >= 0; i--)
        {
            FormField field = _formFields[i];
            if (field.Page == page && field.Fillable && field.Bounds.Contains(at.X, at.Y))
            {
                return field;
            }
        }

        return null;
    }

    private void DrawFormFields(DrawingContext context, int page, Rect pageRect)
    {
        double scale = DipsPerPoint * _zoom;
        foreach (FormField field in _formFields)
        {
            if (field.Page != page || !field.Fillable)
            {
                continue;
            }

            var rect = new Rect(
                pageRect.X + (field.Bounds.Left * scale),
                pageRect.Y + (field.Bounds.Top * scale),
                Math.Max(1, (field.Bounds.Right - field.Bounds.Left) * scale),
                Math.Max(1, (field.Bounds.Bottom - field.Bounds.Top) * scale));
            if (rect.Intersects(new Rect(Bounds.Size)))
            {
                context.DrawRectangle(FieldBrush, FieldPen, rect);
            }
        }
    }

    // A press on a field is the field's, not the start of a text selection.
    private bool PressField(PointerPressedEventArgs e, int page, Point at)
    {
        if (_tool != DrawTool.None || FieldAt(page, at) is not FormField field)
        {
            return false;
        }

        _pressedField = field;
        e.Pointer.Capture(this);
        return true;
    }

    private bool ReleaseField(PointerReleasedEventArgs e)
    {
        FormField? pressed = _pressedField;
        if (pressed is null)
        {
            return false;
        }

        _pressedField = null;
        e.Pointer.Capture(null);
        if (PageAt(e.GetPosition(this), clamp: false) is (int page, Point at) && FieldAt(page, at) == pressed)
        {
            FieldActivated?.Invoke(pressed);
        }

        return true;
    }

    private bool OverField(Point position) =>
        _tool == DrawTool.None && PageAt(position, clamp: false) is (int page, Point at) && FieldAt(page, at) is not null;
}
