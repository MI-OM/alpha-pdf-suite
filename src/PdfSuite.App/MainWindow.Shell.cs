using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// The window's shell (docs/fiypdf-plan.md §3, phase 3; decisions for review, Q50): the command bar
/// with its tool sets, the rail that opens the panels, and the panels' header.
/// </summary>
internal sealed partial class MainWindow
{
    private readonly List<(ToggleButton Button, int Index)> _railButtons = [];
    private CommandBar? _commandBar;
    private TextBlock? _panelTitle;

    // The window's regions, in F6 order (Q52): the tabs, the command bar, the rail, the panel, the
    // document and the find box. Each is skipped while it is hidden.
    private Control[] _regions = [];

    /// <summary>
    /// F6 moves to the next region of the window and Shift+F6 to the previous one, as in Windows' own
    /// apps (docs/fiypdf-plan.md §5; Q52). Focus lands on the region's chosen item: the open tab, the
    /// tool set, the rail's first button, the panel's first control, the page, or the find box's query.
    /// </summary>
    private void InstallRegionKeys(params Control[] regions)
    {
        _regions = regions;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.F6 || (e.KeyModifiers & ~KeyModifiers.Shift) != KeyModifiers.None)
            {
                return;
            }

            e.Handled = true;
            MoveToRegion(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void MoveToRegion(int step)
    {
        List<Control> shown = [.. _regions.Where(r => r.IsEffectivelyVisible)];
        if (shown.Count == 0)
        {
            return;
        }

        int current = shown.FindIndex(r => r.IsKeyboardFocusWithin);
        for (int tried = 0; tried < shown.Count; tried++)
        {
            current = current < 0 ? (step > 0 ? 0 : shown.Count - 1) : (current + step + shown.Count) % shown.Count;
            if (FocusRegion(shown[current]))
            {
                return;
            }
        }
    }

    private bool FocusRegion(Control region)
    {
        if (region == _view)
        {
            return _view.Focus(NavigationMethod.Tab);
        }

        if (region == _searchPanel)
        {
            _searchPanel.FocusQuery();
            return true;
        }

        // The selected item where the region has one (the open tab, the tool set), else its first control.
        IEnumerable<InputElement> candidates = region.GetVisualDescendants().OfType<InputElement>()
            .Where(e => e.Focusable && e.IsEffectivelyVisible && e.IsEffectivelyEnabled);
        InputElement? target = candidates.FirstOrDefault(e => e is ISelectable { IsSelected: true }) ?? candidates.FirstOrDefault();
        return target?.Focus(NavigationMethod.Tab) == true;
    }

    /// <summary>
    /// PDFs dropped anywhere on the window open, each in its own tab (docs/fiypdf-plan.md §3; Q51). Only
    /// files on this device are taken; anything else dropped is ignored.
    /// </summary>
    private void InstallDrop()
    {
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = LocalFiles(e).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        });
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            List<string> paths = LocalFiles(e);

            // On the Pages panel, files go into the document (Q63).
            if (_view.Session is not null && _sidebar.IsVisible && _sidebar.SelectedIndex == 0
                && e.Source is Visual source && (source == _pages || _pages.IsVisualAncestorOf(source)))
            {
                if (await ReadPathsAsync(paths) is { } read)
                {
                    await InsertFilesAsync(read);
                }

                return;
            }

            // Images dropped anywhere else become a new PDF; PDFs open.
            List<string> images = [.. paths.Where(ImageLoader.IsImageName)];
            if (images.Count > 0 && await ReadPathsAsync(images) is { } pictures)
            {
                await OpenImagesAsPdfAsync(pictures);
            }

            foreach (string path in paths.Where(p => !ImageLoader.IsImageName(p)))
            {
                await OpenFileAsync(path);
            }
        });
    }

    private static List<string> LocalFiles(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles() is { } items ? [.. items.Select(i => i.TryGetLocalPath()).OfType<string>()] : [];

    /// <summary>A command button with an icon; it needs an open document unless told otherwise.</summary>
    private Button Command(string label, string icon, string tip, Func<Task> action, bool needsDocument = true)
    {
        Button button = new Button().WithIcon(label, icon, tip);
        button.Click += async (_, _) => await action();
        if (needsDocument)
        {
            _editButtons.Add(button);
        }

        return button;
    }

    private CommandBar BuildCommandBar()
    {
        _undoButton = new Button().WithIcon("Undo", FluentIcons.ArrowUndo, $"Undo the last change ({Shortcuts.Label("Z")})");
        _undoButton.Click += async (_, _) => await UndoAsync();
        _redoButton = new Button().WithIcon("Redo", FluentIcons.ArrowRedo, $"Redo the change ({Shortcuts.Label("Y")})");
        _redoButton.Click += async (_, _) => await RedoAsync();

        Control drawing = BuildDrawingTools();
        if (drawing is ToggleButton draw)
        {
            draw.WithIcon("Draw", FluentIcons.InkingTool, "Draw a rectangle or an ellipse round the selected text, the line being read, or on the page; draw freehand; or add a text box or a stamp");
        }

        var sets = new Dictionary<ToolSet, IReadOnlyList<Control>>
        {
            [ToolSet.Home] =
            [
                Command("Open PDF…", FluentIcons.FolderOpen, $"Open a PDF from your device ({Shortcuts.Label("O")})", PickAndOpenAsync, needsDocument: false),
                Command("Save a Copy…", FluentIcons.SaveCopy, $"Save the document to a new file ({Shortcuts.Label("Shift+S")})", async () => await SaveCopyAsync()),
                Command("Print…", FluentIcons.Print, $"Print this document ({Shortcuts.Label("P")})", PrintAsync),
                Ui.Separator(),
                _undoButton,
                _redoButton,
                Ui.Separator(),
                Command("Copy", FluentIcons.Copy, $"Copy the selected text ({Shortcuts.Label("C")})", CopyAsync),
                Command("Compare…", FluentIcons.History, "Compare this document with an older version and see what changed", CompareAsync),
                Command("Recognize Text…", FluentIcons.Textbox, "Find the words in scanned pages, so they can be searched and copied (OCR)", RecognizeTextAsync),
            ],
            [ToolSet.Edit] =
            [
                _editTextButton,
                Command("Add Text", FluentIcons.Textbox, "Click where new text goes, or drag to set its width", () => ChooseToolAsync(DrawTool.TextBox)),
                Command("Add Image…", FluentIcons.ImageArrowForward, "Place a picture on the page; then move it, resize it or delete it", AddImageAsync),
                BuildFieldButton(),
                Command("Export to Word…", FluentIcons.DocumentArrowRight, "Save as a Word document to edit in your word processor", ExportToWordAsync),
                Ui.Separator(),
                Command("Recognize Text…", FluentIcons.Search, "Make the words in scanned pages editable as found text: searchable and copyable (OCR)", RecognizeTextAsync),
            ],
            [ToolSet.Comment] =
            [
                Command("Highlight", FluentIcons.Highlight, "Highlight the selected text, or the line being read", () => MarkUpAsync(AnnotationKind.Highlight)),
                Command("Underline", FluentIcons.TextUnderline, "Underline the selected text, or the line being read", () => MarkUpAsync(AnnotationKind.Underline)),
                Command("Strikethrough", FluentIcons.TextStrikethrough, "Strike through the selected text, or the line being read", () => MarkUpAsync(AnnotationKind.StrikeOut)),
                Command("Squiggly Underline", FluentIcons.TextGrammarError, "Underline the selected text, or the line being read, with a squiggle", () => MarkUpAsync(AnnotationKind.Squiggly)),
                Ui.Separator(),
                Command("Add Note…", FluentIcons.Comment, "Add a note beside the selected text, or on the page in view", AddNoteAsync),
                drawing,
                Command("Sign…", FluentIcons.Signature, "Draw or type your signature and place it on the page. This is not a digital signature", SignAsync),
                BuildColourButton(),
                Ui.Separator(),
                Command("Show Comments", FluentIcons.CommentMultiple, "List every comment in the panel", () =>
                {
                    ShowCommentsTab();
                    return Task.CompletedTask;
                }),
                Command("Summarize Comments", FluentIcons.TextBulletListTree, "Make a PDF listing every comment, page by page, with replies and status", SummarizeCommentsAsync),
                Command("Flatten Comments…", FluentIcons.Layer, "Make the comments part of the pages", FlattenCommentsAsync),
            ],
            [ToolSet.Organize] =
            [
                Command("Rotate Left", FluentIcons.ArrowRotateCounterclockwise, "Turn the selected pages, or the page in view, a quarter turn to the left", () => RotateAsync(-1)),
                Command("Rotate Right", FluentIcons.ArrowRotateClockwise, "Turn the selected pages, or the page in view, a quarter turn to the right", () => RotateAsync(1)),
                Ui.Separator(),
                Command("Insert Pages…", FluentIcons.DocumentAdd, "Insert the pages of another PDF after the selected pages, or the page in view", InsertPagesAsync),
                Command("Insert Blank Page", FluentIcons.Document, "Add a blank page after the selected pages, or the page in view", InsertBlankPageAsync),
                Command("Duplicate Pages", FluentIcons.DocumentCopy, "Add a copy of the selected pages, or the page in view, after them", DuplicatePagesAsync),
                Command("Delete Page", FluentIcons.Delete, $"Delete the selected pages, or the page in view ({Shortcuts.Label("Z")} undoes it)", DeletePagesAsync),
                Ui.Separator(),
                Command("Page Numbers…", FluentIcons.TextBulletListTree, "Number every page, at the top or bottom", () => AddHeaderFooterAsync(pageNumbers: true)),
                Command("Watermark…", FluentIcons.Layer, "Put text such as CONFIDENTIAL across every page", AddWatermarkAsync),
                Ui.Separator(),
                Command("Extract Pages…", FluentIcons.DocumentArrowRight, "Save the selected pages, or the page in view, as a new PDF", ExtractPagesAsync),
                Command("Split PDF…", FluentIcons.SplitVertical, "Divide this document into new files", SplitDocumentAsync),
                Command("Merge PDFs…", FluentIcons.Merge, "Combine PDFs into a new one", MergeFilesAsync, needsDocument: false),
                Command("Export as Images…", FluentIcons.ImageArrowForward, "Save pages as PNG images", ExportImagesAsync),
                Command("Export to Word…", FluentIcons.DocumentArrowRight, "Save as a Word document to edit: the text, its sizes, bold and italic, and the pictures", ExportToWordAsync),
                Command("Compress PDF…", FluentIcons.DocumentPdf, "Make the file smaller; text, links and comments stay as they are", CompressAsync),
            ],
            [ToolSet.Protect] =
            [
                Command("Sign…", FluentIcons.InkingTool, "Draw or type your signature and place it on the page. This is not a digital signature", SignAsync),
                Command("Sign with Certificate…", FluentIcons.CheckmarkStarburst, "Sign digitally with your certificate: it shows who signed, and that nothing has changed since", SignWithCertificateAsync),
                Command("Signatures…", FluentIcons.Signature, "Check whether each signature is intact", ShowSignaturesAsync),
                Command("Mark for Redaction", FluentIcons.RectangleLandscapeFilled, "Mark the selected text, or drag over an area, to redact", MarkForRedactionAsync),
                Command("Apply Redactions…", FluentIcons.CheckmarkCircle, "Remove what is marked for good, and check the file", ApplyRedactionsAsync),
                Command("Remove Hidden Information…", FluentIcons.EyeOff, "Remove details, attached files, comments or scripts before sharing", RemoveHiddenInformationAsync),
                Command("Attachments…", FluentIcons.Attach, "List the files attached to this document, and save one", ShowAttachmentsAsync),
                Command("Edit Details…", FluentIcons.DocumentEdit, "Change the document's title, author, subject and keywords", EditDetailsFromMenuAsync),
                Command("Document Properties", FluentIcons.Info, $"What the document says about itself ({Shortcuts.Label("D")})", ShowPropertiesAsync),
            ],
        };

        Button find = Command("Find", FluentIcons.Search, $"Find text in this document ({Shortcuts.Label("F")})", () =>
        {
            OpenSearch();
            return Task.CompletedTask;
        });
        Ui.ShowLabel(find, false);
        Button layout = BuildLayoutButton();
        Button fullScreen = Command("Full Screen", FluentIcons.FullScreenMaximize, "Present one page at a time (F11)", () =>
        {
            ToggleFullScreen();
            return Task.CompletedTask;
        });
        Ui.ShowLabel(fullScreen, false);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { find, Ui.Separator(), _navigation, Ui.Separator(), layout, fullScreen } };

        _commandBar = new CommandBar(sets, right);
        _commandBar.SetChanged += set => SetEditing(set == ToolSet.Edit);
        _commandBar.Collapse([.. _navigation.Collapsible, layout]);
        UpdateEditButtons();
        return _commandBar;
    }

    /// <summary>The colour of new comments (Q22): a menu of the named colours, the one in use shown.</summary>
    private Button BuildColourButton()
    {
        var swatch = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
        swatch.UseBrush(Border.BorderBrushProperty, Appearance.ControlBorder);
        PathIcon standard = Ui.Icon(FluentIcons.Color);
        var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var button = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { standard, swatch, name, Ui.Icon(FluentIcons.ChevronDown, 12) } },
            Tag = new CommandInfo("Comment colour", FluentIcons.Color, "The colour of new highlights, underlines, strikethroughs, notes and drawings"),
        };
        button.Classes.Add("command");
        ToolTip.SetTip(button, "The colour of new highlights, underlines, strikethroughs, notes and drawings");

        void Show()
        {
            AnnotationColor? c = _commentColour.Swatch;
            standard.IsVisible = c is null;
            swatch.IsVisible = c is not null;
            if (c is AnnotationColor colour)
            {
                swatch.Background = new SolidColorBrush(Color.FromRgb((byte)(colour.R * 255), (byte)(colour.G * 255), (byte)(colour.B * 255)));
            }

            name.Text = _commentColour.Name;
            AutomationProperties.SetName(button, $"Comment colour, {_commentColour.Name}");
        }

        var items = new List<MenuItem>();
        foreach (CommentColour colour in CommentColour.All)
        {
            var item = new MenuItem { Header = colour.Name, ToggleType = MenuItemToggleType.Radio, GroupName = "CommentColour" };
            if (colour.Swatch is AnnotationColor c)
            {
                item.Icon = new Border
                {
                    Width = 14,
                    Height = 14,
                    CornerRadius = new CornerRadius(3),
                    BorderThickness = new Thickness(1),
                    Background = new SolidColorBrush(Color.FromRgb((byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255))),
                }.UseBrush(Border.BorderBrushProperty, Appearance.ControlBorder);
            }

            item.Click += (_, _) =>
            {
                _commentColour = colour;
                Show();
            };
            items.Add(item);
        }

        var menu = new MenuFlyout { ItemsSource = items };
        menu.Opening += (_, _) =>
        {
            for (int i = 0; i < items.Count; i++)
            {
                items[i].IsChecked = CommentColour.All[i] == _commentColour;
            }
        };
        button.Flyout = menu;
        Show();
        return button;
    }

    /// <summary>View, Page Layout as a button (Q40): one page, two, or two after a cover.</summary>
    private Button BuildLayoutButton()
    {
        (string Header, PageArrangement Arrangement)[] choices =
        [
            ("One Page", PageArrangement.OnePage),
            ("Two Pages", PageArrangement.TwoPages),
            ("Two Pages with Cover", PageArrangement.TwoPagesWithCover),
        ];
        var items = choices.Select(c =>
        {
            var item = new MenuItem { Header = c.Header, ToggleType = MenuItemToggleType.Radio, GroupName = "LayoutButton" };
            item.Click += (_, _) => SetArrangement(c.Arrangement);
            return item;
        }).ToList();
        var menu = new MenuFlyout { ItemsSource = items };
        menu.Opening += (_, _) =>
        {
            for (int i = 0; i < items.Count; i++)
            {
                items[i].IsChecked = _view.Arrangement == choices[i].Arrangement;
            }
        };

        Button button = new Button { Flyout = menu }.WithIcon("Page Layout", FluentIcons.LayoutColumnTwo, "Show one page at a time, two side by side, or two after a cover page");
        Ui.ShowLabel(button, false);
        _editButtons.Add(button);
        return button;
    }

    private void SetArrangement(PageArrangement arrangement)
    {
        _view.Arrangement = arrangement;
        ShowBriefly(arrangement switch
        {
            PageArrangement.TwoPages => "Showing two pages side by side.",
            PageArrangement.TwoPagesWithCover => "Showing two pages side by side, the first page alone as a cover.",
            _ => "Showing one page at a time.",
        });
    }

    /// <summary>The rail at the left: a button for each panel, which shows it, or hides it if it is showing.</summary>
    private Control BuildRail()
    {
        (string Name, string Icon, int Index)[] panels =
        [
            ("Pages", FluentIcons.DocumentOnePageMultiple, 0),
            ("Outline", FluentIcons.TextBulletListTree, 1),
            ("Comments", FluentIcons.CommentMultiple, CommentsTab),
            ("Attachments", FluentIcons.Attach, AttachmentsTab),
            ("Signatures", FluentIcons.Signature, SignaturesTab),
            ("Form", FluentIcons.Textbox, FormTab),
            ("Search Results", FluentIcons.Search, ResultsTab),
        ];
        var stack = new StackPanel { Spacing = 4, Margin = new Thickness(4, 8) };
        AutomationProperties.SetName(stack, "Panels");
        foreach (var (name, icon, index) in panels)
        {
            ToggleButton button = new ToggleButton { Width = 40, Height = 40, HorizontalContentAlignment = HorizontalAlignment.Center }
                .WithIcon(name, icon, $"Show or hide {name.ToLowerInvariant()}");
            Ui.ShowLabel(button, false);
            button.Click += (_, _) => TogglePanel(index);
            _railButtons.Add((button, index));
            stack.Children.Add(button);
        }

        var rail = new Border { Child = stack, BorderThickness = new Thickness(0, 0, 1, 0) };
        rail.UseBrush(Border.BackgroundProperty, Appearance.Surface);
        rail.UseBrush(Border.BorderBrushProperty, Appearance.Stroke);
        return rail;
    }

    /// <summary>The panel area: a header with the panel's name and a close button, over the panel.</summary>
    private Control BuildPanelHost()
    {
        _panelTitle = new TextBlock { FontWeight = FontWeight.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetHeadingLevel(_panelTitle, 2);
        Button close = new Button().WithIcon("Close panel", FluentIcons.Dismiss, "Close the panel", iconSize: 14);
        Ui.ShowLabel(close, false);
        close.Click += (_, _) =>
        {
            _sidebar.IsVisible = false;
            OnSidebarChanged();
        };
        var header = new DockPanel { Margin = new Thickness(12, 4, 4, 0) };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(_panelTitle);

        _sidebar.Classes.Add("panels");
        var host = new DockPanel { Width = 280 };
        DockPanel.SetDock(header, Dock.Top);
        host.Children.Add(header);
        host.Children.Add(_sidebar);
        var border = new Border { Child = host, BorderThickness = new Thickness(0, 0, 1, 0) };
        border.UseBrush(Border.BackgroundProperty, Appearance.Surface);
        border.UseBrush(Border.BorderBrushProperty, Appearance.Stroke);
        border.Bind(IsVisibleProperty, _sidebar.GetObservable(IsVisibleProperty));
        return border;
    }

    private void TogglePanel(int index)
    {
        if (_sidebar.IsVisible && _sidebar.SelectedIndex == index)
        {
            _sidebar.IsVisible = false;
        }
        else
        {
            bool wasHidden = !_sidebar.IsVisible;
            _sidebar.SelectedIndex = index;
            _sidebar.IsVisible = true;
            if (wasHidden && index == 0 && _view.Session is not null)
            {
                _pages.Select([_view.CurrentPage]);
            }
        }

        OnSidebarChanged();
    }

    /// <summary>Shows a panel, whether or not it was showing.</summary>
    private void ShowPanel(int index)
    {
        _sidebar.SelectedIndex = index;
        _sidebar.IsVisible = true;
        OnSidebarChanged();
    }

    /// <summary>
    /// Fills the Attachments or Signatures panel for this document, if it is showing and was filled for
    /// another; called when the panel or the document shown changes (Q53).
    /// </summary>
    private void RefreshDocumentPanels(DocumentSession? session)
    {
        if (_sidebar.IsVisible && _sidebar.SelectedIndex == AttachmentsTab && _attachmentsFor != session)
        {
            _ = LoadAttachmentsPanelAsync(session);
        }

        if (_sidebar.IsVisible && _sidebar.SelectedIndex == SignaturesTab && _signaturesFor != session)
        {
            _ = LoadSignaturesPanelAsync(session);
        }

        if (_sidebar.IsVisible && _sidebar.SelectedIndex == ResultsTab)
        {
            _ = RefreshSearchResultsAsync();
        }

        // The form is read for every document shown, panel or not: the page tints its fields (Q59).
        if (_formFor != session)
        {
            _ = LoadFormAsync(session);
        }
    }

    /// <summary>Shows on the rail which panel is open, and names it in the panel's header.</summary>
    private void UpdateRail()
    {
        foreach (var (button, index) in _railButtons)
        {
            button.IsChecked = _sidebar.IsVisible && _sidebar.SelectedIndex == index;
        }

        if (_panelTitle is not null)
        {
            _panelTitle.Text = _sidebar.SelectedIndex switch
            {
                0 => "Pages",
                1 => "Outline",
                CommentsTab => "Comments",
                AttachmentsTab => "Attachments",
                SignaturesTab => "Signatures",
                FormTab => "Form",
                ResultsTab => "Search Results",
                _ => string.Empty,
            };
        }
    }
}
