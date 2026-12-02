using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>
/// Recognized text, added to pages as an invisible layer over the picture of the page (decisions for
/// review, Q71), so the words can be found, selected, copied and read aloud while the page looks
/// exactly as before. Each word is drawn in text render mode 3 (neither filled nor stroked; ISO
/// 32000-2 §9.3.6), sized to its line's height and stretched to its box, in a font with one glyph
/// for every character, a plain box from descent to ascent that is never painted (embedded, so no
/// viewer looks for it; a box, so viewers that measure glyphs highlight the whole line's height),
/// whose ToUnicode map gives each character back as itself. The page's own content is wrapped in
/// q … Q first.
/// </summary>
public static class QpdfTextLayer
{
    private const string FontKey = "/FiyOcrText";
    private const double HalfEm = 0.5;

    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions do not allow changing it, and its owner password was not given.</exception>
    public static byte[] Add(PageSource source, IReadOnlyList<PageWords> pages, Func<int, PageGeometry> geometry)
    {
        using QpdfEdit edit = QpdfEdit.Open(source.Pdf, source.Password);
        if (!edit.AllowsOtherChanges && !source.OwnerAccess)
        {
            throw new DocumentChangeNotAllowedException();
        }

        edit.PushInheritedPageAttributes();
        QpdfObject? font = null;
        foreach (PageWords page in pages)
        {
            if (page.PageIndex < 0 || page.PageIndex >= edit.PageCount)
            {
                throw new ArgumentException("No such page.", nameof(pages));
            }

            string content = Content(page.Words, geometry(page.PageIndex));
            if (content.Length == 0)
            {
                continue;
            }

            font ??= GlyphlessFont.Make(edit);
            QpdfObject pageObject = edit.Page(page.PageIndex);
            QpdfObject resources = edit.Get(pageObject, "/Resources");
            if (!edit.IsDictionary(resources))
            {
                resources = edit.NewDictionary();
                edit.Set(pageObject, "/Resources", resources);
            }

            QpdfObject fonts = edit.Get(resources, "/Font");
            if (!edit.IsDictionary(fonts))
            {
                fonts = edit.NewDictionary();
                edit.Set(resources, "/Font", fonts);
            }

            edit.Set(fonts, FontKey, font.Value);

            QpdfObject contents = edit.Get(pageObject, "/Contents");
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

            edit.Append(array, edit.NewStream(Encoding.ASCII.GetBytes(content)));
            edit.Set(pageObject, "/Contents", array);
        }

        return edit.Save();
    }

    // The words, line by line: each line's words share its height, from the top of its highest
    // word to the bottom of its lowest, with the baseline a fifth of that above the bottom.
    private static string Content(IReadOnlyList<RecognizedWord> words, PageGeometry g)
    {
        var content = new StringBuilder();
        foreach (IGrouping<int, RecognizedWord> line in words.Where(w => w.Right > w.Left && w.Bottom > w.Top).GroupBy(w => w.Line))
        {
            List<RecognizedWord> lineWords = [.. line];
            double top = lineWords.Min(w => w.Top), bottom = lineWords.Max(w => w.Bottom);
            double size = Math.Max(1, bottom - top), baseline = bottom - (0.2 * size);
            for (int i = 0; i < lineWords.Count; i++)
            {
                RecognizedWord word = lineWords[i];
                string text = Encodable(word.Text);
                if (text.Length == 0)
                {
                    continue;
                }

                // Stretched so the word, without the space after it, fills its box.
                double scale = Math.Clamp(100 * (word.Right - word.Left) / (text.Length * size * HalfEm), 1, 1000);
                (double ox, double oy) = g.ToPage(word.Left, baseline);
                (double ax, double ay) = g.ToPage(word.Left + 1, baseline);
                (double ux, double uy) = g.ToPage(word.Left, baseline - 1);
                string shown = i < lineWords.Count - 1 ? text + " " : text;
                if (content.Length == 0)
                {
                    content.Append("BT 3 Tr\n");
                }

                content.Append(FontKey).Append(' ').Append(F(size)).Append(" Tf ").Append(F(scale)).Append(" Tz ")
                    .Append(F(ax - ox)).Append(' ').Append(F(ay - oy)).Append(' ').Append(F(ux - ox)).Append(' ').Append(F(uy - oy)).Append(' ')
                    .Append(F(ox)).Append(' ').Append(F(oy)).Append(" Tm <").Append(Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(shown))).Append("> Tj\n");
            }
        }

        return content.Length == 0 ? string.Empty : content.Append("ET\n").ToString();
    }

    // Characters outside the Basic Multilingual Plane, and controls, have no code in the font.
    private static string Encodable(string text)
    {
        var kept = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (!char.IsSurrogate(c) && !char.IsControl(c))
            {
                kept.Append(c);
            }
        }

        return kept.ToString();
    }

    private static string F(double value) => Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>
    /// A Type 0 font whose codes are UTF-16 code units (Identity-H), each drawn with one empty glyph
    /// half an em wide, in an embedded TrueType program of two glyphs and the tables PDF requires
    /// (ISO 32000-2 §9.9: head, hhea, hmtx, loca, glyf, maxp; and post).
    /// </summary>
    private static class GlyphlessFont
    {
        public static QpdfObject Make(QpdfEdit edit)
        {
            QpdfObject file = edit.MakeIndirect(edit.NewStream(Program()));
            edit.Set(edit.StreamDictionary(file), "/Length1", edit.NewInteger(Program().Length));

            QpdfObject descriptor = edit.NewDictionary();
            edit.Set(descriptor, "/Type", edit.NewName("/FontDescriptor"));
            edit.Set(descriptor, "/FontName", edit.NewName("/FiypdfGlyphless"));
            edit.Set(descriptor, "/Flags", edit.NewInteger(5));
            edit.Set(descriptor, "/FontBBox", Numbers(edit, 0, -200, 500, 800));
            edit.Set(descriptor, "/ItalicAngle", edit.NewInteger(0));
            edit.Set(descriptor, "/Ascent", edit.NewInteger(800));
            edit.Set(descriptor, "/Descent", edit.NewInteger(-200));
            edit.Set(descriptor, "/CapHeight", edit.NewInteger(800));
            edit.Set(descriptor, "/StemV", edit.NewInteger(80));
            edit.Set(descriptor, "/FontFile2", file);

            // Every code to glyph 1.
            byte[] map = new byte[65536 * 2];
            for (int i = 1; i < map.Length; i += 2)
            {
                map[i] = 1;
            }

            QpdfObject systemInfo = edit.NewDictionary();
            edit.Set(systemInfo, "/Registry", edit.NewText("Adobe"));
            edit.Set(systemInfo, "/Ordering", edit.NewText("Identity"));
            edit.Set(systemInfo, "/Supplement", edit.NewInteger(0));

            QpdfObject descendant = edit.NewDictionary();
            edit.Set(descendant, "/Type", edit.NewName("/Font"));
            edit.Set(descendant, "/Subtype", edit.NewName("/CIDFontType2"));
            edit.Set(descendant, "/BaseFont", edit.NewName("/FiypdfGlyphless"));
            edit.Set(descendant, "/CIDSystemInfo", systemInfo);
            edit.Set(descendant, "/FontDescriptor", edit.MakeIndirect(descriptor));
            edit.Set(descendant, "/DW", edit.NewInteger((int)(HalfEm * 1000)));
            edit.Set(descendant, "/CIDToGIDMap", edit.MakeIndirect(edit.NewStream(map)));

            QpdfObject descendants = edit.NewArray();
            edit.Append(descendants, edit.MakeIndirect(descendant));
            QpdfObject font = edit.NewDictionary();
            edit.Set(font, "/Type", edit.NewName("/Font"));
            edit.Set(font, "/Subtype", edit.NewName("/Type0"));
            edit.Set(font, "/BaseFont", edit.NewName("/FiypdfGlyphless"));
            edit.Set(font, "/Encoding", edit.NewName("/Identity-H"));
            edit.Set(font, "/DescendantFonts", descendants);
            edit.Set(font, "/ToUnicode", edit.MakeIndirect(edit.NewStream(Encoding.ASCII.GetBytes(ToUnicode()))));
            return edit.MakeIndirect(font);
        }

        private static QpdfObject Numbers(QpdfEdit edit, params int[] values)
        {
            QpdfObject array = edit.NewArray();
            foreach (int value in values)
            {
                edit.Append(array, edit.NewInteger(value));
            }

            return array;
        }

        // Each code to the same UTF-16 code unit, in ranges that keep their first byte (the CMap
        // rules for bfrange), surrogates left out.
        private static string ToUnicode()
        {
            var ranges = Enumerable.Range(0, 256).Where(high => high is < 0xD8 or > 0xDF).ToList();
            var cmap = new StringBuilder();
            cmap.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n")
                .Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n")
                .Append("/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n")
                .Append("1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
            foreach (int[] block in ranges.Chunk(100))
            {
                cmap.Append(block.Length).Append(" beginbfrange\n");
                foreach (int high in block)
                {
                    cmap.Append(CultureInfo.InvariantCulture, $"<{high:X2}00> <{high:X2}FF> <{high:X2}00>\n");
                }

                cmap.Append("endbfrange\n");
            }

            return cmap.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString();
        }

        private static byte[]? s_program;

        // A TrueType program: an empty .notdef, and glyph 1, a box half an em wide from descent to ascent.
        private static byte[] Program() => s_program ??= Build();

        private static byte[] Build()
        {
            var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["glyf"] = Be(w =>
                {
                    // One contour of four on-curve points, clockwise: (0,-200) (0,800) (500,800) (500,-200).
                    w.I16(1); w.I16(0); w.I16(-200); w.I16(500); w.I16(800);
                    w.U16(3); w.U16(0);
                    for (int i = 0; i < 4; i++)
                    {
                        w.Byte(1);
                    }

                    w.I16(0); w.I16(0); w.I16(500); w.I16(0);
                    w.I16(-200); w.I16(1000); w.I16(0); w.I16(-1000);
                    w.U16(0);
                }),
                ["head"] = Head(),
                ["hhea"] = Be(w =>
                {
                    w.U32(0x00010000); w.I16(800); w.I16(-200); w.I16(0); w.U16(500); w.I16(0); w.I16(0); w.I16(500);
                    w.I16(1); w.I16(0); w.I16(0); w.I16(0); w.I16(0); w.I16(0); w.I16(0); w.I16(0); w.U16(2);
                }),
                ["hmtx"] = Be(w => { w.U16(500); w.I16(0); w.U16(500); w.I16(0); }),
                ["loca"] = Be(w => { w.U16(0); w.U16(0); w.U16(18); }),
                ["maxp"] = Be(w =>
                {
                    w.U32(0x00010000); w.U16(2);
                    for (int i = 0; i < 13; i++)
                    {
                        w.U16(i switch { 0 => 4, 1 => 1, 4 => 2, _ => 0 });
                    }
                }),
                ["post"] = Be(w => { w.U32(0x00030000); w.U32(0); w.I16(-100); w.I16(50); w.U32(0); w.U32(0); w.U32(0); w.U32(0); w.U32(0); }),
            };

            int count = tables.Count;
            int power = 1, log = 0;
            while (power * 2 <= count)
            {
                power *= 2;
                log++;
            }

            using var output = new MemoryStream();
            var header = new BigEndian();
            header.U32(0x00010000); header.U16((ushort)count); header.U16((ushort)(power * 16)); header.U16((ushort)log); header.U16((ushort)((count * 16) - (power * 16)));
            int offset = 12 + (count * 16);
            var records = new BigEndian();
            var body = new MemoryStream();
            foreach (var (tag, data) in tables)
            {
                records.Tag(tag); records.U32(Checksum(data)); records.U32((uint)offset); records.U32((uint)data.Length);
                body.Write(data);
                int padded = (data.Length + 3) & ~3;
                body.Write(new byte[padded - data.Length]);
                offset += padded;
            }

            output.Write(header.ToArray());
            output.Write(records.ToArray());
            output.Write(body.ToArray());
            byte[] font = output.ToArray();

            // head's checkSumAdjustment makes the whole font sum to 0xB1B0AFBA.
            int headOffset = 12 + (count * 16) + tables.TakeWhile(t => t.Key != "head").Sum(t => (t.Value.Length + 3) & ~3);
            BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(headOffset + 8), unchecked(0xB1B0AFBA - Checksum(font)));
            return font;
        }

        private static byte[] Head() => Be(w =>
        {
            w.U32(0x00010000); w.U32(0x00010000); w.U32(0); w.U32(0x5F0F3CF5); w.U16(0x000B); w.U16(1000);
            w.U32(0); w.U32(0); w.U32(0); w.U32(0);
            w.I16(0); w.I16(-200); w.I16(500); w.I16(800);
            w.U16(0); w.U16(3); w.I16(2); w.I16(0); w.I16(0);
        });

        private static uint Checksum(byte[] data)
        {
            uint sum = 0;
            for (int i = 0; i < data.Length; i += 4)
            {
                uint word = 0;
                for (int j = 0; j < 4; j++)
                {
                    word = (word << 8) | (i + j < data.Length ? data[i + j] : 0u);
                }

                sum = unchecked(sum + word);
            }

            return sum;
        }

        private static byte[] Be(Action<BigEndian> write)
        {
            var writer = new BigEndian();
            write(writer);
            return writer.ToArray();
        }

        private sealed class BigEndian
        {
            private readonly MemoryStream _stream = new();

            public void U32(uint value)
            {
                Span<byte> bytes = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
                _stream.Write(bytes);
            }

            public void U16(ushort value)
            {
                Span<byte> bytes = stackalloc byte[2];
                BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
                _stream.Write(bytes);
            }

            public void I16(short value) => U16(unchecked((ushort)value));

            public void Byte(byte value) => _stream.WriteByte(value);

            public void Tag(string tag) => _stream.Write(Encoding.ASCII.GetBytes(tag));

            public byte[] ToArray() => _stream.ToArray();
        }
    }
}
