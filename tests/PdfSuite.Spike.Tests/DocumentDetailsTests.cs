using System.Text;
using System.Xml.Linq;
using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>
/// Editing a document's details (roadmap Milestone 3: "metadata edits survive save/reopen"). The
/// document information and the XMP metadata must say the same afterwards, whichever a viewer reads.
/// Results are read back with qpdf, with PDFium, and as XML.
/// </summary>
public sealed class DocumentDetailsTests
{
    private static readonly DateTimeOffset When = new(2026, 12, 1, 12, 30, 0, TimeSpan.FromHours(-5));
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Pdf = "http://ns.adobe.com/pdf/1.3/";
    private static readonly XNamespace XmpBasic = "http://ns.adobe.com/xap/1.0/";

    private static readonly string[] InfoKeys = ["/Title", "/Author", "/Subject", "/Keywords", "/ModDate"];

    private readonly PdfiumEngine _pdfium = new();

    [Fact]
    public void Details_AreChangedInTheInformation_AndTheXmp_Together()
    {
        // The fixture's information says CANARY-08 and its XMP CANARY-09.
        byte[] result = Edit(Fixtures.CanaryDocumentLevel(), new DocumentDetails("New title", "A. Writer", "Quarterly results", "alpha, beta; gamma"));

        IReadOnlyDictionary<string, string> info = QpdfStructure.GetMetadata(result, InfoKeys);
        Assert.Equal("New title", info["/Title"]);
        Assert.Equal("A. Writer", info["/Author"]);
        Assert.Equal("Quarterly results", info["/Subject"]);
        Assert.Equal("alpha, beta; gamma", info["/Keywords"]);
        Assert.Equal("D:20261201173000Z", info["/ModDate"]);

        using (IPdfDocument document = _pdfium.Open(result))
        {
            Assert.Equal("New title", document.GetDocumentInfo().Metadata["Title"]);
            Assert.Equal(2, document.PageCount);
        }

        (string text, XDocument xmp) = ReadXmp(result);
        Assert.DoesNotContain("CANARY-09", text, StringComparison.Ordinal);
        Assert.StartsWith("<?xpacket begin=", text, StringComparison.Ordinal);
        Assert.EndsWith("<?xpacket end='w'?>", text, StringComparison.Ordinal);
        Assert.Equal("New title", Only(xmp, Dc + "title").Descendants(Rdf + "li").Single().Value);
        Assert.Equal("x-default", Only(xmp, Dc + "title").Descendants(Rdf + "li").Single().Attribute(XNamespace.Xml + "lang")?.Value);
        Assert.Equal("A. Writer", Only(xmp, Dc + "creator").Element(Rdf + "Seq")!.Element(Rdf + "li")!.Value);
        Assert.Equal("Quarterly results", Only(xmp, Dc + "description").Descendants(Rdf + "li").Single().Value);
        Assert.Equal("alpha, beta; gamma", Only(xmp, Pdf + "Keywords").Value);
        Assert.Equal(new[] { "alpha", "beta", "gamma" }, Only(xmp, Dc + "subject").Element(Rdf + "Bag")!.Elements(Rdf + "li").Select(li => li.Value));
        Assert.Equal("2026-12-01T17:30:00Z", Only(xmp, XmpBasic + "ModifyDate").Value);
        Assert.Equal("2026-12-01T17:30:00Z", Only(xmp, XmpBasic + "MetadataDate").Value);

        // The usual prefixes, not invented ones.
        Assert.Contains("<pdf:Keywords>", text, StringComparison.Ordinal);
        Assert.Contains("<xmp:ModifyDate>", text, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyDetails_AreRemovedFromBoth_AndChangesSurviveReopening()
    {
        byte[] first = Edit(Fixtures.CanaryDocumentLevel(), new DocumentDetails("Kept", "Someone", "Subject", "one"));
        byte[] second = Edit(first, new DocumentDetails(Title: "Kept"));

        IReadOnlyDictionary<string, string> info = QpdfStructure.GetMetadata(second, InfoKeys);
        Assert.Equal("Kept", info["/Title"]);
        Assert.False(info.ContainsKey("/Author"));
        Assert.False(info.ContainsKey("/Subject"));
        Assert.False(info.ContainsKey("/Keywords"));

        (_, XDocument xmp) = ReadXmp(second);
        Assert.Single(xmp.Descendants(Dc + "title"));
        Assert.Empty(xmp.Descendants(Dc + "creator"));
        Assert.Empty(xmp.Descendants(Dc + "description"));
        Assert.Empty(xmp.Descendants(Pdf + "Keywords"));
        Assert.Empty(xmp.Descendants(Dc + "subject"));

        // A third save changes nothing it was not asked to.
        byte[] third = Edit(second, new DocumentDetails(Title: "Kept"));
        Assert.Equal(info, QpdfStructure.GetMetadata(third, InfoKeys));
    }

    [Fact]
    public void PropertiesWrittenAsAttributes_AreReplaced_AndTheRestOfThePacketIsKept()
    {
        const string Packet =
            "<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">"
            + "<rdf:Description rdf:about=\"\" xmlns:pdf=\"http://ns.adobe.com/pdf/1.3/\" pdf:Keywords=\"old words\" pdf:Producer=\"Some producer\"/>"
            + "<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:xmpRights=\"http://ns.adobe.com/xap/1.0/rights/\">"
            + "<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">Old title</rdf:li><rdf:li xml:lang=\"fr\">Ancien titre</rdf:li></rdf:Alt></dc:title>"
            + "<xmpRights:Marked>True</xmpRights:Marked></rdf:Description></rdf:RDF></x:xmpmeta>\n   \n<?xpacket end=\"w\"?>";

        byte[] updated = QpdfMetadata.UpdateXmp(Encoding.UTF8.GetBytes(Packet), new DocumentDetails("New title", Keywords: "new words"), When);
        XDocument xmp = XDocument.Parse(Encoding.UTF8.GetString(updated));

        XElement[] descriptions = [.. xmp.Descendants(Rdf + "Description")];
        Assert.Null(descriptions[0].Attribute(Pdf + "Keywords"));
        Assert.Equal("Some producer", descriptions[0].Attribute(Pdf + "Producer")?.Value);
        Assert.Equal("new words", Only(xmp, Pdf + "Keywords").Value);

        // One title, in the default language only: the old French one would disagree with it.
        Assert.Equal("New title", Only(xmp, Dc + "title").Descendants(Rdf + "li").Single().Value);
        Assert.Equal("True", xmp.Descendants((XNamespace)"http://ns.adobe.com/xap/1.0/rights/" + "Marked").Single().Value);
        Assert.Contains("﻿", Encoding.UTF8.GetString(updated), StringComparison.Ordinal);
    }

    [Fact]
    public void ADocumentWithoutXmp_HasOnlyItsInformationChanged()
    {
        byte[] result = Edit(Fixtures.SimpleText(), new DocumentDetails("Simple", "Author"));

        Assert.Equal("Simple", QpdfStructure.GetMetadata(result, ["/Title"])["/Title"]);
        using QpdfEdit edit = QpdfEdit.Open(result);
        Assert.False(edit.Has(edit.Root, "/Metadata"));
    }

    [Theory]
    [InlineData("<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF")]
    [InlineData("<?xml version='1.0'?><!DOCTYPE x [<!ENTITY a 'aaaaaaaaaa'><!ENTITY b '&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;'>]><x>&b;</x>")]
    [InlineData("<x:xmpmeta xmlns:x='adobe:ns:meta/'><nothing/></x:xmpmeta>")]
    public void UnreadableXmp_IsRefused_AndNothingIsChanged(string packet)
    {
        byte[] source;
        using (QpdfEdit edit = QpdfEdit.Open(Fixtures.SimpleText()))
        {
            QpdfObject xmp = edit.NewStream(Encoding.UTF8.GetBytes(packet));
            edit.Set(edit.StreamDictionary(xmp), "/Type", edit.NewName("/Metadata"));
            edit.Set(edit.Root, "/Metadata", xmp);
            source = edit.Save();
        }

        Assert.Throws<UnreadableMetadataException>(() => Edit(source, new DocumentDetails("Title")));
    }

    [Fact]
    public void AnEncryptedDocument_StaysEncrypted_AndOneThatForbidsChanges_IsRefused()
    {
        byte[] encrypted = QpdfStructure.Encrypt(Fixtures.CanaryDocumentLevel(), "user-pass", "owner-pass", new PdfPermissions(Modify: true));
        byte[] result = QpdfMetadata.EditDetails(new PageSource(encrypted, "user-pass"), new DocumentDetails("Secret title"), When);
        Assert.True(QpdfStructure.IsEncrypted(result));
        Assert.Equal("Secret title", QpdfStructure.GetMetadata(result, ["/Title"], "user-pass")["/Title"]);
        using (IPdfDocument document = _pdfium.Open(result, "user-pass"))
        {
            Assert.Equal("Secret title", document.GetDocumentInfo().Metadata["Title"]);
        }

        byte[] restricted = QpdfStructure.Encrypt(Fixtures.SimpleText(), string.Empty, "owner-pass", new PdfPermissions(Modify: false));
        Assert.Throws<DocumentChangeNotAllowedException>(() => QpdfMetadata.EditDetails(new PageSource(restricted), new DocumentDetails("No"), When));
        byte[] owner = QpdfMetadata.EditDetails(new PageSource(restricted, "owner-pass", OwnerAccess: true), new DocumentDetails("Yes"), When);
        Assert.Equal("Yes", QpdfStructure.GetMetadata(owner, ["/Title"], "owner-pass")["/Title"]);
    }

    [Fact]
    public void LongDetails_AreTrimmedAndCut()
    {
        var details = new DocumentDetails("  padded  ", new string('a', DocumentDetails.MaxLength + 50));
        DocumentDetails normal = details.Normalized();
        Assert.Equal("padded", normal.Title);
        Assert.Equal(DocumentDetails.MaxLength, normal.Author.Length);
    }

    [Fact]
    public async Task ThroughTheWorker_DetailsAreChanged_AndPermissionsHonoured()
    {
        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        byte[] changed;
        using (DocumentSession session = await DocumentSession.OpenAsync(start, Fixtures.CanaryDocumentLevel(), null, Ct))
        {
            changed = await session.EditDetailsAsync(new DocumentDetails("From the worker", Keywords: "k"), Ct);
        }

        using (DocumentSession session = await DocumentSession.OpenAsync(start, changed, null, Ct))
        {
            DocumentInfo info = await session.GetDocumentInfoAsync(Ct);
            Assert.Equal("From the worker", info.Metadata["Title"]);
            Assert.Equal("k", info.Metadata["Keywords"]);
            Assert.Equal(new DocumentDetails("From the worker", Keywords: "k"), DocumentDetails.From(info));
        }

        byte[] restricted = QpdfStructure.Encrypt(Fixtures.SimpleText(), string.Empty, "owner-pass", new PdfPermissions(Modify: false));
        using (DocumentSession session = await DocumentSession.OpenAsync(start, restricted, null, Ct))
        {
            await Assert.ThrowsAsync<DocumentChangeNotAllowedException>(() => session.EditDetailsAsync(new DocumentDetails("x"), Ct));
        }

        using (DocumentSession session = await DocumentSession.OpenAsync(start, restricted, "owner-pass", Ct))
        {
            Assert.NotEmpty(await session.EditDetailsAsync(new DocumentDetails("x"), Ct));
        }

        byte[] broken;
        using (QpdfEdit edit = QpdfEdit.Open(Fixtures.SimpleText()))
        {
            QpdfObject xmp = edit.NewStream(Encoding.UTF8.GetBytes("<not xml"));
            edit.Set(edit.Root, "/Metadata", xmp);
            broken = edit.Save();
        }

        using (DocumentSession session = await DocumentSession.OpenAsync(start, broken, null, Ct))
        {
            var refused = await Assert.ThrowsAsync<UnreadableMetadataException>(() => session.EditDetailsAsync(new DocumentDetails("x"), Ct));
            Assert.Equal("The document's XMP metadata is not well-formed XML.", refused.Message);
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] Edit(byte[] pdf, DocumentDetails details) => QpdfMetadata.EditDetails(new PageSource(pdf), details, When);

    private static (string Text, XDocument Document) ReadXmp(byte[] pdf)
    {
        using QpdfEdit edit = QpdfEdit.Open(pdf);
        string text = Encoding.UTF8.GetString(edit.StreamData(edit.Get(edit.Root, "/Metadata")));
        return (text, XDocument.Parse(text));
    }

    private static XElement Only(XDocument document, XName name) => Assert.Single(document.Descendants(name));
}
