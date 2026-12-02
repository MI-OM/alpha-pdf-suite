using System.Globalization;
using System.Text;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>
/// Prepares a document for a digital signature (decisions for review, Q67). The signature goes in an
/// incremental update after the document's bytes, which stay as they are, so signatures already in it
/// stay checkable: a signature field (shown on a page, or not shown), its appearance, and the page,
/// catalog and form objects that point to it, written again; then a cross-reference section of the
/// same kind as the document's own (a table, or a stream). qpdf reads the document and writes each
/// object's syntax; this writes the update around them. The signature's /Contents is a placeholder,
/// filled by <see cref="PreparedSignature.Complete"/> once the signer's key has signed the rest.
/// Password-protected documents are refused: their new objects would have to be encrypted.
/// </summary>
public static class QpdfSign
{
    private const string FontKey = "FiyHelvetica";

    /// <exception cref="InvalidOperationException">The document is password-protected, or its end cannot be found.</exception>
    public static PreparedSignature Prepare(byte[] pdf, DigitalSignatureRequest request, PageGeometry geometry, TextBoxFont font)
    {
        using QpdfEdit edit = QpdfEdit.Open(pdf);
        if (edit.IsEncrypted)
        {
            throw new InvalidOperationException("A password-protected document cannot be signed here.");
        }

        if (request.Page < 0 || request.Page >= edit.PageCount)
        {
            throw new ArgumentException("No such page.", nameof(request));
        }

        long previous = StartXref(pdf);
        bool streamXref = !pdf.AsSpan((int)previous).TrimStart(" \t\r\n\f\0"u8).StartsWith("xref"u8);
        QpdfObject trailer = edit.Trailer;
        QpdfObject sizeValue = edit.Get(trailer, "/Size");
        int size = edit.IsNumber(sizeValue) ? edit.IntValue(sizeValue) : 0;
        QpdfObject page = edit.Page(request.Page);

        // New objects get qpdf's numbers, past every one in use.
        QpdfObject value = edit.MakeIndirect(edit.NewDictionary());
        QpdfObject? appearance = request.Bounds is null ? null : edit.MakeIndirect(edit.NewDictionary());
        (double left, double bottom, double right, double top) = request.Bounds is PageRect shown ? geometry.ToPage(shown) : (0, 0, 0, 0);
        (left, right) = (Math.Min(left, right), Math.Max(left, right));
        (bottom, top) = (Math.Min(bottom, top), Math.Max(bottom, top));

        QpdfObject form = edit.Get(edit.Root, "/AcroForm");
        var rewritten = new List<QpdfObject>();
        if (!edit.IsDictionary(form))
        {
            form = edit.NewDictionary();
            edit.Set(edit.Root, "/AcroForm", form);
            rewritten.Add(edit.Root);
        }
        else
        {
            rewritten.Add(edit.IsIndirect(form) ? form : edit.Root);
        }

        QpdfObject fields = edit.Get(form, "/Fields");
        if (!edit.IsArray(fields))
        {
            fields = edit.NewArray();
            edit.Set(form, "/Fields", fields);
        }
        else if (edit.IsIndirect(fields))
        {
            rewritten.Add(fields);
        }

        var names = new HashSet<string>(edit.Items(fields).Where(edit.IsDictionary).Select(f => edit.Get(f, "/T")).Where(edit.IsString).Select(edit.Text));
        int number = 1;
        while (names.Contains($"Signature{number}"))
        {
            number++;
        }

        QpdfObject widget = edit.NewDictionary();
        edit.Set(widget, "/Type", edit.NewName("/Annot"));
        edit.Set(widget, "/Subtype", edit.NewName("/Widget"));
        edit.Set(widget, "/FT", edit.NewName("/Sig"));
        edit.Set(widget, "/T", edit.NewText($"Signature{number}"));
        edit.Set(widget, "/V", value);
        edit.Set(widget, "/F", edit.NewInteger(132));
        edit.Set(widget, "/P", page);
        QpdfObject rect = edit.NewArray();
        foreach (double edge in new[] { left, bottom, right, top })
        {
            edit.Append(rect, edit.NewReal(edge, 3));
        }

        edit.Set(widget, "/Rect", rect);
        if (appearance is QpdfObject ap)
        {
            QpdfObject normal = edit.NewDictionary();
            edit.Set(normal, "/N", ap);
            edit.Set(widget, "/AP", normal);
        }

        widget = edit.MakeIndirect(widget);
        edit.Append(fields, widget);
        edit.Set(form, "/SigFlags", edit.NewInteger(3));

        QpdfObject annots = edit.Get(page, "/Annots");
        if (edit.IsArray(annots))
        {
            edit.Append(annots, widget);
            rewritten.Add(edit.IsIndirect(annots) ? annots : page);
        }
        else
        {
            annots = edit.NewArray();
            edit.Append(annots, widget);
            edit.Set(page, "/Annots", annots);
            rewritten.Add(page);
        }

        var update = new Update(pdf.Length);
        if (pdf.Length > 0 && pdf[^1] is not ((byte)'\n' or (byte)'\r'))
        {
            update.Write("\n");
        }

        foreach (QpdfObject existing in rewritten.DistinctBy(edit.ObjectId))
        {
            update.Object(edit.ObjectId(existing), edit.Generation(existing), edit.Unparse(existing));
        }

        update.Object(edit.ObjectId(widget), 0, edit.Unparse(widget));
        if (appearance is QpdfObject apObject)
        {
            byte[] drawing = Appearance(request, geometry, font);
            string dictionary = $"<< /Type /XObject /Subtype /Form /BBox [{F(left)} {F(bottom)} {F(right)} {F(top)}] "
                + $"/Resources << /Font << /{FontKey} << /Type /Font /Subtype /Type1 /BaseFont /{font.Name} /Encoding /WinAnsiEncoding >> >> >> /Length {drawing.Length} >>";
            update.Object(edit.ObjectId(apObject), 0, [.. Encoding.ASCII.GetBytes(dictionary + "\nstream\n"), .. drawing, .. "\nendstream"u8]);
        }

        // The signature value: placeholders for the byte range (ten digits each) and the contents.
        string time = request.Time.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)
            + (request.Time.Offset == TimeSpan.Zero ? "Z" : request.Time.ToString("zzz", CultureInfo.InvariantCulture).Replace(":", "'", StringComparison.Ordinal) + "'");
        var signature = new StringBuilder("<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /ETSI.CAdES.detached /ByteRange [0 0000000000 0000000000 0000000000] /Contents ");
        int contentsAt = signature.Length;
        signature.Append('<').Append('0', DigitalSignatureRequest.ContentsBytes * 2).Append('>');
        signature.Append(" /M (D:").Append(time).Append(") /Name ").Append(PdfString(request.SignerName));
        if (request.Reason.Trim().Length > 0)
        {
            signature.Append(" /Reason ").Append(PdfString(request.Reason.Trim()));
        }

        if (request.Location.Trim().Length > 0)
        {
            signature.Append(" /Location ").Append(PdfString(request.Location.Trim()));
        }

        signature.Append(" >>");
        long valueStart = update.Object(edit.ObjectId(value), 0, Encoding.ASCII.GetBytes(signature.ToString()));
        long contentsStart = valueStart + contentsAt, contentsEnd = contentsStart + 2 + (DigitalSignatureRequest.ContentsBytes * 2);

        int newSize = Math.Max(size, update.Offsets.Keys.Max() + 1);
        string trailerEntries = $"/Root {edit.ObjectId(edit.Root)} {edit.Generation(edit.Root)} R";
        QpdfObject info = edit.Get(trailer, "/Info");
        if (edit.IsDictionary(info) && edit.IsIndirect(info))
        {
            trailerEntries += $" /Info {edit.ObjectId(info)} {edit.Generation(info)} R";
        }

        QpdfObject id = edit.Get(trailer, "/ID");
        if (edit.IsArray(id))
        {
            trailerEntries += " /ID " + Encoding.Latin1.GetString(edit.Unparse(id));
        }

        if (streamXref)
        {
            update.XrefStream(newSize, trailerEntries, previous);
        }
        else
        {
            update.XrefTable(newSize, trailerEntries, previous);
        }

        byte[] result = [.. pdf, .. update.Bytes()];
        long[] range = [0, contentsStart, contentsEnd, result.Length - contentsEnd];
        int rangeAt = (int)valueStart + "<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /ETSI.CAdES.detached /ByteRange [".Length;
        Encoding.ASCII.GetBytes($"{range[0]} {range[1]:D10} {range[2]:D10} {range[3]:D10}").CopyTo(result, rangeAt);
        return new PreparedSignature(result, contentsStart, contentsEnd);
    }

    // The offset after the last "startxref".
    private static long StartXref(byte[] pdf)
    {
        int tail = Math.Max(0, pdf.Length - 2048);
        int at = pdf.AsSpan(tail).LastIndexOf("startxref"u8);
        if (at < 0)
        {
            throw new InvalidOperationException("The document's end could not be found.");
        }

        ReadOnlySpan<byte> rest = pdf.AsSpan(tail + at + "startxref".Length).TrimStart(" \t\r\n\f\0"u8);
        int digits = 0;
        while (digits < rest.Length && rest[digits] is >= (byte)'0' and <= (byte)'9')
        {
            digits++;
        }

        return digits > 0 && long.TryParse(rest[..digits], NumberStyles.None, CultureInfo.InvariantCulture, out long offset) && offset < pdf.Length
            ? offset
            : throw new InvalidOperationException("The document's end could not be read.");
    }

    // A box with the signer's name, the date and the reason, drawn upright on the page as shown.
    private static byte[] Appearance(DigitalSignatureRequest request, PageGeometry geometry, TextBoxFont font)
    {
        PageRect box = request.Bounds!.Value;
        double width = box.Right - box.Left, height = box.Bottom - box.Top;
        var lines = new List<string> { $"Digitally signed by {Drawable(request.SignerName)}", $"Date: {request.Time.ToString("yyyy.MM.dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}" };
        if (request.Reason.Trim().Length > 0)
        {
            lines.Add($"Reason: {Drawable(request.Reason.Trim())}");
        }

        if (request.Location.Trim().Length > 0)
        {
            lines.Add($"Location: {Drawable(request.Location.Trim())}");
        }

        double size = Math.Min(10, (height - 6) / (lines.Count * 1.25));
        double widest = lines.Max(l => font.Measure(l, 1));
        size = Math.Max(3, Math.Min(size, (width - 8) / Math.Max(widest, 1)));

        var content = new StringBuilder("q 0.15 0.25 0.55 RG 0.75 w ");
        (double X, double Y)[] corners = [geometry.ToPage(box.Left, box.Top), geometry.ToPage(box.Right, box.Top), geometry.ToPage(box.Right, box.Bottom), geometry.ToPage(box.Left, box.Bottom)];
        content.Append(F(corners[0].X)).Append(' ').Append(F(corners[0].Y)).Append(" m ");
        foreach ((double x, double y) in corners.Skip(1))
        {
            content.Append(F(x)).Append(' ').Append(F(y)).Append(" l ");
        }

        content.Append("h S Q\n");
        for (int i = 0; i < lines.Count; i++)
        {
            double y = box.Top + 4 + (size * (1.25 * i + 0.95));
            (double ox, double oy) = geometry.ToPage(box.Left + 4, y);
            (double ax, double ay) = geometry.ToPage(box.Left + 5, y);
            (double ux, double uy) = geometry.ToPage(box.Left + 4, y - 1);
            content.Append("BT /").Append(FontKey).Append(' ').Append(F(size)).Append(" Tf 0.1 0.15 0.4 rg ")
                .Append(F(ax - ox)).Append(' ').Append(F(ay - oy)).Append(' ').Append(F(ux - ox)).Append(' ').Append(F(uy - oy)).Append(' ')
                .Append(F(ox)).Append(' ').Append(F(oy)).Append(" Tm <").Append(Convert.ToHexString(TextBoxFont.Encode(lines[i]))).Append("> Tj ET\n");
        }

        return Encoding.ASCII.GetBytes(content.ToString());
    }

    // Text the box's font can draw: other characters become question marks.
    private static string Drawable(string text)
    {
        IReadOnlyList<string> missing = TextBoxFont.Unsupported(text);
        foreach (string character in missing)
        {
            text = text.Replace(character, "?", StringComparison.Ordinal);
        }

        return text;
    }

    // A text string: literal when plain ASCII, else UTF-16 with its byte order mark, in hex.
    private static string PdfString(string text)
    {
        if (text.All(c => c is >= ' ' and < (char)127))
        {
            return "(" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal) + ")";
        }

        return "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text)) + ">";
    }

    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The bytes of an incremental update, and where each object in it starts in the whole file.</summary>
    private sealed class Update(long start)
    {
        private readonly MemoryStream _bytes = new();

        public SortedDictionary<int, (long Offset, int Generation)> Offsets { get; } = [];

        public void Write(string text) => _bytes.Write(Encoding.ASCII.GetBytes(text));

        // Writes "n g obj ... endobj"; returns where the body starts in the whole file.
        public long Object(int number, int generation, byte[] body)
        {
            Offsets[number] = (start + _bytes.Position, generation);
            Write($"{number} {generation} obj\n");
            long bodyAt = start + _bytes.Position;
            _bytes.Write(body);
            Write("\nendobj\n");
            return bodyAt;
        }

        public void XrefTable(int size, string trailer, long previous)
        {
            long at = start + _bytes.Position;
            var text = new StringBuilder("xref\n");
            foreach (List<KeyValuePair<int, (long Offset, int Generation)>> run in Runs())
            {
                text.Append(run[0].Key).Append(' ').Append(run.Count).Append('\n');
                foreach (var entry in run)
                {
                    text.Append(entry.Value.Offset.ToString("D10", CultureInfo.InvariantCulture)).Append(' ')
                        .Append(entry.Value.Generation.ToString("D5", CultureInfo.InvariantCulture)).Append(" n \n");
                }
            }

            text.Append($"trailer\n<< /Size {size} {trailer} /Prev {previous} >>\nstartxref\n{at}\n%%EOF\n");
            Write(text.ToString());
        }

        public void XrefStream(int size, string trailer, long previous)
        {
            int number = size;
            long at = start + _bytes.Position;
            Offsets[number] = (at, 0);
            var data = new MemoryStream();
            var index = new StringBuilder();
            foreach (List<KeyValuePair<int, (long Offset, int Generation)>> run in Runs())
            {
                index.Append(run[0].Key).Append(' ').Append(run.Count).Append(' ');
                foreach (var entry in run)
                {
                    long offset = entry.Value.Offset;
                    data.Write([1, (byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset, (byte)(entry.Value.Generation >> 8), (byte)entry.Value.Generation]);
                }
            }

            byte[] entries = data.ToArray();
            Write($"{number} 0 obj\n<< /Type /XRef /Size {size + 1} /W [1 4 2] /Index [{index.ToString().TrimEnd()}] {trailer} /Prev {previous} /Length {entries.Length} >>\nstream\n");
            _bytes.Write(entries);
            Write($"\nendstream\nendobj\nstartxref\n{at}\n%%EOF\n");
        }

        public byte[] Bytes() => _bytes.ToArray();

        private IEnumerable<List<KeyValuePair<int, (long Offset, int Generation)>>> Runs()
        {
            var run = new List<KeyValuePair<int, (long Offset, int Generation)>>();
            foreach (var entry in Offsets)
            {
                if (run.Count > 0 && entry.Key != run[^1].Key + 1)
                {
                    yield return run;
                    run = [];
                }

                run.Add(entry);
            }

            if (run.Count > 0)
            {
                yield return run;
            }
        }
    }
}
