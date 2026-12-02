using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>
/// Remove Hidden Information (decisions for review, Q43): what a document holds is found, and the kinds
/// chosen are removed, leaving links, form fields and the pages' own content as they were.
/// </summary>
public sealed class SanitizeTests
{
    private static readonly DateTimeOffset When = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly HiddenInformation Everything = new(true, true, true, true);
    private readonly PdfiumEngine _pdfium = new();

    [Fact]
    public void WhatADocumentHolds_IsFound()
    {
        Assert.Equal(new HiddenFindings(true, 3, 7, 4), QpdfSanitize.Find(Holding()));
        // The plain fixture's only hidden information is its details: "Creator (PDFium)".
        Assert.Equal(new HiddenFindings(true, 0, 0, 0), QpdfSanitize.Find(Fixtures.SimpleText()));
    }

    [Fact]
    public void RemovingEverything_LeavesLinksFormFieldsAndPages()
    {
        byte[] source = Holding();
        SanitizeResult result = QpdfSanitize.Remove(new PageSource(source), Everything);

        Assert.Equal(new HiddenFindings(true, 3, 7, 4), result.Removed);
        Assert.Equal(new HiddenFindings(false, 0, 0, 0), QpdfSanitize.Find(result.Pdf));
        Assert.False(QpdfActiveContent.Scan(result.Pdf).Any);
        Assert.Empty(QpdfAnnotations.List(result.Pdf));
        Assert.Empty(QpdfAttachments.List(result.Pdf));

        using (QpdfEdit edit = QpdfEdit.Open(result.Pdf))
        {
            Assert.False(edit.Has(edit.Trailer, "/Info"));
            Assert.False(edit.Has(edit.Root, "/Metadata"));
            Assert.False(edit.Has(edit.Root, "/PieceInfo"));
            Assert.False(edit.Has(edit.Page(0), "/Thumb"));

            // The website link keeps its action; the script link loses its; the form field stays.
            IReadOnlyList<QpdfObject> annots = edit.Items(edit.Get(edit.Page(0), "/Annots"));
            Assert.Equal(new[] { "/Link", "/Link", "/Link", "/Widget" }, annots.Select(a => edit.NameValue(edit.Get(a, "/Subtype"))));
            Assert.Equal(new[] { "/URI", "/GoTo", null }, annots.Take(3).Select(a => edit.NameValue(edit.Get(edit.Get(a, "/A"), "/S"))));
        }

        using IPdfDocument before = _pdfium.Open(source), after = _pdfium.Open(result.Pdf);
        Assert.Equal(before.PageCount, after.PageCount);
        Assert.Equal(before.GetPageText(1), after.GetPageText(1));
    }

    [Fact]
    public void OnlyTheKindsChosen_AreRemoved()
    {
        byte[] source = Holding();
        SanitizeResult comments = QpdfSanitize.Remove(new PageSource(source), new HiddenInformation(false, false, true, false));
        Assert.Equal(new HiddenFindings(true, 3, 0, 4), QpdfSanitize.Find(comments.Pdf) with { Attachments = 3 });
        Assert.DoesNotContain(QpdfAnnotations.List(comments.Pdf), a => a.Subtype != "/FileAttachment");

        SanitizeResult details = QpdfSanitize.Remove(new PageSource(source), new HiddenInformation(true, false, false, false));
        Assert.Equal(new HiddenFindings(false, 3, 7, 4), QpdfSanitize.Find(details.Pdf));

        SanitizeResult scripts = QpdfSanitize.Remove(new PageSource(source), new HiddenInformation(false, false, false, true));
        HiddenFindings left = QpdfSanitize.Find(scripts.Pdf);
        Assert.Equal((0, 7), (left.Scripts, left.Comments));
        Assert.False(QpdfActiveContent.Scan(scripts.Pdf).Scripts);
    }

    [Fact]
    public async Task EncryptionIsKept_PermissionsAreHonoured_AndTheWorkerRemoves()
    {
        byte[] encrypted = QpdfStructure.Encrypt(Holding(), "user-pass", "owner-pass", new PdfPermissions(Modify: true));
        SanitizeResult result = QpdfSanitize.Remove(new PageSource(encrypted, "user-pass"), Everything);
        Assert.True(QpdfStructure.IsEncrypted(result.Pdf));
        Assert.False(QpdfSanitize.Find(result.Pdf, "user-pass").Any);

        byte[] restricted = QpdfStructure.Encrypt(Holding(), string.Empty, "owner-pass", new PdfPermissions(Modify: false));
        Assert.Throws<DocumentChangeNotAllowedException>(() => QpdfSanitize.Remove(new PageSource(restricted), Everything));

        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        using (DocumentSession session = await DocumentSession.OpenAsync(start, encrypted, "user-pass", TestContext.Current.CancellationToken))
        {
            Assert.Equal(new HiddenFindings(true, 3, 7, 4), await session.FindHiddenInformationAsync(TestContext.Current.CancellationToken));
            var (pdf, removed) = await session.RemoveHiddenInformationAsync(new HiddenInformation(true, true, false, true), TestContext.Current.CancellationToken);
            Assert.Equal(new HiddenFindings(true, 3, 7, 4), removed);
            Assert.Equal(new HiddenFindings(false, 0, 7, 0), QpdfSanitize.Find(pdf, "user-pass"));
        }

        using (DocumentSession session = await DocumentSession.OpenAsync(start, restricted, null, TestContext.Current.CancellationToken))
        {
            await Assert.ThrowsAsync<DocumentChangeNotAllowedException>(() => session.RemoveHiddenInformationAsync(Everything, TestContext.Current.CancellationToken));
        }
    }

    // simple-text.pdf with details and XMP, private data and a thumbnail; three attached files (the
    // tree, a comment, an associated file); seven comments; four scripts or actions (a script in the
    // names tree, a launch open action, a page's additional actions, a link's script); and links to a
    // website and a page, and a form field, which stay.
    private static byte[] Holding()
    {
        byte[] pdf = QpdfMetadata.EditDetails(new PageSource(FlattenTests.Annotate(Fixtures.SimpleText())), new DocumentDetails("Secret title", "Secret author", string.Empty, string.Empty), When);
        using QpdfEdit edit = QpdfEdit.Open(pdf);
        QpdfObject D(params (string Key, QpdfObject Value)[] entries)
        {
            QpdfObject d = edit.NewDictionary();
            foreach (var (key, value) in entries)
            {
                edit.Set(d, key, value);
            }

            return d;
        }

        QpdfObject A(params QpdfObject[] items)
        {
            QpdfObject a = edit.NewArray();
            foreach (QpdfObject item in items)
            {
                edit.Append(a, item);
            }

            return a;
        }

        QpdfObject Rect() => A(edit.NewInteger(10), edit.NewInteger(10), edit.NewInteger(50), edit.NewInteger(30));
        QpdfObject File(string name) => edit.MakeIndirect(D(("/Type", edit.NewName("/Filespec")), ("/F", edit.NewText(name)),
            ("/EF", D(("/F", edit.MakeIndirect(edit.NewStream("data"u8)))))));
        QpdfObject Action(string type, params (string Key, QpdfObject Value)[] entries)
        {
            QpdfObject action = D(entries);
            edit.Set(action, "/S", edit.NewName(type));
            return action;
        }

        QpdfObject root = edit.Root, page = edit.Page(0);
        edit.Set(root, "/PieceInfo", D(("/SomeApp", D(("/Private", edit.NewText("internal note"))))));
        edit.Set(page, "/Thumb", edit.MakeIndirect(edit.NewStream("thumbnail"u8)));
        QpdfObject embedded = D(("/Names", A(edit.NewText("a.txt"), File("a.txt"))));
        QpdfObject script = edit.MakeIndirect(Action("/JavaScript", ("/JS", edit.NewText("app.alert(1);"))));
        QpdfObject scripts = D(("/Names", A(edit.NewText("init"), script)));
        edit.Set(root, "/Names", D(("/EmbeddedFiles", embedded), ("/JavaScript", scripts)));
        edit.Set(root, "/AF", A(File("associated.xml")));
        edit.Set(root, "/OpenAction", Action("/Launch", ("/F", edit.NewText("calc.exe"))));
        edit.Set(page, "/AA", D(("/O", Action("/JavaScript", ("/JS", edit.NewText("this.print();"))))));

        QpdfObject annots = edit.Get(page, "/Annots");
        QpdfObject Link(QpdfObject action) => edit.MakeIndirect(D(("/Type", edit.NewName("/Annot")), ("/Subtype", edit.NewName("/Link")), ("/Rect", Rect()), ("/A", action)));
        QpdfObject target = A(edit.Page(1), edit.NewName("/Fit"));
        QpdfObject[] stay =
        [
            Link(Action("/URI", ("/URI", edit.NewText("https://example.com")))),
            Link(Action("/GoTo", ("/D", target))),
            Link(Action("/JavaScript", ("/JS", edit.NewText("app.alert(2);")))),
            edit.MakeIndirect(D(("/Type", edit.NewName("/Annot")), ("/Subtype", edit.NewName("/Widget")), ("/FT", edit.NewName("/Tx")), ("/T", edit.NewText("Name")), ("/Rect", Rect()))),
        ];
        foreach (QpdfObject item in stay)
        {
            edit.Append(annots, item);
        }

        edit.Set(edit.Page(1), "/Annots", A(edit.MakeIndirect(D(("/Type", edit.NewName("/Annot")), ("/Subtype", edit.NewName("/FileAttachment")), ("/Rect", Rect()), ("/FS", File("b.txt"))))));
        return edit.Save();
    }
}
