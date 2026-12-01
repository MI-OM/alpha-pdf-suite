namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// A file attached to a document (decisions for review, Q37): in its embedded files, or in a file
/// attachment comment on a page. It can be saved, never opened.
/// - <paramref name="Index"/> identifies it to ask for its data: its place in the document's list.
/// - <paramref name="Name"/> and <paramref name="Description"/> come from the document: untrusted
///   text, shown but never used as a path without being made safe (<see cref="AttachmentName"/>).
/// - <paramref name="Size"/> is what the document says, if it says; the data may differ.
/// - <paramref name="PageIndex"/> is the page of the comment it is in, or null for the document's own.
/// </summary>
public sealed record AttachedFile(int Index, string Name, string Description, long? Size, int? PageIndex)
{
    /// <summary>The largest attachment saved, in bytes.</summary>
    public const long MaxSize = 256L * 1024 * 1024;

    /// <summary>Attachments listed at most.</summary>
    public const int MaxListed = 10_000;
}

/// <summary>Making an attachment's name, which the document chose, safe to offer as a file name.</summary>
public static class AttachmentName
{
    // Kinds of file Windows runs, or that run code when opened (Microsoft's list of file types
    // blocked in Outlook, in part, and macro-enabled Office files).
    private static readonly HashSet<string> Runnable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".pif", ".msi", ".msp", ".msix", ".appx", ".appinstaller", ".application", ".bat", ".cmd",
        ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".lnk", ".url", ".dll", ".cpl", ".msc",
        ".jar", ".reg", ".inf", ".scf", ".iso", ".img", ".vhd", ".vhdx", ".docm", ".dotm", ".xlsm", ".xltm", ".xlam",
        ".pptm", ".potm", ".ppam", ".sldm", ".chm", ".py", ".pyw", ".sh", ".settingcontent-ms",
    };

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// A file name to suggest: the last part of the document's name, without characters Windows does
    /// not allow or that could hide the real extension, at most 120 characters, never a reserved
    /// device name; "attachment" if nothing is left.
    /// </summary>
    public static string Safe(string name)
    {
        string last = name.Replace('\\', '/').Split('/').LastOrDefault(p => p.Trim().Length > 0) ?? string.Empty;
        char[] invalid = ['<', '>', ':', '"', '|', '?', '*'];
        var kept = new string([.. last.Where(c => !char.IsControl(c) && !invalid.Contains(c) && !IsFormat(c))]).Trim().TrimEnd('.', ' ');
        if (kept.Length > 120)
        {
            string extension = Path.GetExtension(kept);
            kept = extension.Length is > 0 and <= 20 ? kept[..(120 - extension.Length)] + extension : kept[..120];
        }

        string stem = kept.Split('.')[0];
        if (kept.Length == 0 || kept.All(c => c == '.') || Reserved.Contains(stem))
        {
            return "attachment" + (kept.Length > 0 && !kept.All(c => c == '.') ? "-" + kept : string.Empty);
        }

        return kept;
    }

    /// <summary>Whether a file of this name is a program or script, or runs code when opened.</summary>
    public static bool IsRunnable(string name) => Runnable.Contains(Path.GetExtension(Safe(name)));

    // Unicode format characters, such as right-to-left override, can make "invoice‮fdp.exe" read as
    // "invoiceexe.pdf".
    private static bool IsFormat(char c) => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format;
}
