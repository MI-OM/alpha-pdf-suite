using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Document tabs (roadmap Milestone 2; decisions for review, Q30). Opening a document adds a tab; a
/// document already open is shown rather than opened twice. Each tab keeps its own worker, versions,
/// undo history, zoom and place. Closing a tab, or the window, asks about each document's unsaved
/// changes. Ctrl+Tab and Ctrl+Shift+Tab move between tabs; Ctrl+W and Ctrl+F4 close the one shown.
/// </summary>
internal sealed partial class MainWindow
{
    private readonly List<DocumentTab> _tabs = [];
    private DocumentTab? _activeTab;

    /// <summary>Whether any open document, shown or not, has changes not saved.</summary>
    private bool AnyUnsavedChanges => HasUnsavedChanges || _view.HasPendingDrawing || _tabs.Any(t => t != _activeTab && t.Unsaved);

    private DocumentTab? OpenTabFor(string? path) =>
        path is null ? null : _tabs.FirstOrDefault(t => t.Path is not null && string.Equals(Path.GetFullPath(t.Path), Path.GetFullPath(path), OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    /// <summary>Stores the shown document's state in its tab, before another is shown.</summary>
    private void StashActiveTab()
    {
        if (_activeTab is not DocumentTab tab || _view.Session is not DocumentSession session || _currentData is not byte[] current)
        {
            return;
        }

        tab.Session = session;
        tab.Name = _documentName;
        tab.Path = _documentPath;
        tab.Size = _documentSize;
        tab.CurrentData = current;
        tab.SavedData = _savedData ?? current;
        tab.Undo = [.. _undo];
        tab.Redo = [.. _redo];
        tab.Offset = _view.Offset;
        tab.Zoom = _view.Zoom;
    }

    /// <summary>Adds a tab for a document just opened, and shows it.</summary>
    private void AddTab(DocumentSession session, byte[] data, string name, string? path)
    {
        StashActiveTab();
        var tab = new DocumentTab(session, name, path, data) { Zoom = _view.Zoom };
        _tabs.Add(tab);
        _activeTab = null;
        ShowTab(tab);

        // A new document opens at the zoom chosen in Preferences, at the top of its first page.
        switch (_preferences.DefaultZoom)
        {
            case DefaultZoom.Automatic:
                _view.FitAutomatically();
                break;
            case DefaultZoom.FitWidth:
                _view.FitWidth();
                break;
            case DefaultZoom.FitPage:
                _view.FitPage();
                break;
            default:
                _view.SetZoom(1);
                break;
        }

        _view.ScrollToPage(0);
        _ = LookForActiveContentAsync(tab);
    }

    // What the document holds that never runs or opens here, looked for once it shows (Q36). The
    // notice reappears after dismissal only if something new is found, as after inserting pages.
    private readonly ActiveContentNotice _notice = new();

    private async Task LookForActiveContentAsync(DocumentTab tab)
    {
        if (_view.Session is not DocumentSession session || tab != _activeTab)
        {
            return;
        }

        ActiveContent found;
        try
        {
            found = await session.GetActiveContentAsync();
            tab.Signatures ??= await session.GetSignaturesAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            return;
        }

        if (found != tab.Content)
        {
            tab.NoticeDismissed = false;
            tab.Content = found;
        }

        if (tab == _activeTab)
        {
            _notice.Show(tab.Content, tab.NoticeDismissed, tab.Signatures?.Count ?? 0);
        }
    }

    /// <summary>Shows a tab once a drawing in progress is added and changes being made are done.</summary>
    private async Task ShowTabAsync(DocumentTab tab)
    {
        await SettleAsync();
        if (_tabs.Contains(tab))
        {
            ShowTab(tab);
        }
    }

    /// <summary>Shows a tab: its document, place, zoom, history and panels.</summary>
    private void ShowTab(DocumentTab tab)
    {
        if (tab == _activeTab)
        {
            return;
        }

        StashActiveTab();
        _activeTab = tab;
        ClearSearch();
        _searchPanel.Status = string.Empty;
        _view.SetDocument(tab.Session);
        _view.SetZoom(tab.Zoom);
        if (tab.Offset is Avalonia.Vector offset)
        {
            _view.ScrollTo(offset);
        }

        _pages.Show(tab.Session);
        _ = LoadOutlineAsync(tab.Session);
        _ = LoadCommentsAsync(tab.Session);
        _documentName = tab.Name;
        _documentPath = tab.Path;
        _documentSize = tab.Size;
        _currentData = tab.CurrentData;
        _savedData = tab.SavedData;
        _notice.Show(tab.Content, tab.NoticeDismissed, tab.Signatures?.Count ?? 0);
        _undo.Clear();
        _undo.AddRange(tab.Undo);
        _redo.Clear();
        _redo.AddRange(tab.Redo);
        AutomationProperties.SetName(_view, tab.Name);
        UpdateEditButtons();
        ShowMessage(null);
        _view.Focus();
    }

    private void RefreshTabs() =>
        _tabsBar?.Show(_tabs, _activeTab, t => t == _activeTab ? HasUnsavedChanges : t.Unsaved);

    /// <summary>Moves to the next (+1) or previous (-1) tab, going round.</summary>
    private void CycleTabs(int direction)
    {
        if (_activeTab is null || _tabs.Count < 2)
        {
            return;
        }

        int index = _tabs.IndexOf(_activeTab);
        _ = ShowTabAsync(_tabs[(index + direction + _tabs.Count) % _tabs.Count]);
    }

    /// <summary>Closes a tab, shown or not: it is shown first, so "Save your changes?" is about what the reader sees.</summary>
    private async Task CloseTabAsync(DocumentTab tab)
    {
        await SettleAsync();
        if (!_tabs.Contains(tab))
        {
            return;
        }

        if (tab != _activeTab)
        {
            ShowTab(tab);
        }

        await CloseDocumentAsync();
    }

    // Ctrl+Tab would otherwise move keyboard focus, so it is caught on its way down.
    private void OnTabKeys(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && e.KeyModifiers.HasFlag(KeyModifiers.Control) && _tabs.Count > 1)
        {
            e.Handled = true;
            CycleTabs(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
        }
        else if (e.Key == Key.F4 && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            _ = CloseDocumentAsync();
        }
    }

    private void InstallTabKeys() => AddHandler(KeyDownEvent, OnTabKeys, RoutingStrategies.Tunnel);

    /// <summary>When the window closes, asks about each document with unsaved changes, the one shown first.</summary>
    private async Task<bool> ConfirmAllAsync()
    {
        await SettleAsync();
        StashActiveTab();
        foreach (DocumentTab tab in _tabs.OrderBy(t => t == _activeTab ? 0 : 1).ToList())
        {
            if (!(tab == _activeTab ? HasUnsavedChanges : tab.Unsaved))
            {
                continue;
            }

            ShowTab(tab);
            if (!await ConfirmDiscardAsync())
            {
                return false;
            }
        }

        return true;
    }
}
