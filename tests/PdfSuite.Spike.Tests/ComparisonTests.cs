using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Spike.Tests;

/// <summary>Comparing two documents (decisions for review, Q72).</summary>
public sealed class ComparisonTests
{
    [Fact]
    public void Matches_AreAsManyAsTheLongestCommonSubsequence()
    {
        var random = new Random(7);
        for (int run = 0; run < 300; run++)
        {
            string[] a = [.. Enumerable.Range(0, random.Next(0, 30)).Select(_ => ((char)('a' + random.Next(4))).ToString())];
            string[] b = [.. Enumerable.Range(0, random.Next(0, 30)).Select(_ => ((char)('a' + random.Next(4))).ToString())];

            IReadOnlyList<(int A, int B)> matches = DocumentComparison.Matches(a, b);

            Assert.Equal(Lcs(a, b), matches.Count);
            for (int i = 0; i < matches.Count; i++)
            {
                Assert.Equal(a[matches[i].A], b[matches[i].B]);
                if (i > 0)
                {
                    Assert.True(matches[i].A > matches[i - 1].A && matches[i].B > matches[i - 1].B);
                }
            }
        }
    }

    [Fact]
    public void AChangedWord_AnAddedPhrase_AndARemovedOne_AreFound()
    {
        var before = Lines(0, "The draft report is due on Friday.", "It covers sales in the north region.", "Please keep it confidential.");
        var after = Lines(0, "The final report is due on Friday.", "It covers sales and returns in the north region.", "Please keep it.");

        IReadOnlyList<DocumentChange> changes = DocumentComparison.Compare(before, after);

        Assert.Equal(3, changes.Count);
        Assert.Equal((ChangeKind.Changed, "draft", "final"), (changes[0].Kind, changes[0].BeforeText, changes[0].AfterText));
        Assert.Equal((ChangeKind.Added, "", "and returns"), (changes[1].Kind, changes[1].BeforeText, changes[1].AfterText));
        Assert.Equal((ChangeKind.Changed, "it confidential.", "it."), (changes[2].Kind, changes[2].BeforeText, changes[2].AfterText));
        Assert.Equal(0, changes[1].PageAfter);
    }

    [Fact]
    public void ARewrappedParagraph_ShowsOnlyTheWordThatChanged()
    {
        var before = Lines(0, "one two three four", "five six seven eight", "nine ten");
        var after = Lines(1, "one two three", "four five SIX seven", "eight nine ten");

        IReadOnlyList<DocumentChange> changes = DocumentComparison.Compare(before, after);

        DocumentChange change = Assert.Single(changes);
        Assert.Equal((ChangeKind.Changed, "six", "SIX"), (change.Kind, change.BeforeText, change.AfterText));
        Assert.Equal(1, change.PageAfter);
        Assert.Equal(0, change.PageBefore);
    }

    [Fact]
    public void RemovedLines_AreAnchoredToTheWordAfterThem()
    {
        var before = Lines(0, "first line", "a line to remove", "last line");
        var after = Lines(0, "first line", "last line");

        DocumentChange change = Assert.Single(DocumentComparison.Compare(before, after));

        Assert.Equal(ChangeKind.Removed, change.Kind);
        Assert.Equal("a line to remove", change.BeforeText);
        Assert.Equal("last", change.AnchorAfter?.Text);
        Assert.False(change.AnchorIsBefore);

        // At the very end, the word before marks the place.
        DocumentChange atEnd = Assert.Single(DocumentComparison.Compare(Lines(0, "keep this", "drop that"), Lines(0, "keep this")));
        Assert.Equal("this", atEnd.AnchorAfter?.Text);
        Assert.True(atEnd.AnchorIsBefore);
    }

    [Fact]
    public void Words_ComeFromCharacters_WithTheirBoxes()
    {
        var characters = new PageCharacters("Hi you\r\nthere", [.. Enumerable.Range(0, 13).Select(i => new PageRect(i * 10, 0, (i * 10) + 8, 12))]);

        IReadOnlyList<IReadOnlyList<ComparedWord>> lines = DocumentComparison.Lines(2, characters);

        Assert.Equal(["Hi you", "there"], lines.Select(l => string.Join(' ', l.Select(w => w.Text))));
        Assert.Equal(new PageRect(30, 0, 58, 12), lines[0][1].Box);
        Assert.Equal(2, lines[1][0].Page);
    }

    [Fact]
    public void IdenticalDocuments_HaveNoChanges_AndVeryDifferentOnesAreRefused()
    {
        var text = Lines(0, [.. Enumerable.Range(0, 500).Select(i => $"line {i} of the same text")]);
        Assert.Empty(DocumentComparison.Compare(text, text));

        var one = Lines(0, [.. Enumerable.Range(0, 4000).Select(i => $"a{i}")]);
        var other = Lines(0, [.. Enumerable.Range(0, 4000).Select(i => $"b{i}")]);
        Assert.Throws<DocumentsTooDifferentException>(() => DocumentComparison.Compare(one, other));
    }

    private static List<IReadOnlyList<ComparedWord>> Lines(int page, params string[] lines) =>
        [.. lines.Select((line, l) => (IReadOnlyList<ComparedWord>)[.. line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select((w, i) => new ComparedWord(w, page, new PageRect(i * 40, l * 14, (i * 40) + 30, (l * 14) + 12)))])];

    private static int Lcs(string[] a, string[] b)
    {
        int[,] table = new int[a.Length + 1, b.Length + 1];
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                table[i, j] = a[i - 1] == b[j - 1] ? table[i - 1, j - 1] + 1 : Math.Max(table[i - 1, j], table[i, j - 1]);
            }
        }

        return table[a.Length, b.Length];
    }
}
