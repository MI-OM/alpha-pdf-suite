namespace PdfSuite.Pdf.Abstractions;

/// <summary>How pages are placed in the view (decisions for review, Q40).</summary>
public enum PageArrangement
{
    /// <summary>One page to a row, each centred.</summary>
    OnePage,

    /// <summary>Two pages to a row, the first on the left, meeting at a spine.</summary>
    TwoPages,

    /// <summary>The first page alone on the right, as a book's cover, then two pages to a row.</summary>
    TwoPagesWithCover,
}

/// <summary>
/// Where each page goes in a continuous view: rows from the top, each a gap apart, pages in a row
/// top-aligned. In two-page arrangements, left pages end and right pages start at a spine in the
/// middle, so spreads are centred and line up down the document even when page widths differ.
/// Sizes are in the view's units (points times the scale); the gap is in the same units.
/// </summary>
public sealed record PageLayout(double[] Tops, double[] Lefts, double Width, double Height)
{
    public static PageLayout Arrange(IReadOnlyList<PageSize> sizes, double scale, double gap, PageArrangement arrangement)
    {
        int count = sizes.Count;
        double[] tops = new double[count], lefts = new double[count];
        double[] widths = [.. sizes.Select(s => s.Width * scale)];
        double[] heights = [.. sizes.Select(s => s.Height * scale)];
        if (count == 0)
        {
            return new PageLayout(tops, lefts, 2 * gap, gap);
        }

        if (arrangement == PageArrangement.OnePage)
        {
            double widest = widths.Max(), y = gap;
            for (int i = 0; i < count; i++)
            {
                tops[i] = y;
                lefts[i] = gap + ((widest - widths[i]) / 2);
                y += heights[i] + gap;
            }

            return new PageLayout(tops, lefts, widest + (2 * gap), y);
        }

        // Which side each page is on. With pages on both sides, the spine is in the middle and each
        // side as wide as the widest page, so spreads are centred; with pages on one side only (a
        // one-page document), they are centred as one column.
        bool[] right = [.. Enumerable.Range(0, count).Select(i => IsRight(i, arrangement))];
        bool bothSides = right.Any(r => r) && right.Any(r => !r);
        double half = widths.Max();
        double spine = gap + half, between = bothSides ? gap : 0;

        double top = gap;
        foreach (IReadOnlyList<int> row in Rows(count, arrangement))
        {
            double rowHeight = row.Max(i => heights[i]);
            foreach (int i in row)
            {
                tops[i] = top;
                lefts[i] = !bothSides ? gap + ((half - widths[i]) / 2) : right[i] ? spine + between : spine - widths[i];
            }

            top += rowHeight + gap;
        }

        return new PageLayout(tops, lefts, bothSides ? gap + half + between + half + gap : half + (2 * gap), top);
    }

    /// <summary>The pages in the same row as <paramref name="page"/>, in order.</summary>
    public static IReadOnlyList<int> RowOf(int page, int count, PageArrangement arrangement) =>
        Rows(count, arrangement).FirstOrDefault(row => row.Contains(page)) ?? [];

    /// <summary>The rows, each one page or two.</summary>
    public static IEnumerable<IReadOnlyList<int>> Rows(int count, PageArrangement arrangement)
    {
        int i = 0;
        if (arrangement == PageArrangement.TwoPagesWithCover && count > 0)
        {
            yield return [0];
            i = 1;
        }

        for (; i < count; i += arrangement == PageArrangement.OnePage ? 1 : 2)
        {
            yield return arrangement == PageArrangement.OnePage || i + 1 >= count ? [i] : [i, i + 1];
        }
    }

    // In two-page arrangements, the second of each pair is on the right, and the cover is too.
    private static bool IsRight(int page, PageArrangement arrangement) => arrangement switch
    {
        PageArrangement.TwoPages => page % 2 == 1,
        PageArrangement.TwoPagesWithCover => page % 2 == 0,
        _ => false,
    };
}
