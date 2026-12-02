using System.Text;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;

namespace PdfSuite.Pdf.Redaction;

/// <summary>A shown glyph: its character code's bytes, and the text it stands for.</summary>
internal sealed record Glyph(byte[] Code, string Text);

/// <summary>
/// Turns a font's character codes into text and back (ISO 32000-2 §9.10), for replacing text in a
/// page's content (decisions for review, Q58). Text comes from the font's ToUnicode map, then, for a
/// simple font, its encoding, the same order PDFium reads them in; anything unknown stands for its
/// own code, as PDFium does, so that the two agree and a disagreement is caught by the caller's check.
/// Only one-byte simple fonts and two-byte Identity-H composite fonts are handled; Type 3 fonts,
/// vertical writing and other CMaps are not.
/// </summary>
internal sealed class FontCodec
{
    // Bounds for hostile ToUnicode maps.
    private const int MaxMappings = 70_000;
    private const int MaxRange = 0x10000;

    private const int MaxWidths = 0x10000;

    // The standard fonts, and names commonly used for them, whose widths PDFium knows when a
    // document gives none (ISO 32000-2 §9.6.2.2).
    private static readonly Dictionary<string, string> StandardNames = new(StringComparer.Ordinal)
    {
        ["Helvetica"] = "Helvetica", ["Helvetica-Bold"] = "Helvetica-Bold", ["Helvetica-Oblique"] = "Helvetica-Oblique",
        ["Helvetica-BoldOblique"] = "Helvetica-BoldOblique", ["Times-Roman"] = "Times-Roman", ["Times-Bold"] = "Times-Bold",
        ["Times-Italic"] = "Times-Italic", ["Times-BoldItalic"] = "Times-BoldItalic", ["Courier"] = "Courier",
        ["Courier-Bold"] = "Courier-Bold", ["Courier-Oblique"] = "Courier-Oblique", ["Courier-BoldOblique"] = "Courier-BoldOblique",
        ["Arial"] = "Helvetica", ["ArialMT"] = "Helvetica", ["Arial,Bold"] = "Helvetica-Bold", ["Arial-BoldMT"] = "Helvetica-Bold",
        ["Arial,Italic"] = "Helvetica-Oblique", ["Arial-ItalicMT"] = "Helvetica-Oblique", ["Arial,BoldItalic"] = "Helvetica-BoldOblique",
        ["Arial-BoldItalicMT"] = "Helvetica-BoldOblique", ["TimesNewRoman"] = "Times-Roman", ["TimesNewRomanPSMT"] = "Times-Roman",
        ["TimesNewRoman,Bold"] = "Times-Bold", ["TimesNewRomanPS-BoldMT"] = "Times-Bold", ["TimesNewRoman,Italic"] = "Times-Italic",
        ["TimesNewRomanPS-ItalicMT"] = "Times-Italic", ["CourierNew"] = "Courier", ["CourierNewPSMT"] = "Courier",
    };

    private readonly Dictionary<int, string> _toUnicode;
    private readonly string?[] _encoding;
    private readonly Dictionary<char, int> _inverse = [];
    private Func<int, double?> _width = _ => null;

    private FontCodec(int codeLength, Dictionary<int, string> toUnicode, string?[] encoding)
    {
        CodeLength = codeLength;
        _toUnicode = toUnicode;
        _encoding = encoding;

        // The ToUnicode map's codes first, as a reader looks there first; then the encoding's, lowest
        // code first, for codes the map does not cover.
        foreach ((int code, string text) in toUnicode.OrderBy(p => p.Key))
        {
            if (text.Length == 1)
            {
                _inverse.TryAdd(text[0], code);
            }
        }

        for (int code = 0; code < encoding.Length; code++)
        {
            if (encoding[code] is { Length: 1 } text && !toUnicode.ContainsKey(code))
            {
                _inverse.TryAdd(text[0], code);
            }
        }
    }

    /// <summary>1 for a simple font, 2 for an Identity-H composite font.</summary>
    public int CodeLength { get; }

    /// <summary>The font as the content stream names it, or null when it is not handled here.</summary>
    public static FontCodec? From(QpdfEdit edit, QpdfObject font)
    {
        if (!edit.IsDictionary(font))
        {
            return null;
        }

        string? subtype = edit.NameValue(edit.Get(font, "/Subtype"));
        Dictionary<int, string> toUnicode = ReadToUnicode(edit, edit.Get(font, "/ToUnicode"));
        if (subtype == "/Type0")
        {
            QpdfObject encoding = edit.Get(font, "/Encoding");
            if (!edit.IsName(encoding, "/Identity-H"))
            {
                return null;
            }

            var composite = new FontCodec(2, toUnicode, []);
            QpdfObject descendants = edit.Get(font, "/DescendantFonts");
            if (edit.IsArray(descendants) && edit.Items(descendants) is [QpdfObject descendant, ..] && edit.IsDictionary(descendant))
            {
                composite._width = CompositeWidths(edit, descendant);
            }

            return composite;
        }

        if (subtype is not ("/Type1" or "/MMType1" or "/TrueType"))
        {
            return null;
        }

        var simple = new FontCodec(1, toUnicode, SimpleEncoding(edit, font, subtype));
        simple._width = simple.SimpleWidths(edit, font);
        return simple;
    }

    /// <summary>A glyph's advance width in thousandths of an em, or null when the document does not say.</summary>
    public double? Width(byte[] code) => code.Length == CodeLength ? _width(CodeLength == 1 ? code[0] : (code[0] << 8) | code[1]) : null;

    // /FirstChar and /Widths, else /MissingWidth; a standard font without /Widths has PDFium's widths.
    private Func<int, double?> SimpleWidths(QpdfEdit edit, QpdfObject font)
    {
        QpdfObject widths = edit.Get(font, "/Widths");
        QpdfObject descriptor = edit.Get(font, "/FontDescriptor");
        QpdfObject missingWidth = edit.IsDictionary(descriptor) ? edit.Get(descriptor, "/MissingWidth") : default;
        double missing = edit.IsNumber(missingWidth) ? edit.NumberValue(missingWidth) : 0;
        if (edit.IsArray(widths))
        {
            QpdfObject firstChar = edit.Get(font, "/FirstChar");
            int first = edit.IsNumber(firstChar) ? edit.IntValue(firstChar) : 0;
            double?[] table = [.. edit.Items(widths).Take(256).Select(w => edit.IsNumber(w) ? edit.NumberValue(w) : (double?)null)];
            return code => code >= first && code - first < table.Length ? table[code - first] ?? missing : missing;
        }

        string? baseFont = edit.NameValue(edit.Get(font, "/BaseFont"))?[1..];
        if (baseFont is null || !StandardNames.TryGetValue(baseFont, out string? standard))
        {
            return _ => null;
        }

        double?[]? known = null;
        return code =>
        {
            if (known is null)
            {
                int[] codePoints = [.. Enumerable.Range(0, 256).Select(c => TextOf(c) is { Length: 1 } text ? text[0] : 0)];
                known = [.. PdfiumEngine.StandardFontWidths(standard, codePoints).Select(w => double.IsNaN(w) ? (double?)null : w)];
            }

            return code is >= 0 and < 256 ? known[code] : null;
        };
    }

    // /DW, then /W's "c [w1 w2 ...]" and "first last w" entries (ISO 32000-2 §9.7.4.3).
    private static Func<int, double?> CompositeWidths(QpdfEdit edit, QpdfObject descendant)
    {
        QpdfObject defaultWidth = edit.Get(descendant, "/DW");
        double fallback = edit.IsNumber(defaultWidth) ? edit.NumberValue(defaultWidth) : 1000;
        var widths = new Dictionary<int, double>();
        QpdfObject w = edit.Get(descendant, "/W");
        if (edit.IsArray(w))
        {
            IReadOnlyList<QpdfObject> items = edit.Items(w);
            for (int i = 0; i + 1 < items.Count && widths.Count < MaxWidths;)
            {
                if (!edit.IsNumber(items[i]))
                {
                    break;
                }

                int first = edit.IntValue(items[i]);
                if (edit.IsArray(items[i + 1]))
                {
                    int cid = first;
                    foreach (QpdfObject value in edit.Items(items[i + 1]).Take(MaxWidths))
                    {
                        if (edit.IsNumber(value))
                        {
                            widths[cid] = edit.NumberValue(value);
                        }

                        cid++;
                    }

                    i += 2;
                }
                else if (i + 2 < items.Count && edit.IsNumber(items[i + 1]) && edit.IsNumber(items[i + 2]))
                {
                    int last = edit.IntValue(items[i + 1]);
                    double value = edit.NumberValue(items[i + 2]);
                    for (int cid = first; cid <= last && cid - first < MaxWidths && widths.Count < MaxWidths; cid++)
                    {
                        widths[cid] = value;
                    }

                    i += 3;
                }
                else
                {
                    break;
                }
            }
        }

        return cid => widths.TryGetValue(cid, out double value) ? value : fallback;
    }

    /// <summary>The glyphs a string shows, in order.</summary>
    public List<Glyph> Decode(byte[] bytes)
    {
        var glyphs = new List<Glyph>(bytes.Length / CodeLength);
        for (int i = 0; i + CodeLength <= bytes.Length; i += CodeLength)
        {
            int code = CodeLength == 1 ? bytes[i] : (bytes[i] << 8) | bytes[i + 1];
            glyphs.Add(new Glyph(bytes[i..(i + CodeLength)], TextOf(code)));
        }

        if (bytes.Length % CodeLength != 0)
        {
            // A trailing half code: kept, standing for nothing, so the check against PDFium decides.
            glyphs.Add(new Glyph(bytes[^(bytes.Length % CodeLength)..], "￿"));
        }

        return glyphs;
    }

    /// <summary>The codes for <paramref name="text"/>, or null when the font has no code for one of its characters.</summary>
    public byte[]? Encode(string text)
    {
        var bytes = new List<byte>(text.Length * CodeLength);
        foreach (char c in text)
        {
            if (!_inverse.TryGetValue(c, out int code))
            {
                return null;
            }

            if (CodeLength == 2)
            {
                bytes.Add((byte)(code >> 8));
            }

            bytes.Add((byte)code);
        }

        return [.. bytes];
    }

    /// <summary>Whether the font has a code for <paramref name="c"/>.</summary>
    public bool CanEncode(char c) => _inverse.ContainsKey(c);

    private string TextOf(int code)
    {
        string? text = _toUnicode.TryGetValue(code, out string? mapped) && mapped.Length > 0
            ? mapped
            : code < _encoding.Length ? _encoding[code] : null;

        // Unknown codes stand for themselves, as in PDFium's text page.
        text ??= code != 0 ? ((char)code).ToString() : string.Empty;
        return ExpandLigatures(text);
    }

    /// <summary>PDFium's text page splits the ligatures U+FB00 to U+FB06 into their letters.</summary>
    public static string ExpandLigatures(string text)
    {
        if (!text.Any(c => c is >= 'ﬀ' and <= 'ﬆ'))
        {
            return text;
        }

        var expanded = new StringBuilder(text.Length + 2);
        foreach (char c in text)
        {
            expanded.Append(c switch
            {
                'ﬀ' => "ff",
                'ﬁ' => "fi",
                'ﬂ' => "fl",
                'ﬃ' => "ffi",
                'ﬄ' => "ffl",
                'ﬅ' => "ſt",
                'ﬆ' => "st",
                _ => c.ToString(),
            });
        }

        return expanded.ToString();
    }

    // The base encoding, then /Differences (ISO 32000-2 §9.6.5). Symbolic fonts and the two symbol
    // standard fonts have no base encoding of their own here.
    private static string?[] SimpleEncoding(QpdfEdit edit, QpdfObject font, string subtype)
    {
        QpdfObject encoding = edit.Get(font, "/Encoding");
        string? baseName = edit.NameValue(encoding);
        QpdfObject differences = default;
        if (edit.IsDictionary(encoding))
        {
            baseName = edit.NameValue(edit.Get(encoding, "/BaseEncoding"));
            differences = edit.Get(encoding, "/Differences");
        }

        string? fontName = edit.NameValue(edit.Get(font, "/BaseFont"));
        QpdfObject descriptor = edit.Get(font, "/FontDescriptor");
        QpdfObject flags = edit.IsDictionary(descriptor) ? edit.Get(descriptor, "/Flags") : default;
        bool symbolic = edit.IsDictionary(descriptor) && edit.IsNumber(flags) && (edit.IntValue(flags) & 4) != 0;
        bool symbolFont = fontName is not null && (fontName.EndsWith("Symbol", StringComparison.Ordinal) || fontName.EndsWith("ZapfDingbats", StringComparison.Ordinal));

        string?[] table = baseName switch
        {
            "/WinAnsiEncoding" => [.. Encodings.WinAnsi],
            "/StandardEncoding" => [.. Encodings.Standard],
            "/MacRomanEncoding" => [.. Encodings.MacRomanLower],
            _ when symbolic || symbolFont => new string?[256],
            _ => subtype == "/TrueType" ? [.. Encodings.WinAnsi] : [.. Encodings.Standard],
        };

        if (edit.IsArray(differences))
        {
            int code = -1;
            foreach (QpdfObject item in edit.Items(differences).Take(1024))
            {
                if (edit.IsNumber(item))
                {
                    code = edit.IntValue(item);
                }
                else if (edit.NameValue(item) is string name && code is >= 0 and < 256)
                {
                    table[code++] = GlyphNames.ToText(name[1..]);
                }
            }
        }

        return table;
    }

    // bfchar and bfrange entries (ISO 32000-2 §9.10.3). Targets are UTF-16BE.
    private static Dictionary<int, string> ReadToUnicode(QpdfEdit edit, QpdfObject stream)
    {
        var map = new Dictionary<int, string>();
        if (!edit.IsStream(stream))
        {
            return map;
        }

        byte[] data;
        try
        {
            data = edit.StreamData(stream);
        }
        catch (QpdfException)
        {
            return map;
        }

        foreach (Operation operation in ContentParser.Parse(data))
        {
            IReadOnlyList<Operand> o = operation.Operands;
            if (operation.Operator == "endbfchar")
            {
                for (int i = 0; i + 1 < o.Count && map.Count < MaxMappings; i += 2)
                {
                    if (o[i].Kind == OperandKind.String && o[i + 1].Kind == OperandKind.String && Code(o[i].Bytes) is int code)
                    {
                        map[code] = Utf16(o[i + 1].Bytes);
                    }
                }
            }
            else if (operation.Operator == "endbfrange")
            {
                for (int i = 0; i + 2 < o.Count && map.Count < MaxMappings; i += 3)
                {
                    if (o[i].Kind != OperandKind.String || o[i + 1].Kind != OperandKind.String || Code(o[i].Bytes) is not int low || Code(o[i + 1].Bytes) is not int high || high < low || high - low >= MaxRange)
                    {
                        continue;
                    }

                    if (o[i + 2].Kind == OperandKind.String)
                    {
                        string first = Utf16(o[i + 2].Bytes);
                        for (int code = low; code <= high && first.Length > 0 && map.Count < MaxMappings; code++)
                        {
                            // The last character counts up (§9.10.3).
                            map[code] = string.Concat(first.AsSpan(0, first.Length - 1), ((char)(first[^1] + (code - low))).ToString());
                        }
                    }
                    else if (o[i + 2].Kind == OperandKind.Array)
                    {
                        IReadOnlyList<Operand> targets = o[i + 2].Items;
                        for (int code = low; code <= high && code - low < targets.Count && map.Count < MaxMappings; code++)
                        {
                            if (targets[code - low].Kind == OperandKind.String)
                            {
                                map[code] = Utf16(targets[code - low].Bytes);
                            }
                        }
                    }
                }
            }
        }

        return map;
    }

    private static int? Code(byte[] bytes) => bytes.Length switch
    {
        1 => bytes[0],
        2 => (bytes[0] << 8) | bytes[1],
        _ => null,
    };

    private static string Utf16(byte[] bytes)
    {
        var text = new StringBuilder(bytes.Length / 2);
        for (int i = 0; i + 1 < bytes.Length; i += 2)
        {
            text.Append((char)((bytes[i] << 8) | bytes[i + 1]));
        }

        return text.ToString();
    }
}
