using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// The document sidebar's Comments tab (docs/04-UI-COPY-AND-PRODUCT-RULES.md §5g): every highlight,
/// underline, strikethrough, note and other comment, in page order. It is how keyboard and
/// screen-reader users find, read, edit and delete comments, so each entry's name says what it is,
/// where, what text it marks and what it says. Choosing one goes to it.
/// </summary>
internal sealed class CommentsPanel : DockPanel
{
    private const int ShownLength = 160;

    private readonly TextBlock _empty;
    private ListBox _list;
    private bool _showing;

    public CommentsPanel(IReadOnlyList<Control> tools)
    {
        var bar = new WrapPanel { Margin = new Thickness(4) };
        foreach (Control tool in tools)
        {
            tool.Margin = new Thickness(2);
            bar.Children.Add(tool);
        }

        _list = NewList();
        _empty = new TextBlock { Text = "No comments in this document.", Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap, IsVisible = false };

        SetDock(bar, Dock.Top);
        SetDock(_empty, Dock.Top);
        Children.Add(bar);
        Children.Add(_empty);
        Children.Add(_list);
    }

    // A new list for each version of the document. Replacing a list's items kept the old version's
    // entry for the first comment alive beside the new one (spike results, finding 56): listed twice
    // to screen readers, still marked selected, and the other entries could no longer be selected.
    private ListBox NewList()
    {
        var list = new ListBox
        {
            SelectionMode = SelectionMode.Single,
            ItemTemplate = new FuncDataTemplate<Item>((item, _) => Entry(item), supportsRecycling: false),
        };
        AutomationProperties.SetName(list, "Comments");
        list.ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is Item item)
            {
                AutomationProperties.SetName(e.Container, Describe(item));
            }
        };
        list.SelectionChanged += (_, _) =>
        {
            if (!_showing && list.SelectedItem is Item chosen)
            {
                CommentChosen?.Invoke(chosen.Comment);
            }

            SelectionChanged?.Invoke();
        };

        // Delete removes the selected comment, as the Delete button does.
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Delete && e.KeyModifiers == Avalonia.Input.KeyModifiers.None && Selected is not null)
            {
                e.Handled = true;
                DeleteRequested?.Invoke();
            }
        };

        return list;
    }

    /// <summary>Raised when the reader chooses a comment, to go to it.</summary>
    public event Action<PageAnnotation>? CommentChosen;

    public event Action? SelectionChanged;

    /// <summary>Raised when the reader presses Delete on a comment.</summary>
    public event Action? DeleteRequested;

    public PageAnnotation? Selected => (_list.SelectedItem as Item)?.Comment;

    /// <summary>Chooses the entry for a comment at the same page and place, if it is listed.</summary>
    public void Select(PageAnnotation comment)
    {
        if ((_list.ItemsSource as IEnumerable<Item>)?.FirstOrDefault(i => i.Comment.PageIndex == comment.PageIndex && i.Comment.Index == comment.Index) is Item item)
        {
            _list.SelectedItem = item;
            _list.ScrollIntoView(item);
        }
    }

    /// <summary>
    /// Shows a document's comments; null while they load or with no document. The entry at the same
    /// page and place as <paramref name="keep"/> stays selected, if there is one.
    /// </summary>
    public void Show(IReadOnlyList<PageAnnotation>? comments, PageAnnotation? keep = null)
    {
        _showing = true;
        try
        {
            // New items each time, compared by reference: a comment record from the previous version
            // equals its copy in this one, and the list then kept the old entry alive beside the new one,
            // listed twice to screen readers and no longer selectable.
            Item[]? items = comments is null ? null : Thread(comments);
            bool focused = _list.IsKeyboardFocusWithin;
            Children.Remove(_list);
            _list = NewList();
            _list.ItemsSource = items;
            Children.Add(_list);
            if (focused)
            {
                // Keyboard focus goes back to the selected entry once it is built, so a reader who
                // pressed Delete or edited a comment carries on from the same place in the list.
                ListBox list = _list;
                list.Focus();
                Avalonia.Threading.Dispatcher.UIThread.Post(
                    () => (list.ContainerFromIndex(Math.Max(0, list.SelectedIndex)) ?? (Control)list).Focus(),
                    Avalonia.Threading.DispatcherPriority.Loaded);
            }
            _empty.IsVisible = comments is { Count: 0 };
            if (keep is not null && items?.FirstOrDefault(i => i.Comment.PageIndex == keep.PageIndex && i.Comment.Index == keep.Index) is Item same)
            {
                _list.SelectedItem = same;
            }
        }
        finally
        {
            _showing = false;
        }

        SelectionChanged?.Invoke();
    }

    /// <summary>What a kind of comment is called (copy rules §5g).</summary>
    public static string KindName(AnnotationKind kind) => kind switch
    {
        AnnotationKind.Highlight => "Highlight",
        AnnotationKind.Underline => "Underline",
        AnnotationKind.StrikeOut => "Strikethrough",
        AnnotationKind.Squiggly => "Squiggly underline",
        AnnotationKind.Note => "Note",
        AnnotationKind.TextBox => "Text box",
        AnnotationKind.Drawing => "Drawing",
        AnnotationKind.Rectangle => "Rectangle",
        AnnotationKind.Ellipse => "Ellipse",
        AnnotationKind.Line => "Line",
        AnnotationKind.Polygon => "Shape",
        AnnotationKind.Stamp => "Stamp",
        AnnotationKind.Caret => "Insertion mark",
        AnnotationKind.Attachment => "Attached file",
        AnnotationKind.Redact => "Redaction mark",
        _ => "Comment",
    };

    // Each comment with its replies and its latest review status (Q81); replies are not listed alone.
    private static Item[] Thread(IReadOnlyList<PageAnnotation> comments)
    {
        ILookup<(int, int), PageAnnotation> answers = comments.Where(c => c.IsReply).ToLookup(c => (c.PageIndex, c.ReplyTo));
        return [.. comments.Where(c => !c.IsReply).Select(c =>
        {
            List<PageAnnotation> thread = [.. answers[(c.PageIndex, c.Index)]];
            return new Item(c, [.. thread.Where(r => r.State.Length == 0)], thread.LastOrDefault(r => r.State.Length > 0));
        })];
    }

    private static string Describe(Item item)
    {
        string name = Describe(item.Comment);
        if (item.Status is PageAnnotation status && status.State != nameof(ReviewState.None))
        {
            name += $". Status: {status.State}{(status.Author.Length > 0 ? $", set by {Shorten(status.Author)}" : string.Empty)}";
        }

        if (item.Replies.Count > 0)
        {
            name += $". {item.Replies.Count} {(item.Replies.Count == 1 ? "reply" : "replies")}: " + string.Join("; ", item.Replies.Select(r => $"{(r.Author.Length > 0 ? Shorten(r.Author) : "Someone")}: {Shorten(r.Contents)}"));
        }

        return name;
    }

    /// <summary>The entry's accessible name: "Highlight on page 3: “marked text”. Comment: …".</summary>
    public static string Describe(PageAnnotation a)
    {
        string name = $"{KindName(a.Kind)} on page {a.PageIndex + 1}{(a.Hidden ? " (hidden)" : string.Empty)}";
        if (a.MarkedText.Length > 0)
        {
            name += $": “{Shorten(a.MarkedText)}”";
        }

        if (a.Contents.Length > 0)
        {
            name += $". Comment: {Shorten(a.Contents)}";
        }

        if (a.Author.Length > 0)
        {
            name += $". By {Shorten(a.Author)}";
        }

        return name;
    }

    private static Control Entry(Item item)
    {
        PageAnnotation a = item.Comment;
        var heading = new TextBlock
        {
            Text = $"{KindName(a.Kind)} · page {a.PageIndex + 1}{(a.Hidden ? " · hidden" : string.Empty)}",
            FontWeight = FontWeight.SemiBold,
        };
        var panel = new StackPanel { Margin = new Thickness(2, 4) };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        // The comment's colour as a swatch beside its name, never as the only cue.
        if (a.Color is AnnotationColor c)
        {
            top.Children.Add(new Border
            {
                Width = 12,
                Height = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromRgb((byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255))),
                BorderThickness = new Thickness(1),
            }.UseBrush(Border.BorderBrushProperty, Appearance.ControlBorder));
        }

        top.Children.Add(heading);
        panel.Children.Add(top);
        if (a.MarkedText.Length > 0)
        {
            panel.Children.Add(Detail($"“{Shorten(a.MarkedText)}”", FontStyle.Italic));
        }

        if (a.Contents.Length > 0)
        {
            panel.Children.Add(Detail(Shorten(a.Contents), FontStyle.Normal));
        }

        if (a.Author.Length > 0 || a.Modified is not null)
        {
            string by = a.Author.Length > 0 ? Shorten(a.Author) : string.Empty;
            string when = a.Modified is DateTimeOffset m ? m.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture) : string.Empty;
            panel.Children.Add(Detail(string.Join(" · ", new[] { by, when }.Where(s => s.Length > 0)), FontStyle.Normal, small: true));
        }

        // Its review status and its replies, indented under it (Q81).
        if (item.Status is PageAnnotation status && status.State != nameof(ReviewState.None))
        {
            panel.Children.Add(Detail($"Status: {status.State}{(status.Author.Length > 0 ? $" · {Shorten(status.Author)}" : string.Empty)}", FontStyle.Normal, small: true));
        }

        foreach (PageAnnotation reply in item.Replies)
        {
            var text = Detail($"↳ {(reply.Author.Length > 0 ? Shorten(reply.Author) : "Reply")}: {Shorten(reply.Contents)}", FontStyle.Normal);
            text.Margin = new Thickness(12, 2, 0, 0);
            panel.Children.Add(text);
        }

        return panel;
    }

    // A list entry. A class, so entries are equal only to themselves.
    private sealed class Item(PageAnnotation comment, IReadOnlyList<PageAnnotation> replies, PageAnnotation? status)
    {
        public PageAnnotation Comment { get; } = comment;

        public IReadOnlyList<PageAnnotation> Replies { get; } = replies;

        public PageAnnotation? Status { get; } = status;
    }

    private static TextBlock Detail(string text, FontStyle style, bool small = false) => new()
    {
        Text = text,
        FontStyle = style,
        FontSize = small ? 11 : 12,
        TextWrapping = TextWrapping.Wrap,
        MaxLines = 3,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    // Text from the document, on one line and not too long to read out.
    private static string Shorten(string text)
    {
        string single = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return single.Length <= ShownLength ? single : string.Concat(single.AsSpan(0, ShownLength), "…");
    }
}
