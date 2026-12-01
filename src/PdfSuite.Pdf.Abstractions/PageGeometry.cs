namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// Where a page's PDF coordinates appear when the page is shown. (<paramref name="Left"/>,
/// <paramref name="Bottom"/>, <paramref name="Right"/>, <paramref name="Top"/>) is the box the page
/// shows (its crop box within its media box) in PDF space, whose origin is at the bottom left with y
/// going up. <paramref name="QuarterTurns"/> is the page's /Rotate in clockwise quarter turns.
/// Display coordinates are points from the top-left corner of the page as shown, as every other
/// position in these interfaces is (<see cref="PageRect"/>).
/// </summary>
public readonly record struct PageGeometry(double Left, double Bottom, double Right, double Top, int QuarterTurns)
{
    /// <summary>The page's size as shown: the box, turned.</summary>
    public PageSize DisplaySize => (Turns & 1) == 0 ? new(Right - Left, Top - Bottom) : new(Top - Bottom, Right - Left);

    private int Turns => ((QuarterTurns % 4) + 4) % 4;

    /// <summary>A point in PDF space, as a point on the page as shown.</summary>
    public (double X, double Y) ToDisplay(double x, double y) => Turns switch
    {
        0 => (x - Left, Top - y),
        1 => (y - Bottom, x - Left),
        2 => (Right - x, y - Bottom),
        _ => (Top - y, Right - x),
    };

    /// <summary>A point on the page as shown, as a point in PDF space.</summary>
    public (double X, double Y) ToPage(double x, double y) => Turns switch
    {
        0 => (x + Left, Top - y),
        1 => (y + Left, x + Bottom),
        2 => (Right - x, y + Bottom),
        _ => (Right - y, Top - x),
    };

    /// <summary>A rectangle in PDF space, as a rectangle on the page as shown.</summary>
    public PageRect ToDisplay(double left, double bottom, double right, double top)
    {
        var (x1, y1) = ToDisplay(left, bottom);
        var (x2, y2) = ToDisplay(right, top);
        return new PageRect(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
    }

    /// <summary>A rectangle on the page as shown, in PDF space: left, bottom, right, top.</summary>
    public (double Left, double Bottom, double Right, double Top) ToPage(PageRect shown)
    {
        var (x1, y1) = ToPage(shown.Left, shown.Top);
        var (x2, y2) = ToPage(shown.Right, shown.Bottom);
        return (Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
    }
}
