using System.Diagnostics;
using System.Text;
using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>
/// Checking signatures (decisions for review, Q42). The documents are signed by OpenSSL, which shares
/// no code with this project's checker: a signature field is written with qpdf, its byte range filled
/// in, the bytes around the signature signed with `openssl cms`, and the result put in its place, as
/// signing applications do. CI requires OpenSSL (PDF_SUITE_REQUIRE_OPENSSL); elsewhere the tests are
/// skipped without it.
/// </summary>
public sealed class SignatureTests
{
    private const int ContentsBytes = 8192;
    private readonly PdfiumEngine _pdfium = new();

    [Theory]
    [InlineData("rsa", true)]
    [InlineData("rsa", false)]
    [InlineData("ec", true)]
    public void ASignature_IsIntact_WithItsSigner_AndCoversTheWholeDocument(string key, bool attributes)
    {
        byte[] signed = Sign(Fixtures.SimpleText(), key, attributes);
        DocumentSignature signature = Assert.Single(Check(signed));
        Assert.Equal((SignatureIntegrity.Intact, string.Empty), (signature.Integrity, signature.Problem));
        Assert.Equal(("Test Signer", "Test Signer", "Approved", "adbe.pkcs7.detached"), (signature.Signer, signature.Issuer, signature.Reason, signature.Format));
        Assert.True(signature.CoversWholeDocument);
        Assert.False(signature.HasTimestamp);
        Assert.NotNull(signature.SignedAt);
        Assert.True(signature.CertificateFrom < DateTimeOffset.UtcNow && signature.CertificateTo > DateTimeOffset.UtcNow);
    }

    [Fact]
    public void AChangeInTheSignedBytes_IsFound_AndOneAfterSigning_IsReported()
    {
        byte[] signed = Sign(Fixtures.SimpleText(), "rsa", attributes: true);

        // The reason is signed; changing one letter of it breaks the signature.
        byte[] altered = (byte[])signed.Clone();
        int at = IndexOf(altered, "(Approved)"u8);
        altered[at + 1] = (byte)'I';
        Assert.Equal(SignatureIntegrity.Altered, Assert.Single(Check(altered)).Integrity);

        // Bytes added after signing, as an incremental update adds them: the signed part is intact,
        // but the signature no longer covers the whole document.
        byte[] updated = [.. signed, .. "\n% added after signing\n"u8];
        DocumentSignature later = Assert.Single(Check(updated));
        Assert.Equal((SignatureIntegrity.Intact, false), (later.Integrity, later.CoversWholeDocument));

        // The signed version is the file's first bytes up to the end of the signed range (Q44): the
        // document as signed, whose signature covers all of it.
        Assert.Equal(signed.LongLength, later.SignedLength);
        byte[] version = updated[..(int)later.SignedLength];
        Assert.Equal(signed, version);
        DocumentSignature whole = Assert.Single(Check(version));
        Assert.Equal((SignatureIntegrity.Intact, true), (whole.Integrity, whole.CoversWholeDocument));
    }

    [Fact]
    public void WhatCannotBeChecked_SaysWhy()
    {
        // A format this app does not check, and signature data that is not CMS.
        byte[] other = Sign(Fixtures.SimpleText(), "rsa", attributes: true, subFilter: "adbe.x509.rsa_sha1");
        DocumentSignature unsupported = Assert.Single(Check(other));
        Assert.Equal(SignatureIntegrity.NotChecked, unsupported.Integrity);
        Assert.Contains("adbe.x509.rsa_sha1", unsupported.Problem, StringComparison.Ordinal);

        var garbage = new RawSignature([0x30, 0x03, 0x02, 0x01, 0x05], [0, 10, 20, 10], "adbe.pkcs7.detached", string.Empty, string.Empty);
        DocumentSignature unreadable = PdfSignatures.Check(0, garbage, new byte[30]);
        Assert.Equal((SignatureIntegrity.NotChecked, "its signature data could not be read"), (unreadable.Integrity, unreadable.Problem));

        var outside = new RawSignature([], [0, 10, 25, 10], "adbe.pkcs7.detached", string.Empty, string.Empty);
        Assert.Equal("its byte range is not valid", PdfSignatures.Check(0, outside, new byte[30]).Problem);
        Assert.Empty(Check(Fixtures.SimpleText()));
    }

    [Fact]
    public async Task ThroughTheWorker_SignaturesAreChecked()
    {
        byte[] signed = Sign(Fixtures.SimpleText(), "ec", attributes: true);
        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        using DocumentSession session = await DocumentSession.OpenAsync(start, signed, null, TestContext.Current.CancellationToken);
        DocumentSignature signature = Assert.Single(await session.GetSignaturesAsync(TestContext.Current.CancellationToken));
        Assert.Equal((SignatureIntegrity.Intact, "Test Signer"), (signature.Integrity, signature.Signer));
    }

    private List<DocumentSignature> Check(byte[] pdf)
    {
        using IPdfDocument document = _pdfium.Open(pdf);
        return [.. document.GetSignatures().Select((raw, i) => PdfSignatures.Check(i, raw, pdf))];
    }

    // A copy of the document with one signature field, signed by OpenSSL with a new self-signed key.
    internal static byte[] Sign(byte[] source, string key, bool attributes, string subFilter = "adbe.pkcs7.detached")
    {
        string openssl = OpenSsl();
        string directory = Path.Combine(Path.GetTempPath(), "pdf-suite-sign-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string cert = Path.Combine(directory, "cert.pem"), privateKey = Path.Combine(directory, "key.pem");
            string[] keyType = key == "ec" ? ["-newkey", "ec", "-pkeyopt", "ec_paramgen_curve:prime256v1"] : ["-newkey", "rsa:2048"];
            Run(openssl, ["req", "-x509", .. keyType, "-keyout", privateKey, "-out", cert, "-nodes", "-days", "30", "-subj", "/CN=Test Signer/O=Alpha PDF Tests"]);

            byte[] prepared = Prepare(source, subFilter);
            int open = IndexOf(prepared, "/Contents <"u8) + "/Contents ".Length;
            int close = Array.IndexOf(prepared, (byte)'>', open);
            long[] range = [0, open, close + 1, prepared.Length - (close + 1)];

            // The byte range goes where its placeholder was, padded to the same length.
            int rangeAt = IndexOf(prepared, "/ByteRange ["u8) + "/ByteRange ".Length;
            int rangeEnd = Array.IndexOf(prepared, (byte)']', rangeAt) + 1;
            string text = $"[{range[0]} {range[1]} {range[2]} {range[3]}";
            Encoding.ASCII.GetBytes(text.PadRight(rangeEnd - rangeAt - 1) + "]").CopyTo(prepared, rangeAt);

            string data = Path.Combine(directory, "data.bin"), signature = Path.Combine(directory, "signature.der");
            File.WriteAllBytes(data, [.. prepared.AsSpan(0, (int)range[1]), .. prepared.AsSpan((int)range[2], (int)range[3])]);
            Run(openssl, ["cms", "-sign", "-binary", "-in", data, "-signer", cert, "-inkey", privateKey, "-md", "sha256", "-outform", "DER", "-out", signature, .. attributes ? Array.Empty<string>() : ["-noattr"]]);
            byte[] cms = File.ReadAllBytes(signature);
            Assert.True(cms.Length <= ContentsBytes, "The signature is larger than its placeholder.");
            Encoding.ASCII.GetBytes(Convert.ToHexString(cms)).CopyTo(prepared, open + 1);
            return prepared;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The document with a signature field on page 1 whose value holds placeholders: a byte range of
    // four ten-digit numbers, and contents of zeros, written uncompressed so they can be found.
    private static byte[] Prepare(byte[] source, string subFilter)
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

        QpdfObject range = edit.NewArray();
        for (int i = 0; i < 4; i++)
        {
            edit.Append(range, edit.NewInteger(1_000_000_000));
        }

        QpdfObject signature = edit.MakeIndirect(Dictionary(
            ("/Type", edit.NewName("/Sig")), ("/Filter", edit.NewName("/Adobe.PPKLite")), ("/SubFilter", edit.NewName("/" + subFilter)),
            ("/ByteRange", range), ("/Contents", edit.NewBinaryString(new byte[ContentsBytes])),
            ("/M", edit.NewText("D:20261201120000Z")), ("/Reason", edit.NewText("Approved"))));
        QpdfObject rect = edit.NewArray();
        for (int i = 0; i < 4; i++)
        {
            edit.Append(rect, edit.NewInteger(0));
        }

        QpdfObject field = edit.MakeIndirect(Dictionary(
            ("/Type", edit.NewName("/Annot")), ("/Subtype", edit.NewName("/Widget")), ("/FT", edit.NewName("/Sig")), ("/T", edit.NewText("Signature1")),
            ("/V", signature), ("/Rect", rect), ("/F", edit.NewInteger(132)), ("/P", edit.Page(0))));
        QpdfObject annots = edit.NewArray();
        edit.Append(annots, field);
        edit.Set(edit.Page(0), "/Annots", annots);
        QpdfObject fields = edit.NewArray();
        edit.Append(fields, field);
        edit.Set(edit.Root, "/AcroForm", Dictionary(("/Fields", fields), ("/SigFlags", edit.NewInteger(3))));
        return edit.Save(inspectable: true);
    }

    private static int IndexOf(byte[] haystack, ReadOnlySpan<byte> needle)
    {
        int at = haystack.AsSpan().IndexOf(needle);
        Assert.True(at >= 0, $"\"{Encoding.ASCII.GetString(needle)}\" is not in the document.");
        return at;
    }

    // OpenSSL on PATH, or Git for Windows' copy; skipped where neither is, unless CI requires it.
    private static string OpenSsl()
    {
        string file = OperatingSystem.IsWindows() ? "openssl.exe" : "openssl";
        string? found = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, file))
            .Append(@"C:\Program Files\Git\usr\bin\openssl.exe")
            .FirstOrDefault(File.Exists);
        // macOS's openssl is LibreSSL, which may lack what the tests use.
        if (found is not null && Version(found).StartsWith("LibreSSL", StringComparison.Ordinal))
        {
            found = null;
        }

        if (found is null && Environment.GetEnvironmentVariable("PDF_SUITE_REQUIRE_OPENSSL") == "1")
        {
            Assert.Fail("OpenSSL is required here (PDF_SUITE_REQUIRE_OPENSSL=1) but was not found.");
        }

        Assert.SkipUnless(found is not null, "Needs OpenSSL on PATH.");
        return found!;
    }

    private static string Version(string openssl)
    {
        var start = new ProcessStartInfo(openssl, "version") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(30_000);
        return output.Trim();
    }

    private static void Run(string tool, string[] arguments)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // Git's OpenSSL looks for a configuration file it may not find; none is needed here.
        start.Environment["OPENSSL_CONF"] = string.Empty;
        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(60_000), "OpenSSL did not finish.");
        Assert.True(process.ExitCode == 0, $"OpenSSL exited with {process.ExitCode}: {error.Result}");
    }
}
