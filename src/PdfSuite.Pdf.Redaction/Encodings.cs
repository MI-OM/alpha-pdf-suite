using System.Globalization;

namespace PdfSuite.Pdf.Redaction;

/// <summary>
/// The simple-font encodings text replacement reads (ISO 32000-2 Annex D), as code to text.
/// WinAnsi is Windows code page 1252, as PDFium has it; Standard is Adobe's standard Latin encoding;
/// MacRoman is given for ASCII only, its upper half being left unknown. A wrong entry here cannot
/// change a document: every replacement is checked against PDFium's own reading before it is kept.
/// </summary>
internal static class Encodings
{
    public static readonly string?[] WinAnsi = BuildWinAnsi();

    public static readonly string?[] Standard = BuildStandard();

    public static readonly string?[] MacRomanLower = BuildAscii();

    // WinAnsi's codes, for the standard fonts fiypdf adds (Helvetica, Times, Courier).
    private static readonly Dictionary<char, byte> WinAnsiCodes = BuildInverse(WinAnsi);

    /// <summary>The WinAnsi codes for <paramref name="text"/>, or null when one of its characters has none.</summary>
    public static byte[]? EncodeWinAnsi(string text)
    {
        var codes = new byte[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            if (!WinAnsiCodes.TryGetValue(text[i], out codes[i]))
            {
                return null;
            }
        }

        return codes;
    }

    public static bool InWinAnsi(char c) => WinAnsiCodes.ContainsKey(c);

    private static string?[] BuildAscii()
    {
        var table = new string?[256];
        for (int code = 0x20; code < 0x7F; code++)
        {
            table[code] = ((char)code).ToString();
        }

        return table;
    }

    private static string?[] BuildWinAnsi()
    {
        string?[] table = BuildAscii();
        for (int code = 0xA0; code <= 0xFF; code++)
        {
            table[code] = ((char)code).ToString();
        }

        // Code page 1252's 0x80 to 0x9F; 0x81, 0x8D, 0x8F, 0x90 and 0x9D are unassigned.
        const string High = "€\0‚ƒ„…†‡ˆ‰Š‹Œ\0Ž\0\0‘’“”•–—˜™š›œ\0žŸ";
        for (int i = 0; i < High.Length; i++)
        {
            table[0x80 + i] = High[i] == '\0' ? null : High[i].ToString();
        }

        return table;
    }

    private static string?[] BuildStandard()
    {
        string?[] table = BuildAscii();
        table[0x27] = "’";
        table[0x60] = "‘";

        // Octal codes, as Annex D lists them.
        (int Octal, string Name)[] upper =
        [
            (241, "exclamdown"), (242, "cent"), (243, "sterling"), (244, "fraction"), (245, "yen"), (246, "florin"),
            (247, "section"), (250, "currency"), (251, "quotesingle"), (252, "quotedblleft"), (253, "guillemotleft"),
            (254, "guilsinglleft"), (255, "guilsinglright"), (256, "fi"), (257, "fl"), (261, "endash"), (262, "dagger"),
            (263, "daggerdbl"), (264, "periodcentered"), (266, "paragraph"), (267, "bullet"), (270, "quotesinglbase"),
            (271, "quotedblbase"), (272, "quotedblright"), (273, "guillemotright"), (274, "ellipsis"), (275, "perthousand"),
            (277, "questiondown"), (301, "grave"), (302, "acute"), (303, "circumflex"), (304, "tilde"), (305, "macron"),
            (306, "breve"), (307, "dotaccent"), (310, "dieresis"), (312, "ring"), (313, "cedilla"), (315, "hungarumlaut"),
            (316, "ogonek"), (317, "caron"), (320, "emdash"), (341, "AE"), (343, "ordfeminine"), (350, "Lslash"),
            (351, "Oslash"), (352, "OE"), (353, "ordmasculine"), (361, "ae"), (365, "dotlessi"), (370, "lslash"),
            (371, "oslash"), (372, "oe"), (373, "germandbls"),
        ];
        foreach ((int octal, string name) in upper)
        {
            table[Convert.ToInt32(octal.ToString(CultureInfo.InvariantCulture), 8)] = GlyphNames.ToText(name);
        }

        return table;
    }

    private static Dictionary<char, byte> BuildInverse(string?[] table)
    {
        var inverse = new Dictionary<char, byte>();
        for (int code = 0; code < table.Length; code++)
        {
            if (table[code] is { Length: 1 } text)
            {
                inverse.TryAdd(text[0], (byte)code);
            }
        }

        return inverse;
    }
}

/// <summary>
/// Glyph names to text, for /Differences (ISO 32000-2 §9.10.2): the Latin names in common use, and
/// the uniXXXX and uXXXX forms. Names not listed are unknown, and text in them is not replaced.
/// </summary>
internal static class GlyphNames
{
    private static readonly Dictionary<string, string> Names = Build();

    public static string? ToText(string name)
    {
        if (Names.TryGetValue(name, out string? text))
        {
            return text;
        }

        // A suffix such as ".sc" or ".alt" names a variant of the same character.
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        if (dot > 0 && Names.TryGetValue(name[..dot], out text))
        {
            return text;
        }

        if (name.StartsWith("uni", StringComparison.Ordinal) && name.Length >= 7 && (name.Length - 3) % 4 == 0)
        {
            var value = new char[(name.Length - 3) / 4];
            for (int i = 0; i < value.Length; i++)
            {
                if (!int.TryParse(name.AsSpan(3 + (i * 4), 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int unit))
                {
                    return null;
                }

                value[i] = (char)unit;
            }

            return new string(value);
        }

        if (name.Length is >= 5 and <= 7 && name[0] == 'u' && int.TryParse(name.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int scalar) && scalar is >= 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF))
        {
            return char.ConvertFromUtf32(scalar);
        }

        return null;
    }

    private static Dictionary<string, string> Build()
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        for (char c = 'A'; c <= 'Z'; c++)
        {
            names[c.ToString()] = c.ToString();
            names[char.ToLowerInvariant(c).ToString()] = char.ToLowerInvariant(c).ToString();
        }

        string[] digits = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];
        for (int i = 0; i < digits.Length; i++)
        {
            names[digits[i]] = ((char)('0' + i)).ToString();
        }

        // ASCII punctuation, 0x20 to 0x7E, in order; letters and digits are added above.
        string[] ascii =
        [
            "space", "exclam", "quotedbl", "numbersign", "dollar", "percent", "ampersand", "quotesingle", "parenleft",
            "parenright", "asterisk", "plus", "comma", "hyphen", "period", "slash",
        ];
        for (int i = 0; i < ascii.Length; i++)
        {
            names[ascii[i]] = ((char)(0x20 + i)).ToString();
        }

        string[] middle = ["colon", "semicolon", "less", "equal", "greater", "question", "at"];
        for (int i = 0; i < middle.Length; i++)
        {
            names[middle[i]] = ((char)(0x3A + i)).ToString();
        }

        string[] brackets = ["bracketleft", "backslash", "bracketright", "asciicircum", "underscore", "grave"];
        for (int i = 0; i < brackets.Length; i++)
        {
            names[brackets[i]] = ((char)(0x5B + i)).ToString();
        }

        string[] braces = ["braceleft", "bar", "braceright", "asciitilde"];
        for (int i = 0; i < braces.Length; i++)
        {
            names[braces[i]] = ((char)(0x7B + i)).ToString();
        }

        // Latin-1, 0xA0 to 0xFF, in order.
        string[] latin1 =
        [
            "nbspace", "exclamdown", "cent", "sterling", "currency", "yen", "brokenbar", "section", "dieresis", "copyright",
            "ordfeminine", "guillemotleft", "logicalnot", "sfthyphen", "registered", "macron", "degree", "plusminus",
            "twosuperior", "threesuperior", "acute", "mu", "paragraph", "periodcentered", "cedilla", "onesuperior",
            "ordmasculine", "guillemotright", "onequarter", "onehalf", "threequarters", "questiondown", "Agrave", "Aacute",
            "Acircumflex", "Atilde", "Adieresis", "Aring", "AE", "Ccedilla", "Egrave", "Eacute", "Ecircumflex", "Edieresis",
            "Igrave", "Iacute", "Icircumflex", "Idieresis", "Eth", "Ntilde", "Ograve", "Oacute", "Ocircumflex", "Otilde",
            "Odieresis", "multiply", "Oslash", "Ugrave", "Uacute", "Ucircumflex", "Udieresis", "Yacute", "Thorn",
            "germandbls", "agrave", "aacute", "acircumflex", "atilde", "adieresis", "aring", "ae", "ccedilla", "egrave",
            "eacute", "ecircumflex", "edieresis", "igrave", "iacute", "icircumflex", "idieresis", "eth", "ntilde", "ograve",
            "oacute", "ocircumflex", "otilde", "odieresis", "divide", "oslash", "ugrave", "uacute", "ucircumflex",
            "udieresis", "yacute", "thorn", "ydieresis",
        ];
        for (int i = 0; i < latin1.Length; i++)
        {
            names[latin1[i]] = ((char)(0xA0 + i)).ToString();
        }

        (string Name, string Text)[] more =
        [
            ("quoteleft", "‘"), ("quoteright", "’"), ("quotedblleft", "“"), ("quotedblright", "”"),
            ("quotesinglbase", "‚"), ("quotedblbase", "„"), ("guilsinglleft", "‹"), ("guilsinglright", "›"),
            ("endash", "–"), ("emdash", "—"), ("bullet", "•"), ("ellipsis", "…"), ("dagger", "†"),
            ("daggerdbl", "‡"), ("perthousand", "‰"), ("trademark", "™"), ("Euro", "€"), ("florin", "ƒ"),
            ("circumflex", "ˆ"), ("tilde", "˜"), ("Scaron", "Š"), ("scaron", "š"), ("Zcaron", "Ž"),
            ("zcaron", "ž"), ("OE", "Œ"), ("oe", "œ"), ("Ydieresis", "Ÿ"), ("fraction", "⁄"),
            ("dotlessi", "ı"), ("Lslash", "Ł"), ("lslash", "ł"), ("breve", "˘"), ("dotaccent", "˙"),
            ("ring", "˚"), ("ogonek", "˛"), ("caron", "ˇ"), ("hungarumlaut", "˝"), ("minus", "−"),
            ("fi", "fi"), ("fl", "fl"), ("ff", "ff"), ("ffi", "ffi"), ("ffl", "ffl"), ("Delta", "∆"), ("Omega", "Ω"),
            ("mu1", "µ"), ("periodcentered", "·"), ("middot", "·"), ("hyphen", "-"),
        ];
        foreach ((string name, string text) in more)
        {
            names[name] = text;
        }

        // In Latin-1 above, 0xA0 is a no-break space and 0xAD a soft hyphen; their common names follow.
        names["space"] = " ";
        return names;
    }
}
