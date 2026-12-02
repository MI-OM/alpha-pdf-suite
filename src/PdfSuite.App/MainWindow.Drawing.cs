using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// The drawing tools: Rectangle, Ellipse and Freehand (roadmap Milestone 2; decisions for review, Q32;
/// copy rules §5g).
/// - Rectangle and Ellipse go round the selected text, or the line being read, at once, so they work
///   from the keyboard like Highlight. With neither, the tool waits for a drag or a click on the page,
///   or Enter.
/// - Freehand collects strokes until the reader finishes. A drawing in progress is added before
///   anything that reads or leaves the document (<see cref="SettleAsync"/>), so it is never lost.
/// - Changes to the document are made one at a time (<see cref="_versionGate"/>), so a change started
///   while another is being made builds on it instead of replacing it.
/// </summary>
internal sealed partial class MainWindow
{
    /// <summary>The widths offered for lines drawn, in points, with their names (Q45).</summary>
    private static readonly (string Name, double Points)[] LineWidths = [("Thin (1 pt)", 1), ("Medium (2 pt)", 2), ("Thick (4 pt)", 4), ("Heavy (8 pt)", 8)];

    /// <summary>The width of lines drawn, in points: Medium until another is chosen, for this session.</summary>
    private double _lineWidth = 2;

    private double DrawingLineWidth => _lineWidth;

    private readonly SemaphoreSlim _versionGate = new(1, 1);
    private ToggleButton? _drawButton;

    // The stamp the Stamp tool places, chosen with it; or a signature it places instead (Q56).
    private StampKind _stampKind;
    private SignatureChoice? _pendingSignature;

    /// <summary>
    /// Sign… (Q56): draw or type a signature, then click where it goes, as a stamp is placed. Enter
    /// places it at the top left of the page in view; Escape cancels.
    /// </summary>
    private async Task SignAsync()
    {
        if (_view.Session is null)
        {
            return;
        }

        await FinishDrawingAsync();
        if (await SignatureDialog.AskAsync(this, RecentFiles.DefaultDirectory()) is not SignatureChoice signature)
        {
            return;
        }

        _pendingSignature = signature;
        _pendingPicture = null;
        await ChooseToolAsync(DrawTool.Stamp);
    }

    /// <summary>
    /// The edit bar's Draw button: a menu of the tools, pressed while one is chosen. One button rather
    /// than three keeps the edit bar on one line at the window's first size.
    /// </summary>
    private Control BuildDrawingTools()
    {
        MenuItem Tool(string header, DrawTool tool)
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, GroupName = "DrawTool" };
            item.Click += async (_, _) => await ChooseToolAsync(tool);
            return item;
        }

        MenuItem rectangle = Tool("Rectangle", DrawTool.Rectangle), ellipse = Tool("Ellipse", DrawTool.Ellipse), freehand = Tool("Freehand", DrawTool.Freehand);
        MenuItem line = Tool("Line", DrawTool.Line), arrow = Tool("Arrow", DrawTool.Arrow), callout = Tool("Callout…", DrawTool.Callout);
        MenuItem textBox = Tool("Text Box…", DrawTool.TextBox);
        var stamp = new MenuItem { Header = "Stamp", ItemsSource = StampItems() };
        var width = new MenuItem { Header = "Line Width", ItemsSource = LineWidthItems() };
        var finish = new MenuItem { Header = "Finish Drawing" };
        finish.Click += async (_, _) => await FinishDrawingAsync();
        var menu = new MenuFlyout { ItemsSource = new Control[] { rectangle, ellipse, line, arrow, freehand, textBox, callout, stamp, new Separator(), width, new Separator(), finish } };
        menu.Opening += (_, _) =>
        {
            rectangle.IsChecked = _view.Tool == DrawTool.Rectangle;
            ellipse.IsChecked = _view.Tool == DrawTool.Ellipse;
            freehand.IsChecked = _view.Tool == DrawTool.Freehand;
            line.IsChecked = _view.Tool == DrawTool.Line;
            arrow.IsChecked = _view.Tool == DrawTool.Arrow;
            callout.IsChecked = _view.Tool == DrawTool.Callout;
            textBox.IsChecked = _view.Tool == DrawTool.TextBox;
            finish.IsEnabled = _view.Tool != DrawTool.None;
        };

        _drawButton = new ToggleButton { Content = "Draw", Flyout = menu };
        ToolTip.SetTip(_drawButton, "Draw a rectangle or an ellipse round the selected text, the line being read, or on the page; draw freehand; or add a text box or a stamp");

        // Pressed only while a tool is chosen, whatever a click on it did.
        _drawButton.Click += (_, _) => ShowTool();
        _editButtons.Add(_drawButton);
        _view.ToolChanged += ShowTool;
        _view.ToolChanged += OnToolChangedForRedaction;
        _view.Drawn += drawing =>
        {
            if (!TakeRedactionDrawing(drawing) && !TakeCertificateDrawing(drawing) && !TakeFieldDrawing(drawing))
            {
                _ = AddDrawingAsync(drawing);
            }
        };
        return _drawButton;
    }

    // A menu of line widths, the one in use checked. Menus for the Draw button and the Annotate menu
    // each have their own items, so each is kept in step when opened.
    private readonly List<(MenuItem Item, double Points)> _widthItems = [];

    private List<MenuItem> LineWidthItems()
    {
        var items = new List<MenuItem>();
        foreach (var (name, points) in LineWidths)
        {
            var item = new MenuItem { Header = name, ToggleType = MenuItemToggleType.Radio, IsChecked = points == _lineWidth };
            item.Click += (_, _) => ChooseLineWidth(points, name);
            _widthItems.Add((item, points));
            items.Add(item);
        }

        return items;
    }

    private void ChooseLineWidth(double points, string name)
    {
        _lineWidth = points;
        foreach (var (item, itemPoints) in _widthItems)
        {
            item.IsChecked = itemPoints == points;
        }

        ShowBriefly($"Lines will be drawn {name.ToLowerInvariant()}.");
    }

    /// <summary>A menu item for each stamp; choosing one waits for its place on the page.</summary>
    private List<MenuItem> StampItems() => [.. Stamps.All.Select(kind =>
    {
        var item = new MenuItem { Header = Stamps.Title(kind) };
        item.Click += async (_, _) => await ChooseStampAsync(kind);
        return item;
    })];

    private async Task ChooseStampAsync(StampKind kind)
    {
        // Another stamp chosen while one waits replaces it, rather than ending the tool.
        if (_view.Tool == DrawTool.Stamp)
        {
            await FinishDrawingAsync();
        }

        _stampKind = kind;
        _pendingSignature = null;
        _pendingPicture = null;
        await ChooseToolAsync(DrawTool.Stamp);
    }

    private void ShowTool()
    {
        if (_drawButton is not null)
        {
            _drawButton.IsChecked = _view.Tool != DrawTool.None;
        }
    }

    /// <summary>Chooses a drawing tool; choosing the one already chosen finishes with it.</summary>
    private async Task ChooseToolAsync(DrawTool tool)
    {
        bool again = _view.Tool == tool;
        await FinishDrawingAsync();
        ShowTool();
        if (again || _view.Session is null)
        {
            return;
        }

        if (tool is DrawTool.Rectangle or DrawTool.Ellipse)
        {
            AnnotationKind kind = tool == DrawTool.Ellipse ? AnnotationKind.Ellipse : AnnotationKind.Rectangle;
            IReadOnlyList<(int Page, IReadOnlyList<PageRect> Lines)> targets = await _view.GetMarkupTargetsAsync();
            if (targets.Count > 0)
            {
                await AddDrawingAsync(Around(targets[0].Page, targets[0].Lines, kind));
                return;
            }
        }

        AnnotationKind drawn = tool switch
        {
            DrawTool.Rectangle => AnnotationKind.Rectangle,
            DrawTool.Ellipse => AnnotationKind.Ellipse,
            DrawTool.TextBox or DrawTool.Callout => AnnotationKind.TextBox,
            DrawTool.Stamp => AnnotationKind.Stamp,
            DrawTool.Line or DrawTool.Arrow => AnnotationKind.Line,
            _ => AnnotationKind.Drawing,
        };
        AnnotationColor toolColour = tool != DrawTool.Stamp ? _commentColour.For(drawn) : _pendingSignature is not null || _pendingPicture is not null ? AddSignature.Ink : Stamps.Color(_stampKind);
        _view.StartTool(tool, toolColour, DrawingLineWidth);
        ShowTool();
        ShowBriefly(tool switch
        {
            DrawTool.Rectangle => "Drag on the page to draw a rectangle, or click to place one. Enter places one at the top left of the page in view. Escape cancels.",
            DrawTool.Ellipse => "Drag on the page to draw an ellipse, or click to place one. Enter places one at the top left of the page in view. Escape cancels.",
            DrawTool.TextBox => "Click where the text box goes, or drag to set its width. Enter places it at the top left of the page in view. Escape cancels.",
            DrawTool.Line => "Drag from where the line starts to where it ends, or click to place one 2 inches long. Enter places one at the top left of the page in view. Escape cancels.",
            DrawTool.Arrow => "Drag from where the arrow starts to what it points at, or click to place one 2 inches long. Enter places one at the top left of the page in view. Escape cancels.",
            DrawTool.Callout => "Press on what the callout points at and drag to where its text goes, or click to place it. Enter places one at the top left of the page in view. Escape cancels.",
            DrawTool.Stamp when _pendingSignature is not null => "Click where your signature goes. Enter places it at the top left of the page in view. Escape cancels.",
            DrawTool.Stamp when _pendingPicture is not null => "Click where the picture goes. Enter places it at the top left of the page in view. Escape cancels.",
            DrawTool.Stamp => $"Click where the {Stamps.Title(_stampKind)} stamp goes. Enter places it at the top left of the page in view. Escape cancels.",
            _ => "Draw on the page. Press Enter, or choose Freehand again, to add the drawing.",
        });

        // Enter and Escape reach the tool from here.
        _view.Focus();
    }

    // A shape round lines of text, with room for its line on each side.
    private Drawing Around(int page, IReadOnlyList<PageRect> lines, AnnotationKind kind)
    {
        // An ellipse touches its box only at the middle of each side, so it needs more room.
        double pad = kind == AnnotationKind.Ellipse ? 0.21 : 0;
        double left = lines.Min(r => r.Left), top = lines.Min(r => r.Top), right = lines.Max(r => r.Right), bottom = lines.Max(r => r.Bottom);
        double padX = ((right - left) * pad) + DrawingLineWidth + 2, padY = ((bottom - top) * pad) + DrawingLineWidth + 2;
        PageSize size = _view.Session!.PageSizes[page];
        var bounds = new PageRect(Math.Max(0, left - padX), Math.Max(0, top - padY), Math.Min(size.Width, right + padX), Math.Min(size.Height, bottom + padY));
        return new Drawing(page, kind, bounds, [], _commentColour.For(kind), DrawingLineWidth);
    }

    /// <summary>
    /// Adds a rectangle, an ellipse, a freehand drawing or a text box to the document, as a new version
    /// with Undo. A text box's text is asked for first; its place stays shown meanwhile.
    /// </summary>
    private async Task AddDrawingAsync(Drawing drawing)
    {
        try
        {
            AnnotationEdit edit;
            if (drawing.Kind == AnnotationKind.TextBox)
            {
                PagePoint? pointer = drawing.Strokes is [[var spot]] ? spot : null;
                string heading = pointer is null ? "Add Text Box" : "Add Callout";
                if (await AskTextBoxTextAsync(heading, heading) is not string text)
                {
                    return;
                }

                edit = new AddTextBox(drawing.Page, drawing.Bounds, text, drawing.Color, Author: _preferences.AuthorName, Pointer: pointer);
            }
            else if (drawing.Kind == AnnotationKind.Stamp && _pendingSignature is SignatureChoice signature)
            {
                _pendingSignature = null;
                _view.ChooseNewest(drawing.Page);
                await ApplyAnnotationsAsync(
                    [new AddSignature(drawing.Page, drawing.Bounds.Left, drawing.Bounds.Top, AddSignature.DefaultWidth, signature.Strokes, signature.Text, _preferences.AuthorName, signature.Picture)],
                    $"Signed page {drawing.Page + 1}. Drag the signature to move it, or its handles to resize it; Delete removes it. {Shortcuts.Label("Z")} undoes it.", finishDrawing: false);
                return;
            }
            else if (drawing.Kind == AnnotationKind.Stamp && _pendingPicture is PlacedPicture picture)
            {
                // At 150 pixels an inch, but no wider than six tenths of the page (Q78).
                _pendingPicture = null;
                _view.ChooseNewest(drawing.Page);
                double width = Math.Max(AddPicture.MinWidth, Math.Min(picture.Width * 72.0 / 150, _view.Session!.PageSizes[drawing.Page].Width * 0.6));
                await ApplyAnnotationsAsync(
                    [new AddPicture(drawing.Page, drawing.Bounds.Left, drawing.Bounds.Top, width, picture, _preferences.AuthorName)],
                    $"Added the picture on page {drawing.Page + 1}. Drag it to move it, or its handles to resize it; Delete removes it. {Shortcuts.Label("Z")} undoes it.", finishDrawing: false);
                return;
            }
            else if (drawing.Kind == AnnotationKind.Stamp)
            {
                StampKind kind = _stampKind;
                _view.ChooseNewest(drawing.Page);
                await ApplyAnnotationsAsync([new AddStamp(drawing.Page, kind, drawing.Bounds.Left, drawing.Bounds.Top, _preferences.AuthorName)],
                    $"Added the {Stamps.Title(kind)} stamp on page {drawing.Page + 1}; Delete removes it. {Shortcuts.Label("Z")} undoes it.", finishDrawing: false);
                return;
            }
            else if (drawing.Kind == AnnotationKind.Line && drawing.Strokes is [[var from, var to]])
            {
                edit = new AddLine(drawing.Page, from, to, drawing.Color, drawing.Width, drawing.Arrow, Author: _preferences.AuthorName);
            }
            else
            {
                edit = drawing.Kind == AnnotationKind.Drawing
                    ? new AddInk(drawing.Page, drawing.Strokes, drawing.Color, drawing.Width, Author: _preferences.AuthorName)
                    : new AddShape(drawing.Page, drawing.Kind, drawing.Bounds, drawing.Color, drawing.Width, Author: _preferences.AuthorName);
            }

            string what = drawing.Kind switch
            {
                AnnotationKind.Rectangle => "a rectangle",
                AnnotationKind.Ellipse => "an ellipse",
                AnnotationKind.TextBox => drawing.Strokes.Count > 0 ? "a callout" : "a text box",
                AnnotationKind.Line => drawing.Arrow ? "an arrow" : "a line",
                _ => "a drawing",
            };
            await ApplyAnnotationsAsync([edit], $"Added {what} on page {drawing.Page + 1}. {Shortcuts.Label("Z")} undoes it.", finishDrawing: false);
        }
        finally
        {
            _view.ReleaseDrawing(drawing);
        }
    }

    /// <summary>Asks for a text box's text, refusing characters its font cannot draw (Q33). Null if cancelled.</summary>
    private Task<string?> AskTextBoxTextAsync(string heading, string confirm, string initial = "") =>
        CommentDialog.AskAsync(this, heading, confirm, initial, label: "Text",
            hint: "Press Enter for a new line. The text box shows this text on the page, and anyone you share the document with can read it.",
            problem: TextBoxProblem);

    /// <summary>Why a text box cannot show this text, or null if it can.</summary>
    internal static string? TextBoxProblem(string text)
    {
        IReadOnlyList<string> missing = TextBoxFont.Unsupported(text);
        if (missing.Count == 0)
        {
            return null;
        }

        string shown = string.Join(" ", missing.Take(10).Select(c => c.Length == 1 && char.IsControl(c[0]) ? $"U+{(int)c[0]:X4}" : c));
        return $"A text box can show the letters of Western European languages only, for now. Remove: {shown}{(missing.Count > 10 ? " …" : string.Empty)}. A note (Add Note…) can hold any text.";
    }

    /// <summary>Ends the drawing tool, adding a freehand drawing in progress.</summary>
    private async Task FinishDrawingAsync()
    {
        if (_view.Tool != DrawTool.None && _view.FinishTool() is Drawing drawing)
        {
            await AddDrawingAsync(drawing);
        }
    }

    /// <summary>
    /// Before anything that reads the document shown or leaves it (saving, printing, exporting,
    /// another document): adds a drawing in progress, and waits for changes still being made.
    /// </summary>
    private async Task SettleAsync()
    {
        await FinishDrawingAsync();
        await _versionGate.WaitAsync();
        _versionGate.Release();
    }
}
