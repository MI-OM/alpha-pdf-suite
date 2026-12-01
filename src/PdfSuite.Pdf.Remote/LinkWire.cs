using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Remote;

/// <summary>
/// How a page's links travel from the worker to the app. Both sides use this. Everything read is
/// checked, as the worker parses untrusted documents: a link to a page the document does not have,
/// or with a place that is not a number, is read as one that is not followed.
/// </summary>
public static class LinkWire
{
    public static int SizeOf(IReadOnlyList<PageLink> links) => 4 + links.Sum(l => 32 + 4 + 4 + 8 + PayloadWriter.SizeOf(l.Address));

    // [int32 n] then per link [4 x double bounds][int32 kind][int32 target page or -1][double top or NaN][address].
    public static void Write(ref PayloadWriter writer, IReadOnlyList<PageLink> links)
    {
        writer.WriteInt32(links.Count);
        foreach (PageLink link in links)
        {
            writer.WriteDouble(link.Bounds.Left);
            writer.WriteDouble(link.Bounds.Top);
            writer.WriteDouble(link.Bounds.Right);
            writer.WriteDouble(link.Bounds.Bottom);
            writer.WriteInt32((int)link.Kind);
            writer.WriteInt32(link.TargetPage ?? -1);
            writer.WriteDouble(link.TargetTop ?? double.NaN);
            writer.WriteString(link.Address);
        }
    }

    public static IReadOnlyList<PageLink> Read(ref PayloadReader reader, int pageCount)
    {
        int count = reader.ReadInt32();
        if (count is < 0 or > PageLink.MaxPerPage)
        {
            throw new InvalidDataException("The worker sent an impossible number of links.");
        }

        var links = new List<PageLink>(count);
        for (int i = 0; i < count; i++)
        {
            var bounds = new PageRect(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
            int kind = reader.ReadInt32(), page = reader.ReadInt32();
            double top = reader.ReadDouble();
            string address = reader.ReadString() ?? string.Empty;
            if (!double.IsFinite(bounds.Left + bounds.Top + bounds.Right + bounds.Bottom))
            {
                continue;
            }

            PageLink link = (LinkKind)kind switch
            {
                LinkKind.GoTo when page >= 0 && page < pageCount =>
                    new PageLink(bounds, LinkKind.GoTo, page, double.IsFinite(top) ? Math.Max(0, top) : null, string.Empty),
                LinkKind.Address when address.Length > 0 => new PageLink(bounds, LinkKind.Address, null, null, address),
                _ => new PageLink(bounds, LinkKind.Other, null, null, string.Empty),
            };
            links.Add(link);
        }

        return links;
    }
}
