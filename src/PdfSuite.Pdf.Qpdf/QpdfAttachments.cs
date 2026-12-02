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

    /// <summary>The largest file fiypdf attaches, in bytes (Q57).</summary>
    public const long MaxAttachSize = 64L * 1024 * 1024;

    /// <summary>
    /// Attaches a file to the document (decisions for review, Q57): its data in an embedded file
    /// stream with its size and date, under a name made unique among the document's attachments,
    /// with its description, in the document's list of attached files (the EmbeddedFiles name tree).
    /// </summary>
    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions do not allow changes.</exception>
    public static byte[] Attach(PageSource source, string name, string description, ReadOnlySpan<byte> data, DateTimeOffset now)
    {
        if (data.Length > MaxAttachSize)
        {
            throw new ArgumentException($"A file of more than {MaxAttachSize / (1024 * 1024)} MB cannot be attached here.", nameof(data));
        }

        using QpdfEdit edit = QpdfEdit.Open(source.Pdf, source.Password);
        if (!edit.AllowsOtherChanges && !source.OwnerAccess)
        {
            throw new DocumentChangeNotAllowedException();
        }

        string safe = AttachmentName.Safe(name);
        var taken = new HashSet<string>(Find(edit).Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        string unique = safe;
        for (int n = 2; taken.Contains(unique); n++)
        {
            unique = $"{Path.GetFileNameWithoutExtension(safe)} ({n}){Path.GetExtension(safe)}";
        }

        string date = $"D:{now.UtcDateTime:yyyyMMddHHmmss}Z";
        QpdfObject stream = edit.NewStream(data);
        QpdfObject streamDictionary = edit.StreamDictionary(stream);
        edit.Set(streamDictionary, "/Type", edit.NewName("/EmbeddedFile"));
        QpdfObject parameters = edit.NewDictionary();
        edit.Set(parameters, "/Size", edit.NewInteger(data.Length));
        edit.Set(parameters, "/CreationDate", edit.NewText(date));
        edit.Set(parameters, "/ModDate", edit.NewText(date));
        edit.Set(streamDictionary, "/Params", parameters);

        QpdfObject files = edit.NewDictionary();
        edit.Set(files, "/F", stream);
        edit.Set(files, "/UF", stream);
        QpdfObject spec = edit.NewDictionary();
        edit.Set(spec, "/Type", edit.NewName("/Filespec"));
        edit.Set(spec, "/F", edit.NewText(unique));
        edit.Set(spec, "/UF", edit.NewText(unique));
        if (description.Trim().Length > 0)
        {
            edit.Set(spec, "/Desc", edit.NewText(Limit(description.Trim())));
        }

        edit.Set(spec, "/EF", files);
        edit.Set(spec, "/AFRelationship", edit.NewName("/Unspecified"));
        spec = edit.MakeIndirect(spec);

        QpdfObject names = edit.Get(edit.Root, "/Names");
        if (!edit.IsDictionary(names))
        {
            names = edit.NewDictionary();
            edit.Set(edit.Root, "/Names", names);
        }

        QpdfObject tree = edit.Get(names, "/EmbeddedFiles");
        if (!edit.IsDictionary(tree))
        {
            tree = edit.NewDictionary();
            edit.Set(names, "/EmbeddedFiles", tree);
        }

        // Kept in order in a flat list; a tree split into kids gets a kid of its own.
        QpdfObject pairs = edit.Get(tree, "/Names");
        if (edit.IsArray(pairs) || !edit.IsArray(edit.Get(tree, "/Kids")))
        {
            var entries = new List<(string Key, QpdfObject Key0, QpdfObject Value)>();
            if (edit.IsArray(pairs))
            {
                IReadOnlyList<QpdfObject> items = edit.Items(pairs);
                for (int i = 0; i + 1 < items.Count; i += 2)
                {
                    entries.Add((edit.IsString(items[i]) ? edit.Text(items[i]) : string.Empty, items[i], items[i + 1]));
                }
            }

            entries.Add((unique, edit.NewText(unique), spec));
            QpdfObject sorted = edit.NewArray();
            foreach (var entry in entries.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                edit.Append(sorted, entry.Key0);
                edit.Append(sorted, entry.Value);
            }

            edit.Set(tree, "/Names", sorted);
        }
        else
        {
            QpdfObject leaf = edit.NewDictionary();
            QpdfObject leafPairs = edit.NewArray();
            edit.Append(leafPairs, edit.NewText(unique));
            edit.Append(leafPairs, spec);
            edit.Set(leaf, "/Names", leafPairs);
            QpdfObject limits = edit.NewArray();
            edit.Append(limits, edit.NewText(unique));
            edit.Append(limits, edit.NewText(unique));
            edit.Set(leaf, "/Limits", limits);
            edit.Append(edit.Get(tree, "/Kids"), edit.MakeIndirect(leaf));
        }

        return edit.Save();
    }

    /// <summary>
    /// Removes a file the document holds in its list of attached files, by its place in
    /// <see cref="List"/> (Q57). A file in a comment goes with the comment, so it is not removed here.
    /// </summary>
    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions do not allow changes.</exception>
    public static byte[] Detach(PageSource source, int index)
    {
        using QpdfEdit edit = QpdfEdit.Open(source.Pdf, source.Password);
        if (!edit.AllowsOtherChanges && !source.OwnerAccess)
        {
            throw new DocumentChangeNotAllowedException();
        }

        Found? found = index >= 0 ? Find(edit).ElementAtOrDefault(index) : null;
        if (found is null)
        {
            throw new ArgumentException($"The document has no attachment {index + 1}.", nameof(index));
        }

        if (found.Page is not null)
        {
            throw new ArgumentException("A file in a comment is removed by deleting the comment.", nameof(index));
        }

        QpdfObject names = edit.Get(edit.Root, "/Names");
        int target = edit.ObjectId(found.Stream), budget = MaxNodes;
        if (!edit.IsDictionary(names) || !RemoveFromTree(edit, edit.Get(names, "/EmbeddedFiles"), target, 0, [], ref budget))
        {
            throw new ArgumentException($"Attachment {index + 1} could not be found in the document's list.", nameof(index));
        }

        return edit.Save();
    }

    // Drops the pair whose file specification holds the embedded file with this object number.
    private static bool RemoveFromTree(QpdfEdit edit, QpdfObject node, int streamId, int depth, HashSet<int> visited, ref int budget)
    {
        if (!edit.IsDictionary(node) || depth > MaxDepth || --budget < 0 || (edit.IsIndirect(node) && !visited.Add(edit.ObjectId(node))))
        {
            return false;
        }

        QpdfObject pairs = edit.Get(node, "/Names");
        if (edit.IsArray(pairs))
        {
            IReadOnlyList<QpdfObject> items = edit.Items(pairs);
            for (int i = 0; i + 1 < items.Count; i += 2)
            {
                QpdfObject files = edit.IsDictionary(items[i + 1]) ? edit.Get(items[i + 1], "/EF") : default;
                if (!edit.IsDictionary(files))
                {
                    continue;
                }

                QpdfObject stream = edit.IsStream(edit.Get(files, "/UF")) ? edit.Get(files, "/UF") : edit.Get(files, "/F");
                if (edit.IsStream(stream) && edit.ObjectId(stream) == streamId)
                {
                    QpdfObject kept = edit.NewArray();
                    for (int j = 0; j < items.Count; j++)
                    {
                        if (j != i && j != i + 1)
                        {
                            edit.Append(kept, items[j]);
                        }
                    }

                    edit.Set(node, "/Names", kept);
                    return true;
                }
            }
        }

        QpdfObject kids = edit.Get(node, "/Kids");
        if (edit.IsArray(kids))
        {
            foreach (QpdfObject kid in edit.Items(kids))
            {
                if (RemoveFromTree(edit, kid, streamId, depth + 1, visited, ref budget))
                {
                    return true;
                }
            }
        }

        return false;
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
