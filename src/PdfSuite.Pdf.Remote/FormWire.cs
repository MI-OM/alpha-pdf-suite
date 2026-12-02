using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Remote;

/// <summary>
/// How a document's form and form edits travel between the app and the worker (Q59). Both sides use
/// this, so the formats cannot drift apart. What is read is checked: replies come from the process
/// that parses untrusted documents.
/// </summary>
public static class FormWire
{
    private const int MaxEdits = FormField.MaxFields;

    public static int SizeOf(DocumentForm form) => 8 + form.Fields.Sum(f =>
        8 + PayloadWriter.SizeOf(f.Name) + PayloadWriter.SizeOf(f.Label) + 4 + 32 + PayloadWriter.SizeOf(f.Value) + 4 + PayloadWriter.SizeOf(f.ExportValue)
        + 4 + f.Options.Sum(PayloadWriter.SizeOf) + 4 + (4 * f.Selected.Count) + 8);

    // [int32 type][int32 n] then per widget [page][annotation][name][label][kind][rect][value][checked]
    // [export value][options][selected][flags][scripts].
    public static void Write(ref PayloadWriter writer, DocumentForm form)
    {
        writer.WriteInt32((int)form.Type);
        writer.WriteInt32(form.Fields.Count);
        foreach (FormField f in form.Fields)
        {
            writer.WriteInt32(f.Page);
            writer.WriteInt32(f.Annotation);
            writer.WriteString(f.Name);
            writer.WriteString(f.Label);
            writer.WriteInt32((int)f.Kind);
            writer.WriteDouble(f.Bounds.Left);
            writer.WriteDouble(f.Bounds.Top);
            writer.WriteDouble(f.Bounds.Right);
            writer.WriteDouble(f.Bounds.Bottom);
            writer.WriteString(f.Value);
            writer.WriteInt32(f.Checked ? 1 : 0);
            writer.WriteString(f.ExportValue);
            writer.WriteInt32(f.Options.Count);
            foreach (string option in f.Options)
            {
                writer.WriteString(option);
            }

            writer.WriteInt32(f.Selected.Count);
            foreach (int index in f.Selected)
            {
                writer.WriteInt32(index);
            }

            writer.WriteInt32(f.Flags);
            writer.WriteInt32(f.HasScripts ? 1 : 0);
        }
    }

    public static DocumentForm ReadForm(ref PayloadReader reader, int pageCount)
    {
        int type = reader.ReadInt32(), count = reader.ReadInt32();
        if (type is < 0 or > 3 || count < 0 || count > FormField.MaxFields)
        {
            throw new InvalidDataException("The worker sent an impossible form.");
        }

        var fields = new List<FormField>(count);
        for (int n = 0; n < count; n++)
        {
            int page = reader.ReadInt32(), annotation = reader.ReadInt32();
            string name = Text(ref reader), label = Text(ref reader);
            int kind = reader.ReadInt32();
            double left = reader.ReadDouble(), top = reader.ReadDouble(), right = reader.ReadDouble(), bottom = reader.ReadDouble();
            string value = Text(ref reader);
            bool isChecked = reader.ReadInt32() != 0;
            string export = Text(ref reader);
            int options = reader.ReadInt32();
            if (page < 0 || page >= pageCount || annotation < 0 || kind is < 0 or > 7 || options < 0 || options > FormField.MaxOptions
                || !double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(right) || !double.IsFinite(bottom) || right < left || bottom < top)
            {
                throw new InvalidDataException("The worker sent an impossible form field.");
            }

            var labels = new List<string>(options);
            for (int i = 0; i < options; i++)
            {
                labels.Add(Text(ref reader));
            }

            int selectedCount = reader.ReadInt32();
            if (selectedCount < 0 || selectedCount > options)
            {
                throw new InvalidDataException("The worker sent impossible choices.");
            }

            var selected = new List<int>(selectedCount);
            for (int i = 0; i < selectedCount; i++)
            {
                int index = reader.ReadInt32();
                if (index < 0 || index >= options)
                {
                    throw new InvalidDataException("The worker sent impossible choices.");
                }

                selected.Add(index);
            }

            int flags = reader.ReadInt32();
            bool scripts = reader.ReadInt32() != 0;
            fields.Add(new FormField(page, annotation, name, label, (FormFieldKind)kind, new PageRect(left, top, right, bottom), value, isChecked, export, labels, selected, flags, scripts));
        }

        return new DocumentForm((FormType)type, fields);
    }

    public static int SizeOf(IReadOnlyList<FormEdit> edits) => 4 + edits.Sum(e =>
        12 + PayloadWriter.SizeOf(e.Text ?? string.Empty) + 4 + 4 + (4 * (e.Selected?.Count ?? 0)));

    // [int32 n] then per edit [page][annotation][int32 what: 1 text, 2 checked, 4 choices][text][checked][choices].
    public static void Write(ref PayloadWriter writer, IReadOnlyList<FormEdit> edits)
    {
        writer.WriteInt32(edits.Count);
        foreach (FormEdit e in edits)
        {
            writer.WriteInt32(e.Page);
            writer.WriteInt32(e.Annotation);
            writer.WriteInt32((e.Text is not null ? 1 : 0) | (e.Checked is not null ? 2 : 0) | (e.Selected is not null ? 4 : 0));
            writer.WriteString(e.Text ?? string.Empty);
            writer.WriteInt32(e.Checked == true ? 1 : 0);
            writer.WriteInt32(e.Selected?.Count ?? 0);
            foreach (int index in e.Selected ?? [])
            {
                writer.WriteInt32(index);
            }
        }
    }

    public static IReadOnlyList<FormEdit> ReadEdits(ref PayloadReader reader)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > MaxEdits)
        {
            throw new InvalidDataException("Too many form edits.");
        }

        var edits = new List<FormEdit>(count);
        for (int n = 0; n < count; n++)
        {
            int page = reader.ReadInt32(), annotation = reader.ReadInt32(), what = reader.ReadInt32();
            string text = Text(ref reader);
            bool isChecked = reader.ReadInt32() != 0;
            int selectedCount = reader.ReadInt32();
            if (selectedCount < 0 || selectedCount > FormField.MaxOptions)
            {
                throw new InvalidDataException("Too many choices.");
            }

            var selected = new List<int>(selectedCount);
            for (int i = 0; i < selectedCount; i++)
            {
                selected.Add(reader.ReadInt32());
            }

            edits.Add(new FormEdit(page, annotation, (what & 1) != 0 ? text : null, (what & 2) != 0 ? isChecked : null, (what & 4) != 0 ? selected : null));
        }

        return edits;
    }

    private static string Text(ref PayloadReader reader)
    {
        string text = reader.ReadString() ?? string.Empty;
        return text.Length > FormField.MaxText ? text[..FormField.MaxText] : text;
    }
}
