using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>The new document, and what was removed from it.</summary>
public sealed record SanitizeResult(byte[] Pdf, HiddenFindings Removed);

/// <summary>
/// Finds and removes information a reader may not mean to share (decisions for review, Q43), with
/// qpdf, so the document's encryption is kept:
/// - Details and private data: the information dictionary, XMP metadata on any object, applications'
///   private data (/PieceInfo), and page thumbnails, which can show what a page looked like before.
/// - Attached files: the embedded files tree, file attachment comments, and associated files (/AF).
/// - Comments: markup annotations and their pop-ups. Links and form fields stay.
/// - Scripts and actions: JavaScript, and actions that launch programs, open or import other files,
///   send form data or play media; additional actions (/AA) everywhere. Links to pages and websites stay.
/// Every reachable object is visited once, within a budget, as for the active content scan.
/// </summary>
public static class QpdfSanitize
{
    private const int MaxObjects = 2_000_000;

    private static readonly HashSet<string> RiskyActions =
    [
        "/JavaScript", "/ECMAScript", "/Launch", "/ImportData", "/SubmitForm", "/GoToR", "/GoToE", "/GoToDp",
        "/Rendition", "/Movie", "/Sound", "/RichMediaExecute", "/GoTo3DView",
    ];

    /// <exception cref="QpdfException">qpdf could not read the document.</exception>
    public static HiddenFindings Find(ReadOnlySpan<byte> pdf, string? password = null)
    {
        using QpdfEdit edit = QpdfEdit.Open(pdf, password);
        return Walk(edit, new HiddenInformation(false, false, false, false));
    }

    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions forbid changing it.</exception>
    /// <exception cref="QpdfException">qpdf could not read the document or write the result.</exception>
    public static SanitizeResult Remove(PageSource source, HiddenInformation remove)
    {
        using QpdfEdit edit = QpdfEdit.Open(source.Pdf, source.Password);
        if ((!edit.AllowsOtherChanges || (remove.Comments && !edit.AllowsAnnotationChanges)) && !source.OwnerAccess)
        {
            throw new DocumentChangeNotAllowedException();
        }

        HiddenFindings removed = Walk(edit, remove);
        return new SanitizeResult(edit.Save(), removed);
    }

    // Counts what there is, and removes the kinds asked for, in one visit of everything reachable.
    private static HiddenFindings Walk(QpdfEdit edit, HiddenInformation remove)
    {
        bool details = false;
        int attachments = 0, comments = 0, scripts = 0;

        // The document's details and its embedded files and scripts trees.
        if (edit.IsDictionary(edit.Get(edit.Trailer, "/Info")))
        {
            details = true;
            if (remove.Details)
            {
                edit.Remove(edit.Trailer, "/Info");
            }
        }

        QpdfObject names = edit.Get(edit.Root, "/Names");
        if (edit.IsDictionary(names))
        {
            if (edit.Has(names, "/EmbeddedFiles"))
            {
                attachments += QpdfAttachments.CountInTree(edit, edit.Get(names, "/EmbeddedFiles"));
                if (remove.Attachments)
                {
                    edit.Remove(names, "/EmbeddedFiles");
                }
            }

            if (edit.Has(names, "/JavaScript"))
            {
                scripts++;
                if (remove.Scripts)
                {
                    edit.Remove(names, "/JavaScript");
                }
            }
        }

        // Comments and file attachment comments, page by page, with their pop-ups.
        for (int p = 0; p < edit.PageCount; p++)
        {
            QpdfObject page = edit.Page(p);
            QpdfObject annots = edit.Get(page, "/Annots");
            if (!edit.IsArray(annots))
            {
                continue;
            }

            IReadOnlyList<QpdfObject> items = edit.Items(annots);
            var dropped = new HashSet<int>();
            var droppedPopups = new HashSet<int>();
            for (int i = 0; i < items.Count; i++)
            {
                if (!edit.IsDictionary(items[i]) || edit.NameValue(edit.Get(items[i], "/Subtype")) is not string subtype || !QpdfAnnotations.IsMarkup(subtype))
                {
                    continue;
                }

                bool attachment = subtype == "/FileAttachment";
                if (attachment)
                {
                    attachments++;
                }
                else
                {
                    comments++;
                }

                if (attachment ? remove.Attachments || remove.Comments : remove.Comments)
                {
                    dropped.Add(i);
                    if (edit.IsDictionary(edit.Get(items[i], "/Popup")))
                    {
                        droppedPopups.Add(edit.ObjectId(edit.Get(items[i], "/Popup")));
                    }
                }
            }

            if (dropped.Count > 0)
            {
                QpdfObject kept = edit.NewArray();
                for (int i = 0; i < items.Count; i++)
                {
                    bool popup = edit.IsDictionary(items[i]) && edit.ObjectId(items[i]) is int id && id != 0 && droppedPopups.Contains(id);
                    if (!dropped.Contains(i) && !popup)
                    {
                        edit.Append(kept, items[i]);
                    }
                }

                edit.Set(page, "/Annots", kept);
            }
        }

        // Everything still reachable: metadata, private data, thumbnails, associated files and actions.
        var visited = new HashSet<int>();
        var pending = new Stack<QpdfObject>();
        pending.Push(edit.Trailer);
        int budget = MaxObjects;
        while (pending.Count > 0 && --budget >= 0)
        {
            QpdfObject value = pending.Pop();
            if (edit.IsIndirect(value) && !visited.Add(edit.ObjectId(value)))
            {
                continue;
            }

            if (edit.IsArray(value))
            {
                foreach (QpdfObject item in edit.Items(value))
                {
                    if (edit.IsArray(item) || edit.IsDictionary(item) || edit.IsStream(item))
                    {
                        pending.Push(item);
                    }
                }

                continue;
            }

            QpdfObject dictionary = edit.IsStream(value) ? edit.StreamDictionary(value) : value;
            if (!edit.IsDictionary(dictionary))
            {
                continue;
            }

            foreach (string key in new[] { "/Metadata", "/PieceInfo", "/Thumb" })
            {
                if (edit.Has(dictionary, key))
                {
                    details = true;
                    if (remove.Details)
                    {
                        edit.Remove(dictionary, key);
                    }
                }
            }

            if (edit.Has(dictionary, "/AF"))
            {
                attachments++;
                if (remove.Attachments)
                {
                    edit.Remove(dictionary, "/AF");
                }
            }

            if (edit.Has(dictionary, "/AA"))
            {
                scripts++;
                if (remove.Scripts)
                {
                    edit.Remove(dictionary, "/AA");
                }
            }

            foreach (string key in new[] { "/A", "/OpenAction", "/Next" })
            {
                QpdfObject action = edit.Get(dictionary, key);
                if (edit.IsDictionary(action) && edit.NameValue(edit.Get(action, "/S")) is string type && RiskyActions.Contains(type))
                {
                    scripts++;
                    if (remove.Scripts)
                    {
                        edit.Remove(dictionary, key);
                    }
                }
            }

            foreach (string key in edit.Keys(dictionary))
            {
                QpdfObject child = edit.Get(dictionary, key);
                if (edit.IsArray(child) || edit.IsDictionary(child) || edit.IsStream(child))
                {
                    pending.Push(child);
                }
            }
        }

        return new HiddenFindings(details, attachments, comments, scripts);
    }
}
