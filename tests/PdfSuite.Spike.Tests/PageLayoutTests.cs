using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Spike.Tests;

/// <summary>Where pages go in each arrangement (decisions for review, Q40).</summary>
public sealed class PageLayoutTests
{
    private static readonly PageSize Portrait = new(100, 200);
    private static readonly PageSize Landscape = new(200, 100);

    [Fact]
    public void OnePage_StacksPagesCentred_AsBefore()
    {
        PageLayout layout = PageLayout.Arrange([Portrait, Landscape, Portrait], 1, 10, PageArrangement.OnePage);
        Assert.Equal(new[] { 10d, 220, 330 }, layout.Tops);
        Assert.Equal(new[] { 60d, 10, 60 }, layout.Lefts);
        Assert.Equal((220d, 540d), (layout.Width, layout.Height));
    }

    [Fact]
    public void TwoPages_PairsPages_AtASpine_TheLastAloneOnTheLeft()
    {
        PageLayout layout = PageLayout.Arrange([Portrait, Portrait, Landscape, Portrait, Portrait], 1, 10, PageArrangement.TwoPages);

        // Rows: 1-2, 3-4 (as tall as its taller page), 5. Each side is as wide as the widest page
        // (200), so the spine is in the middle at 210: left pages end there, right pages start a gap after.
        Assert.Equal(new[] { 10d, 10, 220, 220, 430 }, layout.Tops);
        Assert.Equal(new[] { 110d, 220, 10, 220, 110 }, layout.Lefts);
        Assert.Equal((430d, 640d), (layout.Width, layout.Height));
        Assert.Equal(new[] { new[] { 0, 1 }, new[] { 2, 3 }, new[] { 4 } }, PageLayout.Rows(5, PageArrangement.TwoPages).Select(r => r.ToArray()));
        Assert.Equal(new[] { 2, 3 }, PageLayout.RowOf(3, 5, PageArrangement.TwoPages));
    }

    [Fact]
    public void TwoPagesWithCover_PutsTheCoverAloneOnTheRight_ThenSpreads()
    {
        PageLayout layout = PageLayout.Arrange([Portrait, Portrait, Portrait, Portrait], 2, 10, PageArrangement.TwoPagesWithCover);

        // Rows: 1 (right), 2-3, 4 (left). At scale 2 pages are 200 by 400.
        Assert.Equal(new[] { 10d, 420, 420, 830 }, layout.Tops);
        Assert.Equal(new[] { 220d, 10, 220, 10 }, layout.Lefts);
        Assert.Equal((430d, 1240d), (layout.Width, layout.Height));
        Assert.Equal(new[] { 0 }, PageLayout.RowOf(0, 4, PageArrangement.TwoPagesWithCover));
        Assert.Equal(new[] { 1, 2 }, PageLayout.RowOf(2, 4, PageArrangement.TwoPagesWithCover));
    }

    [Theory]
    [InlineData(PageArrangement.OnePage)]
    [InlineData(PageArrangement.TwoPages)]
    [InlineData(PageArrangement.TwoPagesWithCover)]
    public void OnePageDocuments_AreCentredAlone_AndNoPagesLeaveRoomForNone(PageArrangement arrangement)
    {
        PageLayout one = PageLayout.Arrange([Portrait], 1, 10, arrangement);
        Assert.Equal((10d, 10d, 120d, 220d), (one.Tops[0], one.Lefts[0], one.Width, one.Height));

        PageLayout none = PageLayout.Arrange([], 1, 10, arrangement);
        Assert.Empty(none.Tops);
        Assert.Empty(PageLayout.Rows(0, arrangement));
    }
}
