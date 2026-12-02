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
    private DocumentSession? _commentsLoadedFor;

    private bool CommentsShown => _sidebar.IsVisible && _sidebar.SelectedIndex == CommentsTab;

    /// <summary>The edit bar's comment tools.</summary>
    private IReadOnlyList<Control> BuildAnnotateTools()
    {
        Button highlight = EditButton("Highlight", "Highlight the selected text, or the line being read", () => MarkUpAsync(AnnotationKind.Highlight));
        Button underline = EditButton("Underline", "Underline the selected text, or the line being read", () => MarkUpAsync(AnnotationKind.Underline));
        Button strike = EditButton("Strikethrough", "Strike through the selected text, or the line being read", () => MarkUpAsync(AnnotationKind.StrikeOut));
        Button note = EditButton("Add Note…", "Add a note beside the selected text, or on the page in view", AddNoteAsync);
        highlight.Margin = new Avalonia.Thickness(12, 0, 0, 0);
        return [highlight, underline, strike, note, BuildDrawingTools(), BuildColourChoice()];
    }

    /// <summary>The colour of new comments: named entries with a swatch beside each name (Q22).</summary>
    private ComboBox BuildColourChoice()
    {
        var choice = new ComboBox
        {
            ItemsSource = CommentColour.All,
            SelectedIndex = 0,
            Margin = new Avalonia.Thickness(4, 0, 0, 0),
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<CommentColour>((colour, _) =>
            {
                var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
                if (colour?.Swatch is AnnotationColor c)
                {
                    row.Children.Add(new Border
                    {
                        Width = 12,
                        Height = 12,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                        Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb((byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255))),
                        BorderBrush = Avalonia.Media.Brushes.Gray,
                        BorderThickness = new Avalonia.Thickness(1),
                    });
                }

                row.Children.Add(new TextBlock { Text = colour?.Name ?? string.Empty, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                return row;
            }),
        };
        Avalonia.Automation.AutomationProperties.SetName(choice, "Comment colour");
        ToolTip.SetTip(choice, "The colour of new highlights, underlines, strikethroughs, notes and drawings");

        // Items are named by their colour for screen readers, not by the template's swatch.
        choice.ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is CommentColour colour)
            {
                Avalonia.Automation.AutomationProperties.SetName(e.Container, colour.Name);
            }
        };
        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedItem is CommentColour colour)
            {
                _commentColour = colour;
            }
        };
        return choice;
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

        // A menu of the named colours; the comment is redrawn in the shade for its kind (Q22).
        _colourCommentButton = new Button { Content = "Change Colour", IsEnabled = false };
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
        _moveCommentButton = new Button { Content = "Move…", IsEnabled = false };
        Avalonia.Controls.ToolTip.SetTip(_moveCommentButton, "Move the selected comment to another place on its page. You can also drag it on the page");
        _moveCommentButton.Click += async (_, _) => await MoveCommentFromDialogAsync();
        _view.CommentPressed += comment =>
        {
            if (CommentsShown)
            {
                _comments.Select(comment);
            }
        };
        _view.CommentMoved += (comment, dx, dy) => _ = MoveCommentAsync(comment, dx, dy);
        return [_editCommentButton, _deleteCommentButton, _colourCommentButton, _moveCommentButton];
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

    private Task MoveCommentAsync(PageAnnotation comment, double dx, double dy)
    {
        string what = CommentsPanel.KindName(comment.Kind).ToLowerInvariant();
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
            ShowBriefly($"Select the text to {verb} first, or move to a line with the arrow keys.");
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
