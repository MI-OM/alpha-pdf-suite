namespace PdfSuite.Pdf.Abstractions;

/// <summary>One file a split makes: pages <see cref="First"/> to <see cref="Last"/> (from 0), and the bookmark that starts it, if any.</summary>
public readonly record struct SplitPart(int First, int Last, string? Title = null)
{
    public int PageCount => Last - First + 1;
}

/// <summary>
/// How Split PDF divides a document and names the files it makes (copy rules §8; decisions for
/// review, Q28). Independent of the UI and the engines, so it is tested on its own.
/// </summary>
public static class SplitPlan
{
    /// <summary>The longest file name made, in characters, before ".pdf".</summary>
    public const int MaxNameLength = 120;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Parts of <paramref name="size"/> pages each; the last may be shorter.</summary>
    public static IReadOnlyList<SplitPart> EveryN(int pageCount, int size)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageCount, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        var parts = new List<SplitPart>();
        for (int first = 0; first < pageCount; first += size)
        {
            parts.Add(new SplitPart(first, Math.Min(pageCount, first + size) - 1));
        }

        return parts;
    }

    /// <summary>
    /// A part for each top-level bookmark, from its page up to the next one's. Pages before the first
    /// bookmark make a part of their own. Bookmarks that go nowhere, or to a page another bookmark
    /// already starts, add no part; the first one's title is kept.
    /// </summary>
    public static IReadOnlyList<SplitPart> ByBookmarks(int pageCount, IReadOnlyList<OutlineItem> outline)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageCount, 1);
        var starts = new SortedDictionary<int, string>();
        foreach (OutlineItem item in outline)
        {
            if (item.PageIndex is int page && page >= 0 && page < pageCount && !starts.ContainsKey(page))
            {
                starts[page] = item.Title;
            }
        }

        var parts = new List<SplitPart>();
        int[] pages = [.. starts.Keys];
        if (pages.Length == 0 || pages[0] > 0)
        {
            parts.Add(new SplitPart(0, (pages.Length == 0 ? pageCount : pages[0]) - 1));
        }

        for (int i = 0; i < pages.Length; i++)
        {
            int last = i + 1 < pages.Length ? pages[i + 1] - 1 : pageCount - 1;
            parts.Add(new SplitPart(pages[i], last, starts[pages[i]]));
        }

        return parts;
    }

    /// <summary>
    /// A part's file name, without ".pdf": "Report (pages 1-10)", "Report (page 3)", or with a
    /// bookmark "Report - Chapter 2". Characters Windows, macOS or Linux would refuse are replaced.
    /// </summary>
    public static string PartName(string documentStem, SplitPart part)
    {
        string stem = string.IsNullOrWhiteSpace(documentStem) ? "Document" : documentStem.Trim();
        // A title with no letter or digit in it, such as "///", names nothing; the pages do instead.
        string name = part.Title is { } title && SafeFileName(title).Any(char.IsLetterOrDigit)
            ? $"{stem} - {title}"
            : part.PageCount == 1 ? $"{stem} (page {part.First + 1})" : $"{stem} (pages {part.First + 1}-{part.Last + 1})";
        return SafeFileName(name);
    }

    /// <summary>
    /// Text made safe as a file name on every OS the app runs on: no path separators, wildcards,
    /// control characters or trailing dots and spaces, not a reserved Windows device name, and at
    /// most <see cref="MaxNameLength"/> characters. Empty if nothing usable is left.
    /// </summary>
    public static string SafeFileName(string text)
    {
        var safe = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            safe.Append(char.IsControl(c) || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' ? '_' : c);
        }

        string name = safe.ToString().Trim();
        if (name.Length > MaxNameLength)
        {
            name = name[..MaxNameLength];
        }

        name = name.TrimEnd('.', ' ');
        string device = name.Split('.')[0];
        return ReservedNames.Contains(device) ? "_" + name : name;
    }

    /// <summary>
    /// "name.pdf" in the folder, or if that exists "name (2).pdf", "name (3).pdf" and so on: a split
    /// never replaces a file that is already there.
    /// </summary>
    public static string FreePath(string folder, string name, Func<string, bool> exists, string extension = ".pdf")
    {
        string path = Path.Combine(folder, name + extension);
        for (int n = 2; exists(path); n++)
        {
            path = Path.Combine(folder, $"{name} ({n}){extension}");
        }

        return path;
    }
}
