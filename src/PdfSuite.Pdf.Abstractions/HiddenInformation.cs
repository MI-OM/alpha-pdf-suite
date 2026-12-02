namespace PdfSuite.Pdf.Abstractions;

/// <summary>What Remove Hidden Information removes (decisions for review, Q43).</summary>
public sealed record HiddenInformation(bool Details, bool Attachments, bool Comments, bool Scripts);

/// <summary>
/// What a document holds of each kind: whether it has details or private data, and how many attached
/// files, comments, and scripts or actions that run or open things.
/// </summary>
public sealed record HiddenFindings(bool Details, int Attachments, int Comments, int Scripts)
{
    public bool Any => Details || Attachments > 0 || Comments > 0 || Scripts > 0;
}
