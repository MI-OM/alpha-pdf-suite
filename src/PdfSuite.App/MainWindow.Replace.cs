using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>Replace and Replace All in the find box (decisions for review, Q58; copy rules §5r).</summary>
internal sealed partial class MainWindow
{
    /// <summary>Opens the find box with its Replace row, the cursor where the next thing to type goes.</summary>
    private void OpenReplace()
    {
        OpenSearch();
        _searchPanel.ShowReplace = true;
        if (!string.IsNullOrWhiteSpace(_searchPanel.Query))
        {
            _searchPanel.FocusReplacement();
        }
    }

    /// <summary>
    /// Replaces the match shown, then shows the next one; with no match shown, it first finds one, so
    /// nothing is replaced unseen. Replace All replaces every match. Each is a new version with Undo.
    /// </summary>
    private async Task ReplaceAsync(bool all)
    {
        string query = _searchPanel.Query;
        if (string.IsNullOrWhiteSpace(query))
        {
            _searchPanel.Status = "Enter the word or phrase to replace.";
            _searchPanel.FocusQuery();
            return;
        }

        if (_view.Session is null)
        {
            _searchPanel.Status = "Open a PDF to replace text in it.";
            return;
        }

        string replacement = _searchPanel.Replacement;
        bool matchCase = _searchPanel.MatchCase, wholeWords = _searchPanel.WholeWords;
        SearchHit? hit = null;
        if (!all)
        {
            if (_search is null || (query, matchCase, wholeWords) != _searchKey || _view.CurrentHit is not SearchHit shown)
            {
                await FindAsync(forward: true);
                return;
            }

            hit = shown;
        }

        var request = new TextReplaceRequest(query, replacement, matchCase, wholeWords, hit?.Page, hit?.Index);
        TextReplaceResult? result = null;
        await ApplyVersionAsync(
            async session =>
            {
                result = await session.ReplaceTextAsync(request);
                return result.Pdf ?? throw new NothingReplacedException(NothingReplaced(result, query, all));
            },
            string.Empty,
            all ? "We couldn't replace the matches." : "We couldn't replace this match.",
            ex => ex switch
            {
                NothingReplacedException nothing => nothing.Message,
                DocumentChangeNotAllowedException => "This document's permissions do not allow changing its text.",
                _ => null,
            },
            describe: () => Replaced(result!, all));

        if (result is null)
        {
            return;
        }

        _searchPanel.Status = result.Pdf is null ? NothingReplaced(result, query, all) : Replaced(result, all);
        if (!all && result.Replaced > 0 && hit is SearchHit done)
        {
            // On to the match after it: past any the replacement itself holds, so "cat" to "cats" moves on.
            int inside = Occurrences(replacement, query, matchCase);
            await FindAsync(forward: true, from: new SearchHit(done.Page, done.Index - 1 + inside, new TextMatch(string.Empty, [])));
        }
    }

    /// <summary>
    /// Edit, Edit Text… (Q61): changes the selected text, or the line being read, in place. The text's
    /// own match on its page is found, so only that one changes, with Replace's checks and Undo.
    /// </summary>
    private async Task EditTextAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        if (await _view.GetEditTargetAsync() is not (int page, string text, PageRect first))
        {
            ShowBriefly("Select the text to edit, on one page, then choose Edit Text.");
            return;
        }

        if (text.Contains('\n', StringComparison.Ordinal) || text.Length > TextReplaceRequest.MaxLength)
        {
            ShowBriefly("Select text on one line to edit it.");
            return;
        }

        await EditTextAtAsync(session, page, text, first);
    }

    // Edits a piece of text on one line, found on its page by its first character (Q61, Q78).
    private async Task EditTextAtAsync(DocumentSession session, int page, string text, PageRect first)
    {
        IReadOnlyList<TextMatch> matches;
        try
        {
            matches = await session.FindTextAsync(page, text, matchCase: true, wholeWord: false);
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException)
        {
            ShowBriefly("We couldn't read this page's text.");
            return;
        }

        double x = (first.Left + first.Right) / 2, y = (first.Top + first.Bottom) / 2;
        int index = -1;
        for (int i = 0; i < matches.Count && index < 0; i++)
        {
            if (matches[i].Bounds.Any(b => b.Left - 1 <= x && x <= b.Right + 1 && b.Top - 1 <= y && y <= b.Bottom + 1))
            {
                index = i;
            }
        }

        if (index < 0)
        {
            ShowBriefly("We couldn't find that text on its page to edit it.");
            return;
        }

        string? edited = await CommentDialog.AskAsync(this, "Edit Text", "Replace", text, allowEmpty: true, label: "Text",
            hint: "The new text takes the place of the old on its line, in the same font where it has the letters. The rest of the line moves to fit.",
            problem: t => t.Contains('\n', StringComparison.Ordinal) ? "The new text must be on one line." : null);
        if (edited is null || edited == text)
        {
            return;
        }

        var request = new TextReplaceRequest(text, edited, MatchCase: true, WholeWords: false, page, index);
        TextReplaceResult? result = null;
        await ApplyVersionAsync(
            async s =>
            {
                result = await s.ReplaceTextAsync(request);
                return result.Pdf ?? throw new NothingReplacedException(NothingReplaced(result, text, all: false));
            },
            string.Empty,
            "We couldn't change this text.",
            ex => ex switch
            {
                NothingReplacedException nothing => nothing.Message,
                DocumentChangeNotAllowedException => "This document's permissions do not allow changing its text.",
                _ => null,
            },
            describe: () => (result!.WithStandardFont > 0
                ? $"Changed the text. It uses a standard font for letters the document's font doesn't have. {Shortcuts.Label("Z")} undoes it."
                : $"Changed the text. {Shortcuts.Label("Z")} undoes it.") + PastMarginNote(result));
    }

    // Lines are not re-wrapped (Q74): say when a longer text now runs past the text's right edge.
    private static string PastMarginNote(TextReplaceResult result) => result.PastMargin switch
    {
        0 => string.Empty,
        1 => " The changed line now reaches past the text's right edge, as fiypdf doesn't re-wrap paragraphs yet: shorten it, or undo.",
        int n => $" {n} changed lines now reach past the text's right edge, as fiypdf doesn't re-wrap paragraphs yet: shorten them, or undo.",
    };

    private static string Replaced(TextReplaceResult result, bool all)
    {
        var text = new List<string> { all ? $"Replaced {Count(result.Replaced, "match", "matches")}." : "Replaced 1 match." };
        if (result.WithStandardFont > 0)
        {
            text.Add(all && result.Replaced > 1
                ? $"{result.WithStandardFont:N0} use a standard font for letters the document's font doesn't have."
                : "It uses a standard font for letters the document's font doesn't have.");
        }

        if (result.InHiddenText > 0)
        {
            text.Add($"{Count(result.InHiddenText, "match", "matches")} in text that isn't shown, such as a scanned page's recognized text, {(result.InHiddenText == 1 ? "was" : "were")} left.");
        }

        if (result.NotReplaced > 0)
        {
            text.Add($"{Count(result.NotReplaced, "match", "matches")} couldn't be replaced, because of how the document sets that text.");
        }

        text.Add($"{Shortcuts.Label("Z")} undoes it.");
        return string.Join(' ', text) + PastMarginNote(result);
    }

    private static string NothingReplaced(TextReplaceResult result, string query, bool all)
    {
        if (result.Found == 0)
        {
            return all ? $"No matches for “{query}” to replace." : "That match is no longer there. Search again.";
        }

        if (result.NotReplaced == 0)
        {
            return "The matches are in text that isn't shown, such as a scanned page's recognized text, so nothing was replaced.";
        }

        return result.Found == 1
            ? $"We couldn't replace “{query}” here, because of how the document sets that text. Nothing was changed."
            : $"We couldn't replace these matches, because of how the document sets that text. Nothing was changed.";
    }

    // How often the query occurs in the replacement, as Find would match it (whole words aside).
    private static int Occurrences(string text, string query, bool matchCase)
    {
        int count = 0;
        StringComparison comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (int at = text.IndexOf(query, comparison); at >= 0; at = text.IndexOf(query, at + query.Length, comparison))
        {
            count++;
        }

        return count;
    }

    /// <summary>Nothing was replaced; the message says why.</summary>
    private sealed class NothingReplacedException(string message) : Exception(message);
}
