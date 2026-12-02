using System.IO.Compression;
using System.Text;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>Office files made into PDFs by the office programs installed (decisions for review, Q73).</summary>
public sealed class OfficeConversionTests
{
    [Fact]
    public void OfficeNames_AreKnown_AndOthersAreNot()
    {
        Assert.True(OfficeConversion.IsOfficeName(@"C:\reports\Q3 Report.DOCX"));
        Assert.True(OfficeConversion.IsOfficeName("budget.xlsx"));
        Assert.True(OfficeConversion.IsOfficeName("deck.pptx"));
        Assert.True(OfficeConversion.IsOfficeName("notes.odt"));
        Assert.False(OfficeConversion.IsOfficeName("scan.pdf"));
        Assert.False(OfficeConversion.IsOfficeName("photo.jpg"));
        Assert.Null(OfficeConversion.For("archive.zip"));
    }

    // Explicit: these start Microsoft Office or LibreOffice, so they run only when asked for.
    [Theory(Explicit = true)]
    [InlineData("letter.docx")]
    [InlineData("memo.rtf")]
    [InlineData("budget.xlsx")]
    public async Task AnOfficeFile_BecomesAPdf_WithItsText(string name)
    {
        Assert.SkipWhen(OfficeConversion.For(name) is null, "Needs Microsoft Office or LibreOffice.");
        string folder = Path.Combine(Path.GetTempPath(), "fiypdf-office-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, name);
            await File.WriteAllBytesAsync(path, Path.GetExtension(name) switch
            {
                ".docx" => Docx("Quarterly letter from fiypdf"),
                ".rtf" => Encoding.ASCII.GetBytes(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Arial;}}\f0\fs24 Quarterly memo from fiypdf\par}"),
                _ => Xlsx("Quarterly budget from fiypdf"),
            }, Ct);

            byte[] pdf;
            try
            {
                pdf = await OfficeConversion.ConvertAsync(path, OfficeConversion.For(name)!, Ct);
            }
            catch (OfficeConversionException ex)
            {
                Assert.Fail(ex.Message + " " + ex.Detail);
                return;
            }

            Assert.StartsWith("%PDF", Encoding.ASCII.GetString(pdf, 0, 4), StringComparison.Ordinal);
            using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
            Assert.Contains("from fiypdf", document.GetPageText(0), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // The smallest WordprocessingML package: content types, the package relationship, one paragraph.
    private static byte[] Docx(string text) => Package(new Dictionary<string, string>
    {
        ["[Content_Types].xml"] = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>""",
        ["_rels/.rels"] = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>""",
        ["word/document.xml"] = $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:body></w:document>""",
    });

    // The smallest SpreadsheetML package: one sheet with one inline string.
    private static byte[] Xlsx(string text) => Package(new Dictionary<string, string>
    {
        ["[Content_Types].xml"] = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>""",
        ["_rels/.rels"] = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""",
        ["xl/workbook.xml"] = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Budget" sheetId="1" r:id="rId1"/></sheets></workbook>""",
        ["xl/_rels/workbook.xml.rels"] = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>""",
        ["xl/worksheets/sheet1.xml"] = $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>{text}</t></is></c></row></sheetData></worksheet>""",
    });

    private static byte[] Package(Dictionary<string, string> parts)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in parts)
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return output.ToArray();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
