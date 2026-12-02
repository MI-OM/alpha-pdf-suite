namespace PdfSuite.Pdf.Abstractions;

/// <summary>A run of text in one style: its size in points, and whether it is bold or italic.</summary>
public sealed record PageRun(string Text, double Size, bool Bold, bool Italic);

/// <summary>A line of text as PDFium reads it, in reading order, with its box on the page as shown.</summary>
public sealed record PageTextLine(PageRect Bounds, IReadOnlyList<PageRun> Runs)
{
    public string Text => string.Concat(Runs.Select(r => r.Text));
}

/// <summary>A picture drawn on the page: its box on the page as shown, and its pixels (BGRA, unpremultiplied).</summary>
public sealed record PagePicture(PageRect Bounds, int Width, int Height, byte[] Bgra);

/// <summary>What a page shows, for export to a word processor (decisions for review, Q79).</summary>
public sealed record PageContent(PageSize Size, IReadOnlyList<PageTextLine> Lines, IReadOnlyList<PagePicture> Pictures)
{
    /// <summary>The most pictures read from one page.</summary>
    public const int MaxPictures = 100;

    /// <summary>The most pixels read from one picture.</summary>
    public const long MaxPicturePixels = 16_000_000;
}
