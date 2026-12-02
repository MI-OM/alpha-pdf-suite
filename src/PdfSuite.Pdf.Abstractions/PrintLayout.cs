using System.Globalization;

namespace PdfSuite.Pdf.Abstractions;

/// <summary>How pages are sized on the paper (decisions for review, Q55).</summary>
public enum PrintScaling
{
    /// <summary>Actual size, made smaller only when the page does not fit the printable area. The default.</summary>
    ShrinkOversized,

    /// <summary>As large as fits the printable area, smaller pages made larger too.</summary>
    Fit,

    /// <summary>Actual size, even when part of the page falls outside the printable area.</summary>
    ActualSize,
}

/// <summary>The paper's orientation: automatic turns each page to match the paper (Q55).</summary>
public enum PrintOrientation
{
    Automatic,
    Portrait,
    Landscape,
}

/// <summary>
/// A sheet of paper as the printer has it, in points: its size, and the part the printer can print on,
/// from its top-left corner.
/// </summary>
public readonly record struct PrintSheet(double PaperWidth, double PaperHeight, double PrintableLeft, double PrintableTop, double PrintableWidth, double PrintableHeight)
{
    /// <summary>US Letter with quarter-inch margins: the preview's sheet when a printer cannot be asked.</summary>
    public static PrintSheet Letter { get; } = new(612, 792, 18, 18, 576, 756);

    /// <summary>A sheet from a printer's device capabilities: sizes in device pixels, at its pixels per inch.</summary>
    public static PrintSheet FromDevice(int paperWidth, int paperHeight, int offsetX, int offsetY, int printableWidth, int printableHeight, int dpiX, int dpiY)
    {
        double x = 72.0 / Math.Max(1, dpiX), y = 72.0 / Math.Max(1, dpiY);
        return new PrintSheet(paperWidth * x, paperHeight * y, offsetX * x, offsetY * y, printableWidth * x, printableHeight * y);
    }
}

/// <summary>Where a page lands on the sheet, in points from the paper's top-left corner; turned a quarter clockwise when Rotate.</summary>
public readonly record struct PrintPlacement(bool Rotate, double Left, double Top, double Width, double Height);

/// <summary>
/// Where each page goes on the paper (Q55). The preview and the printer both use it, so the preview
/// shows what prints. A page is turned a quarter when automatic orientation is on and its shape
/// differs from the paper's; sized as the scaling says; centred on the paper, and moved into the
/// printable area when it fits there.
/// </summary>
public static class PrintLayout
{
    public static PrintPlacement Place(PageSize page, PrintSheet sheet, PrintScaling scaling, bool autoRotate)
    {
        bool rotate = autoRotate && (page.Width > page.Height) != (sheet.PaperWidth > sheet.PaperHeight);
        double width = rotate ? page.Height : page.Width, height = rotate ? page.Width : page.Height;
        double fit = Math.Min(sheet.PrintableWidth / width, sheet.PrintableHeight / height);
        double scale = scaling switch
        {
            PrintScaling.Fit => fit,
            PrintScaling.ActualSize => 1,
            _ => Math.Min(1, fit),
        };
        width *= scale;
        height *= scale;

        double left = (sheet.PaperWidth - width) / 2, top = (sheet.PaperHeight - height) / 2;
        if (width <= sheet.PrintableWidth)
        {
            left = Math.Clamp(left, sheet.PrintableLeft, sheet.PrintableLeft + sheet.PrintableWidth - width);
        }

        if (height <= sheet.PrintableHeight)
        {
            top = Math.Clamp(top, sheet.PrintableTop, sheet.PrintableTop + sheet.PrintableHeight - height);
        }

        return new PrintPlacement(rotate, left, top, width, height);
    }

    /// <summary>
    /// The pages a range names, as indexes from 0, in the order written, each once: "1-3, 5, 8-9".
    /// Null when it names no page, a page the document does not have, or is not a range.
    /// </summary>
    public static IReadOnlyList<int>? ParseRange(string text, int pageCount)
    {
        var pages = new List<int>();
        var seen = new HashSet<int>();
        foreach (string part in text.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string[] ends = part.Split(['-', '–'], StringSplitOptions.TrimEntries);
            if (ends.Length is < 1 or > 2
                || !int.TryParse(ends[0], NumberStyles.None, CultureInfo.CurrentCulture, out int first)
                || (ends.Length == 2 && !int.TryParse(ends[1], NumberStyles.None, CultureInfo.CurrentCulture, out _)))
            {
                return null;
            }

            int last = ends.Length == 2 ? int.Parse(ends[1], NumberStyles.None, CultureInfo.CurrentCulture) : first;
            if (first < 1 || last < first || last > pageCount)
            {
                return null;
            }

            for (int page = first; page <= last; page++)
            {
                if (seen.Add(page - 1))
                {
                    pages.Add(page - 1);
                }
            }
        }

        return pages.Count > 0 ? pages : null;
    }
}
