using System.Globalization;
using System.Text;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>The result of flattening: the new document, and how many comments were made part of their pages and left as they were.</summary>
public sealed record FlattenResult(byte[] Pdf, int Flattened, int Left);

/// <summary>
/// Makes comments part of their pages (decisions for review, Q39). For each visible markup annotation
/// with a normal appearance, the appearance is drawn into the page's content where viewers draw it
/// (ISO 32000-2 §12.5.5, Algorithm 1: the appearance's box, through its matrix, mapped onto the
/// annotation's rectangle), with its opacity, and the annotation and its pop-up are removed. Links,
/// form fields and other non-markup annotations stay. A comment without an appearance, or hidden,
/// is left as it was. The page's existing content is wrapped in q and Q, so what it leaves in the
/// graphics state cannot shift what is added. Resources shared with other pages are copied, not changed.
/// </summary>
public static class QpdfFlatten
{
    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions forbid changing its pages or comments.</exception>
    /// <exception cref="QpdfException">qpdf could not read the document or write the result.</exception>
    public static FlattenResult FlattenComments(PageSource source) => Flatten(source, forms: false);

    /// <summary>
    /// Makes form fields part of their pages (Q66): each shown widget's appearance is drawn in, as for
    /// comments, and every widget but a signature field's is removed, with the form's other fields;
    /// a form left with no fields goes. The fields should have appearances first (PDFium's form engine
    /// gives them), or a field without one is removed and draws nothing.
    /// </summary>
    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions forbid changing its pages or form.</exception>
    public static FlattenResult FlattenFormFields(PageSource source) => Flatten(source, forms: true);

    private static FlattenResult Flatten(PageSource source, bool forms)
    {
        using QpdfEdit edit = QpdfEdit.Open(source.Pdf, source.Password);
        if ((!edit.AllowsOtherChanges || !edit.AllowsAnnotationChanges) && !source.OwnerAccess)
        {
            throw new DocumentChangeNotAllowedException();
        }

        edit.PushInheritedPageAttributes();
        int flattened = 0, left = 0;
        for (int p = 0; p < edit.PageCount; p++)
        {
            QpdfObject page = edit.Page(p);
            QpdfObject annots = edit.Get(page, "/Annots");
            if (!edit.IsArray(annots))
            {
                continue;
            }

            IReadOnlyList<QpdfObject> items = edit.Items(annots);
            var chosen = new List<(int Index, QpdfObject Form, double[] Placement, double? Opacity)>();
            var dropped = new HashSet<int>();
            var removedPopups = new HashSet<int>();
            for (int i = 0; i < items.Count; i++)
            {
                QpdfObject annotation = items[i];
                if (!edit.IsDictionary(annotation) || edit.NameValue(edit.Get(annotation, "/Subtype")) is not string subtype
                    || (forms ? subtype != "/Widget" || FieldType(edit, annotation) == "/Sig" : !QpdfAnnotations.IsMarkup(subtype) || subtype == "/Redact"))
                {
                    continue;
                }

                // Invisible (bit 1), Hidden (2) and NoView (6) annotations are not drawn, so not flattened;
                // a hidden form field is removed with the form all the same.
                int flags = edit.IsNumber(edit.Get(annotation, "/F")) ? (int)edit.NumberValue(edit.Get(annotation, "/F")) : 0;
                if ((flags & (1 | 2 | 32)) != 0 || Appearance(edit, annotation) is not QpdfObject form
                    || Placement(edit, annotation, form) is not double[] cm)
                {
                    if (forms)
                    {
                        dropped.Add(i);
                    }
                    else
                    {
                        left++;
                    }

                    continue;
                }

                QpdfObject opacity = edit.Get(annotation, "/CA");
                double? alpha = edit.IsNumber(opacity) && edit.NumberValue(opacity) is double a && a is >= 0 and < 1 ? a : null;
                chosen.Add((i, form, cm, alpha));
                if (edit.IsDictionary(edit.Get(annotation, "/Popup")))
                {
                    removedPopups.Add(edit.ObjectId(edit.Get(annotation, "/Popup")));
                }
            }

            if (chosen.Count == 0)
            {
                if (dropped.Count > 0)
                {
                    edit.Set(page, "/Annots", Without(edit, items, dropped));
                }

                continue;
            }

            QpdfObject resources = OwnResources(edit, page);
            QpdfObject xobjects = OwnDictionary(edit, resources, "/XObject");
            QpdfObject graphicsStates = chosen.Any(c => c.Opacity is not null) ? OwnDictionary(edit, resources, "/ExtGState") : default;
            var drawing = new StringBuilder();
            int formNumber = 0, stateNumber = 0;
            foreach (var (_, form, cm, alpha) in chosen)
            {
                string name = Unused(edit, xobjects, "/Flat", ref formNumber);
                edit.Set(xobjects, name, form);
                drawing.Append("q ");
                if (alpha is double opacityValue)
                {
                    string state = Unused(edit, graphicsStates, "/FlatGS", ref stateNumber);
                    QpdfObject dictionary = edit.NewDictionary();
                    edit.Set(dictionary, "/Type", edit.NewName("/ExtGState"));
                    edit.Set(dictionary, "/CA", edit.NewReal(opacityValue));
                    edit.Set(dictionary, "/ca", edit.NewReal(opacityValue));
                    edit.Set(graphicsStates, state, dictionary);
                    drawing.Append(state).Append(" gs ");
                }

                drawing.Append(string.Join(' ', cm.Select(Number))).Append(" cm ").Append(name).Append(" Do Q\n");
                flattened++;
            }

            var removed = new HashSet<int>(chosen.Select(c => c.Index));
            removed.UnionWith(dropped);
            WrapContents(edit, page, drawing.ToString());
            QpdfObject kept = edit.NewArray();
            for (int i = 0; i < items.Count; i++)
            {
                bool popup = edit.IsDictionary(items[i]) && edit.ObjectId(items[i]) is int id && id != 0 && removedPopups.Contains(id);
                if (!removed.Contains(i) && !popup)
                {
                    edit.Append(kept, items[i]);
                }
            }

            edit.Set(page, "/Annots", kept);
        }

        if (forms)
        {
            KeepOnlySignatureFields(edit);
        }

        return new FlattenResult(edit.Save(), flattened, left);
    }

    // A field's type, which a widget may take from the field above it (ISO 32000-2 §12.7.4).
    private static string? FieldType(QpdfEdit edit, QpdfObject node)
    {
        for (int depth = 0; depth < 32 && edit.IsDictionary(node); depth++)
        {
            if (edit.NameValue(edit.Get(node, "/FT")) is string type)
            {
                return type;
            }

            node = edit.Get(node, "/Parent");
        }

        return null;
    }

    private static QpdfObject Without(QpdfEdit edit, IReadOnlyList<QpdfObject> items, HashSet<int> removed)
    {
        QpdfObject kept = edit.NewArray();
        for (int i = 0; i < items.Count; i++)
        {
            if (!removed.Contains(i))
            {
                edit.Append(kept, items[i]);
            }
        }

        return kept;
    }

    // After flattening a form: only signature fields stay in it, and a form with none goes.
    private static void KeepOnlySignatureFields(QpdfEdit edit)
    {
        QpdfObject form = edit.Get(edit.Root, "/AcroForm");
        if (!edit.IsDictionary(form))
        {
            return;
        }

        QpdfObject fields = edit.Get(form, "/Fields");
        QpdfObject kept = edit.NewArray();
        int count = 0;
        if (edit.IsArray(fields))
        {
            foreach (QpdfObject field in edit.Items(fields))
            {
                if (FieldType(edit, field) == "/Sig")
                {
                    edit.Append(kept, field);
                    count++;
                }
            }
        }

        if (count == 0)
        {
            edit.Remove(edit.Root, "/AcroForm");
        }
        else
        {
            edit.Set(form, "/Fields", kept);
            edit.Remove(form, "/NeedAppearances");
        }
    }

    // The normal appearance: the stream itself, or the one its appearance state names.
    private static QpdfObject? Appearance(QpdfEdit edit, QpdfObject annotation)
    {
        QpdfObject appearances = edit.Get(annotation, "/AP");
        if (!edit.IsDictionary(appearances))
        {
            return null;
        }

        QpdfObject normal = edit.Get(appearances, "/N");
        if (edit.IsDictionary(normal) && edit.NameValue(edit.Get(annotation, "/AS")) is string state)
        {
            normal = edit.Get(normal, state);
        }

        return edit.IsStream(normal) && edit.IsArray(edit.Get(edit.StreamDictionary(normal), "/BBox")) ? normal : null;
    }

    // The matrix that maps the appearance's box, through its own matrix, onto the annotation's rectangle.
    private static double[]? Placement(QpdfEdit edit, QpdfObject annotation, QpdfObject form)
    {
        QpdfObject dictionary = edit.StreamDictionary(form);
        double[]? box = Numbers(edit, edit.Get(dictionary, "/BBox"), 4);
        double[]? rect = Numbers(edit, edit.Get(annotation, "/Rect"), 4);
        double[] matrix = Numbers(edit, edit.Get(dictionary, "/Matrix"), 6) ?? [1, 0, 0, 1, 0, 0];
        if (box is null || rect is null)
        {
            return null;
        }

        (double X, double Y)[] corners =
        [
            Transform(matrix, box[0], box[1]), Transform(matrix, box[2], box[1]), Transform(matrix, box[0], box[3]), Transform(matrix, box[2], box[3]),
        ];
        double x0 = corners.Min(c => c.X), y0 = corners.Min(c => c.Y), x1 = corners.Max(c => c.X), y1 = corners.Max(c => c.Y);
        double rx0 = Math.Min(rect[0], rect[2]), ry0 = Math.Min(rect[1], rect[3]), rx1 = Math.Max(rect[0], rect[2]), ry1 = Math.Max(rect[1], rect[3]);
        if (x1 - x0 < 1e-6 || y1 - y0 < 1e-6)
        {
            return null;
        }

        double a = (rx1 - rx0) / (x1 - x0), d = (ry1 - ry0) / (y1 - y0);
        return [a, 0, 0, d, rx0 - (a * x0), ry0 - (d * y0)];
    }

    private static (double X, double Y) Transform(double[] m, double x, double y) => ((m[0] * x) + (m[2] * y) + m[4], (m[1] * x) + (m[3] * y) + m[5]);

    private static double[]? Numbers(QpdfEdit edit, QpdfObject value, int count)
    {
        if (!edit.IsArray(value))
        {
            return null;
        }

        IReadOnlyList<QpdfObject> items = edit.Items(value);
        if (items.Count != count || items.Any(i => !edit.IsNumber(i)))
        {
            return null;
        }

        double[] numbers = [.. items.Select(edit.NumberValue)];
        return numbers.All(double.IsFinite) ? numbers : null;
    }

    // The page's own resources dictionary: a copy, if it was shared or inherited, so other pages keep theirs.
    private static QpdfObject OwnResources(QpdfEdit edit, QpdfObject page)
    {
        QpdfObject existing = edit.Get(page, "/Resources");
        QpdfObject own = edit.NewDictionary();
        if (edit.IsDictionary(existing))
        {
            foreach (string key in edit.Keys(existing))
            {
                edit.Set(own, key, edit.Get(existing, key));
            }
        }

        edit.Set(page, "/Resources", own);
        return edit.Get(page, "/Resources");
    }

    // A sub-dictionary of the resources (/XObject, /ExtGState) of the page's own, copied from any shared one.
    private static QpdfObject OwnDictionary(QpdfEdit edit, QpdfObject resources, string key)
    {
        QpdfObject existing = edit.Get(resources, key);
        QpdfObject own = edit.NewDictionary();
        if (edit.IsDictionary(existing))
        {
            foreach (string name in edit.Keys(existing))
            {
                edit.Set(own, name, edit.Get(existing, name));
            }
        }

        edit.Set(resources, key, own);
        return edit.Get(resources, key);
    }

    // A name the dictionary does not have yet: the prefix and the next free number.
    private static string Unused(QpdfEdit edit, QpdfObject dictionary, string prefix, ref int number)
    {
        while (true)
        {
            string name = prefix + number.ToString(CultureInfo.InvariantCulture);
            number++;
            if (!edit.Has(dictionary, name))
            {
                return name;
            }
        }
    }

    // [q] + the page's content + [Q and the comments], so the comments are drawn in the page's
    // original graphics state.
    private static void WrapContents(QpdfEdit edit, QpdfObject page, string drawing)
    {
        QpdfObject contents = edit.Get(page, "/Contents");
        QpdfObject wrapped = edit.NewArray();
        edit.Append(wrapped, edit.MakeIndirect(edit.NewStream("q\n"u8)));
        if (edit.IsArray(contents))
        {
            foreach (QpdfObject part in edit.Items(contents))
            {
                edit.Append(wrapped, part);
            }
        }
        else if (edit.IsStream(contents))
        {
            edit.Append(wrapped, contents);
        }

        edit.Append(wrapped, edit.MakeIndirect(edit.NewStream(Encoding.ASCII.GetBytes("\nQ\n" + drawing))));
        edit.Set(page, "/Contents", wrapped);
    }

    private static string Number(double value) => Math.Round(value, 5).ToString("0.#####", CultureInfo.InvariantCulture);
}
