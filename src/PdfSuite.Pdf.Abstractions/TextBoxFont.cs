using System.Text;

namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// The font text boxes are written in: Helvetica, a standard font every PDF viewer has
/// (ISO 32000-2 §9.6.2.2), with WinAnsiEncoding, which is Windows code page 1252 (Annex D). It draws
/// the letters of Western European languages; other characters cannot be drawn in it, and text
/// holding them is refused, never drawn wrong (decisions for review, Q33).
/// - The characters and their codes come from .NET's code page 1252; the widths from the rendering
///   engine (PDFium), in thousandths of an em, given to the constructor in <see cref="Characters"/>' order.
/// </summary>
public sealed class TextBoxFont
{
    public const string BaseFont = "Helvetica";
    public const string BoldFont = "Helvetica-Bold";

    /// <summary>Typed signatures (Q56).</summary>
    public const string ScriptFont = "Times-Italic";
    public const int FirstCode = 32;
    public const int LastCode = 255;

    // Code page 1252 without global registration; it is part of .NET.
    private static readonly Encoding WinAnsi = CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
        ?? throw new InvalidOperationException("Code page 1252 is not available.");

    // Each code's character, or none for the codes the encoding leaves out.
    private static readonly char?[] ByCode = [.. Enumerable.Range(FirstCode, LastCode - FirstCode + 1).Select(CharacterOf)];
    private static readonly Dictionary<char, byte> Codes = ByCode
        .Select((c, i) => (c, Code: (byte)(i + FirstCode)))
        .Where(t => t.c is not null)
        .ToDictionary(t => t.c!.Value, t => t.Code);

    private readonly double[] _widths = new double[LastCode - FirstCode + 1];

    /// <param name="widths">Each of <see cref="Characters"/>' widths, in thousandths of an em, in the same order.</param>
    /// <param name="name">The standard font's name: <see cref="BaseFont"/> or <see cref="BoldFont"/>.</param>
    public TextBoxFont(IReadOnlyList<double> widths, string name = BaseFont)
    {
        Name = name is BaseFont or BoldFont or ScriptFont ? name : throw new ArgumentException($"{name} is not a font text is drawn in here.", nameof(name));
        if (widths.Count != Characters.Count || widths.Any(w => !double.IsFinite(w) || w < 0 || w > 2000))
        {
            throw new ArgumentException($"A width is needed for each of the font's {Characters.Count} characters.", nameof(widths));
        }

        for (int i = 0; i < Characters.Count; i++)
        {
            _widths[Codes[(char)Characters[i]] - FirstCode] = widths[i];
        }
    }

    /// <summary>The standard font's name, as its /BaseFont.</summary>
    public string Name { get; }

    /// <summary>The Unicode code points the font draws, in the order of their codes.</summary>
    public static IReadOnlyList<int> Characters { get; } = [.. ByCode.Where(c => c is not null).Select(c => (int)c!.Value)];

    /// <summary>The width of a code, in thousandths of an em; 0 for a code with no character.</summary>
    public double WidthOf(byte code) => code < FirstCode ? 0 : _widths[code - FirstCode];

    /// <summary>
    /// Text as a text box holds it: Windows and old Mac line ends become line feeds, tabs become
    /// spaces, and spaces at the ends of lines are kept.
    /// </summary>
    public static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace('\t', ' ');

    /// <summary>The characters of <paramref name="text"/> the font cannot draw, each once, in order.</summary>
    public static IReadOnlyList<string> Unsupported(string text)
    {
        var found = new List<string>();
        string normalized = Normalize(text);
        for (int i = 0; i < normalized.Length; i++)
        {
            string character = char.IsSurrogatePair(normalized, i) ? normalized.Substring(i++, 2) : normalized[i].ToString();
            if (character != "\n" && (character.Length > 1 || !Codes.ContainsKey(character[0])) && !found.Contains(character))
            {
                found.Add(character);
            }
        }

        return found;
    }

    /// <summary>A line's codes; throws if it holds a character the font cannot draw, or a line feed.</summary>
    public static byte[] Encode(string line)
    {
        var codes = new byte[line.Length];
        for (int i = 0; i < line.Length; i++)
        {
            codes[i] = Codes.TryGetValue(line[i], out byte code)
                ? code
                : throw new ArgumentException($"A text box cannot draw the character U+{(int)line[i]:X4}.", nameof(line));
        }

        return codes;
    }

    /// <summary>How wide a line is at a font size, in points.</summary>
    public double Measure(string line, double size) => Encode(line).Sum(c => WidthOf(c)) * size / 1000;

    /// <summary>
    /// Text broken into lines no wider than <paramref name="width"/> at a font size: at line feeds, then
    /// between words, and within a word only when it is wider than a line by itself.
    /// </summary>
    public IReadOnlyList<string> Wrap(string text, double size, double width)
    {
        var lines = new List<string>();
        foreach (string paragraph in Normalize(text).Split('\n'))
        {
            string line = string.Empty;
            foreach (string word in paragraph.Split(' '))
            {
                string candidate = line.Length == 0 ? word : line + " " + word;
                if (Measure(candidate, size) <= width)
                {
                    line = candidate;
                    continue;
                }

                if (line.Length > 0)
                {
                    lines.Add(line);
                }

                // A word wider than a line is broken where it reaches the edge.
                line = word;
                while (line.Length > 1 && Measure(line, size) > width)
                {
                    int fits = 1;
                    while (fits < line.Length && Measure(line[..(fits + 1)], size) <= width)
                    {
                        fits++;
                    }

                    lines.Add(line[..fits]);
                    line = line[fits..];
                }
            }

            lines.Add(line);
        }

        return lines;
    }

    private static char? CharacterOf(int code)
    {
        try
        {
            string decoded = WinAnsi.GetString([(byte)code]);
            return decoded.Length == 1 && !char.IsControl(decoded[0]) ? decoded[0] : null;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}
