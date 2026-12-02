using System.Globalization;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Remote;

/// <summary>
/// How checked signatures travel from the worker to the app. Everything read is checked again: a
/// count or a state that is not possible is refused, and texts are cut to a length that can be shown.
/// </summary>
public static class SignatureWire
{
    private const int MaxText = 1_000;

    public static int SizeOf(IReadOnlyList<DocumentSignature> signatures) => 4 + signatures.Sum(s =>
        4 + Size(s.Signer) + Size(s.Issuer) + Size(Date(s.SignedAt)) + Size(s.Reason) + Size(s.Format) + 4 + Size(s.Problem) + 8
        + Size(Date(s.CertificateFrom)) + Size(Date(s.CertificateTo)) + 8);

    // [int32 n] then per signature [index][signer][issuer][signed at][reason][format][int32 integrity][problem]
    // [int32 flags: 1 covers the whole document, 2 has a timestamp][int32 0][certificate from][certificate to]
    // [int64 signed length].
    public static void Write(ref PayloadWriter writer, IReadOnlyList<DocumentSignature> signatures)
    {
        writer.WriteInt32(signatures.Count);
        foreach (DocumentSignature s in signatures)
        {
            writer.WriteInt32(s.Index);
            writer.WriteString(s.Signer);
            writer.WriteString(s.Issuer);
            writer.WriteString(Date(s.SignedAt));
            writer.WriteString(s.Reason);
            writer.WriteString(s.Format);
            writer.WriteInt32((int)s.Integrity);
            writer.WriteString(s.Problem);
            writer.WriteInt32((s.CoversWholeDocument ? 1 : 0) | (s.HasTimestamp ? 2 : 0));
            writer.WriteInt32(0);
            writer.WriteString(Date(s.CertificateFrom));
            writer.WriteString(Date(s.CertificateTo));
            writer.WriteInt64(s.SignedLength);
        }
    }

    public static IReadOnlyList<DocumentSignature> Read(ref PayloadReader reader)
    {
        int count = reader.ReadInt32();
        if (count is < 0 or > DocumentSignature.MaxListed)
        {
            throw new InvalidDataException("The worker sent an impossible number of signatures.");
        }

        var signatures = new List<DocumentSignature>(count);
        for (int i = 0; i < count; i++)
        {
            int index = reader.ReadInt32();
            string signer = Text(ref reader), issuer = Text(ref reader);
            DateTimeOffset? signedAt = ParseDate(reader.ReadString());
            string reason = Text(ref reader), format = Text(ref reader);
            int integrity = reader.ReadInt32();
            string problem = Text(ref reader);
            int flags = reader.ReadInt32();
            reader.ReadInt32();
            DateTimeOffset? from = ParseDate(reader.ReadString()), to = ParseDate(reader.ReadString());
            long signedLength = reader.ReadInt64();
            if (index != i || !Enum.IsDefined((SignatureIntegrity)integrity) || signedLength < 0)
            {
                throw new InvalidDataException("The worker sent a signature that is not possible.");
            }

            signatures.Add(new DocumentSignature(index, signer, issuer, signedAt, reason, format, (SignatureIntegrity)integrity, problem,
                (flags & 1) != 0, (flags & 2) != 0, from, to, signedLength));
        }

        return signatures;
    }

    private static int Size(string? text) => PayloadWriter.SizeOf(text);

    private static string? Date(DateTimeOffset? value) => value?.ToString("o", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseDate(string? text) =>
        text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset parsed) ? parsed : null;

    private static string Text(ref PayloadReader reader)
    {
        string text = reader.ReadString() ?? string.Empty;
        return text.Length <= MaxText ? text : text[..MaxText];
    }
}
