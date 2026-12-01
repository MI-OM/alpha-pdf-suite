using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>
/// Links in documents (decisions for review, Q35): what each link does is read without following
/// anything, and only web and email addresses are ever offered to open, after the reader confirms.
/// </summary>
public sealed class LinkTests
{
    private readonly PdfiumEngine _pdfium = new();

    [Fact]
    public void EveryKindOfLink_IsRead_WithWhereItGoes()
    {
        byte[] pdf = WithLinks(Fixtures.SimpleText(), rotate: 0);
        using IPdfDocument document = _pdfium.Open(pdf);
        IReadOnlyList<PageLink> links = document.GetLinks(0);

        Assert.Equal(8, links.Count);
        Assert.Equal(new PageLink(new PageRect(72, 72, 200, 92), LinkKind.GoTo, 2, 292, string.Empty), Round(links[0]));
        Assert.Equal((LinkKind.Address, "https://example.com/a?b=c"), (links[1].Kind, links[1].Address));
        Assert.Equal((LinkKind.Address, "javascript:alert(1)"), (links[2].Kind, links[2].Address));
        Assert.Equal(LinkKind.Other, links[3].Kind);
        Assert.Equal((LinkKind.GoTo, (int?)1, (double?)null), (links[4].Kind, links[4].TargetPage, links[4].TargetTop));
        Assert.Equal(LinkKind.Other, links[5].Kind);
        Assert.Equal(LinkKind.Other, links[6].Kind);
        Assert.Equal((LinkKind.GoTo, (int?)1, (double?)492), (links[7].Kind, links[7].TargetPage, links[7].TargetTop));
        Assert.Empty(document.GetLinks(1));
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void OnTurnedPages_ALinkIsWhereThePageShowsIt_AndGoesToThePointAsShown(int rotate)
    {
        byte[] pdf = WithLinks(Fixtures.SimpleText(), rotate);
        using IPdfDocument document = _pdfium.Open(pdf);
        PageLink link = document.GetLinks(0)[0];
        Assert.Equal(document.GetPageGeometry(0).ToDisplay(72, 700, 200, 720), link.Bounds);
        Assert.Equal(rotate % 180 != 0, link.Bounds.Bottom - link.Bounds.Top > link.Bounds.Right - link.Bounds.Left);

        var (_, top) = document.GetPageGeometry(2).ToDisplay(0, 500);
        Assert.Equal(Math.Round(top, 3), Math.Round(link.TargetTop!.Value, 3));
    }

    [Fact]
    public async Task ThroughTheWorker_LinksArrive_AndImpossibleOnesAreNotFollowed()
    {
        byte[] pdf = WithLinks(Fixtures.SimpleText(), rotate: 0);
        IReadOnlyList<PageLink> direct;
        using (IPdfDocument document = _pdfium.Open(pdf))
        {
            direct = document.GetLinks(0);
        }

        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        using DocumentSession session = await DocumentSession.OpenAsync(start, pdf, null, TestContext.Current.CancellationToken);
        Assert.Equal(direct, await session.GetLinksAsync(0, TestContext.Current.CancellationToken));

        // What a worker might send, read safely: a page the document lacks, and a place that is not a number.
        PageLink[] sent =
        [
            new(new PageRect(1, 2, 3, 4), LinkKind.GoTo, 99, 10, string.Empty),
            new(new PageRect(double.NaN, 2, 3, 4), LinkKind.GoTo, 0, 10, string.Empty),
            new(new PageRect(1, 2, 3, 4), (LinkKind)42, null, null, "x"),
            new(new PageRect(1, 2, 3, 4), LinkKind.GoTo, 1, double.NegativeInfinity, string.Empty),
        ];
        byte[] buffer = new byte[LinkWire.SizeOf(sent)];
        var writer = new PayloadWriter(buffer);
        LinkWire.Write(ref writer, sent);
        var reader = new PayloadReader(buffer);
        Assert.Equal(
            new[] { new PageLink(new PageRect(1, 2, 3, 4), LinkKind.Other, null, null, string.Empty), new PageLink(new PageRect(1, 2, 3, 4), LinkKind.Other, null, null, string.Empty), new PageLink(new PageRect(1, 2, 3, 4), LinkKind.GoTo, 1, null, string.Empty) },
            LinkWire.Read(ref reader, pageCount: 3));
    }

    [Fact]
    public void AnOutlineEntryToAnotherFile_GoesToNoPageHere()
    {
        byte[] pdf;
        using (QpdfEdit edit = QpdfEdit.Open(Fixtures.SimpleText()))
        {
            QpdfObject outlines = edit.MakeIndirect(edit.NewDictionary());
            QpdfObject entry = edit.NewDictionary();
            edit.Set(entry, "/Title", edit.NewText("In another file"));
            edit.Set(entry, "/Parent", outlines);
            QpdfObject action = edit.NewDictionary();
            edit.Set(action, "/S", edit.NewName("/GoToR"));
            edit.Set(action, "/F", edit.NewText("other.pdf"));
            QpdfObject destination = edit.NewArray();
            edit.Append(destination, edit.NewInteger(1));
            edit.Append(destination, edit.NewName("/Fit"));
            edit.Set(action, "/D", destination);
            edit.Set(entry, "/A", action);
            entry = edit.MakeIndirect(entry);
            edit.Set(outlines, "/Type", edit.NewName("/Outlines"));
            edit.Set(outlines, "/First", entry);
            edit.Set(outlines, "/Last", entry);
            edit.Set(outlines, "/Count", edit.NewInteger(1));
            edit.Set(edit.Root, "/Outlines", outlines);
            pdf = edit.Save();
        }

        using IPdfDocument document = _pdfium.Open(pdf);
        OutlineItem item = Assert.Single(document.GetOutline());
        Assert.Equal(("In another file", (int?)null), (item.Title, item.PageIndex));
    }

    [Theory]
    [InlineData("https://example.com/a?b=c", "https://example.com/a?b=c", "example.com")]
    [InlineData("  http://example.com:8080/x#part  ", "http://example.com:8080/x#part", "example.com")]
    [InlineData("http://bücher.example/straße", "http://xn--bcher-kva.example/stra%C3%9Fe", "xn--bcher-kva.example")]
    [InlineData("mailto:someone@example.com?subject=Hi", "mailto:someone@example.com?subject=Hi", "someone@example.com")]
    public void WebAndEmailAddresses_AreOffered_AsciiOnly(string address, string shown, string destination)
    {
        Uri uri = Assert.IsType<Uri>(LinkAddress.Openable(address));
        Assert.Equal(shown, LinkAddress.Shown(uri));
        Assert.Equal(destination, LinkAddress.Destination(uri));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("ftp://example.com/file")]
    [InlineData("ms-settings:privacy")]
    [InlineData("https://bank.example@other.example/login")]
    [InlineData("/relative/path")]
    [InlineData("https://")]
    [InlineData("https://exa\u0007mple.com")]
    [InlineData("mailto:")]
    [InlineData("   ")]
    public void OtherAddresses_AreNeverOffered(string address)
    {
        Assert.Null(LinkAddress.Openable(address));
        Assert.Null(LinkAddress.Openable("https://example.com/" + new string('a', LinkAddress.MaxLength)));
    }

    private static PageLink Round(PageLink link) => link with
    {
        Bounds = new PageRect(Math.Round(link.Bounds.Left, 3), Math.Round(link.Bounds.Top, 3), Math.Round(link.Bounds.Right, 3), Math.Round(link.Bounds.Bottom, 3)),
        TargetTop = link.TargetTop is double top ? Math.Round(top, 3) : null,
    };

    // Page 1 with one link of each kind, all 128 by 20 points; pages 1 and 3 turned by `rotate`.
    // A named destination "chapter" in the catalog's /Dests goes to page 2, 300 points from its bottom.
    private static byte[] WithLinks(byte[] source, int rotate)
    {
        using QpdfEdit edit = QpdfEdit.Open(source);
        QpdfObject first = edit.Page(0), second = edit.Page(1), third = edit.Page(2);
        if (rotate != 0)
        {
            edit.Set(first, "/Rotate", edit.NewInteger(rotate));
            edit.Set(third, "/Rotate", edit.NewInteger(rotate));
        }

        QpdfObject Destination(QpdfObject page, params object[] rest)
        {
            QpdfObject array = edit.NewArray();
            edit.Append(array, page);
            foreach (object item in rest)
            {
                edit.Append(array, item is string name ? edit.NewName(name) : edit.NewInteger(Convert.ToInt64(item, System.Globalization.CultureInfo.InvariantCulture)));
            }

            return array;
        }

        QpdfObject Action(string type, params (string Key, QpdfObject Value)[] entries)
        {
            QpdfObject action = edit.NewDictionary();
            edit.Set(action, "/S", edit.NewName(type));
            foreach (var (key, value) in entries)
            {
                edit.Set(action, key, value);
            }

            return action;
        }

        QpdfObject String(string text)
        {
            // An ASCII byte string, as a URI is: qpdf writes a Unicode string's text as PDFDocEncoding when it can.
            return edit.NewText(text);
        }

        var annots = edit.NewArray();
        int row = 0;
        void Link(string key, QpdfObject value)
        {
            QpdfObject link = edit.NewDictionary();
            edit.Set(link, "/Type", edit.NewName("/Annot"));
            edit.Set(link, "/Subtype", edit.NewName("/Link"));
            double bottom = 700 - (row++ * 30);
            QpdfObject rect = edit.NewArray();
            foreach (double v in new[] { 72, bottom, 200, bottom + 20 })
            {
                edit.Append(rect, edit.NewReal(v));
            }

            edit.Set(link, "/Rect", rect);
            if (key.Length > 0)
            {
                edit.Set(link, key, value);
            }

            edit.Append(annots, edit.MakeIndirect(link));
        }

        Link("/Dest", Destination(third, "/XYZ", 0, 500, 0));
        Link("/A", Action("/URI", ("/URI", String("https://example.com/a?b=c"))));
        Link("/A", Action("/URI", ("/URI", String("javascript:alert(1)"))));
        Link("/A", Action("/Launch", ("/F", String("calc.exe"))));
        Link("/A", Action("/GoTo", ("/D", Destination(second, "/Fit"))));
        Link("/A", Action("/GoToR", ("/F", String("other.pdf")), ("/D", Destination(edit.NewInteger(0), "/Fit"))));
        Link(string.Empty, default);
        Link("/Dest", edit.NewName("/chapter"));
        edit.Set(first, "/Annots", annots);

        QpdfObject dests = edit.NewDictionary();
        edit.Set(dests, "/chapter", Destination(second, "/XYZ", 0, 300, 0));
        edit.Set(edit.Root, "/Dests", dests);
        return edit.Save();
    }
}
