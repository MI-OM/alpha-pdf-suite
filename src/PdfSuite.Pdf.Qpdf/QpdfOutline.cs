using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>
/// Adding, renaming and deleting bookmarks (decisions for review, Q65). An entry is named by its place
/// in a depth-first walk of the outline (first child before next sibling), the order PDFium reads it
/// in for the Outline panel, with the same limits on size and depth and the same guard against loops.
/// After a change, the links between entries and each entry's /Count are set right (ISO 32000-2
/// §12.3.3): an open entry counts its visible descendants, a closed one keeps its sign.
/// </summary>
public static class QpdfOutline
{
    /// <summary>Adds a bookmark to a page, after the entry given (at its level) or at the end of the top level.</summary>
    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions do not allow changes.</exception>
    public static byte[] Add(PageSource source, string title, int pageIndex, int? after)
    {
        title = Title(title);
        using QpdfEdit edit = Open(source);
        if (pageIndex < 0 || pageIndex >= edit.PageCount)
        {
            throw new ArgumentException("No such page.", nameof(pageIndex));
        }

        QpdfObject root = edit.Get(edit.Root, "/Outlines");
        if (!edit.IsDictionary(root))
        {
            root = edit.NewDictionary();
            edit.Set(root, "/Type", edit.NewName("/Outlines"));
            root = edit.MakeIndirect(root);
            edit.Set(edit.Root, "/Outlines", root);
        }

        QpdfObject item = edit.NewDictionary();
        edit.Set(item, "/Title", edit.NewText(title));
        QpdfObject destination = edit.NewArray();
        edit.Append(destination, edit.Page(pageIndex));
        edit.Append(destination, edit.NewName("/Fit"));
        edit.Set(item, "/Dest", destination);
        item = edit.MakeIndirect(item);

        if (after is int ordinal)
        {
            List<Entry> entries = Walk(edit, root);
            Entry previous = ordinal >= 0 && ordinal < entries.Count ? entries[ordinal] : throw new ArgumentException("No such bookmark.", nameof(after));
            QpdfObject parent = previous.Parent;
            edit.Set(item, "/Parent", parent);
            QpdfObject next = edit.Get(previous.Item, "/Next");
            edit.Set(item, "/Prev", previous.Item);
            edit.Set(previous.Item, "/Next", item);
            if (edit.IsDictionary(next))
            {
                edit.Set(item, "/Next", next);
                edit.Set(next, "/Prev", item);
            }
            else
            {
                edit.Set(parent, "/Last", item);
            }
        }
        else
        {
            edit.Set(item, "/Parent", root);
            QpdfObject last = edit.Get(root, "/Last");
            if (edit.IsDictionary(last) && edit.IsDictionary(edit.Get(root, "/First")))
            {
                edit.Set(last, "/Next", item);
                edit.Set(item, "/Prev", last);
            }
            else
            {
                edit.Set(root, "/First", item);
            }

            edit.Set(root, "/Last", item);
        }

        Recount(edit, root);
        return edit.Save();
    }

    /// <summary>Gives a bookmark a new title.</summary>
    public static byte[] Rename(PageSource source, int ordinal, string title)
    {
        title = Title(title);
        using QpdfEdit edit = Open(source);
        Entry entry = Find(edit, ordinal);
        edit.Set(entry.Item, "/Title", edit.NewText(title));
        return edit.Save();
    }

    /// <summary>Deletes a bookmark and the entries under it.</summary>
    public static byte[] Delete(PageSource source, int ordinal)
    {
        using QpdfEdit edit = Open(source);
        Entry entry = Find(edit, ordinal);
        QpdfObject prev = edit.Get(entry.Item, "/Prev"), next = edit.Get(entry.Item, "/Next");
        bool hasPrev = edit.IsDictionary(prev), hasNext = edit.IsDictionary(next);
        if (hasPrev && hasNext)
        {
            edit.Set(prev, "/Next", next);
            edit.Set(next, "/Prev", prev);
        }
        else if (hasPrev)
        {
            edit.Remove(prev, "/Next");
            edit.Set(entry.Parent, "/Last", prev);
        }
        else if (hasNext)
        {
            edit.Remove(next, "/Prev");
            edit.Set(entry.Parent, "/First", next);
        }
        else
        {
            edit.Remove(entry.Parent, "/First");
            edit.Remove(entry.Parent, "/Last");
        }

        QpdfObject root = edit.Get(edit.Root, "/Outlines");
        Recount(edit, root);
        return edit.Save();
    }

    private static string Title(string title)
    {
        title = title.Trim().Replace('\n', ' ').Replace('\r', ' ');
        return title.Length is > 0 and <= 500 ? title : throw new ArgumentException("A bookmark needs a title of up to 500 characters.", nameof(title));
    }

    private static QpdfEdit Open(PageSource source)
    {
        QpdfEdit edit = QpdfEdit.Open(source.Pdf, source.Password);
        if (!edit.AllowsOtherChanges && !source.OwnerAccess)
        {
            edit.Dispose();
            throw new DocumentChangeNotAllowedException();
        }

        return edit;
    }

    private static Entry Find(QpdfEdit edit, int ordinal)
    {
        QpdfObject root = edit.Get(edit.Root, "/Outlines");
        List<Entry> entries = edit.IsDictionary(root) ? Walk(edit, root) : [];
        return ordinal >= 0 && ordinal < entries.Count ? entries[ordinal] : throw new ArgumentException("No such bookmark.", nameof(ordinal));
    }

    private readonly record struct Entry(QpdfObject Item, QpdfObject Parent);

    // The entries in the order PDFium reads them, within its limits.
    private static List<Entry> Walk(QpdfEdit edit, QpdfObject root)
    {
        var entries = new List<Entry>();
        var visited = new HashSet<int>();
        Visit(edit, root, 0, entries, visited);
        return entries;
    }

    private static void Visit(QpdfEdit edit, QpdfObject parent, int depth, List<Entry> entries, HashSet<int> visited)
    {
        if (depth >= OutlineItem.MaxDepth)
        {
            return;
        }

        for (QpdfObject item = edit.Get(parent, "/First");
             edit.IsDictionary(item) && entries.Count < OutlineItem.MaxItems && (!edit.IsIndirect(item) || visited.Add(edit.ObjectId(item)));
             item = edit.Get(item, "/Next"))
        {
            entries.Add(new Entry(item, parent));
            Visit(edit, item, depth + 1, entries, visited);
        }
    }

    // Sets /Count on the root and every entry with children: visible descendants, negative when closed.
    private static int Recount(QpdfEdit edit, QpdfObject root)
    {
        var visited = new HashSet<int>();
        int visible = Count(edit, root, 0, visited);
        if (visible > 0)
        {
            edit.Set(root, "/Count", edit.NewInteger(visible));
        }
        else
        {
            edit.Remove(root, "/Count");
        }

        return visible;
    }

    // How many entries under this one show when it is open; sets each child's /Count on the way.
    private static int Count(QpdfEdit edit, QpdfObject parent, int depth, HashSet<int> visited)
    {
        int visible = 0;
        if (depth >= OutlineItem.MaxDepth)
        {
            return 0;
        }

        for (QpdfObject item = edit.Get(parent, "/First");
             edit.IsDictionary(item) && visited.Count < OutlineItem.MaxItems && (!edit.IsIndirect(item) || visited.Add(edit.ObjectId(item)));
             item = edit.Get(item, "/Next"))
        {
            visible++;
            int under = Count(edit, item, depth + 1, visited);
            if (under == 0)
            {
                edit.Remove(item, "/Count");
                continue;
            }

            QpdfObject count = edit.Get(item, "/Count");
            bool closed = edit.IsNumber(count) && edit.IntValue(count) < 0;
            edit.Set(item, "/Count", edit.NewInteger(closed ? -under : under));
            visible += closed ? 0 : under;
        }

        return visible;
    }
}
