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

    private CommentColour _commentColour = CommentColour.All[0];
    private Button? _editCommentButton;
    private Button? _deleteCommentButton;
    private Button? _colourCommentButton;
    private Button? _moveCommentButton;
    private Button? _resizeCommentButton;
    private Button? _replyButton;

    // View, Hide Comments (Q81): the pages drawn without their comments, nothing in the document changed.
    private readonly MenuItem _hideCommentsItem = new() { Header = "Hide _Comments", ToggleType = MenuItemToggleType.CheckBox };

    private void InstallHideComments()
    {
        _hideCommentsItem.Click += (_, _) => ToggleHideComments();
        _hideCommentsItem.AttachedToVisualTree += (_, _) => _hideCommentsItem.IsChecked = _view.Session?.HideComments == true;
    }

    private void ToggleHideComments()
    {
        if (_view.Session is not DocumentSession session)
        {
            _hideCommentsItem.IsChecked = false;
            return;
        }

        session.HideComments = !session.HideComments;
        _hideCommentsItem.IsChecked = session.HideComments;
        _view.RedrawPages();
        ShowBriefly(session.HideComments
            ? "Comments are hidden on the pages. View, Hide Comments again shows them; nothing in the document changed."
            : "Comments are shown on the pages.");
    }
    private Button? _statusButton;
    private DocumentSession? _commentsLoadedFor;

    private bool CommentsShown => _sidebar.IsVisible && _sidebar.SelectedIndex == CommentsTab;

    /// <summary>The Comments tab's own tools. They act on the comment selected in the list.</summary>
    private IReadOnlyList<Control> BuildCommentTools()
    {
        _editCommentButton = new Button { IsEnabled = false }.WithIcon("Edit Comment…", FluentIcons.DocumentEdit, "Change the selected comment's text");
        Avalonia.Controls.ToolTip.SetTip(_editCommentButton, "Change the selected comment's text");
        _editCommentButton.Click += async (_, _) => await EditCommentAsync();
        _deleteCommentButton = new Button { IsEnabled = false }.WithIcon("Delete", FluentIcons.Delete, "Delete the selected comment");
        Avalonia.Controls.ToolTip.SetTip(_deleteCommentButton, $"Delete the selected comment ({Shortcuts.Label("Z")} undoes it)");
        _deleteCommentButton.Click += async (_, _) => await DeleteCommentAsync();

        // A menu of the named colours; the comment is redrawn in the shade for its kind (Q22).
        _colourCommentButton = new Button { IsEnabled = false }.WithIcon("Change Colour", FluentIcons.Color, "Give the selected comment or drawing another colour");
        Avalonia.Controls.ToolTip.SetTip(_colourCommentButton, "Give the selected comment or drawing another colour");
        _colourCommentButton.Flyout = new MenuFlyout
        {
            ItemsSource = CommentColour.All.Skip(1).Select(colour =>
            {
                var item = new MenuItem { Header = colour.Name };
                item.Click += async (_, _) => await RecolourCommentAsync(colour);
                return item;
            }).ToList(),
        };
        // Moving without dragging: where the comment's corner goes, typed (Q38; WCAG 2.5.7).
        _moveCommentButton = new Button { IsEnabled = false }.WithIcon("Move…", FluentIcons.DocumentArrowRight, "Move the selected comment");
        Avalonia.Controls.ToolTip.SetTip(_moveCommentButton, "Move the selected comment to another place on its page. You can also drag it on the page");
        _moveCommentButton.Click += async (_, _) => await MoveCommentFromDialogAsync();

        // Resizing without dragging: the new width and height, typed (Q54; WCAG 2.5.7).
        _resizeCommentButton = new Button { IsEnabled = false }.WithIcon("Resize…", FluentIcons.FullScreenMaximize, "Resize the selected rectangle, ellipse, drawing, text box or stamp. You can also drag its handles on the page");
        _resizeCommentButton.Click += async (_, _) => await ResizeCommentFromDialogAsync();
        _view.CommentResized += (comment, bounds) => _ = ResizeCommentAsync(comment, bounds);
        _view.CommentPressed += comment =>
        {
            if (CommentsShown)
            {
                _comments.Select(comment);
            }
        };
        // Replies and review status (Q81), as in Acrobat's comment list.
        _replyButton = new Button { IsEnabled = false }.WithIcon("Reply…", FluentIcons.CommentMultiple, "Reply to the selected comment");
        Avalonia.Controls.ToolTip.SetTip(_replyButton, "Reply to the selected comment; the reply is listed under it");
        _replyButton.Click += async (_, _) => await ReplyToCommentAsync();
        _statusButton = new Button { IsEnabled = false }.WithIcon("Set Status", FluentIcons.CheckmarkCircle, "Mark the selected comment Accepted, Rejected, Cancelled or Completed");
        Avalonia.Controls.ToolTip.SetTip(_statusButton, "Mark the selected comment Accepted, Rejected, Cancelled or Completed");
        _statusButton.Flyout = new MenuFlyout
        {
            ItemsSource = new[] { ReviewState.Accepted, ReviewState.Rejected, ReviewState.Cancelled, ReviewState.Completed, ReviewState.None }.Select(state =>
            {
                var item = new MenuItem { Header = state == ReviewState.None ? "No Status" : state.ToString() };
                item.Click += async (_, _) => await SetCommentStatusAsync(state);
                return item;
            }).ToList(),
        };
        _view.CommentMoved += (comment, dx, dy) => _ = MoveCommentAsync(comment, dx, dy);
        _view.DeleteChosenRequested += comment => _ = DeleteAnnotationAsync(comment);
        return [_editCommentButton, _replyButton, _statusButton, _deleteCommentButton, _colourCommentButton, _moveCommentButton, _resizeCommentButton];
    }

    private async Task MoveCommentFromDialogAsync()
    {
        if (_comments.Selected is not PageAnnotation chosen || !MoveAnnotation.CanMove(chosen.Kind) || _view.Session is not DocumentSession session
            || chosen.PageIndex >= session.PageSizes.Count)
        {
            return;
        }

        if (await MoveCommentDialog.AskAsync(this, chosen, session.PageSizes[chosen.PageIndex]) is (double dx, double dy) && Math.Abs(dx) + Math.Abs(dy) >= 0.01)
        {
            await MoveCommentAsync(chosen, dx, dy);
        }
    }

    private async Task ResizeCommentFromDialogAsync()
    {
        if (_comments.Selected is not PageAnnotation chosen || !ResizeAnnotation.CanResize(chosen.Kind) || _view.Session is not DocumentSession session
            || chosen.PageIndex >= session.PageSizes.Count)
        {
            return;
        }

        if (await ResizeCommentDialog.AskAsync(this, chosen, session.PageSizes[chosen.PageIndex]) is PageRect bounds)
        {
            await ResizeCommentAsync(chosen, bounds);
        }
    }

    private Task ResizeCommentAsync(PageAnnotation comment, PageRect bounds)
    {
        string what = CommentsPanel.KindName(comment.Kind).ToLowerInvariant();
        _view.Rechoose(comment.PageIndex, comment.Index);
        return ApplyAnnotationsAsync([new ResizeAnnotation(comment.PageIndex, comment.Index, bounds)],
            $"Resized the {what} on page {comment.PageIndex + 1}. {Shortcuts.Label("Z")} undoes it.");
    }

    private Task MoveCommentAsync(PageAnnotation comment, double dx, double dy)
    {
        string what = CommentsPanel.KindName(comment.Kind).ToLowerInvariant();
        _view.Rechoose(comment.PageIndex, comment.Index);
        return ApplyAnnotationsAsync([new MoveAnnotation(comment.PageIndex, comment.Index, dx, dy)],
            $"Moved the {what} on page {comment.PageIndex + 1}. {Shortcuts.Label("Z")} undoes it.");
    }

    private Task RecolourCommentAsync(CommentColour colour)
    {
        if (_comments.Selected is not PageAnnotation chosen || !CanRecolour(chosen))
        {
            return Task.CompletedTask;
        }

        string what = CommentsPanel.KindName(chosen.Kind).ToLowerInvariant();
        return ApplyAnnotationsAsync([new SetAnnotationColor(chosen.PageIndex, chosen.Index, colour.For(chosen.Kind))],
            $"Made the {what} on page {chosen.PageIndex + 1} {colour.Name.ToLowerInvariant()}. {Shortcuts.Label("Z")} undoes it.");
    }

    // The kinds this project can redraw (QpdfAnnotations.SetAnnotationColor).
    private static bool CanRecolour(PageAnnotation comment) =>
        comment.Kind is AnnotationKind.Highlight or AnnotationKind.Underline or AnnotationKind.StrikeOut or AnnotationKind.Squiggly or AnnotationKind.Note
            or AnnotationKind.Rectangle or AnnotationKind.Ellipse or AnnotationKind.Drawing;

    private void UpdateCommentButtons()
    {
        bool chosen = _view.Session is not null && _comments.Selected is not null;
        _editCommentButton?.SetValue(IsEnabledProperty, chosen);
        _deleteCommentButton?.SetValue(IsEnabledProperty, chosen);
        _colourCommentButton?.SetValue(IsEnabledProperty, chosen && CanRecolour(_comments.Selected!));
        _moveCommentButton?.SetValue(IsEnabledProperty, chosen && MoveAnnotation.CanMove(_comments.Selected!.Kind));
        _resizeCommentButton?.SetValue(IsEnabledProperty, chosen && ResizeAnnotation.CanResize(_comments.Selected!.Kind));
        _replyButton?.SetValue(IsEnabledProperty, chosen);
        _statusButton?.SetValue(IsEnabledProperty, chosen);
    }

    /// <summary>Annotate, Summarize Comments: a new PDF listing the comments, opened in its own tab, not saved (Q81).</summary>
    private async Task SummarizeCommentsAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        ShowMessage("Summarizing the comments…");
        byte[] summary;
        try
        {
            summary = await session.SummarizeCommentsAsync(_documentName);
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            ShowBriefly("We couldn't summarize the comments.");
            return;
        }

        string stem = Path.GetFileNameWithoutExtension(_documentPath ?? _documentName);
        if (await OpenAsync(summary, $"{(stem.Length > 0 ? stem : "Document")} comments.pdf", path: null))
        {
            ShowBriefly("Made a summary of the comments, page by page. Save a copy to keep it, or print it.");
        }
    }

    private async Task ReplyToCommentAsync()
    {
        if (_comments.Selected is not PageAnnotation chosen)
        {
            return;
        }

        if (await CommentDialog.AskAsync(this, "Reply", "Reply", string.Empty, label: "Reply", hint: "Your reply is listed under the comment, with your name; anyone you share the document with can read it.") is not string text
            || text.Trim().Length == 0)
        {
            return;
        }

        string what = CommentsPanel.KindName(chosen.Kind).ToLowerInvariant();
        await ApplyAnnotationsAsync([new AddReply(chosen.PageIndex, chosen.Index, text.Trim(), _preferences.AuthorName)],
            $"Replied to the {what} on page {chosen.PageIndex + 1}. {Shortcuts.Label("Z")} undoes it.");
    }

    private async Task SetCommentStatusAsync(ReviewState state)
    {
        if (_comments.Selected is not PageAnnotation chosen)
        {
            return;
        }

        string what = CommentsPanel.KindName(chosen.Kind).ToLowerInvariant();
        await ApplyAnnotationsAsync([new SetReviewState(chosen.PageIndex, chosen.Index, state, _preferences.AuthorName)],
            state == ReviewState.None
                ? $"Cleared the status of the {what} on page {chosen.PageIndex + 1}. {Shortcuts.Label("Z")} undoes it."
                : $"Marked the {what} on page {chosen.PageIndex + 1} {state}. {Shortcuts.Label("Z")} undoes it.");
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
            AnnotationKind.Squiggly => "underline with a squiggle",
            _ => "strike through",
        };
        if (targets.Count == 0)
        {
            ShowBriefly($"Select the text to {verb} first, or press F7 and move to a line with the arrow keys.");
            return;
        }

        AnnotationColor color = _commentColour.For(kind);
        string done = kind switch
        {
            AnnotationKind.Highlight => "Highlighted",
            AnnotationKind.Underline => "Underlined",
            AnnotationKind.Squiggly => "Underlined",
            _ => "Struck through",
        };
        string where = targets.Count == 1 ? $"page {targets[0].Page + 1}" : $"{targets.Count} pages";
        await ApplyAnnotationsAsync(
            [.. targets.Select(t => (AnnotationEdit)new AddTextMarkup(t.Page, kind, t.Lines, color, Author: _preferences.AuthorName))],
            $"{done} text on {where}{(kind == AnnotationKind.Squiggly ? " with a squiggle" : string.Empty)}. {Shortcuts.Label("Z")} undoes it.");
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

        await ApplyAnnotationsAsync([new AddNote(page, x, y, _commentColour.For(AnnotationKind.Note), text.Trim(), _preferences.AuthorName)],
            $"Added a note on page {page + 1}. {Shortcuts.Label("Z")} undoes it.");
    }

    private async Task EditCommentAsync()
    {
        if (_comments.Selected is not PageAnnotation chosen)
        {
            return;
        }

        // A text box shows its text, so it is asked for as such, and must hold some.
        bool textBox = chosen.Kind == AnnotationKind.TextBox;
        string heading = textBox ? "Edit Text Box" : chosen.Contents.Length > 0 ? "Edit Comment" : "Add Comment";
        string? text = textBox
            ? await AskTextBoxTextAsync(heading, "Update Text Box", chosen.Contents)
            : await CommentDialog.AskAsync(this, heading, "Update Comment", chosen.Contents, allowEmpty: true);
        if (text is null || text.Trim() == chosen.Contents.Trim())
        {
            return;
        }

        string trimmed = text.Trim();
        await ApplyAnnotationsAsync([new SetAnnotationComment(chosen.PageIndex, chosen.Index, trimmed)],
            textBox ? "Updated the text box." : trimmed.Length == 0 ? "Removed the comment's text." : "Updated the comment.");
    }

    private Task DeleteCommentAsync() =>
        _comments.Selected is PageAnnotation chosen ? DeleteAnnotationAsync(chosen) : Task.CompletedTask;

    // Deletes a comment, chosen in the Comments list or on the page, as a new version with Undo.
    private Task DeleteAnnotationAsync(PageAnnotation chosen)
    {
        // A signature placed with Sign is a stamp whose comment says it is a signature.
        string what = chosen.Kind == AnnotationKind.Stamp && chosen.Contents.StartsWith("Signature", StringComparison.Ordinal) ? "signature"
            : chosen.Kind == AnnotationKind.Stamp && chosen.Contents == AddPicture.Comment ? "picture"
            : CommentsPanel.KindName(chosen.Kind).ToLowerInvariant();
        return ApplyAnnotationsAsync([new RemoveAnnotation(chosen.PageIndex, chosen.Index)],
            $"Deleted the {what} on page {chosen.PageIndex + 1}. {Shortcuts.Label("Z")} undoes it.");
    }

    /// <summary>Changes the comments in a new version of the document, shown in place, with Undo.</summary>
    private Task ApplyAnnotationsAsync(IReadOnlyList<AnnotationEdit> edits, string done, bool finishDrawing = true) =>
        ApplyVersionAsync(
            session => session.EditAnnotationsAsync(edits),
            done,
            "We couldn't change the comments in this document.",
            ex => ex is AnnotationsNotAllowedException ? "This document does not allow adding or changing comments." : null,
            finishDrawing);

    /// <summary>
    /// Lists a document's comments in the Comments tab, if it is showing; otherwise they are listed
    /// when it is next shown. The comment at the same place as <paramref name="keep"/> stays selected.
    /// </summary>
    private async Task LoadCommentsAsync(DocumentSession? session, PageAnnotation? keep = null)
    {
        RefreshDocumentPanels(session);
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

        RefreshDocumentPanels(_view.Session);
        UpdateRail();
    }
}
