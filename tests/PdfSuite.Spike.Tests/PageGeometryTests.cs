using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;

namespace PdfSuite.Spike.Tests;

/// <summary>
/// Text positions are reported where the page shows them: after its /Rotate, and from the corner of
/// its crop box rather than of PDF space. A page the reader has rotated, or one cropped away from
/// the origin, must still have its selection, search and reading highlights on the text.
/// </summary>
public sealed class PageGeometryTests
{
    private readonly PdfiumEngine _pdfium = new();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ToDisplay_AndToPage_AreInverses(int quarterTurns)
    {
        var geometry = new PageGeometry(10, 20, 610, 820, quarterTurns);
        foreach (var (x, y) in new[] { (10.0, 20.0), (610.0, 820.0), (100.0, 700.0), (333.5, 21.25) })
        {
            var (dx, dy) = geometry.ToDisplay(x, y);
            Assert.InRange(dx, -1e-9, geometry.DisplaySize.Width + 1e-9);
            Assert.InRange(dy, -1e-9, geometry.DisplaySize.Height + 1e-9);
            var (px, py) = geometry.ToPage(dx, dy);
            Assert.Equal(x, px, 9);
            Assert.Equal(y, py, 9);
        }
    }

    [Fact]
    public void ToDisplay_PutsTheBoxsCornersWhereThePageShowsThem()
    {
        // Upright: PDF's top-left corner is the display's origin.
        Assert.Equal((0.0, 0.0), new PageGeometry(0, 0, 600, 800, 0).ToDisplay(0, 800));

        // A quarter turn clockwise puts the bottom-left corner at the top left.
        Assert.Equal((0.0, 0.0), new PageGeometry(0, 0, 600, 800, 1).ToDisplay(0, 0));
        Assert.Equal((800.0, 600.0), new PageGeometry(0, 0, 600, 800, 1).ToDisplay(600, 800));

        // Upside down: the bottom-right corner.
        Assert.Equal((0.0, 0.0), new PageGeometry(0, 0, 600, 800, 2).ToDisplay(600, 0));

        // Three quarter turns: the top-right corner.
        Assert.Equal((0.0, 0.0), new PageGeometry(0, 0, 600, 800, 3).ToDisplay(600, 800));

        // A crop box away from the origin moves everything with it.
        Assert.Equal((0.0, 0.0), new PageGeometry(50, 60, 650, 860, 0).ToDisplay(50, 860));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void OnARotatedPage_CharactersAreWhereThePageShowsThem(int quarterTurns)
    {
        byte[] source = Fixtures.SimpleText();
        byte[] rotated = QpdfPages.Rebuild([new(source)], [new(0, 0, quarterTurns)]);

        PageCharacters upright, turned;
        PageSize size;
        using (IPdfDocument document = _pdfium.Open(source))
        {
            upright = document.GetCharacters(0);
            size = document.GetPageSize(0);
        }

        using (IPdfDocument document = _pdfium.Open(rotated))
        {
            turned = document.GetCharacters(0);
        }

        // PDFium may order the lines differently on a turned page, so compare the heading's characters.
        const string Heading = "Simple text page 1";
        int a = upright.Text.IndexOf(Heading, StringComparison.Ordinal), b = turned.Text.IndexOf(Heading, StringComparison.Ordinal);
        Assert.True(a >= 0 && b >= 0);
        int checkedBoxes = 0;
        for (int k = 0; k < Heading.Length; k++)
        {
            if (upright.Boxes[a + k] == default)
            {
                continue;
            }

            PageRect expected = Turn(upright.Boxes[a + k], size, quarterTurns);
            PageRect actual = turned.Boxes[b + k];
            Assert.Equal(expected.Left, actual.Left, 3);
            Assert.Equal(expected.Top, actual.Top, 3);
            Assert.Equal(expected.Right, actual.Right, 3);
            Assert.Equal(expected.Bottom, actual.Bottom, 3);
            checkedBoxes++;
        }

        Assert.True(checkedBoxes > 10);
    }

    [Fact]
    public void OnARotatedPage_SearchAndReadingLinesAreWhereThePageShowsThem()
    {
        byte[] rotated = QpdfPages.Rebuild([new(Fixtures.SimpleText())], [new(0, 0, 1)]);
        using IPdfDocument document = _pdfium.Open(rotated);
        PageSize size = document.GetPageSize(0);
        Assert.Equal(new PageSize(792, 612), size);

        // Text that runs across an upright page runs down a page turned a quarter turn clockwise.
        TextMatch match = Assert.Single(document.FindText(0, "Simple text page 1", matchCase: true, wholeWord: false));
        PageRect bounds = Union(match.Bounds);
        Assert.True(bounds.Bottom - bounds.Top > bounds.Right - bounds.Left, "The match should be taller than it is wide.");
        Assert.InRange(bounds.Left, 0, size.Width);
        Assert.InRange(bounds.Bottom, 0, size.Height);

        TextLine line = document.GetTextLines(0)[0];
        Assert.True(line.Bottom - line.Top > line.Right - line.Left, "The reading line should be taller than it is wide.");
    }

    [Fact]
    public void OnACroppedPage_CharactersAreMeasuredFromTheCropBox()
    {
        byte[] source = Fixtures.SimpleText();
        byte[] cropped;
        using (QpdfEdit edit = QpdfEdit.Open(source))
        {
            QpdfObject page = edit.Page(0);
            QpdfObject box = edit.NewArray();
            foreach (int value in new[] { 36, 72, 576, 792 })
            {
                edit.Append(box, edit.NewInteger(value));
            }

            edit.Set(page, "/CropBox", box);
            cropped = edit.Save();
        }

        PageCharacters full, inBox;
        using (IPdfDocument document = _pdfium.Open(source))
        {
            full = document.GetCharacters(0);
        }

        using (IPdfDocument document = _pdfium.Open(cropped))
        {
            Assert.Equal(new PageSize(540, 720), document.GetPageSize(0));
            inBox = document.GetCharacters(0);
        }

        int first = full.Boxes.ToList().FindIndex(b => b != default);
        Assert.Equal(full.Boxes[first].Left - 36, inBox.Boxes[first].Left, 3);
        Assert.Equal(full.Boxes[first].Top, inBox.Boxes[first].Top, 3);
    }

    // Where a box on an upright page of size `size` is once the page is turned clockwise.
    private static PageRect Turn(PageRect r, PageSize size, int quarterTurns) => quarterTurns switch
    {
        1 => new PageRect(size.Height - r.Bottom, r.Left, size.Height - r.Top, r.Right),
        2 => new PageRect(size.Width - r.Right, size.Height - r.Bottom, size.Width - r.Left, size.Height - r.Top),
        3 => new PageRect(r.Top, size.Width - r.Right, r.Bottom, size.Width - r.Left),
        _ => r,
    };

    private static PageRect Union(IReadOnlyList<PageRect> rects) => new(
        rects.Min(r => r.Left), rects.Min(r => r.Top), rects.Max(r => r.Right), rects.Max(r => r.Bottom));
}
