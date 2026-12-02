using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>
/// Reads a document's attached files with qpdf (decisions for review, Q37): those in its embedded
/// files name tree, in tree order, then those in file attachment comments, page by page. Nothing is
/// opened or run; data is only decoded when asked for, within <see cref="AttachedFile.MaxSize"/>.
/// The name tree is walked with a limit on nodes and depth, and each node once, so a hostile tree
/// that loops cannot hang the worker.
/// </summary>
public static class QpdfAttachments
{
    private const int MaxNodes = 100_000;
    private const int MaxDepth = 32;

    /// <exception cref="QpdfException">qpdf could not read the document.</exception>
    public static IReadOnlyList<AttachedFile> List(ReadOnlySpan<byte> pdf, string? password = null)
    {
        using QpdfEdit edit = QpdfEdit.Open(pdf, password);
        return [.. Find(edit).Select((f, i) => new AttachedFile(i, f.Name, f.Description, f.Size, f.Page))];
    }

    /// <summary>An attachment's data, decoded.</summary>
    /// <exception cref="ArgumentException">There is no such attachment, or it is larger than <see cref="AttachedFile.MaxSize"/>.</exception>
    public static byte[] Data(ReadOnlySpan<byte> pdf, string? password, int index)
    {
        using QpdfEdit edit = QpdfEdit.Open(pdf, password);
        Found? found = Find(edit).ElementAtOrDefault(index);
        if (index < 0 || found is null)
        {
            throw new ArgumentException($"The document has no attachment {index + 1}.", nameof(index));
        }

        if (found.Size > AttachedFile.MaxSize)
        {
            throw new ArgumentException("The attachment is too large to save.", nameof(index));
        }

        byte[] data = edit.StreamData(found.Stream);
        return data.LongLength <= AttachedFile.MaxSize ? data : throw new ArgumentException("The attachment is too large to save.", nameof(index));
    }

    private sealed record Found(string Name, string Description, long? Size, int? Page, QpdfObject Stream);

    /// <summary>How many file specifications with an embedded file a name tree holds.</summary>
    internal static int CountInTree(QpdfEdit edit, QpdfObject tree)
    {
        int count = 0, budget = MaxNodes;
        WalkNameTree(edit, tree, 0, [], ref budget, (_, spec) => count += edit.IsDictionary(spec) && edit.IsDictionary(edit.Get(spec, "/EF")) ? 1 : 0);
        return count;
    }

    private static List<Found> Find(QpdfEdit edit)
    {
        var found = new List<Found>();
        QpdfObject names = edit.Get(edit.Root, "/Names");
        if (edit.IsDictionary(names))
        {
            var visited = new HashSet<int>();
            int budget = MaxNodes;
            WalkNameTree(edit, edit.Get(names, "/EmbeddedFiles"), 0, visited, ref budget, (key, spec) => Add(edit, found, spec, key, null));
        }

        for (int p = 0; p < edit.PageCount && found.Count < AttachedFile.MaxListed; p++)
        {
            QpdfObject annots = edit.Get(edit.Page(p), "/Annots");
            if (!edit.IsArray(annots))
            {
                continue;
            }

            foreach (QpdfObject annotation in edit.Items(annots))
            {
                if (edit.IsDictionary(annotation) && edit.IsName(edit.Get(annotation, "/Subtype"), "/FileAttachment"))
                {
                    Add(edit, found, edit.Get(annotation, "/FS"), string.Empty, p);
                }
            }
        }

        return found;
    }

    // A name tree node: its own /Names pairs, then its /Kids, in order.
    private static void WalkNameTree(QpdfEdit edit, QpdfObject node, int depth, HashSet<int> visited, ref int budget, Action<string, QpdfObject> visit)
    {
        if (!edit.IsDictionary(node) || depth > MaxDepth || --budget < 0 || (edit.IsIndirect(node) && !visited.Add(edit.ObjectId(node))))
        {
            return;
        }

        QpdfObject pairs = edit.Get(node, "/Names");
        if (edit.IsArray(pairs))
        {
            IReadOnlyList<QpdfObject> items = edit.Items(pairs);
            for (int i = 0; i + 1 < items.Count; i += 2)
            {
                visit(edit.IsString(items[i]) ? edit.Text(items[i]) : string.Empty, items[i + 1]);
            }
        }

        QpdfObject kids = edit.Get(node, "/Kids");
        if (edit.IsArray(kids))
        {
            foreach (QpdfObject kid in edit.Items(kids))
            {
                WalkNameTree(edit, kid, depth + 1, visited, ref budget, visit);
            }
        }
    }

    // A file specification with an embedded file: its name (/UF, else /F, else the tree's key), its
    // description, and the size its parameters declare.
    private static void Add(QpdfEdit edit, List<Found> found, QpdfObject spec, string key, int? page)
    {
        if (found.Count >= AttachedFile.MaxListed || !edit.IsDictionary(spec))
        {
            return;
        }

        QpdfObject files = edit.Get(spec, "/EF");
        if (!edit.IsDictionary(files))
        {
            return;
        }

        QpdfObject stream = edit.Get(files, "/UF");
        if (!edit.IsStream(stream))
        {
            stream = edit.Get(files, "/F");
        }

        if (!edit.IsStream(stream))
        {
            return;
        }

        string Text(string name) => edit.IsString(edit.Get(spec, name)) ? edit.Text(edit.Get(spec, name)) : string.Empty;
        string fileName = Text("/UF") is { Length: > 0 } unicode ? unicode : Text("/F") is { Length: > 0 } plain ? plain : key;
        QpdfObject parameters = edit.Get(edit.StreamDictionary(stream), "/Params");
        QpdfObject size = edit.IsDictionary(parameters) ? edit.Get(parameters, "/Size") : default;
        long? declared = edit.IsDictionary(parameters) && edit.IsNumber(size) && edit.NumberValue(size) is >= 0 and <= long.MaxValue / 2
            ? (long)edit.NumberValue(size)
            : null;
        found.Add(new Found(Limit(fileName), Limit(Text("/Desc")), declared, page, stream));
    }

    private static string Limit(string text) => text.Length <= 1_000 ? text : text[..1_000];
}
