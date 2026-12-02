using System.Globalization;
using System.Text;

namespace PdfSuite.Pdf.Redaction;

internal enum OperandKind
{
    Number,
    String,
    Name,
    Array,
    Other,
}

/// <summary>An operand in a content stream or CMap, with the bytes it spans.</summary>
internal sealed class Operand
{
    public required OperandKind Kind { get; init; }

    public required int Start { get; init; }

    public required int End { get; init; }

    public double Number { get; init; }

    /// <summary>A string's bytes, escapes undone.</summary>
    public byte[] Bytes { get; init; } = [];

    /// <summary>A name as written, without its slash (escapes such as #20 kept).</summary>
    public string Name { get; init; } = string.Empty;

    public IReadOnlyList<Operand> Items { get; init; } = [];
}

/// <summary>An operator with its operands, and the bytes from the first operand to the operator's end.</summary>
internal sealed record Operation(string Operator, IReadOnlyList<Operand> Operands, int Start, int End);

/// <summary>
/// Splits a content stream (or a CMap, which has the same syntax) into operations (ISO 32000-2 §7.8.2).
/// Strings keep their bytes and every operand where it was, so one operation can be rewritten and the
/// rest left byte for byte. Hostile input is bounded: arrays and dictionaries nest at most
/// <see cref="MaxDepth"/> deep, and an inline image's data is skipped as the redaction checks do.
/// </summary>
internal static class ContentParser
{
    private const int MaxDepth = 32;

    public static List<Operation> Parse(ReadOnlySpan<byte> content)
    {
        var operations = new List<Operation>();
        var operands = new List<Operand>();
        int i = 0;
        while (true)
        {
            i = SkipSpace(content, i);
            if (i >= content.Length)
            {
                break;
            }

            if (ReadOperand(content, ref i, 0) is Operand operand)
            {
                operands.Add(operand);
                continue;
            }

            byte b = content[i];
            if (!IsRegular(b))
            {
                // A stray delimiter such as ']' or ')': skipped, as readers do.
                i++;
                continue;
            }

            int start = i;
            while (i < content.Length && IsRegular(content[i]))
            {
                i++;
            }

            string word = Encoding.Latin1.GetString(content[start..i]);
            if (word is "true" or "false" or "null")
            {
                operands.Add(new Operand { Kind = OperandKind.Other, Start = start, End = i });
                continue;
            }

            int first = operands.Count > 0 ? operands[0].Start : start;
            if (word == "BI")
            {
                i = ContentStrings.SkipInlineImage(content, i);
                operations.Add(new Operation(word, [], first, i));
            }
            else
            {
                operations.Add(new Operation(word, [.. operands], first, i));
            }

            operands.Clear();
        }

        return operations;
    }

    // An operand starting at i, or null when i starts an operator (or a stray delimiter).
    private static Operand? ReadOperand(ReadOnlySpan<byte> content, ref int i, int depth)
    {
        int start = i;
        byte b = content[i];
        if (b == '(')
        {
            var bytes = new List<byte>();
            i = ContentStrings.ReadLiteral(content, i + 1, bytes);
            return new Operand { Kind = OperandKind.String, Start = start, End = i, Bytes = [.. bytes] };
        }

        if (b == '<' && i + 1 < content.Length && content[i + 1] == '<')
        {
            i = SkipDictionary(content, i + 2, depth + 1);
            return new Operand { Kind = OperandKind.Other, Start = start, End = i };
        }

        if (b == '<')
        {
            var bytes = new List<byte>();
            i = Math.Min(ContentStrings.ReadHex(content, i + 1, bytes), content.Length);
            return new Operand { Kind = OperandKind.String, Start = start, End = i, Bytes = [.. bytes] };
        }

        if (b == '/')
        {
            i++;
            while (i < content.Length && IsRegular(content[i]))
            {
                i++;
            }

            return new Operand { Kind = OperandKind.Name, Start = start, End = i, Name = Encoding.Latin1.GetString(content[(start + 1)..i]) };
        }

        if (b == '[')
        {
            i++;
            var items = new List<Operand>();
            while (true)
            {
                i = SkipSpace(content, i);
                if (i >= content.Length)
                {
                    break;
                }

                if (content[i] == ']')
                {
                    i++;
                    break;
                }

                if (depth < MaxDepth && ReadOperand(content, ref i, depth + 1) is Operand item)
                {
                    items.Add(item);
                }
                else
                {
                    // An operator or delimiter inside an array: kept as an unknown item.
                    int itemStart = i;
                    i++;
                    while (i < content.Length && IsRegular(content[i]))
                    {
                        i++;
                    }

                    items.Add(new Operand { Kind = OperandKind.Other, Start = itemStart, End = i });
                }
            }

            return new Operand { Kind = OperandKind.Array, Start = start, End = i, Items = items };
        }

        if (b is (byte)'+' or (byte)'-' or (byte)'.' or (>= (byte)'0' and <= (byte)'9'))
        {
            int end = i;
            while (end < content.Length && IsRegular(content[end]))
            {
                end++;
            }

            if (double.TryParse(content[i..end], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value))
            {
                i = end;
                return new Operand { Kind = OperandKind.Number, Start = start, End = end, Number = value };
            }
        }

        return null;
    }

    // Skips a dictionary's contents, nested dictionaries and strings included. Returns the index after ">>".
    private static int SkipDictionary(ReadOnlySpan<byte> content, int i, int depth)
    {
        while (i < content.Length)
        {
            byte b = content[i];
            if (b == '>' && i + 1 < content.Length && content[i + 1] == '>')
            {
                return i + 2;
            }

            if (b == '<' && i + 1 < content.Length && content[i + 1] == '<')
            {
                i = depth < MaxDepth ? SkipDictionary(content, i + 2, depth + 1) : i + 2;
            }
            else if (b == '(')
            {
                i = ContentStrings.ReadLiteral(content, i + 1, []);
            }
            else if (b == '<')
            {
                i = ContentStrings.ReadHex(content, i + 1, []);
            }
            else if (b == '%')
            {
                i = SkipComment(content, i);
            }
            else
            {
                i++;
            }
        }

        return content.Length;
    }

    private static int SkipSpace(ReadOnlySpan<byte> content, int i)
    {
        while (i < content.Length)
        {
            if (content[i] == '%')
            {
                i = SkipComment(content, i);
            }
            else if (ContentStrings.IsWhitespace(content[i]))
            {
                i++;
            }
            else
            {
                break;
            }
        }

        return i;
    }

    private static int SkipComment(ReadOnlySpan<byte> content, int i)
    {
        while (i < content.Length && content[i] is not ((byte)'\r' or (byte)'\n'))
        {
            i++;
        }

        return i;
    }

    private static bool IsRegular(byte b) =>
        !ContentStrings.IsWhitespace(b) && b is not ((byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%');
}
