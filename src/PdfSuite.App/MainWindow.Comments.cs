using Avalonia.Controls;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Comments: highlight, underline and strikethrough over text, notes, and the Comments tab where
/// they are listed, edited and deleted (roadmap Milestone 2; copy rules §5g).
/// - Highlight, Underline and Strikethrough mark the selected text, or with nothing selected the
///   line being read with the keyboard, so they work without a mouse.
/// - A note goes beside the selected text, or near the top-left corner of the page in view.
/// - Every change is a new version of the document, like a page change: Undo takes it back, and
///   nothing is written to a file until the reader saves (decisions for review, Q16).
/// </summary>
internal sealed partial class MainWindow
{
    private const int CommentsTab = 2;

    private Button? _editCommentButton;
    private Button? _deleteCommentButton;
    private DocumentSession? _commentsLoadedFor;

    private bool CommentsShown => _sidebar.IsVisible && _sidebar.SelectedIndex == CommentsTab;

    /// <summary>The edit bar's comment tools.</summary>
    private IReadOnlyList<Button> BuildAnnotateTools()
    {
        Button highlight = EditButton("Highlight", "Highlight the selected text, or the line being read", () => MarkUpAsync(AnnotationKind.Highlight));
        Button underline = EditButton("Underline", "Underline the selected text, or the line being read", () => MarkUpAsync(AnnotationKind.Underline));
        Button strike = EditButton("Strikethrough", "Strike through the selected text, or the line being read", () => MarkUpAsync(AnnotationKind.StrikeOut));
        Button note = EditButton("Add Note…", "Add a note beside the selected text, or on the page in view", AddNoteAsync);
        highlight.Margin = new Avalonia.Thickness(12, 0, 0, 0);
        return [highlight, underline, strike, note];
    }

    /// <summary>The Comments tab's own tools. They act on the comment selected in the list.</summary>
    private IReadOnlyList<Control> BuildCommentTools()
    {
        _editCommentButton = new Button { Content = "Edit Comment…", IsEnabled = false };
        Avalonia.Controls.ToolTip.SetTip(_editCommentButton, "Change the selected comment's text");
        _editCommentButton.Click += async (_, _) => await EditCommentAsync();
        _deleteCommentButton = new Button { Content = "Delete", IsEnabled = false };
        Avalonia.Controls.ToolTip.SetTip(_deleteCommentButton, $"Delete the selected comment ({Shortcuts.Label("Z")} undoes it)");
        _deleteCommentButton.Click += async (_, _) => await DeleteCommentAsync();
        return [_editCommentButton, _deleteCommentButton];
    }

    private void UpdateCommentButtons()
    {
        bool chosen = _view.Session is not null && _comments.Selected is not null;
        _editCommentButton?.SetValue(IsEnabledProperty, chosen);
        _deleteCommentButton?.SetValue(IsEnabledProperty, chosen);
    }

    private async Task MarkUpAsync(AnnotationKind kind)
    {
        if (_view.Session is null)
        {
            return;
        }

        IReadOnlyList<(int Page, IReadOnlyList<PageRect> Lines)> targets = await _view.GetMarkupTargetsAsync();
        string verb = kind switch
        {
            AnnotationKind.Highlight => "highlight",
            AnnotationKind.Underline => "underline",
            _ => "strike through",
        };
        if (targets.Count == 0)
        {
            ShowBriefly($"Select the text to {verb} first, or move to a line with the arrow keys.");
            return;
        }

        AnnotationColor color = kind switch
        {
            AnnotationKind.Highlight => AnnotationColor.Yellow,
            AnnotationKind.Underline => AnnotationColor.Green,
            _ => AnnotationColor.Red,
        };
        string done = kind switch
        {
            AnnotationKind.Highlight => "Highlighted",
            AnnotationKind.Underline => "Underlined",
            _ => "Struck through",
        };
        string where = targets.Count == 1 ? $"page {targets[0].Page + 1}" : $"{targets.Count} pages";
        await ApplyAnnotationsAsync(
            [.. targets.Select(t => (AnnotationEdit)new AddTextMarkup(t.Page, kind, t.Lines, color))],
            $"{done} text on {where}. {Shortcuts.Label("Z")} undoes it.");
    }

    private async Task AddNoteAsync()
    {
        if (_view.Session is null)
        {
            return;
        }

        // Placed before asking, so the place is the one the reader saw when choosing Add Note.
        IReadOnlyList<(int Page, IReadOnlyList<PageRect> Lines)> targets = await _view.GetMarkupTargetsAsync();
        (int page, double x, double y) = targets.Count > 0
            ? (targets[0].Page, Math.Max(0, targets[0].Lines[0].Left - AddNote.IconSize - 4), Math.Max(0, targets[0].Lines[0].Top))
            : _view.VisiblePageCorner();

        if (await CommentDialog.AskAsync(this, "Add Note", "Add Note") is not string text)
        {
            return;
        }

        await ApplyAnnotationsAsync([new AddNote(page, x, y, AnnotationColor.Yellow, text.Trim())],
            $"Added a note on page {page + 1}. {Shortcuts.Label("Z")} undoes it.");
    }

    private async Task EditCommentAsync()
    {
        if (_comments.Selected is not PageAnnotation chosen)
        {
            return;
        }

        string heading = chosen.Contents.Length > 0 ? "Edit Comment" : "Add Comment";
        if (await CommentDialog.AskAsync(this, heading, "Update Comment", chosen.Contents, allowEmpty: true) is not string text
            || text.Trim() == chosen.Contents.Trim())
        {
            return;
        }

        string trimmed = text.Trim();
        await ApplyAnnotationsAsync([new SetAnnotationComment(chosen.PageIndex, chosen.Index, trimmed)],
            trimmed.Length == 0 ? "Removed the comment's text." : "Updated the comment.");
    }

    private Task DeleteCommentAsync()
    {
        if (_comments.Selected is not PageAnnotation chosen)
        {
            return Task.CompletedTask;
        }

        string what = CommentsPanel.KindName(chosen.Kind).ToLowerInvariant();
        return ApplyAnnotationsAsync([new RemoveAnnotation(chosen.PageIndex, chosen.Index)],
            $"Deleted the {what} on page {chosen.PageIndex + 1}. {Shortcuts.Label("Z")} undoes it.");
    }

    /// <summary>Changes the comments in a new version of the document, shown in place, with Undo.</summary>
    private async Task ApplyAnnotationsAsync(IReadOnlyList<AnnotationEdit> edits, string done)
    {
        if (_view.Session is not DocumentSession session || _currentData is not byte[] before)
        {
            return;
        }

        byte[] after;
        try
        {
            after = await session.EditAnnotationsAsync(edits);
        }
        catch (AnnotationsNotAllowedException)
        {
            ShowBriefly("This document does not allow adding or changing comments.");
            return;
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException)
        {
            ShowBriefly("We couldn't change the comments in this document.");
            return;
        }

        if (await ShowVersionAsync(after, session.Password, _pages.SelectedPages, keepOffset: _view.Offset))
        {
            Push(_undo, before);
            _redo.Clear();
            UpdateEditButtons();
            ShowBriefly(done);
        }
    }

    /// <summary>
    /// Lists a document's comments in the Comments tab, if it is showing; otherwise they are listed
    /// when it is next shown. The comment at the same place as <paramref name="keep"/> stays selected.
    /// </summary>
    private async Task LoadCommentsAsync(DocumentSession? session, PageAnnotation? keep = null)
    {
        _commentsLoadedFor = null;
        if (session is null)
        {
            _comments.Show(null);
            UpdateCommentButtons();
            return;
        }

        if (!CommentsShown)
        {
            return;
        }

        _commentsLoadedFor = session;
        IReadOnlyList<PageAnnotation> comments;
        try
        {
            comments = await session.GetAnnotationsAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            comments = [];
            ShowBriefly("We couldn't read this document's comments.");
        }

        if (session == _view.Session)
        {
            _comments.Show(comments, keep);
            UpdateCommentButtons();
        }
    }

    private void OnSidebarChanged()
    {
        if (CommentsShown && _view.Session is DocumentSession session && _commentsLoadedFor != session)
        {
            _ = LoadCommentsAsync(session);
        }
    }
}
