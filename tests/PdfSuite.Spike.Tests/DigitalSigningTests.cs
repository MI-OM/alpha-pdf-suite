using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;

namespace PdfSuite.Spike.Tests;

/// <summary>Signing with a certificate (decisions for review, Q67).</summary>
public sealed class DigitalSigningTests
{
    private static readonly Lazy<AnnotationFonts> Fonts = new(() => AnnotationFonts.From(PdfiumEngine.StandardFontWidths));

    [Theory]
    [InlineData("rsa", true)]
    [InlineData("ec", false)]
    public void ASignedDocument_ChecksAsIntact_AndKeepsItsBytes(string key, bool shown)
    {
        byte[] pdf = Fixtures.SimpleText();
        using X509Certificate2 certificate = Certificate("Ada Lovelace", key);

        byte[] signed = Sign(pdf, certificate, shown ? new PageRect(72, 600, 288, 660) : null, reason: "I approve this document");

        Assert.True(signed.AsSpan().StartsWith(pdf), "The signature should be an incremental update.");
        DocumentSignature signature = Assert.Single(Check(signed));
        Assert.Equal((SignatureIntegrity.Intact, "Ada Lovelace", true), (signature.Integrity, signature.Signer, signature.CoversWholeDocument));
        Assert.Equal("I approve this document", signature.Reason);
        using IPdfDocument document = new PdfiumEngine().Open(signed);
        Assert.Equal(3, document.PageCount);
        if (shown)
        {
            byte[] bgra = new byte[200 * 40 * 4];
            ((PdfiumDocument)document).RenderRegion(0, 1, new PixelRegion(80, 610, 200, 40), bgra);
            Assert.Contains(bgra.Chunk(4), p => p[2] < 120 && p[0] > p[2]);
        }
    }

    [Fact]
    public void ASecondSignature_LeavesTheFirstChecking_AsSignedBeforeTheChange()
    {
        using X509Certificate2 first = Certificate("First Signer", "rsa"), second = Certificate("Second Signer", "ec");
        byte[] once = Sign(Fixtures.SimpleText(), first, new PageRect(72, 600, 288, 660));
        byte[] twice = Sign(once, second, new PageRect(300, 600, 516, 660));

        List<DocumentSignature> signatures = Check(twice);
        Assert.Equal(2, signatures.Count);
        Assert.All(signatures, s => Assert.Equal(SignatureIntegrity.Intact, s.Integrity));
        Assert.False(signatures[0].CoversWholeDocument);
        Assert.True(signatures[1].CoversWholeDocument);
        Assert.Equal(["First Signer", "Second Signer"], signatures.Select(s => s.Signer));
    }

    [Fact]
    public void ADocumentWithACrossReferenceTable_IsSignedWithOne()
    {
        byte[] pdf = RawPdf.OnePage("BT /F1 12 Tf 72 700 Td (Agreement) Tj ET");
        using X509Certificate2 certificate = Certificate("Table Signer", "rsa");

        byte[] signed = Sign(pdf, certificate, null);

        string tail = System.Text.Encoding.Latin1.GetString(signed, pdf.Length, signed.Length - pdf.Length);
        Assert.Contains("\nxref\n", tail);
        Assert.Equal(SignatureIntegrity.Intact, Assert.Single(Check(signed)).Integrity);
    }

    [Fact]
    public void TheSignature_IsValidCms_ToOpenSsl()
    {
        string openssl = SignatureTests.OpenSsl();
        using X509Certificate2 certificate = Certificate("OpenSSL Check", "rsa");
        using var document = (PdfiumDocument)new PdfiumEngine().Open(Fixtures.SimpleText());
        PreparedSignature prepared = QpdfSign.Prepare(Fixtures.SimpleText(), Request(null, "OpenSSL Check", string.Empty), document.GetPageGeometry(0), Fonts.Value.Regular);
        byte[] cms = CmsSignature.Sign(prepared.SignedBytes(), certificate, []);

        string directory = Path.Combine(Path.GetTempPath(), "fiypdf-cms-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string data = Path.Combine(directory, "data.bin"), signature = Path.Combine(directory, "signature.der");
            File.WriteAllBytes(data, prepared.SignedBytes());
            File.WriteAllBytes(signature, cms);
            SignatureTests.Run(openssl, ["cms", "-verify", "-binary", "-inform", "DER", "-in", signature, "-content", data, "-noverify", "-out", Path.Combine(directory, "out.bin")]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void APasswordProtectedDocument_IsRefused()
    {
        byte[] encrypted = QpdfStructure.Encrypt(Fixtures.SimpleText(), string.Empty, "owner-pass", new PdfPermissions());
        using var document = (PdfiumDocument)new PdfiumEngine().Open(encrypted);
        Assert.Throws<InvalidOperationException>(() => QpdfSign.Prepare(encrypted, Request(null, "Nobody", string.Empty), document.GetPageGeometry(0), Fonts.Value.Regular));
    }

    private static byte[] Sign(byte[] pdf, X509Certificate2 certificate, PageRect? bounds, string reason = "")
    {
        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        string name = certificate.GetNameInfo(X509NameType.SimpleName, false);
        PreparedSignature prepared = QpdfSign.Prepare(pdf, Request(bounds, name, reason), document.GetPageGeometry(0), Fonts.Value.Regular);
        return prepared.Complete(CmsSignature.Sign(prepared.SignedBytes(), certificate, CmsSignature.ChainOf(certificate)));
    }

    private static DigitalSignatureRequest Request(PageRect? bounds, string name, string reason) =>
        new(0, bounds, name, reason, "Lagos", new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.FromHours(1)));

    private static List<DocumentSignature> Check(byte[] pdf)
    {
        using IPdfDocument document = new PdfiumEngine().Open(pdf);
        return [.. document.GetSignatures().Select((raw, i) => PdfSignatures.Check(i, raw, pdf))];
    }

    // A self-signed certificate with a private key, made for the test and never stored.
    private static X509Certificate2 Certificate(string name, string key)
    {
        var subject = new X500DistinguishedName($"CN={name}, O=fiypdf tests");
        if (key == "ec")
        {
            using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            return new CertificateRequest(subject, ec, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        }

        using var rsa = RSA.Create(2048);
        return new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }
}
