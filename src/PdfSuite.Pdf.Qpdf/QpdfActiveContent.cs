using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>
/// Looks through a document's structure for content this app never runs or opens (decisions for
/// review, Q36). Everything a viewer can reach from the trailer is visited once, each indirect
/// object by its number, without reading any stream's data, within
/// <see cref="ActiveContent.MaxObjects"/> objects and a nesting depth, so a hostile file that loops or
/// nests deeply cannot hang the worker.
/// </summary>
public static class QpdfActiveContent
{
    private const int MaxDepth = 100;

    // ISO 32000-2 Table 201: action types that run a script, open another file or program, send form
    // data, or play media.
    private static readonly HashSet<string> ScriptActions = ["/JavaScript", "/ECMAScript"];
    private static readonly HashSet<string> OtherFileActions = ["/Launch", "/GoToR", "/GoToE", "/ImportData", "/GoToDp"];
    private static readonly HashSet<string> MediaActions = ["/Rendition", "/Movie", "/Sound", "/GoTo3DView", "/RichMediaExecute"];

    // Annotation subtypes that play media (Table 171).
    private static readonly HashSet<string> MediaAnnotations = ["/Movie", "/Sound", "/Screen", "/3D", "/RichMedia"];

    /// <exception cref="QpdfException">qpdf could not read the document.</exception>
    public static ActiveContent Scan(ReadOnlySpan<byte> pdf, string? password = null)
    {
        using QpdfEdit edit = QpdfEdit.Open(pdf, password);
        bool scripts = false, otherFiles = false, submits = false, xfa = false, media = false, complete = true;
        int attached = 0, budget = ActiveContent.MaxObjects;
        var visited = new HashSet<int>();
        var pending = new Stack<(QpdfObject Value, int Depth)>();
        pending.Push((edit.Trailer, 0));
        while (pending.Count > 0)
        {
            if (--budget < 0)
            {
                complete = false;
                break;
            }

            var (value, depth) = pending.Pop();
            if (edit.IsIndirect(value) && !visited.Add(edit.ObjectId(value)))
            {
                continue;
            }

            if (edit.IsArray(value))
            {
                if (depth < MaxDepth)
                {
                    foreach (QpdfObject item in edit.Items(value))
                    {
                        if (edit.IsArray(item) || edit.IsDictionary(item) || edit.IsStream(item))
                        {
                            pending.Push((item, depth + 1));
                        }
                    }
                }

                continue;
            }

            QpdfObject dictionary = edit.IsStream(value) ? edit.StreamDictionary(value) : value;
            if (!edit.IsDictionary(dictionary))
            {
                continue;
            }

            string? action = edit.NameValue(edit.Get(dictionary, "/S"));
            string? subtype = edit.NameValue(edit.Get(dictionary, "/Subtype"));
            scripts |= (action is not null && ScriptActions.Contains(action)) || edit.Has(dictionary, "/JS");
            otherFiles |= action is not null && OtherFileActions.Contains(action);
            submits |= action == "/SubmitForm";
            media |= (action is not null && MediaActions.Contains(action)) || (subtype is not null && MediaAnnotations.Contains(subtype));
            xfa |= edit.Has(dictionary, "/XFA") && edit.Has(dictionary, "/Fields");
            if (edit.IsDictionary(edit.Get(dictionary, "/EF")))
            {
                attached++;
            }

            if (depth >= MaxDepth)
            {
                continue;
            }

            foreach (string key in edit.Keys(dictionary))
            {
                QpdfObject child = edit.Get(dictionary, key);
                if (edit.IsArray(child) || edit.IsDictionary(child) || edit.IsStream(child))
                {
                    pending.Push((child, depth + 1));
                }
            }
        }

        return new ActiveContent(scripts, attached, otherFiles, submits, xfa, media, complete);
    }
}
