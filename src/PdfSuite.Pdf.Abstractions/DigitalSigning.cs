using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// What a digital signature says, and where it shows (decisions for review, Q67): the page and the
/// box on it as shown (points from the top-left), or none for a signature that is not shown; the
/// signer's name as the box shows it; an optional reason and place; and when.
/// </summary>
public sealed record DigitalSignatureRequest(int Page, PageRect? Bounds, string SignerName, string Reason, string Location, DateTimeOffset Time)
{
    /// <summary>Room for the signature, in bytes: a certificate chain of several certificates fits.</summary>
    public const int ContentsBytes = 16_384;
}

/// <summary>
/// A document ready to sign: an incremental update with a signature whose /Contents is a placeholder
/// from <see cref="ContentsStart"/> (its '&lt;') to <see cref="ContentsEnd"/> (after its '&gt;'),
/// and whose /ByteRange already names everything but the placeholder.
/// </summary>
public sealed record PreparedSignature(byte[] Pdf, long ContentsStart, long ContentsEnd)
{
    /// <summary>The bytes the signature covers: the whole file but the placeholder.</summary>
    public byte[] SignedBytes() => [.. Pdf.AsSpan(0, (int)ContentsStart), .. Pdf.AsSpan((int)ContentsEnd)];

    /// <summary>The signed document: the CMS signature written, in hex, into the placeholder.</summary>
    /// <exception cref="ArgumentException">The signature does not fit.</exception>
    public byte[] Complete(byte[] cms)
    {
        int room = (int)(ContentsEnd - ContentsStart - 2);
        string hex = Convert.ToHexString(cms);
        if (hex.Length > room)
        {
            throw new ArgumentException("The signature is larger than the room left for it.", nameof(cms));
        }

        byte[] signed = [.. Pdf];
        System.Text.Encoding.ASCII.GetBytes(hex).CopyTo(signed, (int)ContentsStart + 1);
        return signed;
    }
}

/// <summary>
/// A detached CMS signature in the form PAdES baseline B-B asks for (ETSI EN 319 142-1, the
/// ETSI.CAdES.detached sub-filter; RFC 5652): SHA-256; signed attributes content type, message digest
/// and the signing certificate (signingCertificateV2, RFC 5035); the signer's certificate and the
/// rest of its chain; signed with RSA (PKCS #1 v1.5) or ECDSA. No signing time is put in the
/// signature, as PAdES puts it in the PDF (/M) instead; and no time-stamp, as fiypdf works offline.
/// </summary>
public static class CmsSignature
{
    private const string Data = "1.2.840.113549.1.7.1";
    private const string SignedData = "1.2.840.113549.1.7.2";
    private const string ContentType = "1.2.840.113549.1.9.3";
    private const string MessageDigest = "1.2.840.113549.1.9.4";
    private const string SigningCertificateV2 = "1.2.840.113549.1.9.16.2.47";
    private const string Sha256 = "2.16.840.1.101.3.4.2.1";
    private const string RsaEncryption = "1.2.840.113549.1.1.1";
    private const string EcdsaWithSha256 = "1.2.840.10045.4.3.2";

    /// <summary>Whether a certificate can sign here: it has a private key fiypdf can use, RSA or EC.</summary>
    public static bool CanSign(X509Certificate2 certificate) =>
        certificate.HasPrivateKey && (certificate.GetKeyAlgorithm() is "1.2.840.113549.1.1.1" or "1.2.840.10045.2.1");

    /// <summary>Signs the bytes a PDF signature covers.</summary>
    /// <param name="chain">The certificates above the signer's, to include; the root may be left out.</param>
    public static byte[] Sign(ReadOnlySpan<byte> content, X509Certificate2 signer, IReadOnlyList<X509Certificate2> chain)
    {
        byte[] digest = SHA256.HashData(content);
        byte[] attributes = SignedAttributes(digest, signer);
        (byte[] signature, string algorithm) = SignAttributes(attributes, signer);

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(SignedData);
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
            using (writer.PushSequence())
            {
                writer.WriteInteger(1);
                using (writer.PushSetOf())
                {
                    DigestAlgorithm(writer);
                }

                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(Data);
                }

                using (writer.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                {
                    writer.WriteEncodedValue(signer.RawData);
                    foreach (X509Certificate2 certificate in chain)
                    {
                        writer.WriteEncodedValue(certificate.RawData);
                    }
                }

                using (writer.PushSetOf())
                using (writer.PushSequence())
                {
                    writer.WriteInteger(1);
                    using (writer.PushSequence())
                    {
                        writer.WriteEncodedValue(signer.IssuerName.RawData);
                        writer.WriteInteger(signer.SerialNumberBytes.Span);
                    }

                    DigestAlgorithm(writer);

                    // The signed attributes as [0] IMPLICIT, the same bytes as the SET that was signed.
                    byte[] implicitAttributes = [.. attributes];
                    implicitAttributes[0] = 0xA0;
                    writer.WriteEncodedValue(implicitAttributes);
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier(algorithm);
                        if (algorithm == RsaEncryption)
                        {
                            writer.WriteNull();
                        }
                    }

                    writer.WriteOctetString(signature);
                }
            }
        }

        return writer.Encode();
    }

    /// <summary>The certificates above the signer's, built from what this device holds, without going online.</summary>
    public static IReadOnlyList<X509Certificate2> ChainOf(X509Certificate2 signer)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllFlags;
        chain.Build(signer);
        return [.. chain.ChainElements.Skip(1).Select(e => e.Certificate).Where(c => !c.SubjectName.RawData.AsSpan().SequenceEqual(c.IssuerName.RawData))];
    }

    private static void DigestAlgorithm(AsnWriter writer)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(Sha256);
        }
    }

    // The SET OF attributes (DER sorts them), as signed.
    private static byte[] SignedAttributes(byte[] digest, X509Certificate2 signer)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSetOf())
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(ContentType);
                using (writer.PushSetOf())
                {
                    writer.WriteObjectIdentifier(Data);
                }
            }

            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(MessageDigest);
                using (writer.PushSetOf())
                {
                    writer.WriteOctetString(digest);
                }
            }

            // SigningCertificateV2 { certs SEQUENCE OF ESSCertIDv2 { certHash (SHA-256 by default), issuerSerial } }
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(SigningCertificateV2);
                using (writer.PushSetOf())
                using (writer.PushSequence())
                using (writer.PushSequence())
                using (writer.PushSequence())
                {
                    writer.WriteOctetString(SHA256.HashData(signer.RawData));
                    using (writer.PushSequence())
                    {
                        using (writer.PushSequence())
                        {
                            // GeneralName directoryName [4]
                            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4, isConstructed: true)))
                            {
                                writer.WriteEncodedValue(signer.IssuerName.RawData);
                            }
                        }

                        writer.WriteInteger(signer.SerialNumberBytes.Span);
                    }
                }
            }
        }

        return writer.Encode();
    }

    private static (byte[] Signature, string Algorithm) SignAttributes(byte[] attributes, X509Certificate2 signer)
    {
        using (RSA? rsa = signer.GetRSAPrivateKey())
        {
            if (rsa is not null)
            {
                return (rsa.SignData(attributes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), RsaEncryption);
            }
        }

        using ECDsa ecdsa = signer.GetECDsaPrivateKey() ?? throw new CryptographicException("The certificate has no private key fiypdf can sign with.");
        return (ecdsa.SignData(attributes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence), EcdsaWithSha256);
    }
}
