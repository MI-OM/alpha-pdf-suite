using System.Globalization;
using System.Text;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>
/// Headers, footers, page numbers and watermarks (decisions for review, Q62). Each page gets a new
/// content stream after its own, which is wrapped in q … Q so whatever state it leaves cannot shift
/// the new text; the page's own content is kept byte for byte. Text is Helvetica (WinAnsi), a
/// standard font every viewer has, placed and turned on the page as shown, whatever its /Rotate.
/// </summary>
public static class QpdfPageMarks
{
    // Resource names say what they hold, so marks added at different times never take each other's
    // font or opacity: "FiyHelvetica", "FiyHelveticaBold", "FiyOpacity25".
    private static string FontKey(TextBoxFont font) => "Fiy" + font.Name.Replace("-", string.Empty, StringComparison.Ordinal);

    private static string StateKey(double opacity) => "FiyOpacity" + ((int)Math.Round(opacity * 100)).ToString(CultureInfo.InvariantCulture);

    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions do not allow changes.</exception>
    /// <exception cref="ArgumentException">Text the font cannot draw, or sizes out of range.</exception>
    public static byte[] AddHeaderFooter(PageSource source, HeaderFooter spec, Func<int, PageGeometry> geometry, TextBoxFont font)
    {
        if (spec.IsEmpty || spec.Texts.Any(t => t.Length > HeaderFooter.MaxLength || TextBoxFont.Unsupported(t).Count > 0 || t.Contains('\n', StringComparison.Ordinal))
            || spec.FontSize is < HeaderFooter.MinFontSize or > HeaderFooter.MaxFontSize || spec.Margin is < 0 or > HeaderFooter.MaxMargin)
        {
            throw new ArgumentException("The header and footer cannot be added as given.", nameof(spec));
        }

        return Mark(source, geometry, null, (pageIndex, pageCount, g) =>
        {
            var content = new StringBuilder();
            (double width, double height) = (g.DisplaySize.Width, g.DisplaySize.Height);
            string[] texts = [.. spec.Texts];
            for (int slot = 0; slot < texts.Length; slot++)
            {
                string text = spec.Resolve(texts[slot], pageIndex, pageCount).Trim();
                if (text.Length == 0 || TextBoxFont.Unsupported(text).Count > 0)
                {
                    continue;
                }

                double w = font.Measure(text, spec.FontSize);
                double x = (slot % 3) switch
                {
                    0 => spec.Margin,
                    1 => (width - w) / 2,
                    _ => width - spec.Margin - w,
                };

                // The top line's capitals start at the margin; the bottom line sits on it.
                double y = slot < 3 ? spec.Margin + (spec.FontSize * 0.72) : height - spec.Margin;
                Show(content, g, FontKey(font), text, spec.FontSize, (x, y), (1, 0), (0, -1), (0, 0, 0));
            }

            return content.ToString();
        }, font);
    }

    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions do not allow changes.</exception>
    /// <exception cref="ArgumentException">Text the font cannot draw, or sizes out of range.</exception>
    public static byte[] AddWatermark(PageSource source, Watermark spec, Func<int, PageGeometry> geometry, TextBoxFont font)
    {
        string text = spec.Text.Trim();
        if (text.Length == 0 || text.Length > Watermark.MaxLength || TextBoxFont.Unsupported(text).Count > 0 || text.Contains('\n', StringComparison.Ordinal)
            || spec.FontSize is < Watermark.MinFontSize or > Watermark.MaxFontSize || spec.Opacity is <= 0 or > 1 || !double.IsFinite(spec.Angle))
        {
            throw new ArgumentException("The watermark cannot be added as given.", nameof(spec));
        }

        return Mark(source, geometry, (StateKey(spec.Opacity), edit =>
        {
            QpdfObject state = edit.NewDictionary();
            edit.Set(state, "/Type", edit.NewName("/ExtGState"));
            edit.Set(state, "/ca", edit.NewReal(spec.Opacity));
            edit.Set(state, "/CA", edit.NewReal(spec.Opacity));
            return edit.MakeIndirect(state);
        }), (pageIndex, pageCount, g) =>
        {
            (double width, double height) = (g.DisplaySize.Width, g.DisplaySize.Height);
            double size = Math.Min(spec.FontSize, Math.Max(Watermark.MinFontSize, spec.FontSize * Math.Min(1, 0.9 * Math.Min(width, height) / Math.Max(1, font.Measure(text, spec.FontSize)))));
            double w = font.Measure(text, size);
            double angle = spec.Angle * Math.PI / 180;

            // Along the text and towards its top, on the page as shown (y down).
            (double X, double Y) along = (Math.Cos(angle), -Math.Sin(angle));
            (double X, double Y) up = (-Math.Sin(angle), -Math.Cos(angle));
            double capital = size * 0.72;
            (double X, double Y) start = ((width / 2) - (along.X * w / 2) - (up.X * capital / 2), (height / 2) - (along.Y * w / 2) - (up.Y * capital / 2));
            var content = new StringBuilder("/").Append(StateKey(spec.Opacity)).Append(" gs\n");
            Show(content, g, FontKey(font), text, size, start, along, up, (spec.Color.R, spec.Color.G, spec.Color.B));
            return content.ToString();
        }, font);
    }

    // Writes one line of text: its start, and the directions along it and towards its top, on the page as shown.
    private static void Show(StringBuilder content, PageGeometry g, string fontKey, string text, double size, (double X, double Y) at, (double X, double Y) along, (double X, double Y) up, (double R, double G, double B) color)
    {
        (double ox, double oy) = g.ToPage(at.X, at.Y);
        (double ax, double ay) = g.ToPage(at.X + along.X, at.Y + along.Y);
        (double ux, double uy) = g.ToPage(at.X + up.X, at.Y + up.Y);
        content.Append("BT /").Append(fontKey).Append(' ').Append(F(size)).Append(" Tf ")
            .Append(F(color.R)).Append(' ').Append(F(color.G)).Append(' ').Append(F(color.B)).Append(" rg ")
            .Append(F(ax - ox)).Append(' ').Append(F(ay - oy)).Append(' ').Append(F(ux - ox)).Append(' ').Append(F(uy - oy)).Append(' ')
            .Append(F(ox)).Append(' ').Append(F(oy)).Append(" Tm <").Append(Convert.ToHexString(TextBoxFont.Encode(text))).Append("> Tj ET\n");
    }

    private static string F(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static byte[] Mark(PageSource source, Func<int, PageGeometry> geometry, (string Key, Func<QpdfEdit, QpdfObject> Make)? state, Func<int, int, PageGeometry, string> pageContent, TextBoxFont font)
    {
        using QpdfEdit edit = QpdfEdit.Open(source.Pdf, source.Password);
        if (!edit.AllowsOtherChanges && !source.OwnerAccess)
        {
            throw new DocumentChangeNotAllowedException();
        }

        edit.PushInheritedPageAttributes();
        QpdfObject fontObject = edit.NewDictionary();
        edit.Set(fontObject, "/Type", edit.NewName("/Font"));
        edit.Set(fontObject, "/Subtype", edit.NewName("/Type1"));
        edit.Set(fontObject, "/BaseFont", edit.NewName("/" + font.Name));
        edit.Set(fontObject, "/Encoding", edit.NewName("/WinAnsiEncoding"));
        fontObject = edit.MakeIndirect(fontObject);
        QpdfObject? stateObject = state is { } s ? s.Make(edit) : null;

        int pageCount = edit.PageCount;
        for (int i = 0; i < pageCount; i++)
        {
            QpdfObject page = edit.Page(i);
            string content = pageContent(i, pageCount, geometry(i));
            if (content.Length == 0)
            {
                continue;
            }

            QpdfObject resources = edit.Get(page, "/Resources");
            if (!edit.IsDictionary(resources))
            {
                resources = edit.NewDictionary();
                edit.Set(page, "/Resources", resources);
            }

            Put(edit, resources, "/Font", "/" + FontKey(font), fontObject);
            if (state is { } named && stateObject is QpdfObject gs)
            {
                Put(edit, resources, "/ExtGState", "/" + named.Key, gs);
            }

            // The page's own content in q … Q, then the new text.
            QpdfObject contents = edit.Get(page, "/Contents");
            QpdfObject array = edit.NewArray();
            if (edit.IsStream(contents) || edit.IsArray(contents))
            {
                edit.Append(array, edit.NewStream("q\n"u8));
                foreach (QpdfObject part in edit.IsArray(contents) ? edit.Items(contents) : [contents])
                {
                    edit.Append(array, part);
                }

                edit.Append(array, edit.NewStream("\nQ\n"u8));
            }

            edit.Append(array, edit.NewStream(Encoding.Latin1.GetBytes("q\n" + content + "Q\n")));
            edit.Set(page, "/Contents", array);
        }

        return edit.Save();
    }

    // Adds a named resource; a name already there holds the same font or state, as names say what they hold.
    private static void Put(QpdfEdit edit, QpdfObject resources, string kind, string key, QpdfObject value)
    {
        QpdfObject dictionary = edit.Get(resources, kind);
        if (!edit.IsDictionary(dictionary))
        {
            dictionary = edit.NewDictionary();
            edit.Set(resources, kind, dictionary);
        }

        edit.Set(dictionary, key, value);
    }
}
