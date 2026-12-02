using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>
/// Comments: highlight, underline, strikethrough and notes (roadmap Milestone 2: "annotations survive
/// save/reopen cycles", and "regression tests cover rendering and text extraction after annotation
/// changes"). qpdf writes them; every result is checked by reading it back with PDFium, which draws
/// them from the appearance streams written, as any other viewer would.
/// </summary>
public sealed class AnnotationTests
{
    private const string Heading = "Simple text page 1";
    private static readonly DateTimeOffset When = new(2026, 12, 1, 12, 30, 0, TimeSpan.FromHours(-5));

    private readonly PdfiumEngine _pdfium = new();

    [Fact]
    public void AHighlight_IsDrawnUnderTheText_AndLeavesTheTextAsItWas()
    {
        byte[] source = Fixtures.SimpleText();
        (PageRect[] lines, string before) = HeadingLines(source);

        byte[] result = Apply(source, new AddTextMarkup(0, AnnotationKind.Highlight, lines, AnnotationColor.Yellow));

        using var document = (PdfiumDocument)_pdfium.Open(result);
        Assert.Equal(1, document.CountAnnotations(0));
        Assert.Equal(before, document.GetPageText(0));

        // Yellow where the highlight is, and the text still dark on top of it: the appearance multiplies.
        byte[] pixels = Render(document, Union(lines));
        Assert.Contains(Pixels(pixels), p => p.R > 200 && p.G > 170 && p.B < 90);
        Assert.Contains(Pixels(pixels), p => p.R < 90 && p.G < 90 && p.B < 90);

        using QpdfEdit edit = QpdfEdit.Open(result);
        QpdfObject annotation = edit.Items(edit.Get(edit.Page(0), "/Annots"))[0];
        QpdfObject appearance = edit.StreamDictionary(edit.Get(edit.Get(annotation, "/AP"), "/N"));
        QpdfObject state = edit.Get(edit.Get(edit.Get(appearance, "/Resources"), "/ExtGState"), "/GS0");
        Assert.True(edit.IsName(edit.Get(state, "/BM"), "/Multiply"));
        Assert.Equal(8 * lines.Length, edit.Items(edit.Get(annotation, "/QuadPoints")).Count);
        Assert.False(edit.Has(annotation, "/T"));
        Assert.Equal("D:20261201173000Z", edit.Text(edit.Get(annotation, "/M")));
    }

    [Theory]
    [InlineData(AnnotationKind.Underline)]
    [InlineData(AnnotationKind.StrikeOut)]
    [InlineData(AnnotationKind.Squiggly)]
    public void UnderlinesAndStrikethroughs_AreDrawnInTheirColour(AnnotationKind kind)
    {
        byte[] source = Fixtures.SimpleText();
        (PageRect[] lines, _) = HeadingLines(source);

        byte[] result = Apply(source, new AddTextMarkup(0, kind, lines, AnnotationColor.Red));

        using var document = (PdfiumDocument)_pdfium.Open(result);
        Assert.Contains(Pixels(Render(document, Union(lines))), p => p.R > 150 && p.G < 90 && p.B < 90);
        QpdfAnnotation listed = Assert.Single(QpdfAnnotations.List(result));
        Assert.Equal(kind, QpdfAnnotations.KindOf(listed.Subtype));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ANote_IsWhereTheReaderPutIt_AndUpright_OnAPageTurnedAnyWay(int quarterTurns)
    {
        byte[] source = QpdfPages.Rebuild([new(Fixtures.SimpleText())], [new(0, 0, quarterTurns)]);
        byte[] result = Apply(source, new AddNote(0, 100, 150, AnnotationColor.Yellow, "Check this figure."));

        using var document = (PdfiumDocument)_pdfium.Open(result);
        PageGeometry geometry = document.GetPageGeometry(0);
        QpdfAnnotation note = Assert.Single(QpdfAnnotations.List(result));
        Assert.Equal("/Text", note.Subtype);
        Assert.Equal("Check this figure.", note.Contents);

        PageRect shown = geometry.ToDisplay(note.Rect.Left, note.Rect.Bottom, note.Rect.Right, note.Rect.Top);
        Assert.Equal(new PageRect(100, 150, 120, 170), Round(shown));

        // Drawn there: its colour inside the box, and the icon's lines run across the page as shown,
        // so a row through the top line is dark across most of the icon's width.
        byte[] pixels = Render(document, shown, out int width, out int height);
        Assert.Contains(Pixels(pixels), p => p.R > 200 && p.G > 170 && p.B < 90);
        int darkRows = Enumerable.Range(0, height).Count(y => Enumerable.Range(0, width).Count(x => pixels[(((y * width) + x) * 4) + 2] < 100) > width / 2);
        int darkColumns = Enumerable.Range(0, width).Count(x => Enumerable.Range(0, height).Count(y => pixels[(((y * width) + x) * 4) + 2] < 100) > height / 2);
        Assert.True(darkRows > darkColumns, $"The icon's lines should run across ({darkRows} dark rows, {darkColumns} dark columns).");
    }

    [Fact]
    public void Comments_SurviveSaveAndReopenCycles()
    {
        byte[] source = Fixtures.SimpleText();
        (PageRect[] lines, string text) = HeadingLines(source);

        // Cycle 1: a highlight and a note.
        byte[] first = Apply(source,
            new AddTextMarkup(0, AnnotationKind.Highlight, lines, AnnotationColor.Yellow, "Title"),
            new AddNote(1, 50, 50, AnnotationColor.Yellow, "First note"));

        // Cycle 2: a strikethrough on page 3, and the note's comment changed.
        QpdfAnnotation firstNote = QpdfAnnotations.List(first).Single(a => a.Subtype == "/Text");
        byte[] second = Apply(first,
            new AddTextMarkup(2, AnnotationKind.StrikeOut, [new PageRect(72, 72, 300, 90)], AnnotationColor.Red),
            new SetAnnotationComment(1, firstNote.Index, "Changed note"));

        // Cycle 3: the highlight removed.
        QpdfAnnotation highlight = QpdfAnnotations.List(second).Single(a => a.Subtype == "/Highlight");
        byte[] third = Apply(second, new RemoveAnnotation(0, highlight.Index));

        IReadOnlyList<QpdfAnnotation> listed = QpdfAnnotations.List(third);
        Assert.Equal(new[] { "/Text", "/StrikeOut" }, listed.Select(a => a.Subtype));
        Assert.Equal("Changed note", listed[0].Contents);

        // Saving again without changes keeps everything; the text is untouched throughout.
        byte[] fourth = Apply(third);
        Assert.Equal(listed.Select(a => (a.PageIndex, a.Subtype, a.Contents)), QpdfAnnotations.List(fourth).Select(a => (a.PageIndex, a.Subtype, a.Contents)));
        using IPdfDocument document = _pdfium.Open(fourth);
        Assert.Equal(text, document.GetPageText(0));
        Assert.Equal(3, document.PageCount);
    }

    [Fact]
    public void Removing_ACommentRemovesItsPopUp_AndLinksCannotBeRemoved()
    {
        byte[] withNote = Apply(Fixtures.SimpleText(), new AddNote(0, 50, 50, AnnotationColor.Yellow, "Note"));

        // Give the note a pop-up, and the page a link, as other applications write them.
        byte[] prepared;
        using (QpdfEdit edit = QpdfEdit.Open(withNote))
        {
            QpdfObject page = edit.Page(0);
            QpdfObject note = edit.Items(edit.Get(page, "/Annots"))[0];
            QpdfObject popup = edit.NewDictionary();
            edit.Set(popup, "/Type", edit.NewName("/Annot"));
            edit.Set(popup, "/Subtype", edit.NewName("/Popup"));
            edit.Set(popup, "/Rect", Numbers(edit, 100, 100, 200, 160));
            edit.Set(popup, "/Parent", note);
            popup = edit.MakeIndirect(popup);
            edit.Set(note, "/Popup", popup);

            QpdfObject link = edit.NewDictionary();
            edit.Set(link, "/Type", edit.NewName("/Annot"));
            edit.Set(link, "/Subtype", edit.NewName("/Link"));
            edit.Set(link, "/Rect", Numbers(edit, 10, 10, 40, 40));
            link = edit.MakeIndirect(link);

            QpdfObject annots = edit.NewArray();
            edit.Append(annots, link);
            edit.Append(annots, note);
            edit.Append(annots, popup);
            edit.Set(page, "/Annots", annots);
            prepared = edit.Save();
        }

        // Only the note is listed: the link and the pop-up are not comments.
        QpdfAnnotation listed = Assert.Single(QpdfAnnotations.List(prepared));
        Assert.Equal(1, listed.Index);
        Assert.Throws<ArgumentException>(() => Apply(prepared, new RemoveAnnotation(0, 0)));
        Assert.Throws<ArgumentException>(() => Apply(prepared, new RemoveAnnotation(0, 2)));
        Assert.Throws<ArgumentException>(() => Apply(prepared, new RemoveAnnotation(0, 3)));

        byte[] removed = Apply(prepared, new RemoveAnnotation(0, 1));
        using (QpdfEdit edit = QpdfEdit.Open(removed))
        {
            QpdfObject remaining = Assert.Single(edit.Items(edit.Get(edit.Page(0), "/Annots")));
            Assert.True(edit.IsName(edit.Get(remaining, "/Subtype"), "/Link"));
        }
    }

    [Fact]
    public void AnEncryptedDocument_StaysEncrypted_AndOneThatForbidsComments_IsRefused()
    {
        byte[] encrypted = QpdfStructure.Encrypt(Fixtures.SimpleText(), "user-pass", "owner-pass", new PdfPermissions());
        byte[] result = QpdfAnnotations.Apply(new PageSource(encrypted, "user-pass"), [new AddNote(0, 10, 10, AnnotationColor.Yellow, "Kept")], Upright(encrypted, "user-pass"), When);
        Assert.True(QpdfStructure.IsEncrypted(result));
        Assert.Equal("Kept", Assert.Single(QpdfAnnotations.List(result, "user-pass")).Contents);

        byte[] restricted = QpdfStructure.Encrypt(Fixtures.SimpleText(), string.Empty, "owner-pass", new PdfPermissions(AnnotateAndFillForms: false));
        AnnotationEdit[] note = [new AddNote(0, 10, 10, AnnotationColor.Yellow, "No")];
        Assert.Throws<AnnotationsNotAllowedException>(() => QpdfAnnotations.Apply(new PageSource(restricted), note, Upright(restricted, null), When));
        byte[] allowed = QpdfAnnotations.Apply(new PageSource(restricted, "owner-pass", OwnerAccess: true), note, Upright(restricted, "owner-pass"), When);
        Assert.Single(QpdfAnnotations.List(allowed, "owner-pass"));
    }

    [Fact]
    public void ImpossibleChanges_AreRejected()
    {
        byte[] source = Fixtures.SimpleText();
        Assert.Throws<ArgumentException>(() => Apply(source, new AddNote(3, 10, 10, AnnotationColor.Yellow, "x")));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddTextMarkup(0, AnnotationKind.Highlight, [], AnnotationColor.Yellow)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddTextMarkup(0, AnnotationKind.Note, [new PageRect(1, 1, 5, 5)], AnnotationColor.Yellow)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddTextMarkup(0, AnnotationKind.Highlight, [new PageRect(double.NaN, 1, 5, 5)], AnnotationColor.Yellow)));
        Assert.Throws<ArgumentException>(() => Apply(source, new SetAnnotationComment(0, 0, "x")));
        Assert.Throws<ArgumentException>(() => Apply(source, new RemoveAnnotation(0, -1)));
    }

    [Fact]
    public async Task ThroughTheWorker_CommentsAreAdded_Listed_WithTheirMarkedText_AndRemoved()
    {
        byte[] encrypted = QpdfStructure.Encrypt(Fixtures.SimpleText(), "user-pass", "owner-pass", new PdfPermissions());
        PageRect[] lines;
        using (IPdfDocument document = _pdfium.Open(encrypted, "user-pass"))
        {
            PageCharacters characters = document.GetCharacters(0);
            int at = characters.Text.IndexOf(Heading, StringComparison.Ordinal);
            lines = [.. TextSelection.Highlight(characters, at, at + Heading.Length)];
        }

        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        byte[] annotated;
        using (DocumentSession session = await DocumentSession.OpenAsync(start, encrypted, "user-pass", Ct))
        {
            annotated = await session.EditAnnotationsAsync(
                [new AddTextMarkup(0, AnnotationKind.Highlight, lines, AnnotationColor.Yellow, Author: "Marker"), new AddNote(1, 30, 40, AnnotationColor.Blue, "On page 2", "Reviewer")], Ct);
        }

        Assert.True(QpdfStructure.IsEncrypted(annotated));
        using (DocumentSession session = await DocumentSession.OpenAsync(start, annotated, "user-pass", Ct))
        {
            IReadOnlyList<PageAnnotation> listed = await session.GetAnnotationsAsync(Ct);
            Assert.Equal(2, listed.Count);

            PageAnnotation highlight = listed[0];
            Assert.Equal(AnnotationKind.Highlight, highlight.Kind);
            Assert.Equal(Heading, highlight.MarkedText);
            Assert.Equal(AnnotationColor.Yellow.R, highlight.Color!.Value.R, 3);
            Assert.InRange(highlight.Bounds.Left, lines[0].Left - 0.01, lines[0].Left + 0.01);
            Assert.NotNull(highlight.Modified);

            PageAnnotation note = listed[1];
            Assert.Equal((1, AnnotationKind.Note, "Text", "On page 2", "Reviewer"), (note.PageIndex, note.Kind, note.Subtype, note.Contents, note.Author));
            Assert.Equal("Marker", highlight.Author);
            Assert.Equal(new PageRect(30, 40, 50, 60), Round(note.Bounds));

            byte[] removed = await session.EditAnnotationsAsync([new RemoveAnnotation(note.PageIndex, note.Index)], Ct);
            Assert.Single(QpdfAnnotations.List(removed, "user-pass"));

            byte[] recoloured = await session.EditAnnotationsAsync([new SetAnnotationColor(note.PageIndex, note.Index, AnnotationColor.Red)], Ct);
            Assert.Equal(AnnotationColor.Red.R, QpdfAnnotations.List(recoloured, "user-pass")[1].Color!.Value.R, 3);
        }

        byte[] restricted = QpdfStructure.Encrypt(Fixtures.SimpleText(), string.Empty, "owner-pass", new PdfPermissions(AnnotateAndFillForms: false));
        using (DocumentSession session = await DocumentSession.OpenAsync(start, restricted, null, Ct))
        {
            await Assert.ThrowsAsync<AnnotationsNotAllowedException>(() => session.EditAnnotationsAsync([new AddNote(0, 1, 1, AnnotationColor.Yellow, "x")], Ct));
        }

        // With the owner password the worker allows it, as it does for page changes.
        using (DocumentSession session = await DocumentSession.OpenAsync(start, restricted, "owner-pass", Ct))
        {
            byte[] owner = await session.EditAnnotationsAsync([new AddNote(0, 1, 1, AnnotationColor.Yellow, "x")], Ct);
            Assert.Single(QpdfAnnotations.List(owner, "owner-pass"));
        }
    }

    [Fact]
    public void Recolouring_RedrawsAComment_InItsNewColour()
    {
        byte[] source = Fixtures.SimpleText();
        (PageRect[] lines, _) = HeadingLines(source);
        var noteBox = new PageRect(400, 40, 420, 60);
        byte[] first = Apply(source,
            new AddTextMarkup(0, AnnotationKind.Highlight, lines, AnnotationColor.Yellow),
            new AddNote(0, noteBox.Left, noteBox.Top, AnnotationColor.Yellow, "Note"));

        IReadOnlyList<QpdfAnnotation> listed = QpdfAnnotations.List(first);
        var blue = new AnnotationColor(0.55, 0.8, 1);
        byte[] recoloured = Apply(first, [.. listed.Select(a => (AnnotationEdit)new SetAnnotationColor(0, a.Index, blue))]);

        using var document = (PdfiumDocument)_pdfium.Open(recoloured);
        Assert.DoesNotContain(Pixels(Render(document, Union(lines))), p => p.R > 200 && p.G > 170 && p.B < 90);
        Assert.Contains(Pixels(Render(document, Union(lines))), p => p.B > 220 && p.R < 180 && p.G > 170);
        Assert.Contains(Pixels(Render(document, noteBox)), p => p.B > 220 && p.R < 180 && p.G > 170);
        Assert.All(QpdfAnnotations.List(recoloured), a => Assert.Equal(blue.R, a.Color!.Value.R, 3));
        Assert.Equal(listed.Select(a => a.Rect), QpdfAnnotations.List(recoloured).Select(a => a.Rect));
    }

    [Fact]
    public void Recolouring_DrawsAnotherApplicationsHighlightAndLine_AndRefusesAMissingComment()
    {
        // A highlight as some applications write it: /QuadPoints and /C, no appearance stream,
        // and a rectangle larger than its line. Beside it, a line annotation, which is not drawn here.
        byte[] source = Fixtures.SimpleText();
        (PageRect[] lines, _) = HeadingLines(source);
        PageRect line = Union(lines);
        double top = 792 - line.Top, bottom = 792 - line.Bottom;
        byte[] foreign;
        using (QpdfEdit edit = QpdfEdit.Open(source))
        {
            QpdfObject highlight = edit.NewDictionary();
            edit.Set(highlight, "/Type", edit.NewName("/Annot"));
            edit.Set(highlight, "/Subtype", edit.NewName("/Highlight"));
            edit.Set(highlight, "/Rect", Reals(edit, line.Left - 5, bottom - 5, line.Right + 5, top + 5));
            edit.Set(highlight, "/QuadPoints", Reals(edit, line.Left, top, line.Right, top, line.Left, bottom, line.Right, bottom));
            edit.Set(highlight, "/C", Reals(edit, 1, 1, 0));
            QpdfObject lineAnnotation = edit.NewDictionary();
            edit.Set(lineAnnotation, "/Type", edit.NewName("/Annot"));
            edit.Set(lineAnnotation, "/Subtype", edit.NewName("/Line"));
            edit.Set(lineAnnotation, "/Rect", Numbers(edit, 300, 300, 400, 400));
            edit.Set(lineAnnotation, "/L", Numbers(edit, 300, 300, 400, 400));
            QpdfObject annots = edit.NewArray();
            edit.Append(annots, edit.MakeIndirect(highlight));
            edit.Append(annots, edit.MakeIndirect(lineAnnotation));
            edit.Set(edit.Page(0), "/Annots", annots);
            foreign = edit.Save();
        }

        byte[] recoloured = Apply(foreign, new SetAnnotationColor(0, 0, AnnotationColor.Red));
        using (var document = (PdfiumDocument)_pdfium.Open(recoloured))
        {
            Assert.Contains(Pixels(Render(document, line)), p => p.R > 200 && p.G < 120 && p.B < 120);
        }

        using (QpdfEdit edit = QpdfEdit.Open(recoloured))
        {
            QpdfObject highlight = edit.Items(edit.Get(edit.Page(0), "/Annots"))[0];
            Assert.True(edit.IsStream(edit.Get(edit.Get(highlight, "/AP"), "/N")));
        }

        // Since Q80 a line is drawn again in its new colour, from its /L.
        byte[] redLine = Apply(foreign, new SetAnnotationColor(0, 1, AnnotationColor.Red));
        using (QpdfEdit edit = QpdfEdit.Open(redLine))
        {
            QpdfObject drawn = edit.Items(edit.Get(edit.Page(0), "/Annots"))[1];
            Assert.True(edit.IsStream(edit.Get(edit.Get(drawn, "/AP"), "/N")));
            Assert.Equal(AnnotationColor.Red.R, edit.NumberValue(edit.Items(edit.Get(drawn, "/C"))[0]), 3);
        }

        Assert.Throws<ArgumentException>(() => Apply(foreign, new SetAnnotationColor(0, 2, AnnotationColor.Red)));
    }

    [Theory]
    [InlineData(AnnotationKind.Rectangle, 0)]
    [InlineData(AnnotationKind.Rectangle, 1)]
    [InlineData(AnnotationKind.Ellipse, 0)]
    [InlineData(AnnotationKind.Ellipse, 3)]
    public void RectanglesAndEllipses_AreOutlinedInsideWhereTheReaderDrewThem_OnAPageTurnedAnyWay(AnnotationKind kind, int quarterTurns)
    {
        byte[] source = QpdfPages.Rebuild([new(Fixtures.SimpleText())], [new(0, 0, quarterTurns)]);
        var drawn = new PageRect(100, 300, 220, 380);
        byte[] result = Apply(source, new AddShape(0, kind, drawn, AnnotationColor.Red, 4, Author: "Shaper"));

        using var document = (PdfiumDocument)_pdfium.Open(result);
        PageGeometry geometry = document.GetPageGeometry(0);
        QpdfAnnotation shape = Assert.Single(QpdfAnnotations.List(result));
        Assert.Equal(kind, QpdfAnnotations.KindOf(shape.Subtype));
        Assert.Equal("Shaper", shape.Author);
        Assert.Equal(drawn, Round(geometry.ToDisplay(shape.Rect.Left, shape.Rect.Bottom, shape.Rect.Right, shape.Rect.Top)));

        // At 2 pixels a point the 4-point line covers the 8 pixels inside each edge. The middle of
        // each edge is red for both shapes; the corners only for a rectangle; the middle for neither.
        byte[] pixels = Render(document, drawn, out int width, out int height);
        bool Red(int x, int y) => pixels[(((y * width) + x) * 4) + 2] > 150 && pixels[(((y * width) + x) * 4) + 1] < 90;
        Assert.True(Red(4, height / 2) && Red(width - 5, height / 2) && Red(width / 2, 4) && Red(width / 2, height - 5), "Each edge's middle should be red.");
        Assert.Equal(kind == AnnotationKind.Rectangle, Red(4, 4));
        Assert.False(Red(width / 2, height / 2));
        Assert.False(Red(12, height / 2));

        using QpdfEdit edit = QpdfEdit.Open(result);
        QpdfObject annotation = edit.Items(edit.Get(edit.Page(0), "/Annots"))[0];
        Assert.Equal(4, edit.NumberValue(edit.Get(edit.Get(annotation, "/BS"), "/W")));
        Assert.False(edit.Has(annotation, "/IC"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ADrawing_FollowsItsStrokes_WithRoundEnds_OnAPageTurnedAnyWay(int quarterTurns)
    {
        byte[] source = QpdfPages.Rebuild([new(Fixtures.SimpleText())], [new(0, 0, quarterTurns)]);
        PagePoint[] line = [new(100, 400), new(160, 400), new(220, 400)];
        PagePoint[] dot = [new(300, 400)];
        byte[] result = Apply(source, new AddInk(0, [line, dot], AnnotationColor.Blue, 6));

        using var document = (PdfiumDocument)_pdfium.Open(result);
        PageGeometry geometry = document.GetPageGeometry(0);
        QpdfAnnotation drawing = Assert.Single(QpdfAnnotations.List(result));
        Assert.Equal(AnnotationKind.Drawing, QpdfAnnotations.KindOf(drawing.Subtype));
        Assert.Equal(new PageRect(97, 397, 303, 403), Round(geometry.ToDisplay(drawing.Rect.Left, drawing.Rect.Bottom, drawing.Rect.Right, drawing.Rect.Top)));

        static bool Blue((byte R, byte G, byte B) p) => p.B > 150 && p.R < 120 && p.G < 160;
        Assert.Contains(Pixels(Render(document, new PageRect(150, 398, 170, 402))), Blue);
        Assert.Contains(Pixels(Render(document, new PageRect(298, 398, 302, 402))), Blue);
        Assert.DoesNotContain(Pixels(Render(document, new PageRect(150, 406, 170, 412))), Blue);
        Assert.DoesNotContain(Pixels(Render(document, new PageRect(240, 398, 280, 402))), Blue);

        using QpdfEdit edit = QpdfEdit.Open(result);
        QpdfObject annotation = edit.Items(edit.Get(edit.Page(0), "/Annots"))[0];
        IReadOnlyList<QpdfObject> strokes = edit.Items(edit.Get(annotation, "/InkList"));
        Assert.Equal(new[] { 6, 2 }, strokes.Select(s => edit.Items(s).Count));
    }

    [Fact]
    public void ShapesAndDrawings_ChangeColour_AndKeepTheirLook()
    {
        byte[] source = Fixtures.SimpleText();
        var box = new PageRect(100, 300, 220, 380);
        byte[] first = Apply(source,
            new AddShape(0, AnnotationKind.Ellipse, box, AnnotationColor.Red, 4),
            new AddInk(0, [[new PagePoint(100, 450), new PagePoint(220, 450)]], AnnotationColor.Red, 6));

        byte[] recoloured = Apply(first, new SetAnnotationColor(0, 0, AnnotationColor.Blue), new SetAnnotationColor(0, 1, AnnotationColor.Blue));
        using (var document = (PdfiumDocument)_pdfium.Open(recoloured))
        {
            foreach (PageRect area in new[] { box, new PageRect(100, 445, 220, 455) })
            {
                Assert.DoesNotContain(Pixels(Render(document, area)), p => p.R > 150 && p.G < 90 && p.B < 90);
                Assert.Contains(Pixels(Render(document, area)), p => p.B > 150 && p.R < 120 && p.G < 160);
            }
        }

        using (QpdfEdit edit = QpdfEdit.Open(recoloured))
        {
            IReadOnlyList<QpdfObject> annots = edit.Items(edit.Get(edit.Page(0), "/Annots"));
            Assert.Equal(new[] { 4d, 6d }, annots.Select(a => edit.NumberValue(edit.Get(edit.Get(a, "/BS"), "/W"))));
        }

        // A filled, dashed rectangle as another application writes one, without an appearance:
        // redrawn in the new colour with its fill and dashes. One with a cloud border is refused.
        byte[] foreign;
        using (QpdfEdit edit = QpdfEdit.Open(source))
        {
            QpdfObject square = edit.NewDictionary();
            edit.Set(square, "/Type", edit.NewName("/Annot"));
            edit.Set(square, "/Subtype", edit.NewName("/Square"));
            edit.Set(square, "/Rect", Numbers(edit, 100, 300, 200, 400));
            edit.Set(square, "/IC", Reals(edit, 1, 1, 0));
            QpdfObject style = edit.NewDictionary();
            edit.Set(style, "/W", edit.NewInteger(3));
            edit.Set(style, "/S", edit.NewName("/D"));
            edit.Set(style, "/D", Numbers(edit, 6, 3));
            edit.Set(square, "/BS", style);
            QpdfObject cloudy = edit.NewDictionary();
            edit.Set(cloudy, "/Type", edit.NewName("/Annot"));
            edit.Set(cloudy, "/Subtype", edit.NewName("/Circle"));
            edit.Set(cloudy, "/Rect", Numbers(edit, 300, 300, 400, 400));
            QpdfObject effect = edit.NewDictionary();
            edit.Set(effect, "/S", edit.NewName("/C"));
            edit.Set(cloudy, "/BE", effect);
            QpdfObject annots = edit.NewArray();
            edit.Append(annots, edit.MakeIndirect(square));
            edit.Append(annots, edit.MakeIndirect(cloudy));
            edit.Set(edit.Page(0), "/Annots", annots);
            foreign = edit.Save();
        }

        byte[] redrawn = Apply(foreign, new SetAnnotationColor(0, 0, AnnotationColor.Red));
        using (var document = (PdfiumDocument)_pdfium.Open(redrawn))
        {
            // PDF space (100, 300)-(200, 400) is (100, 392)-(200, 492) on the upright page as shown.
            byte[] pixels = Render(document, new PageRect(100, 392, 200, 492));
            Assert.Contains(Pixels(pixels), p => p.R > 200 && p.G > 170 && p.B < 90);
            Assert.Contains(Pixels(pixels), p => p.R > 150 && p.G < 90 && p.B < 90);
        }

        Assert.Throws<ArgumentException>(() => Apply(foreign, new SetAnnotationColor(0, 1, AnnotationColor.Red)));
    }

    [Fact]
    public void ImpossibleShapesAndDrawings_AreRejected()
    {
        byte[] source = Fixtures.SimpleText();
        var box = new PageRect(10, 10, 100, 100);
        Assert.Throws<ArgumentException>(() => Apply(source, new AddShape(0, AnnotationKind.Note, box, AnnotationColor.Red)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddShape(0, AnnotationKind.Rectangle, box, AnnotationColor.Red, 0)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddShape(0, AnnotationKind.Rectangle, box, AnnotationColor.Red, double.NaN)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddShape(0, AnnotationKind.Rectangle, box, AnnotationColor.Red, AddShape.MaxWidth + 1)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddShape(0, AnnotationKind.Ellipse, new PageRect(10, 10, 12, 100), AnnotationColor.Red)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddShape(0, AnnotationKind.Ellipse, new PageRect(-50, -50, -10, -10), AnnotationColor.Red)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddInk(0, [], AnnotationColor.Red)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddInk(0, [[new PagePoint(double.NaN, 1)]], AnnotationColor.Red)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddInk(0, [[.. Enumerable.Range(0, AddInk.MaxPoints + 1).Select(i => new PagePoint(i % 500, 10))]], AnnotationColor.Red)));

        // A shape drawn past the page's edge is kept on the page.
        byte[] kept = Apply(source, new AddShape(0, AnnotationKind.Rectangle, new PageRect(500, 700, 900, 900), AnnotationColor.Red));
        var rect = Assert.Single(QpdfAnnotations.List(kept)).Rect;
        Assert.Equal((500d, 0d, 612d, 92d), (rect.Left, rect.Bottom, rect.Right, rect.Top));
    }

    [Fact]
    public async Task ThroughTheWorker_ShapesAndDrawingsAreAdded_AndListed()
    {
        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        using DocumentSession session = await DocumentSession.OpenAsync(start, Fixtures.SimpleText(), null, Ct);
        PagePoint[][] strokes = [[new(50, 500), new(80, 520), new(110, 500)], [new(130, 510)]];
        byte[] drawn = await session.EditAnnotationsAsync([
            new AddShape(0, AnnotationKind.Rectangle, new PageRect(50, 300, 150, 360), AnnotationColor.Red, 2, "Boxed", "Reviewer"),
            new AddShape(1, AnnotationKind.Ellipse, new PageRect(60, 60, 160, 120), AnnotationColor.Green, 3),
            new AddInk(2, strokes, AnnotationColor.Blue, 2.5, Author: "Reviewer"),
        ], Ct);

        IReadOnlyList<QpdfAnnotation> written = QpdfAnnotations.List(drawn);
        Assert.Equal(new[] { "/Square", "/Circle", "/Ink" }, written.Select(a => a.Subtype));
        using DocumentSession reopened = await DocumentSession.OpenAsync(start, drawn, null, Ct);
        IReadOnlyList<PageAnnotation> listed = await reopened.GetAnnotationsAsync(Ct);
        Assert.Equal(
            new[] { (0, AnnotationKind.Rectangle, "Boxed", "Reviewer"), (1, AnnotationKind.Ellipse, "", ""), (2, AnnotationKind.Drawing, "", "Reviewer") },
            listed.Select(a => (a.PageIndex, a.Kind, a.Contents, a.Author)));
        Assert.Equal(new PageRect(50, 300, 150, 360), Round(listed[0].Bounds));
        // The drawing's points, with half its 2.5-point line around them.
        PageRect ink = listed[2].Bounds;
        Assert.Equal((48.75, 498.75, 131.25, 521.25), (Math.Round(ink.Left, 2), Math.Round(ink.Top, 2), Math.Round(ink.Right, 2), Math.Round(ink.Bottom, 2)));
    }

    [Fact]
    public void TheWorkerMessage_RefusesADrawingWithTooManyPoints()
    {
        PagePoint[] stroke = [.. Enumerable.Range(0, 6_000).Select(i => new PagePoint(i % 500, 10))];
        AnnotationEdit[] edits = [new AddInk(0, [stroke, stroke], AnnotationColor.Red)];
        byte[] buffer = new byte[AnnotationWire.SizeOf(edits)];
        var writer = new PayloadWriter(buffer);
        AnnotationWire.Write(ref writer, edits);
        Assert.Throws<InvalidDataException>(() =>
        {
            var reader = new PayloadReader(buffer);
            return AnnotationWire.ReadEdits(ref reader);
        });

        AnnotationEdit[] fine =
        [
            new AddInk(0, [stroke], AnnotationColor.Red, 3, "Comment", "Author"),
            new AddShape(1, AnnotationKind.Ellipse, new PageRect(1, 2, 30, 40), AnnotationColor.Blue, 5),
            new AddTextBox(2, new PageRect(5, 6, 70, 80), "Text\nbox", AnnotationColor.Green, 9, "Writer"),
            new AddStamp(3, StampKind.ForComment, 11, 12, "Stamper"),
            new ResizeAnnotation(4, 2, new PageRect(10, 20, 130, 140)),
            new AddSignature(5, 50, 60, 180, [[new PagePoint(1, 2), new PagePoint(3, 4)]], "Typed", "Signer"),
        ];
        buffer = new byte[AnnotationWire.SizeOf(fine)];
        writer = new PayloadWriter(buffer);
        AnnotationWire.Write(ref writer, fine);
        var read = new PayloadReader(buffer);
        IReadOnlyList<AnnotationEdit> back = AnnotationWire.ReadEdits(ref read);
        var ink = Assert.IsType<AddInk>(back[0]);
        Assert.Equal((3d, "Comment", "Author", 6_000), (ink.Width, ink.Comment, ink.Author, ink.Strokes[0].Count));
        Assert.Equal(fine[1], back[1]);
        Assert.Equal(fine[2], back[2]);
        Assert.Equal(fine[3], back[3]);
        Assert.Equal(fine[4], back[4]);
        var signature = Assert.IsType<AddSignature>(back[5]);
        Assert.Equal((50d, 60d, 180d, "Typed", "Signer", 2), (signature.X, signature.Y, signature.Width, signature.Text, signature.Author, signature.Strokes[0].Count));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Resizing_ARectangle_RedrawsItToFill_WithItsLineAsWideAsBefore(int quarterTurns)
    {
        byte[] first = Apply(BlankPage(quarterTurns), new AddShape(0, AnnotationKind.Rectangle, new PageRect(100, 200, 200, 260), AnnotationColor.Red, 4));
        byte[] resized = Apply(first, new ResizeAnnotation(0, 0, new PageRect(100, 200, 300, 360)));

        using var document = (PdfiumDocument)_pdfium.Open(resized);
        QpdfAnnotation shape = Assert.Single(QpdfAnnotations.List(resized));
        PageRect shown = Round(document.GetPageGeometry(0).ToDisplay(shape.Rect.Left, shape.Rect.Bottom, shape.Rect.Right, shape.Rect.Top));
        Assert.Equal(new PageRect(100, 200, 300, 360), shown);

        // The new right edge is drawn; the old one, now inside, is not.
        static bool Red((byte R, byte G, byte B) p) => p.R > 150 && p.G < 90 && p.B < 90;
        Assert.Contains(Pixels(Render(document, new PageRect(296, 260, 300, 300))), Red);
        Assert.DoesNotContain(Pixels(Render(document, new PageRect(194, 220, 200, 240))), Red);

        using QpdfEdit edit = QpdfEdit.Open(resized);
        QpdfObject annotation = edit.Items(edit.Get(edit.Page(0), "/Annots"))[0];
        Assert.Equal(4, edit.NumberValue(edit.Get(edit.Get(annotation, "/BS"), "/W")));
    }

    [Fact]
    public void Resizing_ADrawing_StretchesItsPoints_TextBoxesWrapAgain_AndStampsKeepTheirProportions()
    {
        byte[] first = Apply(BlankPage(0),
            new AddInk(0, [[new PagePoint(100, 100), new PagePoint(150, 120)]], AnnotationColor.Blue, 2),
            new AddTextBox(0, new PageRect(300, 300, 400, 300), "A text box with enough words to wrap over several lines", AnnotationColor.Red),
            new AddStamp(0, StampKind.Draft, 300, 500));
        IReadOnlyList<QpdfAnnotation> before = QpdfAnnotations.List(first);
        double stampWidth = before[2].Rect.Right - before[2].Rect.Left, stampHeight = before[2].Rect.Top - before[2].Rect.Bottom;

        byte[] resized = Apply(first,
            new ResizeAnnotation(0, 0, new PageRect(99, 99, 201, 141)),
            new ResizeAnnotation(0, 1, new PageRect(300, 300, 560, 310)),
            new ResizeAnnotation(0, 2, new PageRect(300, 500, 300 + (2 * stampWidth), 501)));
        IReadOnlyList<QpdfAnnotation> after = QpdfAnnotations.List(resized);

        // The drawing's two points move to the corners of the new rectangle, inside half the 2-point line.
        using (QpdfEdit edit = QpdfEdit.Open(resized))
        {
            QpdfObject ink = edit.Items(edit.Get(edit.Page(0), "/Annots"))[0];
            double[] points = [.. edit.Items(edit.Items(edit.Get(ink, "/InkList"))[0]).Select(edit.NumberValue)];
            Assert.Equal(new[] { 100d, 692d, 200d, 652d }, points);
        }

        // The text box is as wide as asked; wider, its text needs fewer lines, so it is shorter.
        Assert.Equal(260, Math.Round(after[1].Rect.Right - after[1].Rect.Left, 3));
        Assert.True(after[1].Rect.Top - after[1].Rect.Bottom < before[1].Rect.Top - before[1].Rect.Bottom, "Wider, the text box should need fewer lines.");

        // The stamp doubles both ways, whatever height was asked.
        Assert.Equal((Math.Round(2 * stampWidth, 3), Math.Round(2 * stampHeight, 3)), (Math.Round(after[2].Rect.Right - after[2].Rect.Left, 3), Math.Round(after[2].Rect.Top - after[2].Rect.Bottom, 3)));

        // The text box's text is drawn in its new rectangle.
        using var document = (PdfiumDocument)_pdfium.Open(resized);
        PageRect box = document.GetPageGeometry(0).ToDisplay(after[1].Rect.Left, after[1].Rect.Bottom, after[1].Rect.Right, after[1].Rect.Top);
        byte[] pixels = Render(document, box, out int width, out int height);
        Assert.NotNull(DarkBox(pixels, width, height, inset: 4));
    }

    [Fact]
    public void Resizing_RefusesNotesMarkedTextAndTinySizes()
    {
        byte[] source = Fixtures.SimpleText();
        (PageRect[] lines, _) = HeadingLines(source);
        byte[] first = Apply(source,
            new AddTextMarkup(0, AnnotationKind.Highlight, lines, AnnotationColor.Yellow),
            new AddNote(0, 400, 100, AnnotationColor.Yellow, "Note"),
            new AddShape(0, AnnotationKind.Ellipse, new PageRect(100, 300, 200, 400), AnnotationColor.Green, 2));

        Assert.Throws<ArgumentException>(() => Apply(first, new ResizeAnnotation(0, 0, new PageRect(10, 10, 200, 200))));
        Assert.Throws<ArgumentException>(() => Apply(first, new ResizeAnnotation(0, 1, new PageRect(10, 10, 200, 200))));
        Assert.Throws<ArgumentException>(() => Apply(first, new ResizeAnnotation(0, 2, new PageRect(100, 300, 103, 400))));
        Assert.Throws<ArgumentException>(() => Apply(first, new ResizeAnnotation(0, 2, new PageRect(double.NaN, 300, 200, 400))));
        Assert.False(ResizeAnnotation.CanResize(AnnotationKind.Note));
        Assert.True(ResizeAnnotation.CanResize(AnnotationKind.Stamp));

        // Off the page, it is kept on the page.
        byte[] kept = Apply(first, new ResizeAnnotation(0, 2, new PageRect(500, 700, 900, 1200)));
        QpdfAnnotation ellipse = QpdfAnnotations.List(kept)[2];
        Assert.Equal((500d, 612d, 0d), (Math.Round(ellipse.Rect.Left, 3), Math.Round(ellipse.Rect.Right, 3), Math.Round(ellipse.Rect.Bottom, 3)));
    }

    [Fact]
    public void ADrawnSignature_IsAStampOfItsStrokes_FittedToItsWidth()
    {
        // A zigzag 120 by 50 units on the pad; at 180 points wide, a 1.5-point line and 1.475 points a unit.
        PagePoint[] stroke = [new(0, 50), new(40, 0), new(80, 50), new(120, 25)];
        byte[] signed = Apply(BlankPage(0), new AddSignature(0, 100, 600, 180, [stroke], string.Empty, "Jane"));

        QpdfAnnotation signature = Assert.Single(QpdfAnnotations.List(signed));
        Assert.Equal("/Stamp", signature.Subtype);
        Assert.Equal((100d, 192d, 280d, 115.25), (Math.Round(signature.Rect.Left, 2), Math.Round(signature.Rect.Top, 2), Math.Round(signature.Rect.Right, 2), Math.Round(signature.Rect.Bottom, 2)));
        using (QpdfEdit edit = QpdfEdit.Open(signed))
        {
            QpdfObject annotation = edit.Items(edit.Get(edit.Page(0), "/Annots"))[0];
            Assert.True(edit.IsName(edit.Get(annotation, "/Name"), "/Signature"));
            Assert.Equal("Signature", edit.Text(edit.Get(annotation, "/Contents")));
        }

        // Drawn in the pen's dark blue.
        using var document = (PdfiumDocument)_pdfium.Open(signed);
        Assert.Contains(Pixels(Render(document, new PageRect(100, 600, 280, 677))), p => p.B > p.R + 40 && p.R < 90);
    }

    [Fact]
    public void ATypedSignature_IsSetInTimesItalic_SaysWhose_AndNeedsSomethingToShow()
    {
        byte[] signed = Apply(BlankPage(0), new AddSignature(0, 100, 600, 180, [], "Jane Q. Doe"));

        QpdfAnnotation signature = Assert.Single(QpdfAnnotations.List(signed));
        Assert.Equal(180, Math.Round(signature.Rect.Right - signature.Rect.Left, 3));
        using (QpdfEdit edit = QpdfEdit.Open(signed))
        {
            QpdfObject annotation = edit.Items(edit.Get(edit.Page(0), "/Annots"))[0];
            Assert.Equal("Signature: Jane Q. Doe", edit.Text(edit.Get(annotation, "/Contents")));
            QpdfObject appearance = edit.StreamDictionary(edit.Get(edit.Get(annotation, "/AP"), "/N"));
            QpdfObject font = edit.Get(edit.Get(edit.Get(appearance, "/Resources"), "/Font"), "/Sig");
            Assert.True(edit.IsName(edit.Get(font, "/BaseFont"), "/Times-Italic"));
        }

        using var document = (PdfiumDocument)_pdfium.Open(signed);
        PageRect box = document.GetPageGeometry(0).ToDisplay(signature.Rect.Left, signature.Rect.Bottom, signature.Rect.Right, signature.Rect.Top);
        Assert.Contains(Pixels(Render(document, box)), p => p.B > p.R + 40 && p.R < 90);

        Assert.Throws<ArgumentException>(() => Apply(BlankPage(0), new AddSignature(0, 100, 600, 180, [], "  ")));
        Assert.Throws<ArgumentException>(() => Apply(BlankPage(0), new AddSignature(0, 100, 600, 10, [], "Jane")));
        Assert.Throws<ArgumentException>(() => Apply(BlankPage(0), new AddSignature(0, 100, 600, 180, [], "名前")));
    }

    [Fact]
    public void TheTextBoxFont_HasHelveticasWidths_WrapsAtWords_AndKnowsWhatItCannotDraw()
    {
        TextBoxFont font = Helvetica.Value;
        Assert.Equal(new[] { 222d, 944d, 278d, 556d, 667d }, new[] { "i", "W", " ", "a", "A" }.Select(c => font.Measure(c, 1000)));

        // PDFium gives € 556 on Windows and 667 on Linux (finding 58); either is written into the
        // font's /Widths, so every viewer spaces the text as it was laid out.
        Assert.InRange(font.Measure("€", 1000), 500, 700);
        Assert.Equal(new byte[] { 0x80, 0x93, 0x94, 0xE9 }, TextBoxFont.Encode("€“”é"));
        Assert.Contains(0x20AC, TextBoxFont.Characters);
        Assert.DoesNotContain(0x81, TextBoxFont.Characters);
        Assert.Equal(new[] { "中", "文", "😀", "\u0007" }, TextBoxFont.Unsupported("Café 中文 中 😀\r\n\t\u0007"));
        Assert.Empty(TextBoxFont.Unsupported("Line one\r\nLine two\tand « quotes » – fine"));

        // 12 points: "WWWW" is 45.3 points wide, so 50 points hold one such word a line.
        Assert.Equal(new[] { "WWWW", "WWWW", "", "WW" }, font.Wrap("WWWW WWWW\n\nWW", 12, 50));
        Assert.Equal(new[] { "WWWW", "WWWW", "W" }, font.Wrap("WWWWWWWWW", 12, 50));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ATextBox_ShowsItsText_Upright_WhereTheReaderPutIt_OnAPageTurnedAnyWay(int quarterTurns)
    {
        byte[] source = BlankPage(quarterTurns);
        const string Text = "Check these figures against the appendix before the review.";
        byte[] result = Apply(source, new AddTextBox(0, new PageRect(100, 300, 300, 300), Text, AnnotationColor.Red, Author: "Boxer"));

        QpdfAnnotation box = Assert.Single(QpdfAnnotations.List(result));
        Assert.Equal((AnnotationKind.TextBox, Text, "Boxer"), (QpdfAnnotations.KindOf(box.Subtype), box.Contents, box.Author));

        using var document = (PdfiumDocument)_pdfium.Open(result);
        PageRect shown = Round(document.GetPageGeometry(0).ToDisplay(box.Rect.Left, box.Rect.Bottom, box.Rect.Right, box.Rect.Top));
        int lines = Helvetica.Value.Wrap(Text, 12, 200 - (2 * AddTextBox.Padding)).Count;
        Assert.Equal(2, lines);
        Assert.Equal(new PageRect(100, 300, 300, 300 + Math.Round((2 * AddTextBox.Padding) + (lines * 14.4), 1)), shown);

        // A red border, and black text running across the box as shown, two lines of it.
        byte[] pixels = Render(document, shown, out int width, out int height);
        Assert.Contains(Pixels(pixels), p => p.R > 150 && p.G < 90 && p.B < 90);
        var dark = DarkBox(pixels, width, height, inset: 4);
        Assert.NotNull(dark);
        var (left, top, right, bottom) = dark.Value;
        Assert.True(right - left > 3 * (bottom - top), $"The text should run across the box ({right - left} by {bottom - top} pixels).");
        Assert.InRange(bottom - top, 2 * 12 * 2 * 0.8, 2 * 12 * 2 * 1.2);

        using QpdfEdit edit = QpdfEdit.Open(result);
        QpdfObject annotation = edit.Items(edit.Get(edit.Page(0), "/Annots"))[0];
        Assert.Equal("/Helv 12 Tf 0 g", edit.Text(edit.Get(annotation, "/DA")));
        QpdfObject appearance = edit.Get(edit.Get(annotation, "/AP"), "/N");
        QpdfObject helvetica = edit.Get(edit.Get(edit.Get(edit.StreamDictionary(appearance), "/Resources"), "/Font"), "/Helv");
        Assert.True(edit.IsName(edit.Get(helvetica, "/BaseFont"), "/Helvetica"));
        Assert.Equal(224, edit.Items(edit.Get(helvetica, "/Widths")).Count);
    }

    [Fact]
    public void ATextBox_GrowsToItsText_StaysOnThePage_EscapesItsCharacters_AndRefusesWhatItCannotDraw()
    {
        byte[] source = Fixtures.SimpleText();
        string text = "First (one) \\ back\nSecond: café € “quoted”\n\nFourth";
        byte[] result = Apply(source, new AddTextBox(0, new PageRect(500, 780, 700, 780), text, AnnotationColor.Blue));

        // Kept on the 612 by 792 page: moved left to fit its 200-point width, and up to fit its 4 lines.
        QpdfAnnotation box = Assert.Single(QpdfAnnotations.List(result));
        double height = (2 * AddTextBox.Padding) + (4 * 14.4);
        Assert.Equal((412d, 0d, 612d, Math.Round(height, 3)), (box.Rect.Left, box.Rect.Bottom, box.Rect.Right, Math.Round(box.Rect.Top, 3)));

        using (QpdfEdit edit = QpdfEdit.Open(result))
        {
            QpdfObject annotation = edit.Items(edit.Get(edit.Page(0), "/Annots"))[0];
            string content = System.Text.Encoding.ASCII.GetString(edit.StreamData(edit.Get(edit.Get(annotation, "/AP"), "/N")));
            Assert.Contains(@"(First \(one\) \\ back) Tj", content, StringComparison.Ordinal);
            Assert.Contains(@"(Second: caf\351 \200 \223quoted\224) Tj", content, StringComparison.Ordinal);
            Assert.Contains("() Tj", content, StringComparison.Ordinal);
        }

        var place = new PageRect(10, 10, 210, 10);
        Assert.Throws<ArgumentException>(() => Apply(source, new AddTextBox(0, place, "中文", AnnotationColor.Red)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddTextBox(0, place, "  \n ", AnnotationColor.Red)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddTextBox(0, place, "Big", AnnotationColor.Red, FontSize: 100)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddTextBox(0, place, string.Join('\n', Enumerable.Repeat("line", 80)), AnnotationColor.Red, FontSize: 12)));
        Assert.Throws<ArgumentException>(() => QpdfAnnotations.Apply(new PageSource(source), [new AddTextBox(0, place, "No font", AnnotationColor.Red)], Upright(source, null), When));
    }

    [Fact]
    public void EditingATextBox_DrawsItsNewText_AndAnotherApplicationsLosesItsOldRichText()
    {
        byte[] source = BlankPage(0);
        byte[] first = Apply(source, new AddTextBox(0, new PageRect(100, 300, 300, 300), "Short", AnnotationColor.Red));
        QpdfAnnotation before = Assert.Single(QpdfAnnotations.List(first));
        const string Longer = "A much longer text, which needs more lines than the first one did, so the box grows down.";
        byte[] edited = Apply(first, new SetAnnotationComment(0, before.Index, Longer));

        QpdfAnnotation after = Assert.Single(QpdfAnnotations.List(edited));
        Assert.Equal(Longer, after.Contents);
        Assert.Equal((before.Rect.Left, before.Rect.Right, before.Rect.Top), (after.Rect.Left, after.Rect.Right, after.Rect.Top));
        Assert.True(after.Rect.Bottom < before.Rect.Bottom - 20, "The box should grow down to hold the longer text.");
        using (var document = (PdfiumDocument)_pdfium.Open(edited))
        {
            PageRect shown = document.GetPageGeometry(0).ToDisplay(after.Rect.Left, after.Rect.Bottom, after.Rect.Right, after.Rect.Top);
            byte[] pixels = Render(document, shown, out int width, out int height);
            Assert.True(DarkBox(pixels, width, height, inset: 4)!.Value.Bottom > height / 2, "The new lines should be drawn.");
        }

        Assert.Throws<ArgumentException>(() => Apply(first, new SetAnnotationComment(0, before.Index, "中文")));

        // A text box as another application writes one: a size in /DA, rich text, no appearance.
        // A callout beside it cannot be redrawn.
        byte[] foreign;
        using (QpdfEdit edit = QpdfEdit.Open(source))
        {
            QpdfObject box = edit.NewDictionary();
            edit.Set(box, "/Type", edit.NewName("/Annot"));
            edit.Set(box, "/Subtype", edit.NewName("/FreeText"));
            edit.Set(box, "/Rect", Numbers(edit, 100, 600, 300, 640));
            edit.Set(box, "/DA", edit.NewText("0 0 1 rg /Helv 10 Tf"));
            edit.Set(box, "/Contents", edit.NewText("Old"));
            edit.Set(box, "/RC", edit.NewText("<body><p>Old</p></body>"));
            QpdfObject callout = edit.NewDictionary();
            edit.Set(callout, "/Type", edit.NewName("/Annot"));
            edit.Set(callout, "/Subtype", edit.NewName("/FreeText"));
            edit.Set(callout, "/Rect", Numbers(edit, 300, 300, 400, 400));
            edit.Set(callout, "/CL", Numbers(edit, 250, 250, 300, 300));
            QpdfObject annots = edit.NewArray();
            edit.Append(annots, edit.MakeIndirect(box));
            edit.Append(annots, edit.MakeIndirect(callout));
            edit.Set(edit.Page(0), "/Annots", annots);
            foreign = edit.Save();
        }

        byte[] redrawn = Apply(foreign, new SetAnnotationComment(0, 0, "New"));
        using (QpdfEdit edit = QpdfEdit.Open(redrawn))
        {
            QpdfObject box = edit.Items(edit.Get(edit.Page(0), "/Annots"))[0];
            Assert.False(edit.Has(box, "/RC"));
            Assert.Equal("/Helv 10 Tf 0 g", edit.Text(edit.Get(box, "/DA")));
            Assert.True(edit.IsStream(edit.Get(edit.Get(box, "/AP"), "/N")));
            Assert.Equal("New", edit.Text(edit.Get(box, "/Contents")));
        }

        Assert.Throws<ArgumentException>(() => Apply(foreign, new SetAnnotationComment(0, 1, "New")));
    }

    [Fact]
    public async Task ThroughTheWorker_ATextBoxIsAdded_ListedAndEdited()
    {
        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        byte[] boxed;
        using (DocumentSession session = await DocumentSession.OpenAsync(start, Fixtures.SimpleText(), null, Ct))
        {
            boxed = await session.EditAnnotationsAsync([new AddTextBox(1, new PageRect(50, 60, 250, 60), "Agreed. Café €5", AnnotationColor.Green, 14, "Reviewer")], Ct);
        }

        using (DocumentSession session = await DocumentSession.OpenAsync(start, boxed, null, Ct))
        {
            PageAnnotation box = Assert.Single(await session.GetAnnotationsAsync(Ct));
            Assert.Equal((1, AnnotationKind.TextBox, "Agreed. Café €5", "Reviewer"), (box.PageIndex, box.Kind, box.Contents, box.Author));
            Assert.Equal(new PageRect(50, 60, 250, Math.Round(60 + (2 * AddTextBox.Padding) + (14 * 1.2), 1)), Round(box.Bounds));

            byte[] edited = await session.EditAnnotationsAsync([new SetAnnotationComment(1, box.Index, "Agreed, with changes.")], Ct);
            Assert.Equal("Agreed, with changes.", Assert.Single(QpdfAnnotations.List(edited)).Contents);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AStamp_IsDrawnUpright_InItsColour_WithItsStandardName(int quarterTurns)
    {
        byte[] result = Apply(BlankPage(quarterTurns), new AddStamp(0, StampKind.Approved, 100, 200, "Stamper"));

        QpdfAnnotation stamp = Assert.Single(QpdfAnnotations.List(result));
        Assert.Equal((AnnotationKind.Stamp, "Approved", "Stamper"), (QpdfAnnotations.KindOf(stamp.Subtype), stamp.Contents, stamp.Author));
        PageSize size = Stamps.SizeFor(Fonts.Value.Bold.Measure("APPROVED", Stamps.FontSize));
        using var document = (PdfiumDocument)_pdfium.Open(result);
        PageRect shown = Round(document.GetPageGeometry(0).ToDisplay(stamp.Rect.Left, stamp.Rect.Bottom, stamp.Rect.Right, stamp.Rect.Top));
        Assert.Equal(new PageRect(100, 200, Math.Round(100 + size.Width, 1), Math.Round(200 + size.Height, 1)), shown);

        // Green, its border round the edge and its label running across inside it.
        byte[] pixels = Render(document, shown, out int width, out int height);
        bool Green(int x, int y)
        {
            int i = ((y * width) + x) * 4;
            return pixels[i + 1] > pixels[i + 2] + 40 && pixels[i + 1] > pixels[i] + 40;
        }

        Assert.True(Green(width / 2, 1) && Green(width / 2, height - 2) && Green(1, height / 2) && Green(width - 2, height / 2), "The border should be green on every side.");
        int[] columns = [.. Enumerable.Range(8, width - 16).Where(x => Enumerable.Range(8, height - 16).Any(y => Green(x, y)))];
        int[] rows = [.. Enumerable.Range(8, height - 16).Where(y => Enumerable.Range(8, width - 16).Any(x => Green(x, y)))];
        Assert.True(columns.Max() - columns.Min() > 4 * (rows.Max() - rows.Min()), "The label should run across the stamp.");

        using QpdfEdit edit = QpdfEdit.Open(result);
        QpdfObject annotation = edit.Items(edit.Get(edit.Page(0), "/Annots"))[0];
        Assert.True(edit.IsName(edit.Get(annotation, "/Name"), "/Approved"));
        QpdfObject appearance = edit.StreamDictionary(edit.Get(edit.Get(annotation, "/AP"), "/N"));
        Assert.True(edit.IsName(edit.Get(edit.Get(edit.Get(edit.Get(appearance, "/Resources"), "/Font"), "/HelvB"), "/BaseFont"), "/Helvetica-Bold"));
    }

    [Fact]
    public void EveryStamp_HasAStandardName_ALabel_AndAColourReadableOnWhite_AndStaysOnThePage()
    {
        // ISO 32000-2 §12.5.6.12: the names a rubber stamp annotation's /Name may have.
        string[] standard = ["Approved", "Experimental", "NotApproved", "AsIs", "Expired", "NotForPublicRelease", "Confidential", "Final", "Sold", "Departmental", "ForComment", "TopSecret", "Draft", "ForPublicRelease"];
        foreach (StampKind kind in Stamps.All)
        {
            Assert.Contains(Stamps.Name(kind), standard);
            Assert.Equal(Stamps.Title(kind).ToUpperInvariant(), Stamps.Label(kind));
            Assert.True(ContrastWithWhite(Stamps.Color(kind)) >= 4.5, $"{kind}'s colour should have 4.5:1 contrast with white.");
        }

        byte[] all = Apply(BlankPage(0), [.. Stamps.All.Select((k, i) => (AnnotationEdit)new AddStamp(0, k, 50, 50 + (i * 40)))]);
        using (QpdfEdit edit = QpdfEdit.Open(all))
        {
            Assert.Equal(Stamps.All.Select(k => "/" + Stamps.Name(k)), edit.Items(edit.Get(edit.Page(0), "/Annots")).Select(a => edit.NameValue(edit.Get(a, "/Name"))));
        }

        Assert.Equal(Stamps.All.Select(Stamps.Title), QpdfAnnotations.List(all).Select(a => a.Contents));

        // Put past the page's corner, it is kept on the page.
        var rect = Assert.Single(QpdfAnnotations.List(Apply(BlankPage(0), new AddStamp(0, StampKind.Draft, 900, 900)))).Rect;
        Assert.Equal((612d, 0d), (Math.Round(rect.Right, 3), Math.Round(rect.Bottom, 3)));

        byte[] source = BlankPage(0);
        Assert.Throws<ArgumentException>(() => Apply(source, new AddStamp(0, (StampKind)99, 10, 10)));
        Assert.Throws<ArgumentException>(() => Apply(source, new AddStamp(0, StampKind.Final, double.NaN, 10)));
        Assert.Throws<ArgumentException>(() => QpdfAnnotations.Apply(new PageSource(source), [new AddStamp(0, StampKind.Final, 10, 10)], Upright(source, null), When));
    }

    [Fact]
    public async Task ThroughTheWorker_AStampIsAdded_AndListed()
    {
        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        byte[] stamped;
        using (DocumentSession session = await DocumentSession.OpenAsync(start, Fixtures.SimpleText(), null, Ct))
        {
            stamped = await session.EditAnnotationsAsync([new AddStamp(2, StampKind.Confidential, 400, 30, "Reviewer")], Ct);
        }

        using DocumentSession reopened = await DocumentSession.OpenAsync(start, stamped, null, Ct);
        PageAnnotation stamp = Assert.Single(await reopened.GetAnnotationsAsync(Ct));
        Assert.Equal((2, AnnotationKind.Stamp, "Confidential", "Reviewer"), (stamp.PageIndex, stamp.Kind, stamp.Contents, stamp.Author));
        Assert.Equal((400d, 30d), (Math.Round(stamp.Bounds.Left, 1), Math.Round(stamp.Bounds.Top, 1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Moving_AComment_MovesItAndItsDrawing_AsTheReaderSeesThePage(int quarterTurns)
    {
        byte[] first = Apply(BlankPage(quarterTurns), new AddShape(0, AnnotationKind.Rectangle, new PageRect(100, 200, 200, 260), AnnotationColor.Red, 4));
        byte[] moved = Apply(first, new MoveAnnotation(0, 0, 50, 30));

        using var document = (PdfiumDocument)_pdfium.Open(moved);
        QpdfAnnotation shape = Assert.Single(QpdfAnnotations.List(moved));
        PageRect shown = Round(document.GetPageGeometry(0).ToDisplay(shape.Rect.Left, shape.Rect.Bottom, shape.Rect.Right, shape.Rect.Top));
        Assert.Equal(new PageRect(150, 230, 250, 290), shown);

        // Drawn at the new place, edge included; nothing left at the old left edge.
        static bool Red((byte R, byte G, byte B) p) => p.R > 150 && p.G < 90 && p.B < 90;
        Assert.Contains(Pixels(Render(document, new PageRect(150, 250, 154, 270))), Red);
        Assert.DoesNotContain(Pixels(Render(document, new PageRect(100, 220, 104, 240))), Red);
    }

    [Fact]
    public void Moving_CarriesEveryPositionACommentHolds_AndKeepsItOnThePage()
    {
        byte[] source = BlankPage(0);
        byte[] first = Apply(source,
            new AddInk(0, [[new PagePoint(100, 100), new PagePoint(150, 120)]], AnnotationColor.Blue, 2),
            new AddTextBox(0, new PageRect(300, 300, 450, 300), "Moved text", AnnotationColor.Red),
            new AddNote(0, 50, 600, AnnotationColor.Yellow, "Note"),
            new AddStamp(0, StampKind.Draft, 300, 500));
        IReadOnlyList<QpdfAnnotation> before = QpdfAnnotations.List(first);
        byte[] moved = Apply(first,
            new MoveAnnotation(0, 0, 10, 20),
            new MoveAnnotation(0, 1, -40, 15),
            new MoveAnnotation(0, 2, 10_000, 10_000),
            new MoveAnnotation(0, 3, -10_000, -10_000));
        IReadOnlyList<QpdfAnnotation> after = QpdfAnnotations.List(moved);

        // In PDF space, right is +x and down is -y on an upright page.
        Assert.Equal((before[0].Rect.Left + 10, before[0].Rect.Top - 20), (Math.Round(after[0].Rect.Left, 3), Math.Round(after[0].Rect.Top, 3)));
        Assert.Equal((before[1].Rect.Left - 40, before[1].Rect.Top - 15), (Math.Round(after[1].Rect.Left, 3), Math.Round(after[1].Rect.Top, 3)));
        Assert.Equal((612d, 0d), (Math.Round(after[2].Rect.Right, 3), Math.Round(after[2].Rect.Bottom, 3)));
        Assert.Equal((0d, 792d), (Math.Round(after[3].Rect.Left, 3), Math.Round(after[3].Rect.Top, 3)));
        Assert.Equal(before.Select(a => Math.Round(a.Rect.Right - a.Rect.Left, 3)), after.Select(a => Math.Round(a.Rect.Right - a.Rect.Left, 3)));

        using (QpdfEdit edit = QpdfEdit.Open(moved))
        {
            QpdfObject ink = edit.Items(edit.Get(edit.Page(0), "/Annots"))[0];
            double[] points = [.. edit.Items(edit.Items(edit.Get(ink, "/InkList"))[0]).Select(edit.NumberValue)];
            Assert.Equal(new[] { 110d, 672d, 160d, 652d }, points);
        }

        // The text box's text is drawn at its new place.
        using var document = (PdfiumDocument)_pdfium.Open(moved);
        PageRect box = document.GetPageGeometry(0).ToDisplay(after[1].Rect.Left, after[1].Rect.Bottom, after[1].Rect.Right, after[1].Rect.Top);
        byte[] pixels = Render(document, box, out int width, out int height);
        Assert.NotNull(DarkBox(pixels, width, height, inset: 4));
    }

    [Fact]
    public void Moving_TakesANotesPopUpAlong_AndRefusesWhatCannotMove()
    {
        byte[] source = Fixtures.SimpleText();
        (PageRect[] lines, _) = HeadingLines(source);
        byte[] first = Apply(source, new AddTextMarkup(0, AnnotationKind.Highlight, lines, AnnotationColor.Yellow), new AddNote(0, 400, 100, AnnotationColor.Yellow, "Note"));
        byte[] withPopup;
        using (QpdfEdit edit = QpdfEdit.Open(first))
        {
            QpdfObject note = edit.Items(edit.Get(edit.Page(0), "/Annots"))[1];
            QpdfObject popup = edit.NewDictionary();
            edit.Set(popup, "/Type", edit.NewName("/Annot"));
            edit.Set(popup, "/Subtype", edit.NewName("/Popup"));
            edit.Set(popup, "/Rect", Numbers(edit, 420, 600, 600, 700));
            edit.Set(popup, "/Parent", note);
            popup = edit.MakeIndirect(popup);
            edit.Set(note, "/Popup", popup);
            edit.Append(edit.Get(edit.Page(0), "/Annots"), popup);
            withPopup = edit.Save();
        }

        byte[] moved = Apply(withPopup, new MoveAnnotation(0, 1, 30, 0));
        using (QpdfEdit edit = QpdfEdit.Open(moved))
        {
            QpdfObject popup = edit.Get(edit.Items(edit.Get(edit.Page(0), "/Annots"))[1], "/Popup");
            Assert.Equal(new[] { 450d, 600, 630, 700 }, edit.Items(edit.Get(popup, "/Rect")).Select(edit.NumberValue));
        }

        Assert.Throws<ArgumentException>(() => Apply(first, new MoveAnnotation(0, 0, 10, 10)));
        Assert.Throws<ArgumentException>(() => Apply(first, new MoveAnnotation(0, 1, double.NaN, 10)));
        Assert.Throws<ArgumentException>(() => Apply(first, new MoveAnnotation(0, 5, 10, 10)));
        Assert.False(MoveAnnotation.CanMove(AnnotationKind.Underline));
        Assert.True(MoveAnnotation.CanMove(AnnotationKind.Stamp));
    }

    [Fact]
    public async Task ThroughTheWorker_ACommentIsMoved_AndPlacesAreListedWithoutMarkedText()
    {
        byte[] source = Fixtures.SimpleText();
        (PageRect[] lines, _) = HeadingLines(source);
        byte[] first = Apply(source, new AddTextMarkup(0, AnnotationKind.Highlight, lines, AnnotationColor.Yellow), new AddNote(1, 100, 100, AnnotationColor.Yellow, "Note"));
        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        using DocumentSession session = await DocumentSession.OpenAsync(start, first, null, Ct);
        IReadOnlyList<PageAnnotation> places = await session.GetAnnotationPlacesAsync(Ct);
        Assert.Equal(new[] { string.Empty, string.Empty }, places.Select(p => p.MarkedText));
        Assert.Equal(Heading, (await session.GetAnnotationsAsync(Ct))[0].MarkedText);

        byte[] moved = await session.EditAnnotationsAsync([new MoveAnnotation(1, places[1].Index, 25, 50)], Ct);
        using DocumentSession reopened = await DocumentSession.OpenAsync(start, moved, null, Ct);
        PageAnnotation note = (await reopened.GetAnnotationPlacesAsync(Ct))[1];
        Assert.Equal(new PageRect(125, 150, 145, 170), Round(note.Bounds));
    }

    [Fact]
    public void AnAuthor_IsWritten_OnlyWhenTheReaderChoseOne()
    {
        byte[] source = Fixtures.SimpleText();
        (PageRect[] lines, _) = HeadingLines(source);
        byte[] result = Apply(source,
            new AddNote(0, 10, 10, AnnotationColor.Yellow, "Signed", "  Ada Reviewer  "),
            new AddTextMarkup(0, AnnotationKind.Highlight, lines, AnnotationColor.Yellow),
            new AddNote(0, 40, 10, AnnotationColor.Yellow, "Long", new string('n', 500)));

        IReadOnlyList<QpdfAnnotation> listed = QpdfAnnotations.List(result);
        Assert.Equal("Ada Reviewer", listed[0].Author);
        Assert.Equal(string.Empty, listed[1].Author);
        Assert.Equal(AddNote.MaxAuthorLength, listed[2].Author.Length);
        using QpdfEdit edit = QpdfEdit.Open(result);
        Assert.False(edit.Has(edit.Items(edit.Get(edit.Page(0), "/Annots"))[1], "/T"));
    }

    [Fact]
    public void TextIn_GivesTheCoveredText_WithSingleSpaces()
    {
        var characters = new PageCharacters("ab cd\nef", [
            new(0, 0, 10, 10), new(10, 0, 20, 10), new(20, 0, 25, 10), new(25, 0, 35, 10), new(35, 0, 45, 10), default,
            new(0, 20, 10, 30), new(10, 20, 20, 30),
        ]);
        Assert.Equal("ab cd ef", TextSelection.TextIn(characters, [new PageRect(0, 0, 45, 10), new PageRect(0, 20, 20, 30)]));
        Assert.Equal("cd", TextSelection.TextIn(characters, [new PageRect(24, 0, 45, 10)]));
        Assert.Equal(string.Empty, TextSelection.TextIn(characters, [new PageRect(100, 100, 120, 120)]));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private byte[] Apply(byte[] source, params AnnotationEdit[] edits) =>
        QpdfAnnotations.Apply(new PageSource(source), edits, Upright(source, null), When, Fonts.Value);

    // An empty Letter page, turned a number of quarter turns.
    private static byte[] BlankPage(int quarterTurns)
    {
        byte[] blank = QpdfPages.Rebuild([new(Fixtures.SimpleText())], [PageSpec.Blank(new PageSize(612, 792))]);
        return QpdfPages.Rebuild([new(blank)], [new(0, 0, quarterTurns)]);
    }

    // Helvetica's and Helvetica-Bold's widths as the worker reads them from PDFium.
    internal static readonly Lazy<AnnotationFonts> Fonts = new(() => AnnotationFonts.From(PdfiumEngine.StandardFontWidths));
    internal static readonly Lazy<TextBoxFont> Helvetica = new(() => Fonts.Value.Regular);

    // WCAG 2.2's contrast ratio of a colour against white.
    private static double ContrastWithWhite(AnnotationColor c)
    {
        static double Linear(double v) => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        double luminance = (0.2126 * Linear(c.R)) + (0.7152 * Linear(c.G)) + (0.0722 * Linear(c.B));
        return 1.05 / (luminance + 0.05);
    }

    // The box around a rendered area's dark pixels, in pixels; null if there are none.
    private static (int Left, int Top, int Right, int Bottom)? DarkBox(byte[] bgra, int width, int height, int inset)
    {
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (int y = inset; y < height - inset; y++)
        {
            for (int x = inset; x < width - inset; x++)
            {
                int i = ((y * width) + x) * 4;
                if (bgra[i] < 90 && bgra[i + 1] < 90 && bgra[i + 2] < 90)
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        return right < 0 ? null : (left, top, right, bottom);
    }

    // Each page's geometry, as the worker gets it from PDFium.
    private Func<int, PageGeometry> Upright(byte[] pdf, string? password)
    {
        using IPdfDocument document = _pdfium.Open(pdf, password);
        PageGeometry[] pages = [.. Enumerable.Range(0, document.PageCount).Select(document.GetPageGeometry)];
        return page => pages[page];
    }

    private (PageRect[] Lines, string PageText) HeadingLines(byte[] pdf)
    {
        using IPdfDocument document = _pdfium.Open(pdf);
        PageCharacters characters = document.GetCharacters(0);
        int start = characters.Text.IndexOf(Heading, StringComparison.Ordinal);
        Assert.True(start >= 0);
        return ([.. TextSelection.Highlight(characters, start, start + Heading.Length)], document.GetPageText(0));
    }

    private static byte[] Render(IPdfDocument document, PageRect area) => Render(document, area, out _, out _);

    // The area's pixels at 2 pixels per point, as BGRA.
    private static byte[] Render(IPdfDocument document, PageRect area, out int width, out int height)
    {
        const double Scale = 2;
        int left = (int)Math.Floor(area.Left * Scale), top = (int)Math.Floor(area.Top * Scale);
        width = Math.Max(1, (int)Math.Ceiling(area.Right * Scale) - left);
        height = Math.Max(1, (int)Math.Ceiling(area.Bottom * Scale) - top);
        byte[] pixels = new byte[width * height * 4];
        document.RenderRegion(0, Scale, new PixelRegion(left, top, width, height), pixels);
        return pixels;
    }

    private static IEnumerable<(byte R, byte G, byte B)> Pixels(byte[] bgra)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            yield return (bgra[i + 2], bgra[i + 1], bgra[i]);
        }
    }

    private static PageRect Union(IReadOnlyList<PageRect> rects) => new(
        rects.Min(r => r.Left), rects.Min(r => r.Top), rects.Max(r => r.Right), rects.Max(r => r.Bottom));

    private static PageRect Round(PageRect r) => new(Math.Round(r.Left, 1), Math.Round(r.Top, 1), Math.Round(r.Right, 1), Math.Round(r.Bottom, 1));

    private static QpdfObject Reals(QpdfEdit edit, params double[] values)
    {
        QpdfObject array = edit.NewArray();
        foreach (double value in values)
        {
            edit.Append(array, edit.NewReal(value));
        }

        return array;
    }

    private static QpdfObject Numbers(QpdfEdit edit, params int[] values)
    {
        QpdfObject array = edit.NewArray();
        foreach (int value in values)
        {
            edit.Append(array, edit.NewInteger(value));
        }

        return array;
    }
}
