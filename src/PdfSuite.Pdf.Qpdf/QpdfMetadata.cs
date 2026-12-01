using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>
/// Edits a document's details with qpdf (roadmap Milestone 3: "edit document metadata through the
/// structural engine"). A document can state its title, author, subject and keywords twice: in its
/// document information dictionary and in its XMP metadata. Viewers differ in which they show, so
/// both are changed together, or neither is (decisions for review, Q19).
/// </summary>
public static class QpdfMetadata
{
    /// <summary>The largest XMP packet read, in bytes. Real ones are a few kilobytes.</summary>
    public const int MaxXmpBytes = 4 * 1024 * 1024;

    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Pdf = "http://ns.adobe.com/pdf/1.3/";
    private static readonly XNamespace XmpBasic = "http://ns.adobe.com/xap/1.0/";

    /// <summary>
    /// Sets the document's title, author, subject and keywords, and its modification date, and returns
    /// the new document. Its encryption is kept. An empty detail is removed.
    /// </summary>
    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions forbid changing it.</exception>
    /// <exception cref="UnreadableMetadataException">Its XMP metadata could not be read, so nothing was changed.</exception>
    /// <exception cref="QpdfException">qpdf could not read the document or write the result.</exception>
    public static byte[] EditDetails(PageSource source, DocumentDetails details, DateTimeOffset now)
    {
        DocumentDetails d = details.Normalized();
        using QpdfEdit edit = QpdfEdit.Open(source.Pdf, source.Password);

        // qpdf reports the document's restrictions even when the owner password was given.
        if (!edit.AllowsOtherChanges && !source.OwnerAccess)
        {
            throw new DocumentChangeNotAllowedException();
        }

        // The XMP first: if it cannot be read, nothing is changed.
        QpdfObject metadata = edit.Get(edit.Root, "/Metadata");
        if (edit.IsStream(metadata))
        {
            edit.ReplaceStreamData(metadata, UpdateXmp(edit.StreamData(metadata), d, now));
        }

        QpdfObject info = edit.Get(edit.Trailer, "/Info");
        if (!edit.IsDictionary(info))
        {
            info = edit.MakeIndirect(edit.NewDictionary());
            edit.Set(edit.Trailer, "/Info", info);
        }

        foreach (var (key, value) in new[] { ("/Title", d.Title), ("/Author", d.Author), ("/Subject", d.Subject), ("/Keywords", d.Keywords) })
        {
            if (value.Length == 0)
            {
                edit.Remove(info, key);
            }
            else
            {
                edit.Set(info, key, edit.NewText(value));
            }
        }

        edit.Set(info, "/ModDate", edit.NewText("D:" + now.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "Z"));
        return edit.Save();
    }

    /// <summary>
    /// The XMP packet with the details and dates replaced. Properties written as attributes or as
    /// elements, on any rdf:Description, are all replaced; everything else in the packet is kept.
    /// </summary>
    /// <exception cref="UnreadableMetadataException">The packet is too large, not well-formed XML, has a DTD, or has no RDF.</exception>
    public static byte[] UpdateXmp(byte[] packet, DocumentDetails details, DateTimeOffset now)
    {
        if (packet.Length > MaxXmpBytes)
        {
            throw new UnreadableMetadataException("The document's XMP metadata is too large to edit.");
        }

        XDocument document;
        try
        {
            // A DTD is refused rather than processed, so entities cannot expand or reach outside the file.
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxXmpBytes,
                IgnoreWhitespace = false,
            };
            using var reader = XmlReader.Create(new MemoryStream(packet), settings);
            document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex)
        {
            throw new UnreadableMetadataException("The document's XMP metadata is not well-formed XML.", ex);
        }

        XElement rdf = document.Descendants(Rdf + "RDF").FirstOrDefault()
            ?? throw new UnreadableMetadataException("The document's XMP metadata has no RDF description.");
        XElement description = rdf.Elements(Rdf + "Description").FirstOrDefault() ?? AddDescription(rdf);

        string[] keywords = [.. details.Keywords.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        string date = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        Replace(rdf, description, Dc + "title", details.Title.Length == 0 ? null : Alternative(details.Title));
        Replace(rdf, description, Dc + "creator", details.Author.Length == 0 ? null : List("Seq", [details.Author]));
        Replace(rdf, description, Dc + "description", details.Subject.Length == 0 ? null : Alternative(details.Subject));
        Replace(rdf, description, Pdf + "Keywords", details.Keywords.Length == 0 ? null : details.Keywords);
        Replace(rdf, description, Dc + "subject", keywords.Length == 0 ? null : List("Bag", keywords));
        Replace(rdf, description, XmpBasic + "ModifyDate", date);
        Replace(rdf, description, XmpBasic + "MetadataDate", date);

        var output = new MemoryStream();
        var writerSettings = new XmlWriterSettings
        {
            OmitXmlDeclaration = document.Declaration is null,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = false,
        };
        using (var writer = XmlWriter.Create(output, writerSettings))
        {
            document.Save(writer);
        }

        return output.ToArray();
    }

    private static XElement AddDescription(XElement rdf)
    {
        var description = new XElement(Rdf + "Description", new XAttribute(Rdf + "about", string.Empty));
        rdf.Add(description);
        return description;
    }

    // Removes the property wherever it is, then adds it to the first description; null leaves it out.
    private static void Replace(XElement rdf, XElement description, XName name, object? value)
    {
        foreach (XElement each in rdf.Elements(Rdf + "Description"))
        {
            each.Attribute(name)?.Remove();
            each.Elements(name).Remove();
        }

        if (value is null)
        {
            return;
        }

        // Declared on the description, so the output uses the usual prefix rather than one made up.
        if (description.GetPrefixOfNamespace(name.Namespace) is null)
        {
            string prefix = name.Namespace == Dc ? "dc" : name.Namespace == Pdf ? "pdf" : "xmp";
            if (description.GetNamespaceOfPrefix(prefix) is null)
            {
                description.SetAttributeValue(XNamespace.Xmlns + prefix, name.Namespace.NamespaceName);
            }
        }

        description.Add(new XElement(name, value));
    }

    // A language alternative with only the default language: how XMP holds a title or description.
    private static XElement Alternative(string text) =>
        new(Rdf + "Alt", new XElement(Rdf + "li", new XAttribute(XNamespace.Xml + "lang", "x-default"), text));

    private static XElement List(string kind, IEnumerable<string> items) =>
        new(Rdf + kind, items.Select(item => new XElement(Rdf + "li", item)));
}
