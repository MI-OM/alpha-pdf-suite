using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>Split PDF: how a document is divided and how the files are named (roadmap Milestone 3).</summary>
public sealed class SplitPlanTests
{
    [Fact]
    public void EveryN_MakesEqualParts_AndAShorterLastOne()
    {
        Assert.Equal(new SplitPart[] { new(0, 9), new(10, 19), new(20, 24) }, SplitPlan.EveryN(25, 10));
        Assert.Equal(new SplitPart[] { new(0, 2) }, SplitPlan.EveryN(3, 10));
        Assert.Equal(3, SplitPlan.EveryN(3, 1).Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => SplitPlan.EveryN(3, 0));
    }

    [Fact]
    public void ByBookmarks_StartsAPartAtEachTopLevelBookmark()
    {
        OutlineItem[] outline =
        [
            new("Chapter 2", 5, null, []),
            new("Chapter 1", 2, null, [new("Ignored child", 3, null, [])]),
            new("Also page 5", 5, null, []),
            new("Nowhere", null, null, []),
            new("Past the end", 40, null, []),
            new("Chapter 3", 12, null, []),
        ];

        Assert.Equal(
            new SplitPart[] { new(0, 1), new(2, 4, "Chapter 1"), new(5, 11, "Chapter 2"), new(12, 19, "Chapter 3") },
            SplitPlan.ByBookmarks(20, outline));
        Assert.Equal(new SplitPart[] { new(0, 19) }, SplitPlan.ByBookmarks(20, []));
        Assert.Equal(new SplitPart[] { new(0, 9, "Start") }, SplitPlan.ByBookmarks(10, [new("Start", 0, null, [])]));
    }

    [Fact]
    public void Names_AreSafeOnEveryOS_AndNeverReplaceAFile()
    {
        Assert.Equal("Report (pages 1-10)", SplitPlan.PartName("Report", new SplitPart(0, 9)));
        Assert.Equal("Report (page 3)", SplitPlan.PartName("Report", new SplitPart(2, 2)));
        Assert.Equal("Report - Chapter 2_ Results", SplitPlan.PartName("Report", new SplitPart(5, 9, "Chapter 2: Results")));
        Assert.Equal("Report (pages 1-2)", SplitPlan.PartName("Report", new SplitPart(0, 1, "///")));

        Assert.Equal("a_b_c_d_e", SplitPlan.SafeFileName("a/b\\c:d*e"));
        Assert.Equal("_CON.txt", SplitPlan.SafeFileName("CON.txt"));
        Assert.Equal("trailing", SplitPlan.SafeFileName("trailing. . "));
        Assert.Equal("tab_here", SplitPlan.SafeFileName("tab\there"));
        Assert.Equal(SplitPlan.MaxNameLength, SplitPlan.SafeFileName(new string('x', 500)).Length);

        var taken = new HashSet<string> { Path.Combine("out", "a.pdf"), Path.Combine("out", "a (2).pdf") };
        Assert.Equal(Path.Combine("out", "a (3).pdf"), SplitPlan.FreePath("out", "a", taken.Contains));
        Assert.Equal(Path.Combine("out", "b.pdf"), SplitPlan.FreePath("out", "b", taken.Contains));
    }

    // The parts of a split are page rebuilds of the document, as the app asks the worker for them.
    [Fact]
    public async Task ThroughTheWorker_EachPartHasItsPages()
    {
        using var client = WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        byte[] source = Fixtures.SimpleText();
        var engine = new PdfiumEngine();
        foreach (SplitPart part in SplitPlan.EveryN(3, 2))
        {
            byte[] pdf = await client.RebuildPagesAsync([new(source)], [.. Enumerable.Range(part.First, part.PageCount).Select(p => new PageSpec(0, p))], TestContext.Current.CancellationToken);
            using IPdfDocument document = engine.Open(pdf);
            Assert.Equal(part.PageCount, document.PageCount);
            Assert.Contains($"Simple text page {part.First + 1}", document.GetPageText(0), StringComparison.Ordinal);
        }
    }
}
