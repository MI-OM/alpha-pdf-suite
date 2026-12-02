using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PdfSuite.Pdf.Abstractions;

/// <summary>A signature as the document holds it: its CMS data, the byte ranges it covers, and what its dictionary says.</summary>
public sealed record RawSignature(byte[] Contents, long[] ByteRange, string SubFilter, string Reason, string Time);

/// <summary>Whether the signed bytes are as they were signed.</summary>
public enum SignatureIntegrity
{
    /// <summary>The signed bytes' digest matches, and the signature verifies with the signer's certificate.</summary>
    Intact,

    /// <summary>The signed bytes have been changed since signing.</summary>
    Altered,

    /// <summary>The digest matches, but the signature does not verify with the certificate it names.</summary>
    Invalid,

    /// <summary>It could not be checked, for the reason given.</summary>
    NotChecked,
}

/// <summary>
/// A signature as this app reports it (decisions for review, Q42). <paramref name="SignedLength"/> is
/// how many of the file's first bytes the signature covers: that prefix is the document as it was
/// signed (Q44), or 0 when the byte range is not valid. Only integrity is checked: whether
/// the signed bytes are unchanged and the signature verifies with the certificate it carries. Trust in
/// the signer (the certificate chain), revocation and timestamps are not evaluated, and are reported so.
/// </summary>
public sealed record DocumentSignature(
    int Index,
    string Signer,
    string Issuer,
    DateTimeOffset? SignedAt,
    string Reason,
    string Format,
    SignatureIntegrity Integrity,
    string Problem,
    bool CoversWholeDocument,
    bool HasTimestamp,
    DateTimeOffset? CertificateFrom,
    DateTimeOffset? CertificateTo,
    long SignedLength = 0)
{
    /// <summary>Signatures read at most.</summary>
    public const int MaxListed = 100;
}

/// <summary>
/// Checks PDF signatures (ISO 32000-2 §12.8): CMS SignedData (RFC 5652) in the adbe.pkcs7.detached,
/// ETSI.CAdES.detached and adbe.pkcs7.sha1 forms, with RSA (PKCS #1 v1.5, and PSS when its salt is
/// the hash's length) or ECDSA, and SHA-1, SHA-256, SHA-384 or SHA-512. Everything comes from an
/// untrusted document, so anything unexpected gives <see cref="SignatureIntegrity.NotChecked"/>,
/// never an exception. Runs in the worker.
/// </summary>
public static class PdfSignatures
{
    private const string SignedData = "1.2.840.113549.1.7.2";
    private const string MessageDigest = "1.2.840.113549.1.9.4";
    private const string SigningTime = "1.2.840.113549.1.9.5";
    private const string TimeStampToken = "1.2.840.113549.1.9.16.2.14";

    public static DocumentSignature Check(int index, RawSignature raw, ReadOnlySpan<byte> file)
    {
        var result = new DocumentSignature(index, string.Empty, string.Empty, PdfDate.TryParse(raw.Time, out DateTimeOffset when) ? when : null,
            raw.Reason, raw.SubFilter, SignatureIntegrity.NotChecked, string.Empty, false, false, null, null);
        if (!ValidRanges(raw.ByteRange, file.Length))
        {
            return result with { Problem = "its byte range is not valid" };
        }

        // The signed revision is the file up to the end of the signed range.
        result = result with { CoversWholeDocument = raw.ByteRange[2] + raw.ByteRange[3] == file.Length, SignedLength = raw.ByteRange[2] + raw.ByteRange[3] };
        if (raw.SubFilter is not ("adbe.pkcs7.detached" or "ETSI.CAdES.detached" or "adbe.pkcs7.sha1"))
        {
            return result with { Problem = $"its format ({Shorten(raw.SubFilter)}) is not one this app checks" };
        }

        try
        {
            return Verify(result, raw, file);
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException or ArgumentException or InvalidOperationException or OverflowException)
        {
            return result with { Problem = "its signature data could not be read" };
        }
    }

    private static DocumentSignature Verify(DocumentSignature result, RawSignature raw, ReadOnlySpan<byte> file)
    {
        // ContentInfo { contentType, [0] SignedData }; the hex string is padded with zeros after it.
        var outer = new AsnReader(raw.Contents, AsnEncodingRules.BER);
        AsnReader contentInfo = outer.ReadSequence();
        if (contentInfo.ReadObjectIdentifier() != SignedData)
        {
            return result with { Problem = "it is not CMS signed data" };
        }

        AsnReader signedData = contentInfo.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
        signedData.ReadInteger();
        signedData.ReadSetOf();
        AsnReader encapsulated = signedData.ReadSequence();
        encapsulated.ReadObjectIdentifier();
        byte[]? eContent = null;
        if (encapsulated.HasData)
        {
            AsnReader explicitContent = encapsulated.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0));
            eContent = ReadOctets(explicitContent);
        }

        var certificates = new List<X509Certificate2>();
        if (signedData.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
        {
            AsnReader set = signedData.ReadSetOf(new Asn1Tag(TagClass.ContextSpecific, 0));
            while (set.HasData)
            {
                Asn1Tag tag = set.PeekTag();
                ReadOnlyMemory<byte> encoded = set.ReadEncodedValue();
                if (tag.HasSameClassAndValue(Asn1Tag.Sequence))
                {
                    certificates.Add(X509CertificateLoader.LoadCertificate(encoded.Span));
                }
            }
        }

        if (signedData.HasData && signedData.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1)))
        {
            signedData.ReadEncodedValue();
        }

        AsnReader signerInfos = signedData.ReadSetOf();
        AsnReader signer = signerInfos.ReadSequence();
        signer.ReadInteger();

        // Which certificate signed: by issuer and serial number, or by subject key identifier.
        X509Certificate2? certificate;
        if (signer.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
        {
            byte[] keyId = signer.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0));
            certificate = certificates.FirstOrDefault(c => c.Extensions.OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault()?.SubjectKeyIdentifierBytes.Span.SequenceEqual(keyId) == true);
        }
        else
        {
            AsnReader issuerAndSerial = signer.ReadSequence();
            byte[] issuer = issuerAndSerial.ReadEncodedValue().ToArray();
            byte[] serial = Trim(issuerAndSerial.ReadIntegerBytes().Span);
            certificate = certificates.FirstOrDefault(c => c.IssuerName.RawData.AsSpan().SequenceEqual(issuer) && Trim(c.SerialNumberBytes.Span).SequenceEqual(serial));
        }

        HashAlgorithmName? digestName = HashOf(ReadAlgorithm(signer).Oid);
        byte[]? signedAttributes = null;
        byte[]? messageDigest = null;
        DateTimeOffset? signingTime = null;
        if (signer.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
        {
            // Signed over the attributes' DER encoding, tagged as a SET (RFC 5652 §5.4).
            signedAttributes = signer.ReadEncodedValue().ToArray();
            signedAttributes[0] = 0x31;
            var attributes = new AsnReader(signedAttributes, AsnEncodingRules.BER).ReadSetOf();
            while (attributes.HasData)
            {
                AsnReader attribute = attributes.ReadSequence();
                string type = attribute.ReadObjectIdentifier();
                AsnReader values = attribute.ReadSetOf();
                if (type == MessageDigest)
                {
                    messageDigest = values.ReadOctetString();
                }
                else if (type == SigningTime)
                {
                    signingTime = values.PeekTag().HasSameClassAndValue(Asn1Tag.UtcTime) ? values.ReadUtcTime() : values.ReadGeneralizedTime();
                }
            }
        }

        var (signatureOid, signatureParameters) = ReadAlgorithm(signer);
        byte[] signature = signer.ReadOctetString();
        bool timestamp = signer.HasData && signer.ReadEncodedValue().Span.IndexOf(Oid(TimeStampToken)) >= 0;

        result = result with
        {
            Signer = certificate?.GetNameInfo(X509NameType.SimpleName, forIssuer: false) ?? string.Empty,
            Issuer = certificate?.GetNameInfo(X509NameType.SimpleName, forIssuer: true) ?? string.Empty,
            SignedAt = signingTime ?? result.SignedAt,
            HasTimestamp = timestamp,
            CertificateFrom = certificate?.NotBefore.ToUniversalTime(),
            CertificateTo = certificate?.NotAfter.ToUniversalTime(),
        };
        if (digestName is not HashAlgorithmName digest)
        {
            return result with { Problem = "it uses a digest algorithm this app does not check" };
        }

        if (certificate is null)
        {
            return result with { Problem = "it does not include the signer's certificate" };
        }

        // What was signed: the document's bytes outside the signature, or, for adbe.pkcs7.sha1,
        // their SHA-1 digest carried in the signature.
        byte[] rangesDigest = DigestOfRanges(file, digest, raw.ByteRange);
        byte[] content;
        if (raw.SubFilter == "adbe.pkcs7.sha1")
        {
            if (eContent is null || !SHA1.HashData(Ranges(file, raw.ByteRange)).AsSpan().SequenceEqual(eContent))
            {
                return result with { Integrity = SignatureIntegrity.Altered };
            }

            content = eContent;
        }
        else
        {
            content = [];
        }

        byte[] contentDigest = raw.SubFilter == "adbe.pkcs7.sha1" ? Hash(digest, content) : rangesDigest;
        if (signedAttributes is not null && (messageDigest is null || !messageDigest.AsSpan().SequenceEqual(contentDigest)))
        {
            return result with { Integrity = SignatureIntegrity.Altered };
        }

        byte[] signedBytes = signedAttributes ?? (raw.SubFilter == "adbe.pkcs7.sha1" ? content : Ranges(file, raw.ByteRange));
        bool? verified = VerifySignature(certificate, signatureOid, signatureParameters, digest, signedBytes, signature);
        // Without signed attributes a failed check cannot tell a changed document from a wrong key.
        return verified switch
        {
            true => result with { Integrity = SignatureIntegrity.Intact },
            false => result with { Integrity = SignatureIntegrity.Invalid },
            null => result with { Problem = "it uses a signature algorithm this app does not check" },
        };
    }

    // RSA (PKCS #1 v1.5 or PSS with the hash's length of salt) or ECDSA; null for anything else.
    private static bool? VerifySignature(X509Certificate2 certificate, string oid, ReadOnlyMemory<byte>? parameters, HashAlgorithmName digest, byte[] data, byte[] signature)
    {
        HashAlgorithmName hash = oid switch
        {
            "1.2.840.113549.1.1.5" or "1.2.840.10045.4.1" => HashAlgorithmName.SHA1,
            "1.2.840.113549.1.1.11" or "1.2.840.10045.4.3.2" => HashAlgorithmName.SHA256,
            "1.2.840.113549.1.1.12" or "1.2.840.10045.4.3.3" => HashAlgorithmName.SHA384,
            "1.2.840.113549.1.1.13" or "1.2.840.10045.4.3.4" => HashAlgorithmName.SHA512,
            _ => digest,
        };
        switch (oid)
        {
            case "1.2.840.113549.1.1.1" or "1.2.840.113549.1.1.5" or "1.2.840.113549.1.1.11" or "1.2.840.113549.1.1.12" or "1.2.840.113549.1.1.13":
                using (RSA? rsa = certificate.GetRSAPublicKey())
                {
                    return rsa?.VerifyData(data, signature, hash, RSASignaturePadding.Pkcs1);
                }

            case "1.2.840.113549.1.1.10":
                if (PssHash(parameters) is not (HashAlgorithmName pssHash, int salt) || salt != Hash(pssHash, []).Length)
                {
                    return null;
                }

                using (RSA? rsa = certificate.GetRSAPublicKey())
                {
                    return rsa?.VerifyData(data, signature, pssHash, RSASignaturePadding.Pss);
                }

            case "1.2.840.10045.2.1" or "1.2.840.10045.4.1" or "1.2.840.10045.4.3.2" or "1.2.840.10045.4.3.3" or "1.2.840.10045.4.3.4":
                using (ECDsa? ecdsa = certificate.GetECDsaPublicKey())
                {
                    return ecdsa?.VerifyData(data, signature, hash, DSASignatureFormat.Rfc3279DerSequence);
                }

            default:
                return null;
        }
    }

    // RSASSA-PSS parameters: [0] hash algorithm (SHA-1 by default), [2] salt length (20 by default).
    private static (HashAlgorithmName Hash, int Salt)? PssHash(ReadOnlyMemory<byte>? parameters)
    {
        HashAlgorithmName hash = HashAlgorithmName.SHA1;
        int salt = 20;
        if (parameters is ReadOnlyMemory<byte> encoded)
        {
            AsnReader sequence = new AsnReader(encoded, AsnEncodingRules.BER).ReadSequence();
            while (sequence.HasData)
            {
                Asn1Tag tag = sequence.PeekTag();
                AsnReader field = sequence.ReadSequence(tag);
                if (tag.TagValue == 0)
                {
                    hash = HashOf(ReadAlgorithm(field).Oid) is HashAlgorithmName h ? h : default;
                }
                else if (tag.TagValue == 2)
                {
                    salt = (int)field.ReadInteger();
                }
            }
        }

        return hash.Name is null ? null : (hash, salt);
    }

    private static (string Oid, ReadOnlyMemory<byte>? Parameters) ReadAlgorithm(AsnReader reader)
    {
        AsnReader algorithm = reader.ReadSequence();
        string oid = algorithm.ReadObjectIdentifier();
        ReadOnlyMemory<byte>? parameters = algorithm.HasData ? algorithm.ReadEncodedValue() : null;
        return (oid, parameters);
    }

    private static HashAlgorithmName? HashOf(string oid) => oid switch
    {
        "1.3.14.3.2.26" => HashAlgorithmName.SHA1,
        "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
        "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
        "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
        _ => null,
    };

    private static byte[] Hash(HashAlgorithmName name, byte[] data)
    {
        using var hash = IncrementalHash.CreateHash(name);
        hash.AppendData(data);
        return hash.GetHashAndReset();
    }

    private static byte[] DigestOfRanges(ReadOnlySpan<byte> file, HashAlgorithmName name, long[] range)
    {
        using var hash = IncrementalHash.CreateHash(name);
        hash.AppendData(file.Slice((int)range[0], (int)range[1]));
        hash.AppendData(file.Slice((int)range[2], (int)range[3]));
        return hash.GetHashAndReset();
    }

    private static byte[] Ranges(ReadOnlySpan<byte> file, long[] range) =>
        [.. file.Slice((int)range[0], (int)range[1]), .. file.Slice((int)range[2], (int)range[3])];

    // Two ranges in order inside the file, the first from its start, with the signature between them.
    private static bool ValidRanges(long[] range, int length) =>
        range.Length == 4 && range[0] == 0 && range[1] > 0 && range[2] > range[0] + range[1] && range[3] >= 0
        && range[2] + range[3] <= length;

    // An OCTET STRING, or a constructed one (BER) whose pieces are joined.
    private static byte[] ReadOctets(AsnReader reader) => reader.ReadOctetString();

    private static byte[] Trim(ReadOnlySpan<byte> integer)
    {
        int start = 0;
        while (start < integer.Length - 1 && integer[start] == 0)
        {
            start++;
        }

        return integer[start..].ToArray();
    }

    // An object identifier's DER encoding, to look for it among unsigned attributes.
    private static byte[] Oid(string oid)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        writer.WriteObjectIdentifier(oid);
        return writer.Encode();
    }

    private static string Shorten(string text) => text.Length <= 60 ? text : text[..60];
}
