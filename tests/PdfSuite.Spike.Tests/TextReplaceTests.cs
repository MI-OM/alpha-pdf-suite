using System.Text;
using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Pdfium.Authoring;
using PdfSuite.Pdf.Pdfium.Native;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Redaction;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>Find and Replace (decisions for review, Q58).</summary>
public sealed class TextReplaceTests
{
    // Character spacing, word spacing, kerning, horizontal scaling and rise, which carry over from one
    // text object to the next; PDFium's own page rewriting loses the first two.
    private const string Spaced = """
        BT /F1 12 Tf 72 700 Td 2 Tc 3 Tw (Hello spaced World) Tj ET
        BT /F1 12 Tf 72 680 Td [(A) 120 (V) -500 (A) 80 (Tokens kerned)] TJ ET
        BT /F1 12 Tf 150 Tz 72 660 Td (Wide text here) Tj ET
        BT /F1 12 Tf 72 640 Td 5 Ts (Raised text) Tj ET
        BT /F1 12 Tf 72 620 Td (Replace me here) Tj ET
        """;

    [Fact]
    public void Replacing_ChangesOnlyTheMatch_AndMovesNothingElseOnThePage()
    {
        byte[] pdf = RawPdf.OnePage(Spaced);

        TextReplaceResult result = Replace(pdf, new TextReplaceRequest("Replace", "Changed", MatchCase: true, WholeWords: false));

        Assert.Equal((1, 0, 0, 0), (result.Replaced, result.WithStandardFont, result.InHiddenText, result.NotReplaced));
        Assert.Contains("Changed me here", PageText(result.Pdf!));
        Assert.DoesNotContain("Replace", PageText(result.Pdf!));

        List<(char C, double X, double Y)> before = Origins(pdf), after = Origins(result.Pdf!);
        int replacedLine = before.FindIndex(o => o.C == 'R');
        for (int i = 0; i < replacedLine; i++)
        {
            Assert.Equal(before[i].C, after[i].C);
            Assert.Equal(before[i].X, after[i].X, 0.01);
            Assert.Equal(before[i].Y, after[i].Y, 0.01);
        }

        // The line starts where it did.
        Assert.Equal(before[replacedLine].X, after[replacedLine].X, 0.01);
        Assert.Equal(before[replacedLine].Y, after[replacedLine].Y, 0.01);
    }

    [Fact]
    public void TheRestOfTheLine_FollowsTheReplacement_WhenEachPieceIsPlacedOnItsOwn()
    {
        // As browsers write text: a word split where it is kerned, each piece placed from the one before.
        byte[] pdf = RawPdf.OnePage("""
            BT /F1 12 Tf 1 0 0 1 72 700 Tm (Dear ) Tj 30.01 0 Td (Cus) Tj 20.68 0 Td (tomer) Tj 30.68 0 Td (, thank you) Tj ET
            BT /F1 12 Tf 72 680 Td (Second line) Tj ET
            """);
        List<(char C, double X, double Y)> before = Origins(pdf);

        TextReplaceResult result = Replace(pdf, new TextReplaceRequest("Customer", "Client", MatchCase: true, WholeWords: false));

        Assert.Equal(1, result.Replaced);
        Assert.Contains("Dear Client, thank you", PageText(result.Pdf!));
        List<(char C, double X, double Y)> after = Origins(result.Pdf!);
        double client = PdfiumEngine.StandardFontWidths("Helvetica", [.. "Client".Select(c => (int)c)]).Sum() * 12 / 1000;
        double oldComma = before.First(o => o.C == ',').X, oldStart = before.First(o => o.C == 'C').X;
        Assert.Equal(oldStart + client, after.First(o => o.C == ',').X, 0.01);
        Assert.Equal(before.Where(o => o.Y < 690), after.Where(o => o.Y < 690));
        Assert.Equal(before.TakeWhile(o => o.C != 'C'), after.TakeWhile(o => o.C != 'C'));
        Assert.NotEqual(oldComma, after.First(o => o.C == ',').X);
    }

    [Fact]
    public void AMatchAcrossKerning_IsReplaced_AndTheKerningInsideItGoes()
    {
        byte[] pdf = RawPdf.OnePage("BT /F1 12 Tf 72 700 Td [(Big ) -20 (Tok) 120 (ens) 30 ( here)] TJ ET");

        TextReplaceResult result = Replace(pdf, new TextReplaceRequest("Tokens", "Words", MatchCase: false, WholeWords: true));

        Assert.Equal(1, result.Replaced);
        Assert.Contains("Big Words here", PageText(result.Pdf!));
        string content = Content(result.Pdf!);
        Assert.Contains("-20", content);
        Assert.Contains("30", content);
        Assert.DoesNotContain("120", content);
    }

    [Fact]
    public void ReplacingOneMatch_ChangesOnlyThatOne()
    {
        byte[] pdf = RawPdf.OnePage("BT /F1 12 Tf 72 700 Td (cat and cat and cat) Tj ET");

        TextReplaceResult result = Replace(pdf, new TextReplaceRequest("cat", "dog", MatchCase: true, WholeWords: false, Page: 0, Index: 1));

        Assert.Equal(1, result.Replaced);
        Assert.Contains("cat and dog and cat", PageText(result.Pdf!));
    }

    [Fact]
    public void EveryMatch_OnEveryPage_IsReplaced_WithMatchCaseAndWholeWords()
    {
        byte[] pdf = RawPdf.Pages(
            "BT /F1 12 Tf 72 700 Td (Cat, cat and category) Tj ET",
            "BT /F1 12 Tf 72 700 Td (A cat) Tj 0 -20 Td (Cat) Tj ET");

        TextReplaceResult all = Replace(pdf, new TextReplaceRequest("cat", "dog", MatchCase: false, WholeWords: true));
        Assert.Equal(4, all.Replaced);
        Assert.Contains("dog, dog and category", PageText(all.Pdf!, 0));
        Assert.Contains("A dog", PageText(all.Pdf!, 1));

        TextReplaceResult cased = Replace(pdf, new TextReplaceRequest("cat", "dog", MatchCase: true, WholeWords: false));
        Assert.Equal(3, cased.Replaced);
        Assert.Contains("Cat, dog and dogegory", PageText(cased.Pdf!, 0));
    }

    [Fact]
    public void LettersASubsetFontLacks_AreSetInAStandardFont_AndTheFontSwitchesBack()
    {
        // A subset's name says it holds only the letters its document uses: here a, b, c and space.
        byte[] pdf = RawPdf.OnePage(
            "BT /F1 12 Tf 72 700 Td (abc cab) Tj ET",
            "/F1 << /Type /Font /Subtype /Type1 /BaseFont /ABCDEF+Times-Bold /Encoding /WinAnsiEncoding >>");

        TextReplaceResult result = Replace(pdf, new TextReplaceRequest("abc", "abz", MatchCase: true, WholeWords: false));

        Assert.Equal((1, 1), (result.Replaced, result.WithStandardFont));
        Assert.Contains("abz cab", PageText(result.Pdf!));
        string content = Content(result.Pdf!);
        Assert.Contains("/FiyTimesBold 12 Tf <7A> Tj /F1 12 Tf", content);
        Assert.Contains("/BaseFont /Times-Bold", Encoding.Latin1.GetString(QpdfStructure.Rewrite(result.Pdf!, inspectable: true)));
    }

    [Fact]
    public void ACompositeFont_IsReplacedWithItsOwnCodes()
    {
        byte[] pdf = RawPdf.Build(CompositeFontObjects("BT /F1 12 Tf 72 700 Td <000100020003> Tj ET"));

        TextReplaceResult own = Replace(pdf, new TextReplaceRequest("Hia", "cab", MatchCase: true, WholeWords: false));
        Assert.Equal((1, 0), (own.Replaced, own.WithStandardFont));
        Assert.Contains("cab", PageText(own.Pdf!));
        Assert.Contains("<000500030004>", Content(own.Pdf!));

        // z is not in the font's map, so it comes from Helvetica.
        TextReplaceResult mixed = Replace(pdf, new TextReplaceRequest("Hia", "Hz", MatchCase: true, WholeWords: false));
        Assert.Equal((1, 1), (mixed.Replaced, mixed.WithStandardFont));
        Assert.Contains("Hz", PageText(mixed.Pdf!));
    }

    [Fact]
    public void TextThatIsNotShown_IsLeft()
    {
        byte[] pdf = RawPdf.OnePage("BT /F1 12 Tf 3 Tr 72 700 Td (scanned words) Tj ET");

        TextReplaceResult result = Replace(pdf, new TextReplaceRequest("words", "text", MatchCase: false, WholeWords: false));

        Assert.Equal((0, 1, 0), (result.Replaced, result.InHiddenText, result.NotReplaced));
        Assert.Null(result.Pdf);
    }

    [Fact]
    public void TextDrawnTwiceToLookBold_IsChangedInBothCopies()
    {
        byte[] pdf = RawPdf.OnePage("BT /F1 12 Tf 72 700 Td (Total due) Tj ET BT /F1 12 Tf 72.3 700 Td (Total due) Tj ET");

        TextReplaceResult result = Replace(pdf, new TextReplaceRequest("due", "paid", MatchCase: true, WholeWords: false));

        Assert.Equal(1, result.Replaced);
        Assert.False(PdfText.Contains(QpdfStructure.Rewrite(result.Pdf!, inspectable: true), "due"));
    }

    [Fact]
    public void TextAfterAStateRestore_UsesTheRestoredFont()
    {
        byte[] pdf = RawPdf.OnePage(
            "BT /F1 12 Tf 72 700 Td q /F2 10 Tf (inner) Tj Q (outer) Tj ET",
            "/F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> /F2 << /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>");

        TextReplaceResult result = Replace(pdf, new TextReplaceRequest("outer", "OUTER", MatchCase: true, WholeWords: false));

        Assert.Equal(1, result.Replaced);
        Assert.Contains("OUTER", PageText(result.Pdf!));
    }

    [Fact]
    public void ADocumentThatForbidsChanges_IsRefused_AndTheOwnerPasswordAllowsIt()
    {
        byte[] encrypted = QpdfStructure.Encrypt(RawPdf.OnePage("BT /F1 12 Tf 72 700 Td (secret plan) Tj ET"), "user-pass", "owner-pass", new PdfPermissions());
        var request = new TextReplaceRequest("plan", "idea", MatchCase: false, WholeWords: false);

        using (var asUser = (PdfiumDocument)new PdfiumEngine().Open(encrypted, "user-pass"))
        {
            Assert.Throws<DocumentChangeNotAllowedException>(() => TextReplacer.Replace(asUser, new PageSource(encrypted, "user-pass"), request));
        }

        using var asOwner = (PdfiumDocument)new PdfiumEngine().Open(encrypted, "owner-pass");
        TextReplaceResult result = TextReplacer.Replace(asOwner, new PageSource(encrypted, "owner-pass", OwnerAccess: true), request);
        Assert.Equal(1, result.Replaced);
        Assert.Contains("secret idea", PageText(result.Pdf!, password: "owner-pass"));
        Assert.Throws<PdfOpenException>(() => new PdfiumEngine().Open(result.Pdf!).Dispose());
    }

    [Fact]
    public void ARealDocument_IsReplacedWhereverItChecksOut()
    {
        byte[] pdf = Fixtures.SimpleText();
        string before = PageText(pdf);
        string word = before.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).First(w => w.Length > 3 && w.All(char.IsLetter));

        TextReplaceResult result = Replace(pdf, new TextReplaceRequest(word, "Zebra", MatchCase: true, WholeWords: true));

        Assert.True(result.Replaced > 0, $"Nothing replaced for \"{word}\": {result}");
        Assert.Contains("Zebra", PageText(result.Pdf!));
    }

    [Fact]
    public async Task ThroughTheWorker_TextIsReplaced_AndCountsComeBack()
    {
        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        byte[] pdf = RawPdf.OnePage("BT /F1 12 Tf 72 700 Td (red, red and red) Tj ET BT /F1 12 Tf 3 Tr 72 680 Td (red) Tj ET");
        using DocumentSession session = await DocumentSession.OpenAsync(start, pdf, null, TestContext.Current.CancellationToken);

        TextReplaceResult all = await session.ReplaceTextAsync(new TextReplaceRequest("red", "blue", MatchCase: true, WholeWords: true), TestContext.Current.CancellationToken);
        Assert.Equal((3, 0, 1, 0), (all.Replaced, all.WithStandardFont, all.InHiddenText, all.NotReplaced));
        Assert.Contains("blue, blue and blue", PageText(all.Pdf!));

        TextReplaceResult none = await session.ReplaceTextAsync(new TextReplaceRequest("green", "blue", MatchCase: false, WholeWords: false), TestContext.Current.CancellationToken);
        Assert.Equal(0, none.Found);
        Assert.Null(none.Pdf);
    }

    // Lines are not re-wrapped (Q74): a longer word on the page's longest line is counted as reaching
    // past the text's right edge; one of the same width, or on a shorter line, is not.
    [Fact]
    public void ALongerText_PastTheRightEdge_IsCounted()
    {
        byte[] pdf = RawPdf.OnePage("""
            BT /F1 12 Tf 72 700 Td (The longest line of this page ends here) Tj ET
            BT /F1 12 Tf 72 680 Td (A short line) Tj ET
            """);

        TextReplaceResult longer = Replace(pdf, new TextReplaceRequest("ends", "finishes, at last,", MatchCase: true, WholeWords: true));
        TextReplaceResult same = Replace(pdf, new TextReplaceRequest("ends", "stop", MatchCase: true, WholeWords: true));
        TextReplaceResult shortLine = Replace(pdf, new TextReplaceRequest("short", "rather short", MatchCase: true, WholeWords: true));

        Assert.Equal((1, 1), (longer.Replaced, longer.PastMargin));
        Assert.Equal((1, 0), (same.Replaced, same.PastMargin));
        Assert.Equal((1, 0), (shortLine.Replaced, shortLine.PastMargin));
    }

    private static TextReplaceResult Replace(byte[] pdf, TextReplaceRequest request)
    {
        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        return TextReplacer.Replace(document, new PageSource(pdf), request);
    }

    private static string PageText(byte[] pdf, int page = 0, string? password = null)
    {
        using IPdfDocument document = new PdfiumEngine().Open(pdf, password);
        return document.GetPageText(page);
    }

    private static string Content(byte[] pdf) => Encoding.Latin1.GetString(QpdfStructure.Rewrite(pdf, inspectable: true));

    private static unsafe List<(char C, double X, double Y)> Origins(byte[] pdf)
    {
        var list = new List<(char, double, double)>();
        using var document = PdfiumDocumentWriter.Load(pdf);
        lock (PdfiumLibrary.Sync)
        {
            nint page = PdfiumNative.FPDF_LoadPage(document.Handle, 0);
            nint textPage = PdfiumNative.FPDFText_LoadPage(page);
            int count = PdfiumNative.FPDFText_CountChars(textPage);
            for (int i = 0; i < count; i++)
            {
                if (PdfiumNative.FPDFText_GetTextObject(textPage, i) == 0)
                {
                    continue;
                }

                double x = 0, y = 0;
                PdfiumNative.FPDFText_GetCharOrigin(textPage, i, &x, &y);
                list.Add(((char)PdfiumNative.FPDFText_GetUnicode(textPage, i), x, y));
            }

            PdfiumNative.FPDFText_ClosePage(textPage);
            PdfiumNative.FPDF_ClosePage(page);
        }

        return list;
    }

    // A Type 0 font, Identity-H, whose ToUnicode map has H, i, a, b, c at codes 1 to 5.
    private static List<string> CompositeFontObjects(string content)
    {
        const string cmap = """
            /CIDInit /ProcSet findresource begin
            12 dict begin
            begincmap
            /CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def
            /CMapName /Adobe-Identity-UCS def
            /CMapType 2 def
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange
            2 beginbfchar
            <0001> <0048>
            <0002> <0069>
            endbfchar
            1 beginbfrange
            <0003> <0005> <0061>
            endbfrange
            endcmap
            CMapName currentdict /CMap defineresource pop
            end
            end
            """;
        return
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type0 /BaseFont /Arial /Encoding /Identity-H /DescendantFonts [6 0 R] /ToUnicode 7 0 R >>",
            RawPdf.Stream(content),
            "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Arial /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor 8 0 R /DW 600 >>",
            RawPdf.Stream(cmap),
            "<< /Type /FontDescriptor /FontName /Arial /Flags 32 /FontBBox [0 -200 1000 900] /ItalicAngle 0 /Ascent 900 /Descent -200 /CapHeight 700 /StemV 80 >>",
        ];
    }
}

/// <summary>Hand-written PDFs for tests of page content. /F1 is Helvetica unless fonts are given.</summary>
internal static class RawPdf
{
    private const string Helvetica = "/F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    public static byte[] OnePage(string content, string fonts = Helvetica) => Pages([content], fonts);

    public static byte[] Pages(params string[] contents) => Pages(contents, Helvetica);

    public static byte[] Pages(IReadOnlyList<string> contents, string fonts)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(' ', contents.Select((_, i) => $"{3 + (2 * i)} 0 R"))}] /Count {contents.Count} >>",
        };
        for (int i = 0; i < contents.Count; i++)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << {fonts} >> >> /Contents {4 + (2 * i)} 0 R >>");
            objects.Add(Stream(contents[i]));
        }

        return Build(objects);
    }

    public static string Stream(string data) => $"<< /Length {Encoding.Latin1.GetByteCount(data)} >>\nstream\n{data}\nendstream";

    public static byte[] Build(IReadOnlyList<string> objects)
    {
        var pdf = new StringBuilder("%PDF-1.7\n%âãÏÓ\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(Encoding.Latin1.GetByteCount(pdf.ToString()));
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        int xref = Encoding.Latin1.GetByteCount(pdf.ToString());
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets)
        {
            pdf.Append($"{offset:D10} 00000 n \n");
        }

        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }
}
