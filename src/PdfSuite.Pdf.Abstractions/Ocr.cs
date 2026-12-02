namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// A word found by text recognition (decisions for review, Q71): its text, the number of its line on
/// the page, in reading order, and its box: in the picture's pixels as the recognizer gives it, or
/// in points from the top left of the page as shown.
/// </summary>
public sealed record RecognizedWord(string Text, int Line, double Left, double Top, double Right, double Bottom);

/// <summary>The words recognized on one page, in points on the page as shown.</summary>
public sealed record PageWords(int PageIndex, IReadOnlyList<RecognizedWord> Words);

/// <summary>A page's recognized words and the language they were read in, such as "en-US".</summary>
public sealed record RecognizedPage(IReadOnlyList<RecognizedWord> Words, string Language);

/// <summary>Text recognition is not available: not Windows 10 or later, or no recognizer for the language.</summary>
public sealed class OcrUnavailableException(string message) : Exception(message);

/// <summary>Settings for text recognition.</summary>
public static class OcrSettings
{
    /// <summary>Pages are drawn for the recognizer at this many pixels an inch, or less if Windows' limit needs.</summary>
    public const double PixelsPerInch = 300;
}
