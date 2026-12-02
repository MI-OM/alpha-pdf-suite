namespace PdfSuite.Pdf.Abstractions;

/// <summary>A word of a document being compared: its text, page and box in points on the page as shown.</summary>
public sealed record ComparedWord(string Text, int Page, PageRect Box);

/// <summary>What happened to some words between the older document and this one.</summary>
public enum ChangeKind
{
    Added,
    Removed,
    Changed,
}

/// <summary>
/// One difference (decisions for review, Q72): the words as they were (<see cref="Before"/>) and as
/// they are (<see cref="After"/>), either of which may be empty, and where to find the change in
/// each document: the first changed word, or for words that are gone, the word next to where they
/// were (<see cref="AnchorAfter"/>, with <see cref="AnchorIsBefore"/> when it is the word before).
/// </summary>
public sealed record DocumentChange(
    ChangeKind Kind,
    IReadOnlyList<ComparedWord> Before,
    IReadOnlyList<ComparedWord> After,
    ComparedWord? AnchorBefore,
    ComparedWord? AnchorAfter,
    bool AnchorIsBefore)
{
    /// <summary>The page in this document to show the change on.</summary>
    public int? PageAfter => After.Count > 0 ? After[0].Page : AnchorAfter?.Page;

    /// <summary>The page in the older document the change was on.</summary>
    public int? PageBefore => Before.Count > 0 ? Before[0].Page : AnchorBefore?.Page;

    public string BeforeText => Join(Before);

    public string AfterText => Join(After);

    private static string Join(IReadOnlyList<ComparedWord> words) => string.Join(' ', words.Select(w => w.Text));
}

/// <summary>Two documents' texts too different to compare word by word within the effort allowed.</summary>
public sealed class DocumentsTooDifferentException() : Exception("The documents are too different to compare word by word.");

/// <summary>
/// Compares two documents' words (decisions for review, Q72): lines first, then the words of each
/// run of lines that differ, each with Myers' shortest edit script, so a paragraph that was
/// re-wrapped shows only the words that changed. Words are compared exactly, case and punctuation
/// included; spacing and line breaks are not differences.
/// </summary>
public static class DocumentComparison
{
    /// <summary>The most edits looked for in one comparison, which bounds time and memory.</summary>
    public const int MaxEdits = 3000;

    /// <summary>A page's words, in reading order, line by line: runs of characters between spaces and line breaks, each with the box round its characters.</summary>
    public static IReadOnlyList<IReadOnlyList<ComparedWord>> Lines(int page, PageCharacters characters)
    {
        var lines = new List<IReadOnlyList<ComparedWord>>();
        var line = new List<ComparedWord>();
        int start = -1;
        for (int i = 0; i <= characters.Count; i++)
        {
            char c = i < characters.Count ? characters.Text[i] : '\n';
            bool breakLine = c is '\n' or '\r';
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                if (start >= 0)
                {
                    line.Add(Word(page, characters, start, i));
                    start = -1;
                }

                if (breakLine && line.Count > 0)
                {
                    lines.Add(line);
                    line = [];
                }
            }
            else if (start < 0)
            {
                start = i;
            }
        }

        return lines;
    }

    private static ComparedWord Word(int page, PageCharacters characters, int start, int end)
    {
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        for (int i = start; i < end && i < characters.Boxes.Count; i++)
        {
            PageRect box = characters.Boxes[i];
            if (box.Right > box.Left || box.Bottom > box.Top)
            {
                left = Math.Min(left, box.Left);
                top = Math.Min(top, box.Top);
                right = Math.Max(right, box.Right);
                bottom = Math.Max(bottom, box.Bottom);
            }
        }

        PageRect bounds = left <= right ? new PageRect(left, top, right, bottom) : default;
        return new ComparedWord(characters.Text[start..end], page, bounds);
    }

    /// <exception cref="DocumentsTooDifferentException">More than <see cref="MaxEdits"/> lines or words differ in one place.</exception>
    public static IReadOnlyList<DocumentChange> Compare(IReadOnlyList<IReadOnlyList<ComparedWord>> before, IReadOnlyList<IReadOnlyList<ComparedWord>> after)
    {
        string[] a = [.. before.Select(Key)], b = [.. after.Select(Key)];
        IReadOnlyList<(int A, int B)> lineMatches = Matches(a, b);
        var changes = new List<DocumentChange>();
        int ai = 0, bi = 0;
        foreach (var (ma, mb) in lineMatches.Append((a.Length, b.Length)))
        {
            if (ma > ai || mb > bi)
            {
                List<ComparedWord> wa = [.. before.Skip(ai).Take(ma - ai).SelectMany(l => l)];
                List<ComparedWord> wb = [.. after.Skip(bi).Take(mb - bi).SelectMany(l => l)];
                ComparedWord? nextA = ma < before.Count ? before[ma][0] : null, previousA = ai > 0 ? before[ai - 1][^1] : null;
                ComparedWord? nextB = mb < after.Count ? after[mb][0] : null, previousB = bi > 0 ? after[bi - 1][^1] : null;
                changes.AddRange(WordChanges(wa, wb, previousA, nextA, previousB, nextB));
            }

            ai = ma + 1;
            bi = mb + 1;
        }

        return changes;
    }

    private static string Key(IReadOnlyList<ComparedWord> line) => string.Join(' ', line.Select(w => w.Text));

    // The changes within a run of differing lines, word by word.
    private static IEnumerable<DocumentChange> WordChanges(List<ComparedWord> a, List<ComparedWord> b, ComparedWord? previousA, ComparedWord? nextA, ComparedWord? previousB, ComparedWord? nextB)
    {
        IReadOnlyList<(int A, int B)> matches = Matches([.. a.Select(w => w.Text)], [.. b.Select(w => w.Text)]);
        int ai = 0, bi = 0;
        foreach (var (ma, mb) in matches.Append((a.Count, b.Count)))
        {
            if (ma > ai || mb > bi)
            {
                List<ComparedWord> removed = a.GetRange(ai, ma - ai), added = b.GetRange(bi, mb - bi);
                ChangeKind kind = removed.Count == 0 ? ChangeKind.Added : added.Count == 0 ? ChangeKind.Removed : ChangeKind.Changed;

                // Where words are gone, the word after them marks the place, or the one before at the end.
                ComparedWord? afterNext = mb < b.Count ? b[mb] : nextB, afterPrevious = bi > 0 ? b[bi - 1] : previousB;
                ComparedWord? beforeNext = ma < a.Count ? a[ma] : nextA, beforePrevious = ai > 0 ? a[ai - 1] : previousA;
                bool anchorIsBefore = afterNext is null;
                yield return new DocumentChange(kind, removed, added, beforeNext ?? beforePrevious, afterNext ?? afterPrevious, anchorIsBefore);
            }

            ai = ma + 1;
            bi = mb + 1;
        }
    }

    /// <summary>The pairs of equal items, in order, that a shortest edit script keeps (Myers, 1986).</summary>
    public static IReadOnlyList<(int A, int B)> Matches(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        // Common ends first: most of two versions is usually the same.
        int prefix = 0;
        while (prefix < a.Count && prefix < b.Count && string.Equals(a[prefix], b[prefix], StringComparison.Ordinal))
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < a.Count - prefix && suffix < b.Count - prefix && string.Equals(a[a.Count - 1 - suffix], b[b.Count - 1 - suffix], StringComparison.Ordinal))
        {
            suffix++;
        }

        var matches = new List<(int, int)>(prefix + suffix);
        for (int i = 0; i < prefix; i++)
        {
            matches.Add((i, i));
        }

        int n = a.Count - prefix - suffix, m = b.Count - prefix - suffix;
        if (n > 0 && m > 0)
        {
            matches.AddRange(Middle(a, b, prefix, n, m));
        }

        for (int i = suffix; i > 0; i--)
        {
            matches.Add((a.Count - i, b.Count - i));
        }

        return matches;
    }

    // Myers' greedy algorithm over a[offset..offset+n) and b[offset..offset+m). Each round keeps the
    // furthest point reached on each diagonal; the rounds' starting points are kept, for the
    // diagonals they can reach, to walk the path back.
    private static List<(int, int)> Middle(IReadOnlyList<string> a, IReadOnlyList<string> b, int offset, int n, int m)
    {
        int max = Math.Min(n + m, MaxEdits);
        int centre = max + 1;
        int[] v = new int[(2 * max) + 3];
        var trace = new List<int[]>();
        bool done = false;
        for (int d = 0; d <= max && !done; d++)
        {
            // Diagonals -(d+1)..d+1, at index k + d + 1.
            trace.Add(v.AsSpan(centre - d - 1, (2 * d) + 3).ToArray());
            for (int k = -d; k <= d; k += 2)
            {
                int x = k == -d || (k != d && v[centre + k - 1] < v[centre + k + 1]) ? v[centre + k + 1] : v[centre + k - 1] + 1;
                int y = x - k;
                while (x < n && y < m && string.Equals(a[offset + x], b[offset + y], StringComparison.Ordinal))
                {
                    x++;
                    y++;
                }

                v[centre + k] = x;
                if (x >= n && y >= m)
                {
                    done = true;
                    break;
                }
            }
        }

        if (!done)
        {
            throw new DocumentsTooDifferentException();
        }

        var pairs = new List<(int, int)>();
        int px = n, py = m;
        for (int d = trace.Count - 1; d >= 0; d--)
        {
            int[] start = trace[d];
            int k = px - py;
            int previousK = k == -d || (k != d && start[k - 1 + d + 1] < start[k + 1 + d + 1]) ? k + 1 : k - 1;
            int previousX = start[previousK + d + 1], previousY = previousX - previousK;
            while (px > previousX && py > previousY)
            {
                px--;
                py--;
                pairs.Add((offset + px, offset + py));
            }

            px = previousX;
            py = previousY;
        }

        pairs.Reverse();
        return pairs;
    }
}
