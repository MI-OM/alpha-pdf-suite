using Avalonia.Threading;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Redaction (decisions for review, Q60; copy rules §5t). Areas are marked first: dragged over on the
/// page, the selected text, or every result of the current search. Nothing is removed until Apply
/// Redactions…, which says what redaction does and asks; the worker then rebuilds the document with
/// the marked areas gone and checks the file (spike S5, ADR-0006). The result is a new version, with
/// Undo until it is saved.
/// </summary>
internal sealed partial class MainWindow
{
    // Text is marked a little beyond its boxes, so the edges of glyphs go too; less across, where
    // the next character is close.
    private const double TextMargin = 1;
    private const double TextMarginAcross = 0.25;

    private readonly Dictionary<DocumentTab, List<RedactionArea>> _redactionMarks = [];
    private bool _markingRedaction;

    private List<RedactionArea> Marks()
    {
        if (_activeTab is not DocumentTab tab)
        {
            return [];
        }

        if (!_redactionMarks.TryGetValue(tab, out List<RedactionArea>? marks))
        {
            _redactionMarks[tab] = marks = [];
        }

        return marks;
    }

    /// <summary>
    /// Marks the selected text (or the line being read) for redaction; with neither, starts the marking
    /// tool, which marks each area dragged over or clicked until Escape.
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
            foreach ((int page, IReadOnlyList<PageRect> lines) in targets)
            {
                foreach (PageRect line in lines)
                {
                    AddMark(page, Grow(line));
                }
            }

            _view.ClearSelection();
            AnnounceMarks();
            return;
        }

        _markingRedaction = true;
        _view.StartTool(DrawTool.Rectangle, AnnotationColor.Red, 1);
        ShowBriefly("Drag over what to redact, or click to mark an area 2 by 1 inches. Escape stops marking.");
    }

    /// <summary>Marks every match of the current search for redaction, once the search has finished.</summary>
    private Task MarkSearchResultsAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            return Task.CompletedTask;
        }

        if (_search is not DocumentSearch search)
        {
            OpenSearch();
            ShowBriefly("Find the text to redact first, then mark the results.");
            return Task.CompletedTask;
        }

        if (search.Status != SearchStatus.Complete)
        {
            ShowBriefly("Wait until the search has finished, then mark its results.");
            return Task.CompletedTask;
        }

        int found = 0;
        for (int page = 0; page < session.PageSizes.Count; page++)
        {
            foreach (TextMatch match in search.MatchesOn(page) ?? [])
            {
                found++;
                foreach (PageRect line in Lines(match.Bounds))
                {
                    AddMark(page, Grow(line));
                }
            }
        }

        if (found == 0)
        {
            ShowBriefly("The search found nothing to mark.");
            return Task.CompletedTask;
        }

        AnnounceMarks();
        return Task.CompletedTask;
    }

    /// <summary>Removes every mark; nothing in the document changes.</summary>
    private Task ClearRedactionMarksAsync()
    {
        Marks().Clear();
        _view.SetRedactionMarks([]);
        ShowBriefly("Cleared the redaction marks.");
        return Task.CompletedTask;
    }

    /// <summary>Applies the marks, after saying what redaction does; Cancel is the default.</summary>
    private async Task ApplyRedactionsAsync()
    {
        await FinishDrawingAsync();
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        List<RedactionArea> marks = Marks();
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

        RedactionArea[] areas = [.. marks];
        bool applied = false;
        await ApplyVersionAsync(
            async s =>
            {
                RedactionResult result = await s.RedactAsync(areas, info.Encrypted);
                applied = true;
                return result.Pdf;
            },
            string.Empty,
            "We couldn't redact this document. Nothing was changed.",
            ex => ex is RedactionFailedException ? "We couldn't redact this document safely: the check found something left under a marked area. Nothing was changed." : null,
            describe: () => $"Redacted {Count(count, "area", "areas")} on {Count(pages, "page", "pages")}, and checked that nothing under them is left in the file. Save a copy to keep it. {Shortcuts.Label("Z")} undoes it.");
        if (applied)
        {
            marks.Clear();
            _view.SetRedactionMarks([]);
        }
    }

    // A rectangle dragged with the marking tool becomes a mark, and the tool goes on until Escape.
    private bool TakeRedactionDrawing(Drawing drawing)
    {
        if (!_markingRedaction || drawing.Kind != AnnotationKind.Rectangle)
        {
            return false;
        }

        AddMark(drawing.Page, drawing.Bounds);
        _view.ReleaseDrawing(drawing);
        _view.StartTool(DrawTool.Rectangle, AnnotationColor.Red, 1);
        AnnounceMarks();
        return true;
    }

    // The tool also ends between marks, just before the mark is taken; only a tool still off a
    // moment later means the reader stopped marking.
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

    private void AddMark(int page, PageRect rect)
    {
        if (_view.Session is not DocumentSession session || page < 0 || page >= session.PageSizes.Count)
        {
            return;
        }

        PageSize size = session.PageSizes[page];
        var kept = new PageRect(Math.Max(0, rect.Left), Math.Max(0, rect.Top), Math.Min(size.Width, rect.Right), Math.Min(size.Height, rect.Bottom));
        if (kept.Right > kept.Left && kept.Bottom > kept.Top)
        {
            Marks().Add(new RedactionArea(page, kept));
            _view.SetRedactionMarks([.. Marks()]);
        }
    }

    private void AnnounceMarks()
    {
        List<RedactionArea> marks = Marks();
        int pages = marks.Select(m => m.PageIndex).Distinct().Count();
        ShowBriefly($"Marked {Count(marks.Count, "area", "areas")} for redaction on {Count(pages, "page", "pages")}. Protect, Apply Redactions… removes them for good.");
    }

    /// <summary>Shows the active tab's marks on its document; marks past the end of a shorter version are dropped.</summary>
    private void ShowRedactionMarks(DocumentSession? session)
    {
        List<RedactionArea> marks = Marks();
        if (session is not null && marks.RemoveAll(m => m.PageIndex >= session.PageSizes.Count) > 0)
        {
            ShowBriefly("Some redaction marks were on pages that are gone, so they were removed.");
        }

        _view.SetRedactionMarks(session is null ? [] : [.. marks]);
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
