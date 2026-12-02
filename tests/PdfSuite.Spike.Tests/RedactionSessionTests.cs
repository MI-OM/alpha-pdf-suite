using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>Applying redaction marks from the app's session (decisions for review, Q60).</summary>
public sealed class RedactionSessionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarkedText_IsGoneFromTheRedactedVersion_EvenFromAPasswordProtectedDocument(bool encrypted)
    {
        byte[] pdf = Fixtures.SimpleText();
        string word;
        PageRect area;
        using (var document = (PdfiumDocument)new PdfiumEngine().Open(pdf))
        {
            word = document.GetPageText(0).Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).First(w => w.Length > 4 && w.All(char.IsLetter));
            TextMatch match = document.FindText(0, word, matchCase: true, wholeWord: true)[0];
            PageRect box = match.Bounds[0];
            area = new PageRect(box.Left - 1, box.Top - 1, box.Right + 1, box.Bottom + 1);
        }

        string? password = encrypted ? "user-pass" : null;
        if (encrypted)
        {
            pdf = QpdfStructure.Encrypt(pdf, "user-pass", "owner-pass", DocumentInfo.AllPermitted);
        }

        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        using DocumentSession session = await DocumentSession.OpenAsync(start, pdf, password, TestContext.Current.CancellationToken);
        RedactionResult result = await session.RedactAsync([new RedactionArea(0, area)], encrypted, TestContext.Current.CancellationToken);

        Assert.True(result.Report.Passed);
        using IPdfDocument redacted = new PdfiumEngine().Open(result.Pdf);
        Assert.Equal(3, redacted.PageCount);

        // The redacted page is a picture now, with no text at all; the other pages keep theirs.
        Assert.Empty(redacted.GetPageText(0).Trim());
        Assert.NotEmpty(redacted.GetPageText(1).Trim());
    }
}
