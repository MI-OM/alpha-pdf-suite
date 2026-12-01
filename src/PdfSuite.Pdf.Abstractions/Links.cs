namespace PdfSuite.Pdf.Abstractions;

/// <summary>What a link in a document does, as far as this app is concerned (decisions for review, Q35).</summary>
public enum LinkKind
{
    /// <summary>Goes to a page of this document.</summary>
    GoTo,

    /// <summary>Has an address (a URI action): opened only if <see cref="LinkAddress.Openable"/> allows it, and only after asking.</summary>
    Address,

    /// <summary>Anything else: another file, a program, a script, a named action. Never followed.</summary>
    Other,
}

/// <summary>
/// A link on a page.
/// - <paramref name="Bounds"/> is where it is on the page as shown.
/// - For <see cref="LinkKind.GoTo"/>, <paramref name="TargetPage"/> and, when the link gives one,
///   <paramref name="TargetTop"/>, the point on that page as shown, in points from its top.
/// - For <see cref="LinkKind.Address"/>, <paramref name="Address"/>, as the document has it. It is
///   untrusted text: never opened without <see cref="LinkAddress.Openable"/>.
/// </summary>
public sealed record PageLink(PageRect Bounds, LinkKind Kind, int? TargetPage, double? TargetTop, string Address)
{
    /// <summary>Links read on one page at most.</summary>
    public const int MaxPerPage = 1_000;
}

/// <summary>
/// Which addresses a link may open, and how they are shown before the reader agrees (decisions for
/// review, Q35). Only web pages (http, https) and email (mailto) are opened, in the reader's own
/// browser or mail program, after they confirm. Addresses that could open a file or run something
/// (file:, javascript:, data:, and every other scheme), or that hide their real website behind a user
/// name ("https://bank.example@other.example"), are not opened.
/// </summary>
public static class LinkAddress
{
    /// <summary>The longest address considered, in characters.</summary>
    public const int MaxLength = 2_048;

    /// <summary>The address as it will be opened, or null if this app does not open it.</summary>
    public static Uri? Openable(string address)
    {
        string trimmed = address.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxLength || trimmed.Any(char.IsControl)
            || !Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        return uri.Scheme switch
        {
            "http" or "https" when uri.Host.Length > 0 && uri.UserInfo.Length == 0 => uri,
            "mailto" when uri.UserInfo.Length > 0 || uri.AbsoluteUri.Length > "mailto:".Length => uri,
            _ => null,
        };
    }

    /// <summary>
    /// The address as the reader is shown it, and as it is opened: ASCII only, an international
    /// website name in its ASCII form (punycode) and other characters escaped, so no letter can pass
    /// for another.
    /// </summary>
    public static string Shown(Uri uri) => uri.Scheme == "mailto"
        ? uri.AbsoluteUri
        : $"{uri.Scheme}://{uri.IdnHost}{(uri.IsDefaultPort ? string.Empty : ":" + uri.Port)}{uri.PathAndQuery}{uri.Fragment}";

    /// <summary>Where the address goes, said on its own: the website's name, or the email address.</summary>
    public static string Destination(Uri uri) => uri.Scheme == "mailto"
        ? Uri.UnescapeDataString(uri.AbsoluteUri["mailto:".Length..].Split('?')[0])
        : uri.IdnHost;
}
