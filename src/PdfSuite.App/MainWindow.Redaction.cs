using Avalonia.Threading;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Redaction (decisions for review, Q60 and Q75; copy rules §5t). Areas are marked first: dragged over
/// on the page, the selected text, or every result of the current search. Each mark is a redaction
/// annotation in the document (ISO 32000-2 §12.5.6.23), so marking is undone with Undo, a mark is
/// moved, resized and deleted like any comment, and marks are kept when the document is saved, as
/// Acrobat's are. Nothing is removed until Apply Redactions…, which says what redaction does and
/// asks; the worker then rebuilds the document with the marked areas gone and checks the file
/// (spike S5, ADR-0006). The result is a new version, with Undo until it is saved.
/// </summary>
internal sealed partial class MainWindow
{
    // Text is marked a little beyond its boxes, so the edges of glyphs go too; less across, where
    // the next character is close.
    private const double TextMargin = 1;
    private const double TextMarginAcross = 0.25;

    private bool _markingRedaction;

    /// <summary>
    /// Marks the selected text (or the line being read) for redaction; with neither, starts the marking
    /// tool, which marks the area dragged over or clicked.
    /// </summary>
    private async Task MarkForRedactionAsync()
    {
        await FinishDrawingAsync();
        if (_view.Session is null)
        {
            return;
        }

        IReadOnlyList<(int Page, IReadOnlyList<PageRect> Lines)> targets = await _view.GetMarkupTargetsAsync();
        if (targets.Count > 0)
        {
            List<AnnotationEdit> marks = [.. targets.SelectMany(t => t.Lines.Select(line => (AnnotationEdit)new AddRedactionMark(t.Page, Grow(line), _preferences.AuthorName)))];
            _view.ClearSelection();
            await AddMarksAsync(marks);
            return;
        }

        _markingRedaction = true;
        _view.StartTool(DrawTool.Rectangle, AnnotationColor.Red, 1);
        ShowBriefly("Drag over what to redact, or click to mark an area 2 by 1 inches. Escape cancels.");
    }

    /// <summary>Marks every match of the current search for redaction, once the search has finished.</summary>
    private async Task MarkSearchResultsAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        if (_search is not DocumentSearch search)
        {
            OpenSearch();
            ShowBriefly("Find the text to redact first, then mark the results.");
            return;
        }

        if (search.Status != SearchStatus.Complete)
        {
            ShowBriefly("Wait until the search has finished, then mark its results.");
            return;
        }

        var marks = new List<AnnotationEdit>();
        for (int page = 0; page < session.PageSizes.Count; page++)
        {
            foreach (TextMatch match in search.MatchesOn(page) ?? [])
            {
                int onPage = page;
                marks.AddRange(Lines(match.Bounds).Select(line => new AddRedactionMark(onPage, Grow(line), _preferences.AuthorName)));
            }
        }

        if (marks.Count == 0)
        {
            ShowBriefly("The search found nothing to mark.");
            return;
        }

        await AddMarksAsync(marks);
    }

    private async Task AddMarksAsync(IReadOnlyList<AnnotationEdit> marks)
    {
        int pages = marks.Select(m => m.PageIndex).Distinct().Count();
        await ApplyAnnotationsAsync(marks,
            $"Marked {Count(marks.Count, "area", "areas")} for redaction on {Count(pages, "page", "pages")}. Protect, Apply Redactions… removes them for good; {Shortcuts.Label("Z")} undoes the marking.");
    }

    // The redaction marks in the document shown.
    private async Task<List<PageAnnotation>?> RedactionMarksAsync(DocumentSession session)
    {
        try
        {
            return [.. (await session.GetAnnotationPlacesAsync()).Where(p => p.Kind == AnnotationKind.Redact && !p.Hidden)];
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            ShowBriefly("We couldn't read this document's redaction marks.");
            return null;
        }
    }

    /// <summary>Removes every redaction mark, as a new version with Undo; nothing under them changes.</summary>
    private async Task ClearRedactionMarksAsync()
    {
        if (_view.Session is not DocumentSession session || await RedactionMarksAsync(session) is not { } marks)
        {
            return;
        }

        if (marks.Count == 0)
        {
            ShowBriefly("There are no redaction marks to clear.");
            return;
        }

        // Last first on each page, so each removal leaves the others' places as they were.
        List<AnnotationEdit> removals = [.. marks.OrderBy(m => m.PageIndex).ThenByDescending(m => m.Index).Select(m => (AnnotationEdit)new RemoveAnnotation(m.PageIndex, m.Index))];
        await ApplyAnnotationsAsync(removals, $"Cleared {Count(marks.Count, "redaction mark", "redaction marks")}. {Shortcuts.Label("Z")} undoes it.");
    }

    /// <summary>Applies the marks, after saying what redaction does; Cancel is the default.</summary>
    private async Task ApplyRedactionsAsync()
    {
        await FinishDrawingAsync();
        if (_view.Session is not DocumentSession session || await RedactionMarksAsync(session) is not { } marks)
        {
            return;
        }

        if (marks.Count == 0)
        {
            ShowBriefly("Mark what to redact first: Protect, Mark for Redaction.");
            return;
        }

        DocumentInfo info;
        try
        {
            info = await session.GetDocumentInfoAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException)
        {
            ShowBriefly("We couldn't redact this document.");
            return;
        }

        if (!info.Permissions.Modify)
        {
            ShowBriefly("This document's permissions do not allow changing it.");
            return;
        }

        int count = marks.Count, pages = marks.Select(m => m.PageIndex).Distinct().Count();
        string body = $"This removes everything under the {(count == 1 ? "marked area" : $"{count:N0} marked areas")} for good: text, pictures and drawings. fiypdf then checks the file to be sure none of it is left.\n\n"
            + $"Pages with redactions become pictures, so their text can no longer be selected or searched. The redacted document also leaves out bookmarks, attached files, form fields, scripts and the document's details{(info.Encrypted ? ", and its password" : string.Empty)}.\n\n"
            + $"Save a copy to keep it. Until then, {Shortcuts.Label("Z")} undoes it.";
        if (await ChoiceDialog.AskAsync(this, "Apply redactions?", body, ["Apply Redactions", "Cancel"], defaultIndex: 1, cancelIndex: 1) != 0)
        {
            return;
        }

        RedactionArea[] areas = [.. marks.Select(m => new RedactionArea(m.PageIndex, m.Bounds))];
        await ApplyVersionAsync(
            async s => (await s.RedactAsync(areas, info.Encrypted)).Pdf,
            string.Empty,
            "We couldn't redact this document. Nothing was changed.",
            ex => ex is RedactionFailedException ? "We couldn't redact this document safely: the check found something left under a marked area. Nothing was changed." : null,
            describe: () => $"Redacted {Count(count, "area", "areas")} on {Count(pages, "page", "pages")}, and checked that nothing under them is left in the file. Save a copy to keep it. {Shortcuts.Label("Z")} undoes it.");
    }

    // A rectangle dragged with the marking tool becomes a mark, chosen at once so it can be moved,
    // resized or deleted (Q75).
    private bool TakeRedactionDrawing(Drawing drawing)
    {
        if (!_markingRedaction || drawing.Kind != AnnotationKind.Rectangle)
        {
            return false;
        }

        _markingRedaction = false;
        _view.ReleaseDrawing(drawing);
        _view.ChooseNewest(drawing.Page);
        _ = ApplyAnnotationsAsync([new AddRedactionMark(drawing.Page, drawing.Bounds, _preferences.AuthorName)],
            $"Marked an area for redaction on page {drawing.Page + 1}. Drag it to move it, or its handles to resize it; Delete removes it, and {Shortcuts.Label("Z")} undoes it. Protect, Apply Redactions… removes what is under it for good.",
            finishDrawing: false);
        return true;
    }

    // The marking tool ends when another tool is chosen or Escape is pressed.
    private void OnToolChangedForRedaction()
    {
        if (_markingRedaction && _view.Tool == DrawTool.None)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_view.Tool == DrawTool.None)
                {
                    _markingRedaction = false;
                }
            }, DispatcherPriority.Background);
        }
    }

    // A match's rectangles, one for each line it is on: a word some programs draw in pieces is one area.
    private static List<PageRect> Lines(IReadOnlyList<PageRect> bounds)
    {
        var lines = new List<PageRect>();
        foreach (PageRect r in bounds.OrderBy(b => b.Top).ThenBy(b => b.Left))
        {
            int i = lines.FindIndex(l => Math.Min(l.Bottom, r.Bottom) - Math.Max(l.Top, r.Top) > Math.Min(l.Bottom - l.Top, r.Bottom - r.Top) / 2);
            if (i < 0)
            {
                lines.Add(r);
            }
            else
            {
                PageRect l = lines[i];
                lines[i] = new PageRect(Math.Min(l.Left, r.Left), Math.Min(l.Top, r.Top), Math.Max(l.Right, r.Right), Math.Max(l.Bottom, r.Bottom));
            }
        }

        return lines;
    }

    private static PageRect Grow(PageRect rect) =>
        new(rect.Left - TextMarginAcross, rect.Top - TextMargin, rect.Right + TextMarginAcross, rect.Bottom + TextMargin);
}
