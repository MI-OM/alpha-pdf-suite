using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Remote;

/// <summary>Recognized words on the wire (decisions for review, Q71): [int32 n] then per word [text][int32 line][left][top][right][bottom].</summary>
public static class OcrWire
{
    /// <summary>More words than any page holds; a longer list is refused as malformed.</summary>
    public const int MaxWords = 200_000;

    public static int SizeOf(IReadOnlyList<RecognizedWord> words) => 4 + words.Sum(w => PayloadWriter.SizeOf(w.Text) + 4 + 32);

    public static void Write(ref PayloadWriter writer, IReadOnlyList<RecognizedWord> words)
    {
        writer.WriteInt32(words.Count);
        foreach (RecognizedWord word in words)
        {
            writer.WriteString(word.Text);
            writer.WriteInt32(word.Line);
            writer.WriteDouble(word.Left);
            writer.WriteDouble(word.Top);
            writer.WriteDouble(word.Right);
            writer.WriteDouble(word.Bottom);
        }
    }

    public static IReadOnlyList<RecognizedWord> Read(ref PayloadReader reader)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > MaxWords)
        {
            throw new InvalidDataException("Too many recognized words.");
        }

        var words = new List<RecognizedWord>(count);
        for (int i = 0; i < count; i++)
        {
            string text = reader.ReadString() ?? string.Empty;
            int line = reader.ReadInt32();
            double left = reader.ReadDouble(), top = reader.ReadDouble(), right = reader.ReadDouble(), bottom = reader.ReadDouble();
            if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(right) || !double.IsFinite(bottom))
            {
                throw new InvalidDataException("A recognized word's box is not a number.");
            }

            words.Add(new RecognizedWord(text, line, left, top, right, bottom));
        }

        return words;
    }
}
