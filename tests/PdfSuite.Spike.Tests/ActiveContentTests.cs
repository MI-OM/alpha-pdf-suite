using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>
/// Finding what a document holds that this app never runs or opens (decisions for review, Q36):
/// scripts, attached files, actions that open other files or programs, forms that send data, XFA
/// forms and media. Each is put into a copy of a plain document with qpdf, where real documents put it.
/// </summary>
public sealed class ActiveContentTests
{
    public static TheoryData<string> Kinds => ["scripts", "open action", "page action", "attachments", "xfa", "media", "annotation script"];

    [Fact]
    public void APlainDocument_HasNothingToTellAbout()
    {
        ActiveContent found = QpdfActiveContent.Scan(Fixtures.SimpleText());
        Assert.Equal(ActiveContent.None, found);
        Assert.False(found.Any);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void EachKind_IsFound_WhereDocumentsPutIt(string kind)
    {
        ActiveContent found = QpdfActiveContent.Scan(With(Fixtures.SimpleText(), kind));
        ActiveContent expected = kind switch
        {
            "scripts" or "annotation script" => ActiveContent.None with { Scripts = true },
            "open action" => ActiveContent.None with { OpensOtherFiles = true },
            "page action" => ActiveContent.None with { SubmitsForms = true },
            "attachments" => ActiveContent.None with { AttachedFiles = 2 },
            "xfa" => ActiveContent.None with { XfaForm = true },
            _ => ActiveContent.None with { Multimedia = true },
        };
        Assert.Equal(expected, found);
        Assert.True(found.Any);
    }

    [Fact]
    public void EverythingTogether_IsFound_ThroughLoops_AndInAnEncryptedDocument()
    {
        byte[] pdf = Fixtures.SimpleText();
        foreach (string kind in Kinds)
        {
            pdf = With(pdf, kind);
        }

        // An object that refers to itself, and two that refer to each other, are each looked at once.
        using (QpdfEdit edit = QpdfEdit.Open(pdf))
        {
            QpdfObject self = edit.MakeIndirect(edit.NewDictionary());
            edit.Set(self, "/Self", self);
            QpdfObject a = edit.MakeIndirect(edit.NewDictionary()), b = edit.MakeIndirect(edit.NewDictionary());
            edit.Set(a, "/Other", b);
            edit.Set(b, "/Other", a);
            edit.Set(edit.Root, "/Loops", edit.NewArray());
            edit.Append(edit.Get(edit.Root, "/Loops"), self);
            edit.Append(edit.Get(edit.Root, "/Loops"), a);
            pdf = edit.Save();
        }

        var all = new ActiveContent(true, 2, true, true, true, true, true);
        Assert.Equal(all, QpdfActiveContent.Scan(pdf));

        byte[] encrypted = QpdfStructure.Encrypt(pdf, "user-pass", "owner-pass", new PdfPermissions());
        Assert.Equal(all, QpdfActiveContent.Scan(encrypted, "user-pass"));
    }

    [Fact]
    public async Task ThroughTheWorker_TheSameIsFound()
    {
        byte[] encrypted = QpdfStructure.Encrypt(With(With(Fixtures.SimpleText(), "scripts"), "attachments"), "user-pass", "owner-pass", new PdfPermissions());
        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        using DocumentSession session = await DocumentSession.OpenAsync(start, encrypted, "user-pass", TestContext.Current.CancellationToken);
        Assert.Equal(ActiveContent.None with { Scripts = true, AttachedFiles = 2 }, await session.GetActiveContentAsync(TestContext.Current.CancellationToken));

        using DocumentSession plain = await DocumentSession.OpenAsync(start, Fixtures.SimpleText(), null, TestContext.Current.CancellationToken);
        Assert.Equal(ActiveContent.None, await plain.GetActiveContentAsync(TestContext.Current.CancellationToken));
    }

    // A copy of the document with one kind of active content added.
    private static byte[] With(byte[] source, string kind)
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

        QpdfObject Names(QpdfObject root)
        {
            if (!edit.IsDictionary(edit.Get(root, "/Names")))
            {
                edit.Set(root, "/Names", edit.NewDictionary());
            }

            return edit.Get(root, "/Names");
        }

        QpdfObject Annotation(QpdfObject annotation)
        {
            QpdfObject page = edit.Page(0);
            if (!edit.IsArray(edit.Get(page, "/Annots")))
            {
                edit.Set(page, "/Annots", edit.NewArray());
            }

            edit.Set(annotation, "/Rect", Array(edit.NewInteger(10), edit.NewInteger(10), edit.NewInteger(50), edit.NewInteger(50)));
            edit.Append(edit.Get(page, "/Annots"), edit.MakeIndirect(annotation));
            return annotation;
        }

        QpdfObject root = edit.Root;
        switch (kind)
        {
            case "scripts":
                // Document-level JavaScript, in the names tree, as form tools write it.
                QpdfObject script = Dictionary(("/S", edit.NewName("/JavaScript")), ("/JS", edit.NewText("app.alert('hello');")));
                edit.Set(Names(root), "/JavaScript", Dictionary(("/Names", Array(edit.NewText("init"), edit.MakeIndirect(script)))));
                break;
            case "annotation script":
                // A link whose action is a script.
                Annotation(Dictionary(("/Type", edit.NewName("/Annot")), ("/Subtype", edit.NewName("/Link")),
                    ("/A", Dictionary(("/S", edit.NewName("/JavaScript")), ("/JS", edit.NewText("this.print();"))))));
                break;
            case "open action":
                edit.Set(root, "/OpenAction", Dictionary(("/S", edit.NewName("/Launch")), ("/F", edit.NewText("calc.exe"))));
                break;
            case "page action":
                // A page's open action that would send form data to a website.
                edit.Set(edit.Page(0), "/AA", Dictionary(("/O", Dictionary(("/S", edit.NewName("/SubmitForm")),
                    ("/F", Dictionary(("/FS", edit.NewName("/URL")), ("/F", edit.NewText("https://example.com/collect"))))))));
                break;
            case "attachments":
                // One in the embedded files tree, and one in a file attachment annotation.
                QpdfObject File(string name) => Dictionary(("/Type", edit.NewName("/Filespec")), ("/F", edit.NewText(name)),
                    ("/EF", Dictionary(("/F", edit.MakeIndirect(edit.NewStream("attached"u8))))));
                edit.Set(Names(root), "/EmbeddedFiles", Dictionary(("/Names", Array(edit.NewText("a.txt"), edit.MakeIndirect(File("a.txt"))))));
                Annotation(Dictionary(("/Type", edit.NewName("/Annot")), ("/Subtype", edit.NewName("/FileAttachment")), ("/FS", File("b.txt"))));
                break;
            case "xfa":
                edit.Set(root, "/AcroForm", Dictionary(("/Fields", edit.NewArray()), ("/XFA", edit.MakeIndirect(edit.NewStream("<xdp:xdp/>"u8)))));
                break;
            case "media":
                Annotation(Dictionary(("/Type", edit.NewName("/Annot")), ("/Subtype", edit.NewName("/RichMedia"))));
                break;
        }

        return edit.Save();
    }
}
