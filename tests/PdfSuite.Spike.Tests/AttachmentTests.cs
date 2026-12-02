using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>
/// Attached files (decisions for review, Q37): listed from the embedded files name tree and from file
/// attachment comments, their data read only to be saved, and their names made safe to save under.
/// </summary>
public sealed class AttachmentTests
{
    private static readonly byte[] Invoice = "<Invoice>42</Invoice>"u8.ToArray();
    private static readonly byte[] Notes = "Notes from the review."u8.ToArray();

    [Fact]
    public void Attachments_AreListed_FromTheNameTreeAndFromComments_InOrder()
    {
        IReadOnlyList<AttachedFile> files = QpdfAttachments.List(WithAttachments(Fixtures.SimpleText()));
        Assert.Equal(
            new[]
            {
                new AttachedFile(0, "factur-x.xml", "The invoice's data", Invoice.Length, null),
                new AttachedFile(1, "second.txt", string.Empty, null, null),
                new AttachedFile(2, "notes.txt", "Review notes", null, 1),
            },
            files);
        Assert.Empty(QpdfAttachments.List(Fixtures.SimpleText()));
    }

    [Fact]
    public void AnAttachmentsData_IsRead_ExactlyAndOnlyWithinTheLimit()
    {
        byte[] pdf = WithAttachments(Fixtures.SimpleText());
        Assert.Equal(Invoice, QpdfAttachments.Data(pdf, null, 0));
        Assert.Equal("second"u8.ToArray(), QpdfAttachments.Data(pdf, null, 1));
        Assert.Equal(Notes, QpdfAttachments.Data(pdf, null, 2));
        Assert.Throws<ArgumentException>(() => QpdfAttachments.Data(pdf, null, 3));
        Assert.Throws<ArgumentException>(() => QpdfAttachments.Data(pdf, null, -1));

        // One that says it is larger than the limit is refused before its data is decoded.
        byte[] huge = WithAttachments(Fixtures.SimpleText(), declaredSize: AttachedFile.MaxSize + 1);
        Assert.Throws<ArgumentException>(() => QpdfAttachments.Data(huge, null, 0));
    }

    [Fact]
    public async Task ThroughTheWorker_AttachmentsAreListedAndRead_InAnEncryptedDocument()
    {
        byte[] encrypted = QpdfStructure.Encrypt(WithAttachments(Fixtures.SimpleText()), "user-pass", "owner-pass", new PdfPermissions());
        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        using DocumentSession session = await DocumentSession.OpenAsync(start, encrypted, "user-pass", TestContext.Current.CancellationToken);
        IReadOnlyList<AttachedFile> files = await session.GetAttachmentsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "factur-x.xml", "second.txt", "notes.txt" }, files.Select(f => f.Name));
        Assert.Equal(Notes, await session.GetAttachmentDataAsync(2, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<WorkerException>(() => session.GetAttachmentDataAsync(7, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AFileIsAttached_WithItsSizeDateAndDescription_UnderAUniqueName()
    {
        var now = new DateTimeOffset(2026, 12, 2, 1, 30, 0, TimeSpan.Zero);
        byte[] once = QpdfAttachments.Attach(new PageSource(Fixtures.SimpleText()), "notes.txt", "Meeting notes", Notes, now);
        byte[] twice = QpdfAttachments.Attach(new PageSource(once), "Notes.txt", string.Empty, Invoice, now);
        byte[] unsafeName = QpdfAttachments.Attach(new PageSource(twice), @"..\evil.exe", string.Empty, Invoice, now);

        IReadOnlyList<AttachedFile> files = QpdfAttachments.List(unsafeName);
        Assert.Equal(new[] { "Notes (2).txt", "evil.exe", "notes.txt" }, files.Select(f => f.Name));
        Assert.Equal("Meeting notes", files[2].Description);
        Assert.Equal(Notes.Length, files[2].Size);
        Assert.Equal(Notes, QpdfAttachments.Data(unsafeName, null, 2));
        Assert.Equal(Invoice, QpdfAttachments.Data(unsafeName, null, 0));
        Assert.Throws<ArgumentException>(() => QpdfAttachments.Attach(new PageSource(Fixtures.SimpleText()), "big.bin", string.Empty, new byte[QpdfAttachments.MaxAttachSize + 1], now));
    }

    [Fact]
    public void AnAttachedFileIsRemoved_ButAFileInACommentIsLeftToItsComment()
    {
        byte[] pdf = WithAttachments(Fixtures.SimpleText());

        byte[] removed = QpdfAttachments.Detach(new PageSource(pdf), 0);

        Assert.Equal(new[] { "second.txt", "notes.txt" }, QpdfAttachments.List(removed).Select(f => f.Name));
        Assert.Throws<ArgumentException>(() => QpdfAttachments.Detach(new PageSource(pdf), 2));
        Assert.Throws<ArgumentException>(() => QpdfAttachments.Detach(new PageSource(pdf), 3));
    }

    [Fact]
    public async Task ThroughTheWorker_FilesAreAttachedAndRemoved()
    {
        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        using DocumentSession session = await DocumentSession.OpenAsync(start, Fixtures.SimpleText(), null, TestContext.Current.CancellationToken);
        byte[] attached = await session.AttachAsync("data.xml", "The data", Invoice, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "data.xml" }, QpdfAttachments.List(attached).Select(f => f.Name));

        using DocumentSession next = await DocumentSession.OpenAsync(start, attached, null, TestContext.Current.CancellationToken);
        byte[] detached = await next.DetachAsync(0, TestContext.Current.CancellationToken);
        Assert.Empty(QpdfAttachments.List(detached));
    }

    [Theory]
    [InlineData("invoice.xml", "invoice.xml")]
    [InlineData(@"C:\Users\someone\..\invoice.xml", "invoice.xml")]
    [InlineData("../../Windows/evil.exe", "evil.exe")]
    [InlineData("a<b>:c\"d|e?f*.txt", "abcdef.txt")]
    [InlineData("report.pdf. . ", "report.pdf")]
    [InlineData("CON", "attachment-CON")]
    [InlineData("com1.txt", "attachment-com1.txt")]
    [InlineData("...", "attachment")]
    [InlineData("", "attachment")]
    [InlineData("invoice\u202Efdp.exe", "invoicefdp.exe")]
    [InlineData("tab\there\u0001.txt", "tabhere.txt")]
    public void Names_AreMadeSafeToSaveUnder(string name, string safe) => Assert.Equal(safe, AttachmentName.Safe(name));

    [Fact]
    public void LongNames_KeepTheirExtension_AndProgramsAreRecognised()
    {
        string safe = AttachmentName.Safe(new string('n', 300) + ".xml");
        Assert.Equal(120, safe.Length);
        Assert.EndsWith(".xml", safe, StringComparison.Ordinal);

        Assert.True(AttachmentName.IsRunnable("setup.EXE"));
        Assert.True(AttachmentName.IsRunnable("budget.xlsm"));
        Assert.True(AttachmentName.IsRunnable("invoice\u202Efdp.exe"));
        Assert.True(AttachmentName.IsRunnable("run.ps1"));
        Assert.False(AttachmentName.IsRunnable("factur-x.xml"));
        Assert.False(AttachmentName.IsRunnable("photo.jpg"));
        Assert.False(AttachmentName.IsRunnable("attachment"));
    }

    // Two embedded files in a two-level name tree whose root's kids include the root itself, a file
    // specification without data (not listed), and a file attachment comment on page 2.
    private static byte[] WithAttachments(byte[] source, long declaredSize = -1)
    {
        using QpdfEdit edit = QpdfEdit.Open(source);
        QpdfObject Dictionary(params (string Key, QpdfObject Value)[] entries)
        {
            QpdfObject dictionary = edit.NewDictionary();
            foreach (var (key, value) in entries)
            {
                edit.Set(dictionary, key, value);
            }

            return dictionary;
        }

        QpdfObject Array(params QpdfObject[] items)
        {
            QpdfObject array = edit.NewArray();
            foreach (QpdfObject item in items)
            {
                edit.Append(array, item);
            }

            return array;
        }

        QpdfObject Embedded(byte[] data, long size)
        {
            QpdfObject stream = edit.NewStream(data);
            if (size >= 0)
            {
                edit.Set(edit.StreamDictionary(stream), "/Params", Dictionary(("/Size", edit.NewInteger(size))));
            }

            return edit.MakeIndirect(stream);
        }

        QpdfObject invoice = Dictionary(("/Type", edit.NewName("/Filespec")), ("/F", edit.NewText("invoice.xml")), ("/UF", edit.NewText("factur-x.xml")),
            ("/Desc", edit.NewText("The invoice's data")), ("/EF", Dictionary(("/F", Embedded(Invoice, declaredSize >= 0 ? declaredSize : Invoice.Length)))));
        QpdfObject second = Dictionary(("/Type", edit.NewName("/Filespec")), ("/EF", Dictionary(("/F", Embedded("second"u8.ToArray(), -1)))));
        QpdfObject dataless = Dictionary(("/Type", edit.NewName("/Filespec")), ("/F", edit.NewText("missing.txt")));

        QpdfObject leaf = edit.MakeIndirect(Dictionary(("/Names", Array(
            edit.NewText("a"), edit.MakeIndirect(invoice), edit.NewText("b"), edit.MakeIndirect(dataless), edit.NewText("second.txt"), edit.MakeIndirect(second)))));
        QpdfObject root = edit.MakeIndirect(edit.NewDictionary());
        edit.Set(root, "/Kids", Array(leaf, root));
        edit.Set(edit.Root, "/Names", Dictionary(("/EmbeddedFiles", root)));

        QpdfObject spec = Dictionary(("/Type", edit.NewName("/Filespec")), ("/F", edit.NewText("notes.txt")), ("/Desc", edit.NewText("Review notes")),
            ("/EF", Dictionary(("/F", Embedded(Notes, -1)))));
        QpdfObject annotation = Dictionary(("/Type", edit.NewName("/Annot")), ("/Subtype", edit.NewName("/FileAttachment")), ("/FS", spec),
            ("/Rect", Array(edit.NewInteger(10), edit.NewInteger(10), edit.NewInteger(30), edit.NewInteger(30))));
        edit.Set(edit.Page(1), "/Annots", Array(edit.MakeIndirect(annotation)));
        return edit.Save();
    }
}
