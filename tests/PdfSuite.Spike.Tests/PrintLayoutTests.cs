using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Spike.Tests;

/// <summary>Where pages land on the paper, which the print preview and the printer share (decisions for review, Q55).</summary>
public sealed class PrintLayoutTests
{
    private static readonly PageSize Letter = new(612, 792);
    private static readonly PageSize LetterLandscape = new(792, 612);
    private static readonly PrintSheet Sheet = PrintSheet.Letter;

    [Fact]
    public void APageThatFits_IsPrintedAtActualSize_Centred()
    {
        PrintPlacement half = PrintLayout.Place(new PageSize(306, 396), Sheet, PrintScaling.ShrinkOversized, autoRotate: true);

        Assert.Equal(new PrintPlacement(false, 153, 198, 306, 396), half);
    }

    [Fact]
    public void APageLargerThanThePrintableArea_IsShrunk_UnlessActualSizeIsAsked()
    {
        PrintPlacement shrunk = PrintLayout.Place(Letter, Sheet, PrintScaling.ShrinkOversized, autoRotate: true);
        Assert.Equal((576d, 745.41), (Math.Round(shrunk.Width, 2), Math.Round(shrunk.Height, 2)));
        Assert.True(shrunk.Left >= Sheet.PrintableLeft && shrunk.Top >= Sheet.PrintableTop);

        PrintPlacement actual = PrintLayout.Place(Letter, Sheet, PrintScaling.ActualSize, autoRotate: true);
        Assert.Equal(new PrintPlacement(false, 0, 0, 612, 792), actual);
    }

    [Fact]
    public void Fit_MakesASmallPageAsLargeAsThePrintableArea()
    {
        PrintPlacement fitted = PrintLayout.Place(new PageSize(200, 200), Sheet, PrintScaling.Fit, autoRotate: true);

        Assert.Equal((576d, 576d), (fitted.Width, fitted.Height));
        Assert.Equal(18, fitted.Left);
    }

    [Fact]
    public void ALandscapePage_IsTurnedOntoPortraitPaper_OnlyWhenOrientationIsAutomatic()
    {
        PrintPlacement turned = PrintLayout.Place(LetterLandscape, Sheet, PrintScaling.ShrinkOversized, autoRotate: true);
        Assert.True(turned.Rotate);
        Assert.True(turned.Height > turned.Width);

        PrintPlacement kept = PrintLayout.Place(LetterLandscape, Sheet, PrintScaling.ShrinkOversized, autoRotate: false);
        Assert.False(kept.Rotate);
        Assert.Equal(576, Math.Round(kept.Width, 3));
        Assert.True(kept.Width > kept.Height);
    }

    [Theory]
    [InlineData("1-3, 5", 10, new[] { 0, 1, 2, 4 })]
    [InlineData("5, 1-2, 2", 10, new[] { 4, 0, 1 })]
    [InlineData(" 7 ", 7, new[] { 6 })]
    [InlineData("2–4", 4, new[] { 1, 2, 3 })]
    public void ARange_NamesItsPagesInOrder_EachOnce(string text, int count, int[] expected)
    {
        Assert.Equal(expected, PrintLayout.ParseRange(text, count));
    }

    [Theory]
    [InlineData("", 5)]
    [InlineData("0", 5)]
    [InlineData("6", 5)]
    [InlineData("3-1", 5)]
    [InlineData("1-", 5)]
    [InlineData("a", 5)]
    [InlineData("1-2-3", 5)]
    [InlineData("-1", 5)]
    public void ARangeThatNamesNoRealPage_IsRefused(string text, int count)
    {
        Assert.Null(PrintLayout.ParseRange(text, count));
    }
}
