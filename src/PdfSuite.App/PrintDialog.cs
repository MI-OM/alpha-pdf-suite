using System.Globalization;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// fiypdf's Print window (decisions for review, Q55): the printer, copies, pages, orientation and size,
/// with a preview of each sheet as it will print, drawn with the same placement the printer uses.
/// Printer Properties… opens the printer's own settings. It replaces Windows' Print dialog, which
/// shows no preview for apps that print as fiypdf does. Returns the print job, or null if cancelled.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class PrintDialog : Window
{
    // Kept while fiypdf runs, so the next print starts where the last one left off.
    private static string? s_printer;
    private static byte[]? s_settings;
    private static PrintScaling s_scaling = PrintScaling.ShrinkOversized;
    private static PrintOrientation s_orientation = PrintOrientation.Automatic;

    private static readonly (string Name, PrintScaling Scaling)[] Sizes =
    [
        ("Actual size, shrinking pages too large", PrintScaling.ShrinkOversized),
        ("Fit to the paper", PrintScaling.Fit),
        ("Actual size", PrintScaling.ActualSize),
    ];

    private readonly DocumentSession _session;
    private readonly int _currentPage;
    private readonly string _title;
    private readonly ComboBox _printer;
    private readonly NumericUpDown _copies;
    private readonly CheckBox _collate;
    private readonly RadioButton _all;
    private readonly RadioButton _current;
    private readonly RadioButton _range;
    private readonly TextBox _rangeText;
    private readonly TextBlock _rangeError;
    private readonly ComboBox _orientation;
    private readonly ComboBox _size;
    private readonly Border _previewArea;
    private readonly Border _sheet;
    private readonly Canvas _paper;
    private readonly Image _page;
    private readonly TextBlock _sheetText;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Button _print;
    private readonly Dictionary<(int Page, int Width), WriteableBitmap> _images = [];

    private byte[] _settings = [];
    private PrintSheet _sheetSize = PrintSheet.Letter;
    private int _sheetIndex;
    private int _previewVersion;

    private PrintDialog(DocumentSession session, int currentPage, string title, IReadOnlyList<string> printers)
    {
        _session = session;
        _currentPage = Math.Clamp(currentPage, 0, session.PageSizes.Count - 1);
        _title = title;
        Title = "Print";
        Width = 900;
        Height = 640;
        MinWidth = 720;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        int count = session.PageSizes.Count;

        var settings = new StackPanel { Spacing = 6, Margin = new Thickness(20, 16, 12, 16) };
        var heading = new TextBlock { Text = "Print", FontSize = 20, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetHeadingLevel(heading, 1);
        settings.Children.Add(heading);

        _printer = new ComboBox { ItemsSource = printers, HorizontalAlignment = HorizontalAlignment.Stretch };
        Labelled(settings, "Printer", _printer);
        var properties = new Button { Content = "Printer Properties…", Padding = new Thickness(0, 2), Margin = new Thickness(0, 0, 0, 6) };
        properties.Classes.Add("command");
        properties.UseBrush(Button.ForegroundProperty, Appearance.Accent);
        ToolTip.SetTip(properties, "The printer's own settings: paper, quality, colour, both sides and more");
        properties.Click += (_, _) => EditPrinterSettings();
        settings.Children.Add(properties);

        _copies = new NumericUpDown { Minimum = 1, Maximum = 999, Value = 1, Increment = 1, FormatString = "0", HorizontalAlignment = HorizontalAlignment.Stretch };
        Labelled(settings, "Copies", _copies);
        _collate = new CheckBox { Content = "Collate", IsChecked = true, IsVisible = false };
        ToolTip.SetTip(_collate, "Print each copy whole before the next, rather than each page's copies together");
        _copies.ValueChanged += (_, _) => _collate.IsVisible = (_copies.Value ?? 1) > 1;
        settings.Children.Add(_collate);

        var pagesLabel = new TextBlock { Text = "Pages", Margin = new Thickness(0, 6, 0, 0) };
        settings.Children.Add(pagesLabel);
        _all = new RadioButton { Content = string.Create(CultureInfo.CurrentCulture, $"All {count:N0} pages"), GroupName = "Pages", IsChecked = true };
        _current = new RadioButton { Content = string.Create(CultureInfo.CurrentCulture, $"Current page ({_currentPage + 1:N0})"), GroupName = "Pages" };
        _range = new RadioButton { Content = "Pages", GroupName = "Pages" };
        _rangeText = new TextBox { PlaceholderText = "For example 1–3, 5", Margin = new Thickness(28, 0, 0, 0) };
        AutomationProperties.SetName(_rangeText, "Pages to print");
        _rangeError = new TextBlock { Text = string.Create(CultureInfo.CurrentCulture, $"Type pages from 1 to {count:N0}, such as 1–3, 5."), TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false, Margin = new Thickness(28, 0, 0, 0) };
        _rangeError.UseBrush(TextBlock.ForegroundProperty, Appearance.Error);
        AutomationProperties.SetLiveSetting(_rangeError, AutomationLiveSetting.Polite);
        foreach (Control control in new Control[] { _all, _current, _range, _rangeText, _rangeError })
        {
            settings.Children.Add(control);
        }

        _orientation = new ComboBox { ItemsSource = new[] { "Automatic", "Portrait", "Landscape" }, SelectedIndex = (int)s_orientation, HorizontalAlignment = HorizontalAlignment.Stretch };
        ToolTip.SetTip(_orientation, "Automatic turns each page to suit the paper");
        Labelled(settings, "Orientation", _orientation);
        _size = new ComboBox { ItemsSource = Sizes.Select(s => s.Name).ToArray(), SelectedIndex = Array.FindIndex(Sizes, s => s.Scaling == s_scaling), HorizontalAlignment = HorizontalAlignment.Stretch };
        Labelled(settings, "Size", _size);

        // The preview: the sheet, white, with the page drawn where it will print, clipped at the paper's edge.
        _page = new Image { Stretch = Stretch.Fill, RenderTransformOrigin = RelativePoint.Center };
        _paper = new Canvas { ClipToBounds = true, Children = { _page } };
        _sheet = new Border
        {
            Background = Brushes.White,
            Child = _paper,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 2, Blur = 10, Color = Color.FromArgb(0x40, 0, 0, 0) }),
        };
        _previewArea = new Border { Child = _sheet, Padding = new Thickness(24), ClipToBounds = true };
        _previewArea.UseBrush(Border.BackgroundProperty, Appearance.Canvas);
        _previewArea.SizeChanged += (_, _) => _ = UpdatePreviewAsync();

        _previous = new Button().WithIcon("Previous sheet", FluentIcons.ChevronLeft, "The previous sheet");
        Ui.ShowLabel(_previous, false);
        _previous.Click += (_, _) => ShowSheet(_sheetIndex - 1);
        _next = new Button().WithIcon("Next sheet", FluentIcons.ChevronRight, "The next sheet");
        Ui.ShowLabel(_next, false);
        _next.Click += (_, _) => ShowSheet(_sheetIndex + 1);
        _sheetText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0), MinWidth = 160, TextAlignment = TextAlignment.Center };
        AutomationProperties.SetLiveSetting(_sheetText, AutomationLiveSetting.Polite);
        var navigation = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8), Children = { _previous, _sheetText, _next } };
        var preview = new DockPanel();
        DockPanel.SetDock(navigation, Dock.Bottom);
        preview.Children.Add(navigation);
        preview.Children.Add(_previewArea);

        _print = new Button { Content = "Print", IsDefault = true, Classes = { "accent" }, MinWidth = 96 };
        _print.Click += (_, _) => Finish();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 96, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 12), Children = { _print, cancel } };

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("320,*"), RowDefinitions = new RowDefinitions("*,Auto") };
        var settingsScroll = new ScrollViewer { Content = settings };
        Grid.SetColumn(preview, 1);
        Grid.SetRow(buttons, 1);
        Grid.SetColumnSpan(buttons, 2);
        layout.Children.Add(settingsScroll);
        layout.Children.Add(preview);
        layout.Children.Add(buttons);
        Content = layout;

        _printer.SelectionChanged += (_, _) => ChoosePrinter();
        _orientation.SelectionChanged += (_, _) => RefreshSheet();
        _size.SelectionChanged += (_, _) => _ = UpdatePreviewAsync();
        foreach (RadioButton choice in new[] { _all, _current, _range })
        {
            choice.IsCheckedChanged += (_, _) => ShowSheet(0);
        }

        _rangeText.TextChanged += (_, _) =>
        {
            _range.IsChecked = true;
            ShowSheet(0);
        };

        int chosen = s_printer is not null && printers.Contains(s_printer) ? printers.ToList().IndexOf(s_printer) : 0;
        _printer.SelectedIndex = printers.Count > 0 ? chosen : -1;
        if (printers.Count == 0)
        {
            _print.IsEnabled = false;
            properties.IsEnabled = false;
            _sheetText.Text = "No printer is installed. Add one in Windows Settings, Bluetooth & devices, Printers & scanners.";
        }

        Opened += (_, _) => _printer.Focus();
    }

    /// <summary>Shows the Print window for a document; the job, or null if cancelled.</summary>
    public static Task<PrintJob?> AskAsync(Window owner, DocumentSession session, int currentPage, string title) =>
        new PrintDialog(session, currentPage, title, WindowsPrinters.Names()).ShowDialog<PrintJob?>(owner);

    private PrintScaling Scaling => Sizes[Math.Clamp(_size.SelectedIndex, 0, Sizes.Length - 1)].Scaling;

    private PrintOrientation PaperOrientation => (PrintOrientation)Math.Clamp(_orientation.SelectedIndex, 0, 2);

    private string? Printer => _printer.SelectedItem as string;

    private static void Labelled(Panel panel, string label, Control control)
    {
        var text = new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) };
        AutomationProperties.SetLabeledBy(control, text);
        AutomationProperties.SetName(control, label);
        panel.Children.Add(text);
        panel.Children.Add(control);
    }

    // The pages chosen, in order; null when the typed range names no real page.
    private IReadOnlyList<int>? Pages()
    {
        int count = _session.PageSizes.Count;
        if (_current.IsChecked == true)
        {
            return [_currentPage];
        }

        if (_range.IsChecked == true)
        {
            return PrintLayout.ParseRange(_rangeText.Text ?? string.Empty, count);
        }

        return [.. Enumerable.Range(0, count)];
    }

    private void ChoosePrinter()
    {
        if (Printer is not string printer)
        {
            return;
        }

        _settings = printer == s_printer && s_settings is not null ? s_settings : WindowsPrinters.DefaultSettings(printer);
        RefreshSheet();
    }

    // The paper and printable area for the printer's settings with this orientation.
    private void RefreshSheet()
    {
        if (Printer is string printer)
        {
            _sheetSize = WindowsPrinters.Sheet(printer, WindowsPrinters.WithChoices(printer, _settings, 1, true, PaperOrientation));
        }

        _ = UpdatePreviewAsync();
    }

    private void EditPrinterSettings()
    {
        if (Printer is not string printer)
        {
            return;
        }

        nint owner = TryGetPlatformHandle()?.Handle ?? 0;
        if (WindowsPrinters.Edit(owner, printer, WindowsPrinters.WithChoices(printer, _settings, 1, true, PaperOrientation)) is byte[] edited)
        {
            // The printer's window may choose the paper's orientation itself; it is then kept.
            _settings = edited;
            _orientation.SelectedIndex = (int)PrintOrientation.Automatic;
            RefreshSheet();
        }
    }

    private void ShowSheet(int index)
    {
        _sheetIndex = index;
        _ = UpdatePreviewAsync();
    }

    private async Task UpdatePreviewAsync()
    {
        int version = ++_previewVersion;
        IReadOnlyList<int>? pages = Pages();
        _rangeError.IsVisible = pages is null;
        _print.IsEnabled = pages is not null && Printer is not null;
        if (pages is null || Printer is null)
        {
            _sheet.IsVisible = false;
            _previous.IsEnabled = _next.IsEnabled = false;
            if (Printer is not null)
            {
                _sheetText.Text = "Choose the pages to print.";
            }

            return;
        }

        _sheetIndex = Math.Clamp(_sheetIndex, 0, pages.Count - 1);
        int page = pages[_sheetIndex];
        _previous.IsEnabled = _sheetIndex > 0;
        _next.IsEnabled = _sheetIndex < pages.Count - 1;
        _sheetText.Text = string.Create(CultureInfo.CurrentCulture, $"Sheet {_sheetIndex + 1:N0} of {pages.Count:N0} · page {page + 1:N0}");

        // The sheet as large as the area allows, the page placed on it as the printer will place it.
        Size area = _previewArea.Bounds.Size;
        double scale = Math.Min((area.Width - 48) / _sheetSize.PaperWidth, (area.Height - 48) / _sheetSize.PaperHeight);
        if (scale <= 0 || !double.IsFinite(scale))
        {
            return;
        }

        PageSize size = _session.PageSizes[page];
        PrintPlacement place = PrintLayout.Place(size, _sheetSize, Scaling, PaperOrientation == PrintOrientation.Automatic);
        _sheet.IsVisible = true;
        _sheet.Width = _paper.Width = _sheetSize.PaperWidth * scale;
        _sheet.Height = _paper.Height = _sheetSize.PaperHeight * scale;
        double pageScale = scale * place.Width / (place.Rotate ? size.Height : size.Width);
        double imageWidth = size.Width * pageScale, imageHeight = size.Height * pageScale;
        _page.Width = imageWidth;
        _page.Height = imageHeight;
        Canvas.SetLeft(_page, ((place.Left + (place.Width / 2)) * scale) - (imageWidth / 2));
        Canvas.SetTop(_page, ((place.Top + (place.Height / 2)) * scale) - (imageHeight / 2));
        _page.RenderTransform = place.Rotate ? new RotateTransform(90) : null;
        AutomationProperties.SetName(_page, $"Preview of sheet {_sheetIndex + 1} of {pages.Count}: page {page + 1}");

        double pixelsPerPoint = pageScale * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        var (width, height) = size.ToPixels(pixelsPerPoint);
        if (!_images.TryGetValue((page, width), out WriteableBitmap? bitmap))
        {
            _page.Source = null;
            try
            {
                using RenderedTile tile = await _session.RenderTileAsync(page, pixelsPerPoint, new PixelRegion(0, 0, width, height));
                bitmap = TileBitmaps.ToBitmap(tile);
                _images[(page, width)] = bitmap;
            }
            catch (Exception ex) when (ex is WorkerException or WorkerExitedException or OperationCanceledException)
            {
                return;
            }
        }

        if (version == _previewVersion)
        {
            _page.Source = bitmap;
        }
    }

    private void Finish()
    {
        if (Printer is not string printer || Pages() is not IReadOnlyList<int> pages)
        {
            return;
        }

        int copies = (int)(_copies.Value ?? 1);
        byte[] settings = WindowsPrinters.WithChoices(printer, _settings, copies, _collate.IsChecked == true, PaperOrientation);
        s_printer = printer;
        s_settings = _settings;
        s_scaling = Scaling;
        s_orientation = PaperOrientation;
        Close(new PrintJob(printer, settings, pages, _title, Scaling: Scaling, AutoRotate: PaperOrientation == PrintOrientation.Automatic));
    }
}
