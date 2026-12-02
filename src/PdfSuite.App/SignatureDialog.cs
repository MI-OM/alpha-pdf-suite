using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>A signature drawn (its strokes, in the pad's units) or typed (its text).</summary>
internal sealed record SignatureChoice(IReadOnlyList<IReadOnlyList<PagePoint>> Strokes, string Text)
{
    public bool IsEmpty => Strokes.Count == 0 && Text.Trim().Length == 0;
}

/// <summary>
/// Sign (decisions for review, Q56): draw a signature with the mouse, a pen or a finger, or type it,
/// then place it on the page. Typing is there for anyone who cannot draw it (WCAG 2.5.7). The
/// signature can be remembered on this device, in fiypdf's settings folder, and nowhere else. It is
/// not a digital signature, and says so. Returns the signature, or null if cancelled.
/// </summary>
internal sealed class SignatureDialog : Window
{
    private readonly SignaturePad _pad = new();
    private readonly TextBox _name;
    private readonly TextBlock _preview;
    private readonly TabStrip _mode;
    private readonly Control _drawPanel;
    private readonly Control _typePanel;
    private readonly CheckBox _remember;
    private readonly Button _place;

    private SignatureDialog(SignatureChoice? saved)
    {
        Title = "Sign";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var content = new StackPanel { Margin = new Thickness(24), Spacing = 10 };
        var heading = new TextBlock { Text = "Sign", FontSize = 20, FontWeight = FontWeight.SemiBold };
        AutomationProperties.SetHeadingLevel(heading, 1);
        content.Children.Add(heading);
        var note = new TextBlock
        {
            Text = "Draw or type your signature, then click where it goes on the page. This adds a picture of your signature; it is not a digital signature.",
            TextWrapping = TextWrapping.Wrap,
        };
        note.UseBrush(TextBlock.ForegroundProperty, Appearance.TextSecondary);
        content.Children.Add(note);

        _mode = new TabStrip { ItemsSource = new[] { new TabStripItem { Content = "Draw", FontSize = 16 }, new TabStripItem { Content = "Type", FontSize = 16 } } };
        AutomationProperties.SetName(_mode, "How to sign");
        content.Children.Add(_mode);

        // Draw: the pad, and Clear.
        var clear = new Button { Content = "Clear", HorizontalAlignment = HorizontalAlignment.Right };
        clear.Classes.Add("command");
        clear.Click += (_, _) => _pad.Clear();
        _drawPanel = new StackPanel { Spacing = 4, Children = { _pad, clear } };

        // Type: the name, shown as it will look.
        var nameLabel = new TextBlock { Text = "Your name" };
        _name = new TextBox { MaxLength = AddSignature.MaxTextLength, PlaceholderText = "Type your name" };
        AutomationProperties.SetLabeledBy(_name, nameLabel);
        _preview = new TextBlock
        {
            FontFamily = new FontFamily("Times New Roman, Times, serif"),
            FontStyle = FontStyle.Italic,
            FontSize = 40,
            Foreground = new ImmutableSolidColorBrush(Color.FromRgb(0x0D, 0x1A, 0x59)),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var previewBox = new Border { Background = Brushes.White, Height = 90, Padding = new Thickness(16, 8), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Child = _preview };
        previewBox.UseBrush(Border.BorderBrushProperty, Appearance.ControlBorder);
        AutomationProperties.SetAccessibilityView(previewBox, AccessibilityView.Raw);
        _typePanel = new StackPanel { Spacing = 4, IsVisible = false, Children = { nameLabel, _name, previewBox } };
        content.Children.Add(_drawPanel);
        content.Children.Add(_typePanel);

        _remember = new CheckBox { Content = "Remember this signature on this device", IsChecked = saved is not null };
        ToolTip.SetTip(_remember, "Kept only on this computer, in fiypdf's settings folder, for the next time you sign. Untick it to forget it.");
        content.Children.Add(_remember);

        _place = new Button { Content = "Place on Page", IsDefault = true, Classes = { "accent" }, IsEnabled = false };
        _place.Click += (_, _) => Close(Choice());
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(null);
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0), Children = { _place, cancel } });
        Content = content;

        _mode.SelectionChanged += (_, _) =>
        {
            _drawPanel.IsVisible = _mode.SelectedIndex == 0;
            _typePanel.IsVisible = _mode.SelectedIndex == 1;
            Update();
        };
        _pad.Changed += Update;
        _name.TextChanged += (_, _) =>
        {
            _preview.Text = _name.Text;
            Update();
        };

        // A saved signature is shown ready to place.
        if (saved is not null && saved.Strokes.Count > 0)
        {
            _pad.Show(saved.Strokes);
        }
        else if (saved is not null)
        {
            _name.Text = saved.Text;
            _mode.SelectedIndex = 1;
        }

        _mode.SelectedIndex = saved is not null && saved.Strokes.Count == 0 ? 1 : 0;
        Opened += (_, _) => (_mode.SelectedIndex == 1 ? (Control)_name : _mode).Focus();
    }

    /// <summary>Asks for a signature; remembers or forgets it as the person chose. Null if cancelled.</summary>
    public static async Task<SignatureChoice?> AskAsync(Window owner, string settingsFolder)
    {
        string file = Path.Combine(settingsFolder, "signature.json");
        var dialog = new SignatureDialog(Load(file));
        if (await dialog.ShowDialog<SignatureChoice?>(owner) is not SignatureChoice choice || choice.IsEmpty)
        {
            return null;
        }

        if (dialog._remember.IsChecked == true)
        {
            Save(file, choice);
        }
        else
        {
            Forget(file);
        }

        return choice;
    }

    private SignatureChoice Choice() => _mode.SelectedIndex == 0
        ? new SignatureChoice(_pad.Strokes, string.Empty)
        : new SignatureChoice([], (_name.Text ?? string.Empty).Trim());

    private void Update() => _place.IsEnabled = !Choice().IsEmpty && (_mode.SelectedIndex == 0 || TextBoxFont.Unsupported(_name.Text ?? string.Empty).Count == 0);

    private static SignatureChoice? Load(string file)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject json)
            {
                return null;
            }

            string text = json["text"]?.GetValue<string>() ?? string.Empty;
            var strokes = new List<IReadOnlyList<PagePoint>>();
            if (json["strokes"] is JsonArray all)
            {
                foreach (JsonNode? stroke in all.Take(500))
                {
                    if (stroke is JsonArray points)
                    {
                        strokes.Add([.. points.OfType<JsonArray>().Where(p => p.Count == 2).Take(AddInk.MaxPoints)
                            .Select(p => new PagePoint(p[0]!.GetValue<double>(), p[1]!.GetValue<double>()))]);
                    }
                }
            }

            var choice = new SignatureChoice(strokes, text);
            return choice.IsEmpty ? null : choice;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static void Save(string file, SignatureChoice choice)
    {
        var strokes = new JsonArray();
        foreach (IReadOnlyList<PagePoint> stroke in choice.Strokes)
        {
            var points = new JsonArray();
            foreach (PagePoint point in stroke)
            {
                points.Add((JsonNode)new JsonArray(Math.Round(point.X, 1), Math.Round(point.Y, 1)));
            }

            strokes.Add((JsonNode)points);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, new JsonObject { ["text"] = choice.Text, ["strokes"] = strokes }.ToJsonString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not remembered; the signature is still placed.
        }
    }

    private static void Forget(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing to forget, or it cannot be removed now.
        }
    }
}

/// <summary>A white pad to sign on with the mouse, a pen or a finger, with a line to sign along.</summary>
internal sealed class SignaturePad : Control
{
    private static readonly IPen Ink = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0x0D, 0x1A, 0x59)), 2.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static readonly IPen Baseline = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xB8, 0xBC, 0xC2)), 1);
    private readonly List<List<Point>> _strokes = [];
    private List<Point>? _stroke;

    public SignaturePad()
    {
        Height = 170;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Cross);
        AutomationProperties.SetName(this, "Signature pad: draw your signature here with the mouse, a pen or a finger");
    }

    public event Action? Changed;

    /// <summary>The strokes, in the pad's own units.</summary>
    public IReadOnlyList<IReadOnlyList<PagePoint>> Strokes =>
        [.. _strokes.Where(s => s.Count > 0).Select(s => (IReadOnlyList<PagePoint>)[.. s.Select(p => new PagePoint(p.X, p.Y))])];

    public void Clear()
    {
        _strokes.Clear();
        _stroke = null;
        InvalidateVisual();
        Changed?.Invoke();
    }

    /// <summary>Shows a remembered signature, fitted to the pad.</summary>
    public void Show(IReadOnlyList<IReadOnlyList<PagePoint>> strokes)
    {
        _strokes.Clear();
        _strokes.AddRange(strokes.Select(s => s.Select(p => new Point(p.X, p.Y)).ToList()));
        InvalidateVisual();
        Changed?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.DrawRectangle(Brushes.White, Baseline, new RoundedRect(bounds, 6));
        double line = bounds.Height * 0.75;
        context.DrawLine(Baseline, new Point(24, line), new Point(bounds.Width - 24, line));
        if (_strokes.Count == 0)
        {
            var hint = new FormattedText("Sign here", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 13, Baseline.Brush);
            context.DrawText(hint, new Point(24, line + 6));
        }

        foreach (List<Point> stroke in _strokes)
        {
            if (stroke.Count == 1)
            {
                context.DrawEllipse(Ink.Brush, null, stroke[0], 1.5, 1.5);
                continue;
            }

            for (int i = 1; i < stroke.Count; i++)
            {
                context.DrawLine(Ink, stroke[i - 1], stroke[i]);
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _stroke = [e.GetPosition(this)];
        _strokes.Add(_stroke);
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_stroke is not null && _strokes.Sum(s => s.Count) < AddInk.MaxPoints)
        {
            Point at = e.GetPosition(this);
            at = new Point(Math.Clamp(at.X, 0, Bounds.Width), Math.Clamp(at.Y, 0, Bounds.Height));
            if (Math.Abs(at.X - _stroke[^1].X) + Math.Abs(at.Y - _stroke[^1].Y) >= 1)
            {
                _stroke.Add(at);
                InvalidateVisual();
            }
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_stroke is not null)
        {
            _stroke = null;
            e.Pointer.Capture(null);
            Changed?.Invoke();
        }
    }
}
