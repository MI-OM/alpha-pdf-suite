using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>Adding, renaming and deleting bookmarks (decisions for review, Q65; copy rules §5x).</summary>
internal sealed partial class MainWindow
{
    /// <summary>Adds a bookmark to the page in view, after the chosen one or at the end, with Undo.</summary>
    private async Task AddBookmarkAsync(int? after)
    {
        if (_view.Session is null)
        {
            return;
        }

        int page = _view.CurrentPage;
        string? title = await CommentDialog.AskAsync(this, "Add Bookmark", "Add", $"Page {page + 1}", label: "Title",
            hint: $"The bookmark goes to page {page + 1}, the page in view. It is added after the chosen bookmark, or at the end.",
            problem: t => t.Trim().Length > 500 ? "A bookmark's title can be up to 500 characters." : null);
        if (title is null || title.Trim().Length == 0)
        {
            return;
        }

        await ApplyVersionAsync(
            s => s.AddBookmarkAsync(title.Trim(), page, after),
            string.Empty,
            "We couldn't add the bookmark.",
            ex => ex is DocumentChangeNotAllowedException ? "This document's permissions do not allow changing it." : null,
            describe: () => $"Added the bookmark “{title.Trim()}” for page {page + 1}. {Shortcuts.Label("Z")} undoes it.");
        ShowPanel(1);
    }

    private async Task RenameBookmarkAsync(int bookmark, string current)
    {
        string? title = await CommentDialog.AskAsync(this, "Rename Bookmark", "Rename", current, label: "Title",
            hint: "The bookmark keeps its page.",
            problem: t => t.Trim().Length > 500 ? "A bookmark's title can be up to 500 characters." : null);
        if (title is null || title.Trim().Length == 0 || title.Trim() == current)
        {
            return;
        }

        await ApplyVersionAsync(
            s => s.RenameBookmarkAsync(bookmark, title.Trim()),
            string.Empty,
            "We couldn't rename the bookmark.",
            ex => ex is DocumentChangeNotAllowedException ? "This document's permissions do not allow changing it." : null,
            describe: () => $"Renamed the bookmark to “{title.Trim()}”. {Shortcuts.Label("Z")} undoes it.");
    }

    private Task DeleteBookmarkAsync(int bookmark, OutlineItem item)
    {
        int under = Descendants(item);
        return ApplyVersionAsync(
            s => s.DeleteBookmarkAsync(bookmark),
            string.Empty,
            "We couldn't delete the bookmark.",
            ex => ex is DocumentChangeNotAllowedException ? "This document's permissions do not allow changing it." : null,
            describe: () => under == 0
                ? $"Deleted the bookmark “{item.Title}”. {Shortcuts.Label("Z")} undoes it."
                : $"Deleted the bookmark “{item.Title}” and the {Count(under, "bookmark", "bookmarks")} under it. {Shortcuts.Label("Z")} undoes it.");
    }

    private static int Descendants(OutlineItem item) => item.Children.Sum(c => 1 + Descendants(c));
}
