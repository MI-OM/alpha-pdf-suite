namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// What to replace (decisions for review, Q58): every match of <see cref="Query"/> as Find matches it,
/// or, with <see cref="Page"/> and <see cref="Index"/>, only that match, the Index-th Find finds on that page.
/// </summary>
public sealed record TextReplaceRequest(string Query, string Replacement, bool MatchCase, bool WholeWords, int? Page = null, int? Index = null)
{
    /// <summary>The longest query or replacement taken, in characters.</summary>
    public const int MaxLength = 1000;
}

/// <summary>
/// What a replacement did. <see cref="Replaced"/> counts every match replaced, of which
/// <see cref="WithStandardFont"/> needed a standard font for letters the document's font lacks.
/// <see cref="InHiddenText"/> matches were in text that is not shown, such as a scanned page's
/// recognised text, and were left; <see cref="NotReplaced"/> could not be replaced safely.
/// <see cref="Pdf"/> is null when nothing was replaced.
/// </summary>
public sealed record TextReplaceResult(byte[]? Pdf, int Replaced, int WithStandardFont, int InHiddenText, int NotReplaced, int PastMargin = 0)
{
    public int Found => Replaced + InHiddenText + NotReplaced;
}
