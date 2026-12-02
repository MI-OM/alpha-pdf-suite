using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Full screen, for presenting and reading (decisions for review, Q41): View, Full Screen or F11. The
/// window fills the screen; menus, toolbars, tabs, notices, the sidebar and the status bar are hidden;
/// one page fits the screen. Right, Down, Space and Page Down go to the next page; Left, Up, Backspace
/// and Page Up to the previous; Home and End to the first and last. Escape or F11 leaves, and
/// everything comes back as it was, at the page reached. A panel at the top says how to leave, with a
/// Leave Full Screen button for touch and mouse, and screen readers announce it; it shows on entering
/// and whenever the pointer comes to the top edge.
/// </summary>
internal sealed partial class MainWindow
{
    private Control[] _chrome = [];
    private bool _fullScreen;
    private (WindowState State, PageArrangement Arrangement, double Zoom, ZoomMode Mode, bool[] Visible) _beforeFullScreen;
    private readonly Border _fullScreenHint = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x20, 0x20, 0x20)),
        Padding = new Thickness(16, 8),
        CornerRadius = new CornerRadius(4),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 16, 0, 0),
        IsVisible = false,
    };

    private DispatcherTimer? _hintTimer;

    private void InstallFullScreenKeys()
    {
        var text = new TextBlock
        {
            Text = "Full screen. Press Esc to leave; arrow keys go from page to page.",
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        // Light on the dark panel, for contrast (WCAG 1.4.3).
        var leave = new Button { Content = "Leave Full Screen", Margin = new Thickness(16, 0, 0, 0), Background = Brushes.White, Foreground = Brushes.Black };
        leave.Click += (_, _) => LeaveFullScreen();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(text);
        row.Children.Add(leave);
        _fullScreenHint.Child = row;
        AddHandler(KeyDownEvent, OnFullScreenKeys, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_fullScreen && e.GetPosition(this).Y < 48)
            {
                ShowHint();
            }
        }, RoutingStrategies.Tunnel);
    }

    // The panel shows for a few seconds, longer while the pointer stays at the top.
    private void ShowHint()
    {
        _fullScreenHint.IsVisible = true;
        _hintTimer?.Stop();
        _hintTimer = new DispatcherTimer(TimeSpan.FromSeconds(4), DispatcherPriority.Background, (_, _) =>
        {
            if (!_fullScreenHint.IsPointerOver)
            {
                _fullScreenHint.IsVisible = false;
                _hintTimer?.Stop();
            }
        });
        _hintTimer.Start();
    }

    private void ToggleFullScreen()
    {
        if (_fullScreen)
        {
            LeaveFullScreen();
        }
        else if (_view.Session is not null)
        {
            EnterFullScreen();
        }
    }

    private void EnterFullScreen()
    {
        int page = _view.CurrentPage;
        _beforeFullScreen = (WindowState, _view.Arrangement, _view.Zoom, _view.ZoomMode, [.. _chrome.Select(c => c.IsVisible)]);
        _fullScreen = true;
        foreach (Control control in _chrome)
        {
            control.IsVisible = false;
        }

        WindowState = WindowState.FullScreen;
        _scrollBars.Enabled = false;
        _view.Arrangement = PageArrangement.OnePage;

        // After the window has its full-screen size, one page fits it.
        Dispatcher.UIThread.Post(() =>
        {
            if (_fullScreen)
            {
                _view.ScrollToPage(page);
                _view.FitPage();
                _view.Focus();
            }
        }, DispatcherPriority.Background);

        ShowHint();
    }

    private void LeaveFullScreen()
    {
        if (!_fullScreen)
        {
            return;
        }

        int page = _view.CurrentPage;
        var (state, arrangement, zoom, mode, visible) = _beforeFullScreen;
        _fullScreen = false;
        _hintTimer?.Stop();
        _fullScreenHint.IsVisible = false;
        for (int i = 0; i < _chrome.Length && i < visible.Length; i++)
        {
            _chrome[i].IsVisible = visible[i];
        }

        WindowState = state == WindowState.FullScreen ? WindowState.Normal : state;
        _scrollBars.Enabled = true;
        _view.Arrangement = arrangement;
        Dispatcher.UIThread.Post(() =>
        {
            _view.ScrollToPage(page);
            switch (mode)
            {
                case ZoomMode.FitWidth:
                    _view.FitWidth();
                    break;
                case ZoomMode.FitPage:
                    _view.FitPage();
                    break;
                default:
                    _view.SetZoom(zoom);
                    _view.ScrollToPage(page);
                    break;
            }

            _view.Focus();
            ShowBriefly($"Left full screen at page {page + 1}.");
        }, DispatcherPriority.Background);
    }

    // F11 anywhere; in full screen, the keys that go from page to page, caught before the page's own.
    private void OnFullScreenKeys(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (e.Key == Key.F11)
        {
            e.Handled = true;
            ToggleFullScreen();
            return;
        }

        if (!_fullScreen || _view.PageCount == 0)
        {
            return;
        }

        int page = _view.CurrentPage, last = _view.PageCount - 1;
        int? target = e.Key switch
        {
            Key.Escape => -1,
            Key.Right or Key.Down or Key.Space or Key.PageDown => Math.Min(page + 1, last),
            Key.Left or Key.Up or Key.Back or Key.PageUp => Math.Max(page - 1, 0),
            Key.Home => 0,
            Key.End => last,
            _ => null,
        };
        if (target is not int to)
        {
            return;
        }

        e.Handled = true;
        if (to < 0)
        {
            LeaveFullScreen();
        }
        else
        {
            _view.ScrollToPage(to);
        }
    }
}
