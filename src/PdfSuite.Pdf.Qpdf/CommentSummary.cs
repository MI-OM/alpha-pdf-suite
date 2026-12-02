using System.Globalization;
using System.Text;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>
/// Summarize Comments (decisions for review, Q81): a PDF that lists a document's comments page by
/// page, each with its kind, author, date and review status, the text it marks, what it says, and
/// its replies, as Acrobat's comment summary does. US Letter pages in Helvetica, with page numbers;
/// characters Helvetica cannot draw are shown as question marks.
/// </summary>
public static class CommentSummary
{
    private const double Width = 612, Height = 792, Margin = 54;

    public static byte[] Build(string documentName, IReadOnlyList<PageAnnotation> comments, AnnotationFonts fonts, DateTimeOffset made)
    {
        var lines = new List<(string Text, double Size, bool Bold, double Indent, double SpaceBefore)>();
        void Add(string text, double size, bool bold, double indent = 0, double spaceBefore = 0)
        {
            TextBoxFont font = bold ? fonts.Bold : fonts.Regular;
            bool first = true;
            foreach (string line in font.Wrap(Drawable(text), size, Width - (2 * Margin) - indent))
            {
                lines.Add((line, size, bold, indent, first ? spaceBefore : 0));
                first = false;
            }
        }

        List<PageAnnotation> listed = [.. comments.Where(c => !c.IsReply)];
        ILookup<(int, int), PageAnnotation> answers = comments.Where(c => c.IsReply).ToLookup(c => (c.PageIndex, c.ReplyTo));
        Add($"Comments on {documentName}", 18, bold: true);
        Add($"{Count(listed.Count, "comment")}, summarized on {made.ToString("d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)}.", 10, bold: false, spaceBefore: 4);
        foreach (IGrouping<int, PageAnnotation> page in listed.GroupBy(c => c.PageIndex).OrderBy(g => g.Key))
        {
            Add($"Page {page.Key + 1}", 13, bold: true, spaceBefore: 16);
            foreach (PageAnnotation c in page)
            {
                List<PageAnnotation> thread = [.. answers[(c.PageIndex, c.Index)]];
                PageAnnotation? status = thread.LastOrDefault(r => r.State.Length > 0 && r.State != nameof(ReviewState.None));
                var heading = new List<string> { Kind(c.Kind) };
                if (c.Author.Length > 0)
                {
                    heading.Add(c.Author);
                }

                if (c.Modified is DateTimeOffset when)
                {
                    heading.Add(when.ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture));
                }

                if (status is not null)
                {
                    heading.Add(status.State);
                }

                Add(string.Join(" · ", heading), 10, bold: true, spaceBefore: 8);
                if (c.MarkedText.Length > 0)
                {
                    Add($"“{c.MarkedText}”", 10, bold: false, indent: 12);
                }

                if (c.Contents.Length > 0)
                {
                    Add(c.Contents, 10, bold: false, indent: 12);
                }

                foreach (PageAnnotation reply in thread.Where(r => r.State.Length == 0))
                {
                    Add($"Reply from {(reply.Author.Length > 0 ? reply.Author : "someone")}: {reply.Contents}", 10, bold: false, indent: 24, spaceBefore: 2);
                }
            }
        }

        if (listed.Count == 0)
        {
            Add("This document has no comments.", 11, bold: false, spaceBefore: 16);
        }

        // Lines onto pages, top to bottom.
        var pages = new List<StringBuilder>();
        StringBuilder? content = null;
        double y = 0;
        foreach (var (text, size, bold, indent, spaceBefore) in lines)
        {
            double step = (size * 1.3) + spaceBefore;
            if (content is null || y - step < Margin)
            {
                content = new StringBuilder();
                pages.Add(content);
                y = Height - Margin;
                step = size * 1.3;
            }

            y -= step;
            content.Append(CultureInfo.InvariantCulture, $"BT /{(bold ? "FiyBold" : "FiyRegular")} {N(size)} Tf {N(Margin + indent)} {N(y)} Td <{Convert.ToHexString(TextBoxFont.Encode(text))}> Tj ET\n");
        }

        for (int i = 0; i < pages.Count; i++)
        {
            string number = $"Page {i + 1} of {pages.Count}";
            double x = Width - Margin - fonts.Regular.Measure(number, 8);
            pages[i].Append(CultureInfo.InvariantCulture, $"0.4 g BT /FiyRegular 8 Tf {N(x)} {N(Margin / 2)} Td <{Convert.ToHexString(TextBoxFont.Encode(number))}> Tj ET\n");
        }

        return Write(pages, documentName);
    }

    // Objects: 1 catalog, 2 pages, 3 and 4 the fonts, 5 the information dictionary, then each page and its content.
    private static byte[] Write(List<StringBuilder> pages, string documentName)
    {
        var objects = new List<byte[]>
        {
            Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"),
            Encoding.ASCII.GetBytes($"<< /Type /Pages /Kids [{string.Join(' ', pages.Select((_, i) => $"{6 + (2 * i)} 0 R"))}] /Count {pages.Count} >>"),
            Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
            Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>"),
            Encoding.ASCII.GetBytes($"<< /Title <{Convert.ToHexString(Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes($"Comments on {documentName}")).ToArray())}> /Producer (fiypdf) >>"),
        };
        foreach (StringBuilder page in pages)
        {
            int contentObject = objects.Count + 2;
            objects.Add(Encoding.ASCII.GetBytes($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(Width)} {N(Height)}] /Resources << /Font << /FiyRegular 3 0 R /FiyBold 4 0 R >> >> /Contents {contentObject} 0 R >>"));
            byte[] stream = Encoding.ASCII.GetBytes(page.ToString());
            objects.Add([.. Encoding.ASCII.GetBytes($"<< /Length {stream.Length} >>\nstream\n"), .. stream, .. "\nendstream"u8.ToArray()]);
        }

        using var output = new MemoryStream();
        output.Write("%PDF-1.7\n%\xE2\xE3\xCF\xD3\n"u8);
        var offsets = new List<long>();
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            output.Write(Encoding.ASCII.GetBytes($"{i + 1} 0 obj\n"));
            output.Write(objects[i]);
            output.Write("\nendobj\n"u8);
        }

        long xref = output.Position;
        var table = new StringBuilder($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (long offset in offsets)
        {
            table.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        table.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R /Info 5 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        output.Write(Encoding.ASCII.GetBytes(table.ToString()));
        return QpdfStructure.Rewrite(output.ToArray());
    }

    // Characters Helvetica cannot draw become question marks; line breaks become spaces.
    private static string Drawable(string text)
    {
        string single = string.Join(' ', TextBoxFont.Normalize(text).Split('\n', StringSplitOptions.RemoveEmptyEntries));
        HashSet<string> missing = [.. TextBoxFont.Unsupported(single)];
        if (missing.Count == 0)
        {
            return single;
        }

        var kept = new StringBuilder(single.Length);
        foreach (System.Text.Rune rune in single.EnumerateRunes())
        {
            kept.Append(missing.Contains(rune.ToString()) ? "?" : rune.ToString());
        }

        return kept.ToString();
    }

    private static string Kind(AnnotationKind kind) => kind switch
    {
        AnnotationKind.Highlight => "Highlight",
        AnnotationKind.Underline => "Underline",
        AnnotationKind.StrikeOut => "Strikethrough",
        AnnotationKind.Squiggly => "Squiggly underline",
        AnnotationKind.Note => "Note",
        AnnotationKind.TextBox => "Text box",
        AnnotationKind.Drawing => "Drawing",
        AnnotationKind.Rectangle => "Rectangle",
        AnnotationKind.Ellipse => "Ellipse",
        AnnotationKind.Line => "Line",
        AnnotationKind.Polygon => "Shape",
        AnnotationKind.Stamp => "Stamp",
        AnnotationKind.Caret => "Insertion mark",
        AnnotationKind.Attachment => "Attached file",
        AnnotationKind.Redact => "Redaction mark",
        _ => "Comment",
    };

    private static string Count(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";

    private static string N(double value) => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
}
