using System.Globalization;
using System.Text;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>
/// Prepare Form (decisions for review, Q82): form fields added to and removed from a document's
/// interactive form (ISO 32000-2 §12.7). A field is a field dictionary merged with its widget
/// annotation, added to the page's /Annots and the form's /Fields; a radio button is a widget under
/// its group's field, made with the first button and joined by later ones. Every widget gets its own
/// appearance (a white box with a grey border, a check or a dot when on), so every viewer shows it
/// before it is filled in, and the form's default font is Helvetica. Fields are turned with their
/// page (/MK /R). Removing a field removes its widgets from their pages.
/// </summary>
public static class QpdfFormFields
{
    private const int RadioFlags = (1 << 15) | (1 << 14);
    private const int ComboFlag = 1 << 17;
    private const int MultilineFlag = 1 << 12;

    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions do not allow changing it.</exception>
    /// <exception cref="FieldNameTakenException">A field of that name is already in the form (and, for a radio button, is not a radio group).</exception>
    public static byte[] Add(PageSource source, NewFormField field, PageGeometry geometry)
    {
        if (NewFormField.NameProblem(field.Name) is string problem)
        {
            throw new ArgumentException(problem, nameof(field));
        }

        using QpdfEdit edit = Open(source);
        if (field.Page < 0 || field.Page >= edit.PageCount)
        {
            throw new ArgumentException("No such page.", nameof(field));
        }

        string name = field.Name.Trim();
        QpdfObject form = AcroForm(edit);
        QpdfObject fields = edit.Get(form, "/Fields");
        QpdfObject page = edit.Page(field.Page);

        // The box as shown, kept on the page, at least 6 points each way.
        PageSize shown = geometry.DisplaySize;
        PageRect b = field.Bounds;
        double left = Math.Clamp(Math.Min(b.Left, b.Right), 0, shown.Width), right = Math.Clamp(Math.Max(b.Left, b.Right), 0, shown.Width);
        double top = Math.Clamp(Math.Min(b.Top, b.Bottom), 0, shown.Height), bottom = Math.Clamp(Math.Max(b.Top, b.Bottom), 0, shown.Height);
        if (!double.IsFinite(left + right + top + bottom) || right - left < 6 || bottom - top < 6)
        {
            throw new ArgumentException("A field needs a box of at least 6 points each way on the page.", nameof(field));
        }

        double width = right - left, height = bottom - top;
        var rect = geometry.ToPage(new PageRect(left, top, right, bottom));
        QpdfObject? existing = Find(edit, fields, name);
        if (existing is QpdfObject taken && (field.Kind != NewFieldKind.Radio || !IsRadioGroup(edit, taken)))
        {
            throw new FieldNameTakenException(name);
        }

        QpdfObject widget = edit.NewDictionary();
        edit.Set(widget, "/Type", edit.NewName("/Annot"));
        edit.Set(widget, "/Subtype", edit.NewName("/Widget"));
        edit.Set(widget, "/Rect", Numbers(edit, rect.Left, rect.Bottom, rect.Right, rect.Top));
        edit.Set(widget, "/F", edit.NewInteger(4));
        edit.Set(widget, "/P", page);
        QpdfObject look = edit.NewDictionary();
        edit.Set(look, "/BC", Numbers(edit, 0.55, 0.55, 0.55));
        edit.Set(look, "/BG", Numbers(edit, 1, 1, 1));
        int turns = ((geometry.QuarterTurns % 4) + 4) % 4;
        if (turns != 0)
        {
            edit.Set(look, "/R", edit.NewInteger(turns * 90));
        }

        edit.Set(widget, "/MK", look);
        double[] matrix = Rotation(turns);
        switch (field.Kind)
        {
            case NewFieldKind.Text:
                edit.Set(widget, "/FT", edit.NewName("/Tx"));
                edit.Set(widget, "/T", edit.NewText(name));
                edit.Set(widget, "/V", edit.NewText(string.Empty));
                edit.Set(widget, "/DA", edit.NewText(field.Multiline ? "/Helv 10 Tf 0 g" : "/Helv 0 Tf 0 g"));
                if (field.Multiline)
                {
                    edit.Set(widget, "/Ff", edit.NewInteger(MultilineFlag));
                }

                edit.Set(widget, "/AP", Normal(edit, Appearance(edit, width, height, Box(width, height, "/Tx BMC EMC"), matrix)));
                break;
            case NewFieldKind.Dropdown:
            {
                List<string> options = [.. field.Options.Select(o => o.Trim()).Where(o => o.Length > 0).Distinct().Take(NewFormField.MaxOptions)];
                if (options.Count == 0)
                {
                    throw new ArgumentException("A dropdown needs at least one choice.", nameof(field));
                }

                edit.Set(widget, "/FT", edit.NewName("/Ch"));
                edit.Set(widget, "/Ff", edit.NewInteger(ComboFlag));
                edit.Set(widget, "/T", edit.NewText(name));
                QpdfObject list = edit.NewArray();
                foreach (string option in options)
                {
                    edit.Append(list, edit.NewText(option));
                }

                edit.Set(widget, "/Opt", list);
                edit.Set(widget, "/DA", edit.NewText("/Helv 0 Tf 0 g"));

                // A small triangle at the right says it opens.
                double s = Math.Min(height * 0.3, 6), cx = width - (height / 2), cy = height / 2;
                string arrow = $"0.35 g {N(cx - s)} {N(cy + (s / 2))} m {N(cx + s)} {N(cy + (s / 2))} l {N(cx)} {N(cy - (s / 2))} l f\n";
                edit.Set(widget, "/AP", Normal(edit, Appearance(edit, width, height, Box(width, height, arrow), matrix)));
                break;
            }

            case NewFieldKind.Signature:
                edit.Set(widget, "/FT", edit.NewName("/Sig"));
                edit.Set(widget, "/T", edit.NewText(name));
                edit.Set(widget, "/AP", Normal(edit, Appearance(edit, width, height, Box(width, height, string.Empty, fill: "0.94 0.96 1 rg"), matrix)));
                break;
            case NewFieldKind.CheckBox:
            {
                edit.Set(widget, "/FT", edit.NewName("/Btn"));
                edit.Set(widget, "/T", edit.NewText(name));
                edit.Set(widget, "/V", edit.NewName("/Off"));
                edit.Set(widget, "/AS", edit.NewName("/Off"));
                edit.Set(look, "/CA", edit.NewText("4"));
                edit.Set(widget, "/DA", edit.NewText("/ZaDb 0 Tf 0 g"));
                string tick = $"0 g {N(Math.Max(1, Math.Min(width, height) / 10))} w 1 J 1 j {N(width * 0.22)} {N(height * 0.52)} m {N(width * 0.42)} {N(height * 0.28)} l {N(width * 0.78)} {N(height * 0.74)} l S\n";
                edit.Set(widget, "/AP", OnOff(edit, "/Yes", Appearance(edit, width, height, Box(width, height, tick), matrix), Appearance(edit, width, height, Box(width, height, string.Empty), matrix)));
                break;
            }

            case NewFieldKind.Radio:
            {
                string value = Choice(field.ExportValue);
                double r = (Math.Min(width, height) / 2) - 1, cx = width / 2, cy = height / 2;
                string ring = "1 g " + Circle(cx, cy, r) + " f\n0.55 G 1 w " + Circle(cx, cy, r - 0.5) + " S\n";
                string dot = ring + "0 g " + Circle(cx, cy, r * 0.45) + " f\n";
                edit.Set(look, "/CA", edit.NewText("l"));
                edit.Set(widget, "/AS", edit.NewName("/Off"));
                edit.Set(widget, "/AP", OnOff(edit, "/" + value, Appearance(edit, width, height, dot, matrix), Appearance(edit, width, height, ring, matrix)));
                QpdfObject group;
                if (existing is QpdfObject joined)
                {
                    group = joined;
                }
                else
                {
                    group = edit.NewDictionary();
                    edit.Set(group, "/FT", edit.NewName("/Btn"));
                    edit.Set(group, "/Ff", edit.NewInteger(RadioFlags));
                    edit.Set(group, "/T", edit.NewText(name));
                    edit.Set(group, "/V", edit.NewName("/Off"));
                    edit.Set(group, "/Kids", edit.NewArray());
                    edit.Set(group, "/DA", edit.NewText("/ZaDb 0 Tf 0 g"));
                    group = edit.MakeIndirect(group);
                    edit.Append(fields, group);
                }

                edit.Set(widget, "/Parent", group);
                widget = edit.MakeIndirect(widget);
                edit.Append(edit.Get(group, "/Kids"), widget);
                Annots(edit, page, widget);
                return edit.Save();
            }
        }

        widget = edit.MakeIndirect(widget);
        edit.Append(fields, widget);
        Annots(edit, page, widget);
        return edit.Save();
    }

    /// <summary>The document without the field of that name and its widgets.</summary>
    /// <exception cref="ArgumentException">No field of that name.</exception>
    public static byte[] Remove(PageSource source, string name)
    {
        using QpdfEdit edit = Open(source);
        QpdfObject form = edit.Get(edit.Root, "/AcroForm");
        QpdfObject fields = edit.IsDictionary(form) ? edit.Get(form, "/Fields") : default;
        if (!edit.IsArray(fields) || Find(edit, fields, name) is not QpdfObject field)
        {
            throw new ArgumentException($"There is no field named “{name}”.", nameof(name));
        }

        // Its widgets: the field itself, or its kids and theirs.
        var widgets = new HashSet<int>();
        void Collect(QpdfObject node, int depth)
        {
            if (depth > 32 || !edit.IsDictionary(node))
            {
                return;
            }

            if (edit.IsName(edit.Get(node, "/Subtype"), "/Widget") && edit.IsIndirect(node))
            {
                widgets.Add(edit.ObjectId(node));
            }

            QpdfObject kids = edit.Get(node, "/Kids");
            foreach (QpdfObject kid in edit.IsArray(kids) ? edit.Items(kids) : [])
            {
                Collect(kid, depth + 1);
            }
        }

        Collect(field, 0);
        for (int p = 0; p < edit.PageCount; p++)
        {
            QpdfObject page = edit.Page(p);
            QpdfObject annots = edit.Get(page, "/Annots");
            if (edit.IsArray(annots) && edit.Items(annots).Any(a => edit.IsIndirect(a) && widgets.Contains(edit.ObjectId(a))))
            {
                QpdfObject kept = edit.NewArray();
                foreach (QpdfObject a in edit.Items(annots).Where(a => !edit.IsIndirect(a) || !widgets.Contains(edit.ObjectId(a))))
                {
                    edit.Append(kept, a);
                }

                edit.Set(page, "/Annots", kept);
            }
        }

        // Out of its parent's /Kids, or the form's /Fields.
        QpdfObject parent = edit.Get(field, "/Parent");
        QpdfObject list = edit.IsDictionary(parent) ? edit.Get(parent, "/Kids") : fields;
        int id = edit.ObjectId(field);
        QpdfObject rest = edit.NewArray();
        foreach (QpdfObject item in edit.Items(list).Where(i => !edit.IsIndirect(i) || edit.ObjectId(i) != id))
        {
            edit.Append(rest, item);
        }

        edit.Set(edit.IsDictionary(parent) ? parent : form, edit.IsDictionary(parent) ? "/Kids" : "/Fields", rest);
        return edit.Save();
    }

    private static QpdfEdit Open(PageSource source)
    {
        QpdfEdit edit = QpdfEdit.Open(source.Pdf, source.Password);
        if (!edit.AllowsOtherChanges && !source.OwnerAccess)
        {
            edit.Dispose();
            throw new DocumentChangeNotAllowedException();
        }

        edit.PushInheritedPageAttributes();
        return edit;
    }

    // The form, made if the document has none, with Helvetica (and Zapf Dingbats for check marks)
    // as its fonts.
    private static QpdfObject AcroForm(QpdfEdit edit)
    {
        QpdfObject form = edit.Get(edit.Root, "/AcroForm");
        if (!edit.IsDictionary(form))
        {
            form = edit.MakeIndirect(edit.NewDictionary());
            edit.Set(edit.Root, "/AcroForm", form);
        }

        if (!edit.IsArray(edit.Get(form, "/Fields")))
        {
            edit.Set(form, "/Fields", edit.NewArray());
        }

        if (!edit.Has(form, "/DA"))
        {
            edit.Set(form, "/DA", edit.NewText("/Helv 0 Tf 0 g"));
        }

        QpdfObject resources = edit.Get(form, "/DR");
        if (!edit.IsDictionary(resources))
        {
            resources = edit.NewDictionary();
            edit.Set(form, "/DR", resources);
        }

        QpdfObject fonts = edit.Get(resources, "/Font");
        if (!edit.IsDictionary(fonts))
        {
            fonts = edit.NewDictionary();
            edit.Set(resources, "/Font", fonts);
        }

        foreach (var (key, baseFont) in new[] { ("/Helv", "/Helvetica"), ("/ZaDb", "/ZapfDingbats") })
        {
            if (!edit.Has(fonts, key))
            {
                QpdfObject font = edit.NewDictionary();
                edit.Set(font, "/Type", edit.NewName("/Font"));
                edit.Set(font, "/Subtype", edit.NewName("/Type1"));
                edit.Set(font, "/BaseFont", edit.NewName(baseFont));
                if (key == "/Helv")
                {
                    edit.Set(font, "/Encoding", edit.NewName("/WinAnsiEncoding"));
                }

                edit.Set(fonts, key, edit.MakeIndirect(font));
            }
        }

        return form;
    }

    // A field by its full name (names joined with full stops down the tree).
    private static QpdfObject? Find(QpdfEdit edit, QpdfObject fields, string name)
    {
        QpdfObject? found = null;
        void Walk(QpdfObject list, string prefix, int depth)
        {
            if (depth > 32 || found is not null || !edit.IsArray(list))
            {
                return;
            }

            foreach (QpdfObject field in edit.Items(list))
            {
                if (!edit.IsDictionary(field))
                {
                    continue;
                }

                QpdfObject t = edit.Get(field, "/T");
                string full = edit.IsString(t) ? (prefix.Length > 0 ? prefix + "." : string.Empty) + edit.Text(t) : prefix;
                if (edit.IsString(t) && string.Equals(full, name, StringComparison.Ordinal))
                {
                    found = field;
                    return;
                }

                Walk(edit.Get(field, "/Kids"), full, depth + 1);
            }
        }

        Walk(fields, string.Empty, 0);
        return found;
    }

    private static bool IsRadioGroup(QpdfEdit edit, QpdfObject field) =>
        edit.IsName(edit.Get(field, "/FT"), "/Btn") && edit.IsNumber(edit.Get(field, "/Ff")) && ((int)edit.NumberValue(edit.Get(field, "/Ff")) & (1 << 15)) != 0
        && edit.IsArray(edit.Get(field, "/Kids"));

    // A choice's name: letters, digits, hyphens and underscores, as a PDF name holds them plainly.
    private static string Choice(string value)
    {
        var kept = new StringBuilder();
        foreach (char c in value.Trim())
        {
            kept.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        }

        return kept.Length == 0 || kept.ToString() == "Off" ? "Choice1" : kept.ToString();
    }

    private static void Annots(QpdfEdit edit, QpdfObject page, QpdfObject widget)
    {
        QpdfObject updated = edit.NewArray();
        QpdfObject existing = edit.Get(page, "/Annots");
        foreach (QpdfObject item in edit.IsArray(existing) ? edit.Items(existing) : [])
        {
            edit.Append(updated, item);
        }

        edit.Append(updated, widget);
        edit.Set(page, "/Annots", updated);
    }

    // A white box with a grey border inside its edge, and what goes in it.
    private static string Box(double width, double height, string inside, string fill = "1 g") =>
        $"q {fill} 0 0 {N(width)} {N(height)} re f 0.55 G 1 w 0.5 0.5 {N(width - 1)} {N(height - 1)} re S Q\n{inside}";

    private static string Circle(double cx, double cy, double r)
    {
        double k = r * 0.5523;
        return $"{N(cx + r)} {N(cy)} m {N(cx + r)} {N(cy + k)} {N(cx + k)} {N(cy + r)} {N(cx)} {N(cy + r)} c "
            + $"{N(cx - k)} {N(cy + r)} {N(cx - r)} {N(cy + k)} {N(cx - r)} {N(cy)} c "
            + $"{N(cx - r)} {N(cy - k)} {N(cx - k)} {N(cy - r)} {N(cx)} {N(cy - r)} c "
            + $"{N(cx + k)} {N(cy - r)} {N(cx + r)} {N(cy - k)} {N(cx + r)} {N(cy)} c";
    }

    private static QpdfObject Appearance(QpdfEdit edit, double width, double height, string content, double[] matrix)
    {
        QpdfObject stream = edit.MakeIndirect(edit.NewStream(Encoding.ASCII.GetBytes(content)));
        QpdfObject dictionary = edit.StreamDictionary(stream);
        edit.Set(dictionary, "/Type", edit.NewName("/XObject"));
        edit.Set(dictionary, "/Subtype", edit.NewName("/Form"));
        edit.Set(dictionary, "/BBox", Numbers(edit, 0, 0, width, height));
        edit.Set(dictionary, "/Matrix", Numbers(edit, matrix));
        return stream;
    }

    private static QpdfObject Normal(QpdfEdit edit, QpdfObject appearance)
    {
        QpdfObject ap = edit.NewDictionary();
        edit.Set(ap, "/N", appearance);
        return ap;
    }

    private static QpdfObject OnOff(QpdfEdit edit, string on, QpdfObject onAppearance, QpdfObject offAppearance)
    {
        QpdfObject states = edit.NewDictionary();
        edit.Set(states, on, onAppearance);
        edit.Set(states, "/Off", offAppearance);
        QpdfObject ap = edit.NewDictionary();
        edit.Set(ap, "/N", states);
        return ap;
    }

    // As the annotations' appearances: a turned page's box drawn turned back (QpdfAnnotations).
    private static double[] Rotation(int turns) => turns switch
    {
        1 => [0, 1, -1, 0, 0, 0],
        2 => [-1, 0, 0, -1, 0, 0],
        3 => [0, -1, 1, 0, 0, 0],
        _ => [1, 0, 0, 1, 0, 0],
    };

    private static QpdfObject Numbers(QpdfEdit edit, params double[] values)
    {
        QpdfObject array = edit.NewArray();
        foreach (double value in values)
        {
            edit.Append(array, edit.NewReal(Math.Round(value, 3)));
        }

        return array;
    }

    private static string N(double value) => Math.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture);
}
