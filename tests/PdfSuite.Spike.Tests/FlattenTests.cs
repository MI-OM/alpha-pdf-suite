using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>
/// Flattening comments (decisions for review, Q39): each visible comment's appearance becomes part of
/// its page's content, drawn where viewers drew it, and the comment itself is removed. Checked by
/// rendering every page with PDFium before (comments drawn as annotations) and after (drawn as content).
/// </summary>
public sealed class FlattenTests
{
    private static readonly DateTimeOffset When = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly PdfiumEngine _pdfium = new();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void EveryKindOfComment_IsDrawnIntoItsPage_AsItWasShown(int quarterTurns)
    {
        byte[] source = QpdfPages.Rebuild([new(Fixtures.SimpleText())], [new(0, 0, quarterTurns), new(0, 1, 0), new(0, 2, 0)]);
        byte[] annotated = Annotate(source);
        FlattenResult result = QpdfFlatten.FlattenComments(new PageSource(annotated));

        Assert.Equal((7, 0), (result.Flattened, result.Left));
        Assert.Empty(QpdfAnnotations.List(result.Pdf));
        using var before = (PdfiumDocument)_pdfium.Open(annotated);
        using var after = (PdfiumDocument)_pdfium.Open(result.Pdf);
        Assert.Equal(0, after.CountAnnotations(0));
        // A text box's and a stamp's words are now page text, found by search and copied like the rest.
        Assert.StartsWith(before.GetPageText(0).TrimEnd(), after.GetPageText(0), StringComparison.Ordinal);
        Assert.Contains("Flattened text box", after.GetPageText(0), StringComparison.Ordinal);
        Assert.Contains("FINAL", after.GetPageText(0), StringComparison.Ordinal);
        foreach (int page in new[] { 0, 1 })
        {
            AssertSame(Render(before, page), Render(after, page));
        }
    }

    [Fact]
    public void LinksStay_AndHiddenCommentsOrThoseWithoutADrawingAreLeftAsTheyWere()
    {
        byte[] annotated = Annotate(Fixtures.SimpleText());
        byte[] mixed;
        using (QpdfEdit edit = QpdfEdit.Open(annotated))
        {
            QpdfObject annots = edit.Get(edit.Page(0), "/Annots");
            QpdfObject link = Dictionary(edit, ("/Type", edit.NewName("/Annot")), ("/Subtype", edit.NewName("/Link")), ("/Rect", Reals(edit, 72, 72, 200, 92)));
            QpdfObject bare = Dictionary(edit, ("/Type", edit.NewName("/Annot")), ("/Subtype", edit.NewName("/Square")), ("/Rect", Reals(edit, 300, 300, 400, 400)));
            edit.Append(annots, edit.MakeIndirect(link));
            edit.Append(annots, edit.MakeIndirect(bare));

            // The highlight, hidden.
            edit.Set(edit.Items(annots)[0], "/F", edit.NewInteger(2));
            mixed = edit.Save();
        }

        FlattenResult result = QpdfFlatten.FlattenComments(new PageSource(mixed));
        Assert.Equal((6, 2), (result.Flattened, result.Left));
        Assert.Equal(new[] { "/Highlight", "/Square" }, QpdfAnnotations.List(result.Pdf).Select(a => a.Subtype));
        using var after = (PdfiumDocument)_pdfium.Open(result.Pdf);
        Assert.Equal(3, after.CountAnnotations(0));
    }

    [Fact]
    public void ResourcesSharedWithAnotherPage_AreNotChanged_AndOpacityIsKept()
    {
        byte[] shared;
        using (QpdfEdit edit = QpdfEdit.Open(Fixtures.SimpleText()))
        {
            edit.PushInheritedPageAttributes();
            QpdfObject resources = edit.MakeIndirect(edit.NewDictionary());
            QpdfObject first = edit.Get(edit.Page(0), "/Resources");
            foreach (string key in edit.Keys(first))
            {
                edit.Set(resources, key, edit.Get(first, key));
            }

            edit.Set(edit.Page(0), "/Resources", resources);
            edit.Set(edit.Page(1), "/Resources", resources);
            shared = edit.Save();
        }

        byte[] annotated = QpdfAnnotations.Apply(new PageSource(shared), [new AddShape(0, AnnotationKind.Rectangle, new PageRect(300, 300, 400, 400), AnnotationColor.Red, 4)], Geometry(shared), When);
        using (QpdfEdit edit = QpdfEdit.Open(annotated))
        {
            edit.Set(edit.Items(edit.Get(edit.Page(0), "/Annots"))[0], "/CA", edit.NewReal(0.5));
            annotated = edit.Save();
        }

        FlattenResult result = QpdfFlatten.FlattenComments(new PageSource(annotated));
        using (QpdfEdit edit = QpdfEdit.Open(result.Pdf))
        {
            QpdfObject second = edit.Get(edit.Page(1), "/Resources");
            Assert.False(edit.IsDictionary(edit.Get(second, "/XObject")) && edit.Has(edit.Get(second, "/XObject"), "/Flat0"));
            QpdfObject first = edit.Get(edit.Page(0), "/Resources");
            Assert.True(edit.Has(edit.Get(first, "/XObject"), "/Flat0"));
            Assert.Equal(0.5, edit.NumberValue(edit.Get(edit.Get(edit.Get(first, "/ExtGState"), "/FlatGS0"), "/CA")));
        }

        using var before = (PdfiumDocument)_pdfium.Open(annotated);
        using var after = (PdfiumDocument)_pdfium.Open(result.Pdf);
        // The other page is as it was.
        AssertSame(Render(before, 1), Render(after, 1));

        // The rectangle's edge is half see-through once flattened, as /CA says (ISO 32000-2 Table 166).
        // PDFium draws the comment itself ignoring /CA, solid (finding 61).
        byte[] solid = Render(before, 0), flattened = Render(after, 0);
        var (width, _) = before.GetPageSize(0).ToPixels(1.5);
        int i = (((int)(340 * 1.5) * width) + (int)(301 * 1.5)) * 4;
        Assert.True(solid[i + 2] > 180 && solid[i + 1] < 60, "PDFium draws the comment solid red.");
        Assert.True(flattened[i + 2] > 180 && flattened[i + 1] is > 90 and < 200, $"Flattened, it should be half see-through ({flattened[i + 2]},{flattened[i + 1]},{flattened[i]}).");
    }

    [Fact]
    public async Task EncryptionIsKept_PermissionsAreHonoured_AndTheWorkerFlattens()
    {
        byte[] encrypted = QpdfStructure.Encrypt(Annotate(Fixtures.SimpleText()), "user-pass", "owner-pass", new PdfPermissions(Modify: true));
        FlattenResult result = QpdfFlatten.FlattenComments(new PageSource(encrypted, "user-pass"));
        Assert.True(QpdfStructure.IsEncrypted(result.Pdf));
        Assert.Empty(QpdfAnnotations.List(result.Pdf, "user-pass"));

        byte[] restricted = QpdfStructure.Encrypt(Annotate(Fixtures.SimpleText()), string.Empty, "owner-pass", new PdfPermissions(Modify: false));
        Assert.Throws<DocumentChangeNotAllowedException>(() => QpdfFlatten.FlattenComments(new PageSource(restricted)));

        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        using (DocumentSession session = await DocumentSession.OpenAsync(start, encrypted, "user-pass", TestContext.Current.CancellationToken))
        {
            var (pdf, flattened, left) = await session.FlattenCommentsAsync(TestContext.Current.CancellationToken);
            Assert.Equal((7, 0), (flattened, left));
            Assert.Empty(QpdfAnnotations.List(pdf, "user-pass"));
        }

        using (DocumentSession session = await DocumentSession.OpenAsync(start, restricted, null, TestContext.Current.CancellationToken))
        {
            await Assert.ThrowsAsync<DocumentChangeNotAllowedException>(() => session.FlattenCommentsAsync(TestContext.Current.CancellationToken));
        }

        // With the owner password it is allowed, as for other changes.
        using (DocumentSession session = await DocumentSession.OpenAsync(start, restricted, "owner-pass", TestContext.Current.CancellationToken))
        {
            Assert.Equal(7, (await session.FlattenCommentsAsync(TestContext.Current.CancellationToken)).Flattened);
        }
    }

    // A highlight, a strikethrough, a note, a rectangle, a drawing, a text box and a stamp on page 1.
    internal static byte[] Annotate(byte[] source)
    {
        Func<int, PageGeometry> geometry = Geometry(source);
        PageRect heading;
        using (IPdfDocument document = new PdfiumEngine().Open(source))
        {
            PageCharacters characters = document.GetCharacters(0);
            int start = characters.Text.IndexOf("Simple text page 1", StringComparison.Ordinal);
            IReadOnlyList<PageRect> lines = TextSelection.Highlight(characters, start, start + 18);
            heading = new PageRect(lines.Min(r => r.Left), lines.Min(r => r.Top), lines.Max(r => r.Right), lines.Max(r => r.Bottom));
        }

        return QpdfAnnotations.Apply(new PageSource(source), [
            new AddTextMarkup(0, AnnotationKind.Highlight, [heading], AnnotationColor.Yellow),
            new AddTextMarkup(0, AnnotationKind.StrikeOut, [heading], AnnotationColor.Red),
            new AddNote(0, 450, 40, AnnotationColor.Yellow, "Note"),
            new AddShape(0, AnnotationKind.Rectangle, new PageRect(100, 300, 220, 380), AnnotationColor.Blue, 4),
            new AddInk(0, [[new PagePoint(100, 420), new PagePoint(200, 450), new PagePoint(260, 420)]], AnnotationColor.Green, 3),
            new AddTextBox(0, new PageRect(300, 300, 480, 300), "Flattened text box", AnnotationColor.Red),
            new AddStamp(0, StampKind.Final, 300, 420),
        ], geometry, When, AnnotationTests.Fonts.Value);
    }

    private static Func<int, PageGeometry> Geometry(byte[] pdf)
    {
        using IPdfDocument document = new PdfiumEngine().Open(pdf);
        PageGeometry[] pages = [.. Enumerable.Range(0, document.PageCount).Select(document.GetPageGeometry)];
        return page => pages[page];
    }

    // A whole page at 1.5 pixels a point, as BGRA.
    private static byte[] Render(PdfiumDocument document, int page)
    {
        var (width, height) = document.GetPageSize(page).ToPixels(1.5);
        byte[] pixels = new byte[width * height * 4];
        document.RenderRegion(page, 1.5, new PixelRegion(0, 0, width, height), pixels);
        return pixels;
    }

    // The same picture: at most 1 pixel in 500 off by more than a little, as edges may be smoothed differently.
    private static void AssertSame(byte[] before, byte[] after)
    {
        Assert.Equal(before.Length, after.Length);
        int pixels = before.Length / 4, differ = 0;
        for (int i = 0; i < before.Length; i += 4)
        {
            int delta = Math.Max(Math.Abs(before[i] - after[i]), Math.Max(Math.Abs(before[i + 1] - after[i + 1]), Math.Abs(before[i + 2] - after[i + 2])));
            differ += delta > 48 ? 1 : 0;
        }

        Assert.True(differ <= pixels / 500, $"{differ} of {pixels} pixels differ.");
    }

    private static QpdfObject Dictionary(QpdfEdit edit, params (string Key, QpdfObject Value)[] entries)
    {
        QpdfObject dictionary = edit.NewDictionary();
        foreach (var (key, value) in entries)
        {
            edit.Set(dictionary, key, value);
        }

        return dictionary;
    }

    private static QpdfObject Reals(QpdfEdit edit, params double[] values)
    {
        QpdfObject array = edit.NewArray();
        foreach (double value in values)
        {
            edit.Append(array, edit.NewReal(value));
        }

        return array;
    }
}
