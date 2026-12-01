namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// The details a reader can edit in Document Properties (roadmap Milestone 3: "edit document
/// metadata"). An empty value means the document has none, and removes it.
/// </summary>
public sealed record DocumentDetails(string Title = "", string Author = "", string Subject = "", string Keywords = "")
{
    /// <summary>The longest value accepted for one detail, in characters.</summary>
    public const int MaxLength = 4_000;

    /// <summary>The details a document has now, as Document Properties read them.</summary>
    public static DocumentDetails From(DocumentInfo info) => new(Get(info, "Title"), Get(info, "Author"), Get(info, "Subject"), Get(info, "Keywords"));

    /// <summary>The same details with surrounding white space removed and each cut to <see cref="MaxLength"/>.</summary>
    public DocumentDetails Normalized() => new(Clean(Title), Clean(Author), Clean(Subject), Clean(Keywords));

    private static string Get(DocumentInfo info, string key) => info.Metadata.TryGetValue(key, out string? value) ? value : string.Empty;

    private static string Clean(string value)
    {
        string trimmed = value.Trim();
        return trimmed.Length <= MaxLength ? trimmed : trimmed[..MaxLength];
    }
}

/// <summary>
/// The document's permissions do not allow changing it (ISO 32000-1 Table 22, bit 4: changes other
/// than comments, form filling and page assembly), and its owner password was not given.
/// </summary>
public sealed class DocumentChangeNotAllowedException()
    : Exception("This document's permissions do not allow changing it.");

/// <summary>
/// The document's XMP metadata could not be read, so its details were not changed: changing the
/// document information alone would leave the two disagreeing. The message never quotes the document.
/// </summary>
public sealed class UnreadableMetadataException(string message, Exception? inner = null) : Exception(message, inner);
