using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

// Spike shell for S1: open a PDF and scroll or zoom it. Messages follow docs/04-UI-COPY-AND-PRODUCT-RULES.md.
internal sealed partial class MainWindow : Window
{
    private readonly AppOptions _options;
    private readonly DocumentView _view;
    private readonly DocumentScrollBars _scrollBars;
    private readonly TextBlock _status;
    private readonly TextBlock _announcement;
    private readonly SearchPanel _searchPanel;
    private readonly NavigationBar _navigation;
    private readonly OutlinePanel _outline;
    private readonly PagesPanel _pages;
    private readonly CommentsPanel _comments;
    private readonly EmptyWorkspace _emptyWorkspace;
    private readonly DocumentTabsBar _tabsBar;
    private readonly TabControl _sidebar;
    private readonly RecentFiles _recent = new(RecentFiles.DefaultDirectory());
    private readonly Preferences _preferences = Preferences.Load(RecentFiles.DefaultDirectory());
    private string _documentName = string.Empty;
    private long _documentSize;
    private string? _message;

    // The search being shown, and what it was started with; a different query or option starts a new one.
    private DocumentSearch? _search;
    private (string Query, bool MatchCase, bool WholeWords) _searchKey;
    private CancellationTokenSource? _findCts;

    public MainWindow(AppOptions options)
    {
        _options = options;
        Title = Product.Name;
        Icon = Product.Icon;
        Appearance.Apply(_preferences.Theme);

        // Windows 11's Mica backdrop behind the menus and toolbars, or a solid colour where it is not
        // available, transparency is off, or a contrast theme is on (Q49).
        Appearance.Changed += UpdateBackdrop;
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ActualTransparencyLevelProperty)
            {
                UpdateBackdrop();
            }
        };
        UpdateBackdrop();

        // Room for the command bar's labels; smaller on a smaller screen (docs/fiypdf-plan.md §3).
        Width = 1200;
        Height = 860;
        MinWidth = 640;
        MinHeight = 480;
        if (Screens.Primary is { } screen)
        {
            Size area = screen.WorkingArea.Size.ToSize(screen.Scaling);
            Width = Math.Min(Width, area.Width * 0.92);
            Height = Math.Min(Height, area.Height * 0.92);
        }

        _view = new DocumentView { TileSize = options.TileSize, ReadingElementsEnabled = !options.NoReadingElements };
        _scrollBars = new DocumentScrollBars(_view);
        _view.UseBrush(DocumentView.CanvasBrushProperty, Appearance.Canvas);
        _view.StatusChanged += QueueStatus;

        // A status bar along the bottom, with the window's full width: in the toolbar, messages were cut
        // off. Messages are a live region, so screen readers announce them (decisions for review, Q23);
        // the page and zoom are not, or every scroll would be read out.
        _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 4) };
        _announcement = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(12, 4) };
        AutomationProperties.SetLiveSetting(_announcement, AutomationLiveSetting.Polite);

        _navigation = new NavigationBar(_view);
        _outline = new OutlinePanel();
        _pages = new PagesPanel(BuildPageTools());
        _pages.PageChosen += page => _view.ScrollToPage(page);
        _comments = new CommentsPanel(BuildCommentTools());
        _comments.CommentChosen += comment => _view.ShowComment(comment);
        _comments.SelectionChanged += UpdateCommentButtons;
        _comments.DeleteRequested += () => _ = DeleteCommentAsync();
        // The panels, chosen with the rail; the tab headers are hidden, and the panel host names the one shown.
        _sidebar = new TabControl
        {
            IsVisible = false,
            ItemsSource = new[]
            {
                new TabItem { Header = "Pages", Content = _pages },
                new TabItem { Header = "Outline", Content = _outline },
                new TabItem { Header = "Comments", Content = _comments },
                new TabItem { Header = "Attachments", Content = _attachmentsPanel },
                new TabItem { Header = "Signatures", Content = _signaturesPanel },
                new TabItem { Header = "Form", Content = _formPanel },
                new TabItem { Header = "Search Results", Content = _resultsPanel },
            },
        };

        // SelectionChanged bubbles up from the lists inside the tabs too.
        _sidebar.SelectionChanged += (_, e) =>
        {
            if (e.Source == _sidebar)
            {
                OnSidebarChanged();
            }
        };
        _outline.EntryChosen += (page, top) => _view.ShowPagePoint(page, top);
        _outline.AddRequested += after => _ = AddBookmarkAsync(after);
        _outline.RenameRequested += (bookmark, title) => _ = RenameBookmarkAsync(bookmark, title);
        _outline.DeleteRequested += (bookmark, item) => _ = DeleteBookmarkAsync(bookmark, item);
        _view.CopyRequested += () => _ = CopyAsync();
        InstallEditing();
        InstallHideComments();
        _view.LineByLineChanged += on => ShowBriefly(on
            ? "Reading line by line: Down and Up arrows move from line to line. Press F7 again to scroll with them."
            : "The arrow keys scroll. Press F7 to read line by line.");
        _view.LinkActivated += (links, fromKeyboard) => _ = FollowLinksAsync(links, fromKeyboard);
        _view.FieldActivated += OnFieldActivated;
        _formPanel.EditRequested += (edit, label) => _ = FillFieldAsync(edit, label);
        _formPanel.FlattenRequested += () => _ = FlattenFormAsync();
        var copyItem = new MenuItem { Header = "Copy", InputGesture = Shortcuts.Gesture(Avalonia.Input.Key.C) };
        copyItem.Click += async (_, _) => await CopyAsync();
        var selectAllItem = new MenuItem { Header = "Select All", InputGesture = Shortcuts.Gesture(Avalonia.Input.Key.A) };
        selectAllItem.Click += async (_, _) => await _view.SelectAllOnPageAsync();
        var editTextItem = new MenuItem { Header = "Edit Text…", InputGesture = Shortcuts.Gesture(Avalonia.Input.Key.E) };
        editTextItem.Click += async (_, _) => await EditTextAsync();
        _view.ContextMenu = new ContextMenu { ItemsSource = new[] { copyItem, selectAllItem, editTextItem } };
        _searchPanel = new SearchPanel { IsVisible = false };
        _searchPanel.FindRequested += forward => _ = FindAsync(forward);
        _searchPanel.QueryChanged += OnSearchQueryChanged;
        _searchPanel.OptionsChanged += OnSearchOptionsChanged;
        _searchPanel.CloseRequested += () => _ = CloseSearchAsync();
        _searchPanel.ReplaceRequested += all => _ = ReplaceAsync(all);
        _searchPanel.ListRequested += () => _ = ShowSearchResultsAsync();
        _resultsPanel.HitChosen += ChooseSearchResult;

        var root = new DockPanel();
        Menu menuBar = BuildMenuBar();
        DockPanel.SetDock(menuBar, Dock.Top);
        root.Children.Add(menuBar);
        _tabsBar = new DocumentTabsBar();
        _tabsBar.Chosen += tab => _ = ShowTabAsync(tab);
        _tabsBar.CloseRequested += tab => _ = CloseTabAsync(tab);
        _notice.AttachmentsRequested += () => _ = ShowAttachmentsAsync();
        _attachmentsPanel.AddRequested += () => _ = AttachFilesAsync();
        _attachmentsPanel.RemoveRequested += file => _ = DetachFileAsync(file);
        _notice.SignaturesRequested += () => _ = ShowSignaturesAsync();
        _notice.Dismissed += () =>
        {
            if (_activeTab is DocumentTab shown)
            {
                shown.NoticeDismissed = true;
            }
        };
        InstallTabKeys();
        InstallFullScreenKeys();
        _tabsBar.NewRequested += () => _ = PickAndOpenAsync();

        // Top to bottom: menus, document tabs, the command bar, and a notice when there is one; the
        // panel rail and panel at the left; the status bar along the bottom (Q50).
        CommandBar commandBar = BuildCommandBar();
        DockPanel.SetDock(_tabsBar, Dock.Top);
        DockPanel.SetDock(commandBar, Dock.Top);
        DockPanel.SetDock(_notice, Dock.Top);
        root.Children.Add(_tabsBar);
        root.Children.Add(commandBar);
        root.Children.Add(_notice);
        var statusRow = new DockPanel();
        DockPanel.SetDock(_status, Dock.Right);
        statusRow.Children.Add(_status);
        statusRow.Children.Add(_announcement);
        var statusBar = new Border
        {
            Child = statusRow,
            BorderThickness = new Thickness(0, 1, 0, 0),
        };
        statusBar.UseBrush(Border.BorderBrushProperty, Appearance.Stroke);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(statusBar);
        Control rail = BuildRail();
        Control panels = BuildPanelHost();
        DockPanel.SetDock(rail, Dock.Left);
        DockPanel.SetDock(panels, Dock.Left);
        root.Children.Add(rail);
        root.Children.Add(panels);
        // The empty workspace covers the view while no document is open (copy rules §2).
        _emptyWorkspace = new EmptyWorkspace(PickAndOpenAsync);
        _emptyWorkspace.ShowRecent(_recent.Paths, OpenRecentAsync);
        _emptyWorkspace.RemoveRequested += path =>
        {
            _recent.Remove(path);
            FillRecentMenu();
            ShowBriefly($"Removed {Path.GetFileName(path)} from the list.");
        };
        _emptyWorkspace.ClearRequested += () =>
        {
            _recent.Clear();
            FillRecentMenu();
            ShowBriefly("The recent documents list is cleared.");
        };
        InstallDrop();
        var workspace = new Grid();
        workspace.Children.Add(_view);
        workspace.Children.Add(_scrollBars.Vertical);
        workspace.Children.Add(_scrollBars.Horizontal);
        workspace.Children.Add(_emptyWorkspace);
        workspace.Children.Add(_fullScreenHint);

        // Find floats over the top right of the document, as in a browser.
        _searchPanel.HorizontalAlignment = HorizontalAlignment.Right;
        _searchPanel.VerticalAlignment = VerticalAlignment.Top;
        _searchPanel.Margin = new Thickness(0, 12, 24, 0);
        workspace.Children.Add(_searchPanel);
        _chrome = [menuBar, commandBar, _tabsBar, _notice, _searchPanel, statusBar, rail, panels];
        InstallRegionKeys(_tabsBar, commandBar, rail, panels, _view, _searchPanel);
        root.Children.Add(workspace);
        Content = root;

        Opened += async (_, _) => await OnOpenedAsync();
        Closing += OnWindowClosing;
        Closed += (_, _) =>
        {
            Appearance.Changed -= UpdateBackdrop;
            ClearSearch();
            _view.Session?.Dispose();
            foreach (DocumentTab tab in _tabs.Where(t => t.Session != _view.Session))
            {
                tab.Session.Dispose();
            }
        };
        UpdateStatus();
    }

    public DocumentView View => _view;

    private IDisposable? _backgroundBinding;

    private void UpdateBackdrop()
    {
        WindowTransparencyLevel[] wanted = Appearance.IsHighContrast ? [WindowTransparencyLevel.None] : [WindowTransparencyLevel.Mica, WindowTransparencyLevel.None];
        if (!TransparencyLevelHint.SequenceEqual(wanted))
        {
            TransparencyLevelHint = wanted;
        }

        if (ActualTransparencyLevel == WindowTransparencyLevel.Mica)
        {
            _backgroundBinding?.Dispose();
            _backgroundBinding = null;
            Background = Avalonia.Media.Brushes.Transparent;
        }
        else
        {
            _backgroundBinding ??= this.Bind(BackgroundProperty, this.GetResourceObservable(Appearance.WindowBackground));
        }
    }

    public SearchPanel SearchBar => _searchPanel;

    /// <summary>Time from process start to the window opening.</summary>
    public TimeSpan StartupTime { get; private set; }

    public async Task<bool> OpenFileAsync(string path)
    {
        // A Word, Excel or PowerPoint file becomes a new PDF, not saved anywhere yet (Q73).
        if (OfficeConversion.IsOfficeName(path))
        {
            await OpenOfficeAsPdfAsync(path);
            return _view.Session is not null;
        }

        byte[] data;
        try
        {
            data = await File.ReadAllBytesAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowMessage("We couldn't open this PDF. The file may be damaged, unsupported, or inaccessible.");
            return false;
        }

        // An image becomes a new PDF of one page, not saved anywhere yet (Q63).
        if (ImageLoader.IsImageName(path) && !data.AsSpan().StartsWith("%PDF"u8))
        {
            await OpenImagesAsPdfAsync([(Path.GetFileName(path), data)]);
            return _view.Session is not null;
        }

        bool opened = await OpenAsync(data, Path.GetFileName(path), path);

        // Smoke tests and benchmarks leave the list alone, as does a reader who turned it off.
        if (opened && !_options.SmokeTest && !_options.Benchmark && _preferences.RememberRecent)
        {
            _recent.Add(path);
            FillRecentMenu();
        }

        return opened;
    }

    private async Task OnOpenedAsync()
    {
        StartupTime = DateTime.Now - Process.GetCurrentProcess().StartTime;
        if (_options.File is null)
        {
            return;
        }

        if (_options.Benchmark || _options.SmokeTest)
        {
            bool rendered = await new Benchmark(this, _options).RunAsync();
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Shutdown(rendered ? 0 : 1);
            }
        }
        else
        {
            await OpenFileAsync(_options.File);
        }
    }

    private async Task PickAndOpenAsync()
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open PDF",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("PDF documents")
                {
                    Patterns = ["*.pdf"],
                    MimeTypes = ["application/pdf"],
                    AppleUniformTypeIdentifiers = ["com.adobe.pdf"],
                },

                // An image opens as a new PDF of one page (Q63); an Office file as a new PDF (Q73).
                ImageLoader.ImageFiles,
                OfficeFiles,
            ],
        });

        if (files.Count == 0)
        {
            return;
        }

        if (OfficeConversion.IsOfficeName(files[0].Name))
        {
            if (files[0].TryGetLocalPath() is string officePath)
            {
                await OpenOfficeAsPdfAsync(officePath);
            }

            return;
        }

        try
        {
            await using Stream stream = await files[0].OpenReadAsync();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            string? local = files[0].TryGetLocalPath();
            if (await OpenAsync(buffer.ToArray(), files[0].Name, local) && local is not null && _preferences.RememberRecent)
            {
                _recent.Add(local);
                FillRecentMenu();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowMessage("We couldn't open this PDF. The file may be damaged, unsupported, or inaccessible.");
        }
    }

    private async Task<bool> OpenAsync(byte[] data, string name, string? path)
    {
        await SettleAsync();
        // A document already open is shown, not opened twice.
        if (OpenTabFor(path) is DocumentTab open)
        {
            ShowTab(open);
            return true;
        }

        ShowMessage($"Opening {name}…");
        try
        {
            DocumentSession session;
            try
            {
                session = await DocumentSession.OpenAsync(StartWorker, data, password: null);
            }
            catch (PdfOpenException ex) when (ex.Error == PdfOpenError.Password)
            {
                if (await AskPasswordAsync(data, name) is not DocumentSession unlocked)
                {
                    // Cancelled: whatever was open before stays open.
                    ShowMessage(null);
                    return false;
                }

                session = unlocked;
            }

            // A new tab: the documents already open stay open (Q30).
            AddTab(session, data, name, path);
            _ = SuggestRecognizingTextAsync(session);
            return true;
        }
        catch (Exception ex) when (ex is PdfOpenException or WorkerException)
        {
            // Any other error the worker reports while opening also means this file could not be used.
            ShowMessage("We couldn't open this PDF. The file may be damaged, unsupported, or inaccessible.");
        }
        catch (Exception ex) when (ex is WorkerExitedException or Win32Exception or InvalidOperationException)
        {
            ShowMessage("The rendering process could not start.");
        }

        return false;
    }

    protected override void OnKeyDown(Avalonia.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
        {
            return;
        }

        var modifiers = e.KeyModifiers;
        switch (e.Key)
        {
            case Avalonia.Input.Key.O when modifiers == Shortcuts.Command:
                e.Handled = true;
                _ = PickAndOpenAsync();
                break;
            case Avalonia.Input.Key.P when modifiers == Shortcuts.Command:
                e.Handled = true;
                _ = PrintAsync();
                break;
            case Avalonia.Input.Key.F when modifiers == Shortcuts.Command:
                e.Handled = true;
                OpenSearch();
                break;
            case Avalonia.Input.Key.H when modifiers == Shortcuts.Command:
                e.Handled = true;
                OpenReplace();
                break;
            case Avalonia.Input.Key.E when modifiers == Shortcuts.Command:
                e.Handled = true;
                _ = EditTextAsync();
                break;
            case Avalonia.Input.Key.W when modifiers == Shortcuts.Command:
                e.Handled = true;
                _ = CloseDocumentAsync();
                break;
            case Avalonia.Input.Key.G when modifiers == Shortcuts.Command:
                e.Handled = true;
                _navigation.FocusPageNumber();
                break;
            case Avalonia.Input.Key.D when modifiers == Shortcuts.Command:
                e.Handled = true;
                _ = ShowPropertiesAsync();
                break;
            case Avalonia.Input.Key.Z when modifiers == Shortcuts.Command:
                e.Handled = true;
                _ = UndoAsync();
                break;
            case Avalonia.Input.Key.Y when modifiers == Shortcuts.Command:
            case Avalonia.Input.Key.Z when modifiers == (Shortcuts.Command | Avalonia.Input.KeyModifiers.Shift):
                e.Handled = true;
                _ = RedoAsync();
                break;
            case Avalonia.Input.Key.S when modifiers == (Shortcuts.Command | Avalonia.Input.KeyModifiers.Shift):
                e.Handled = true;
                _ = SaveCopyAsync();
                break;
            case Avalonia.Input.Key.F3 when modifiers is Avalonia.Input.KeyModifiers.None or Avalonia.Input.KeyModifiers.Shift:
                e.Handled = true;
                if (!_searchPanel.IsVisible)
                {
                    OpenSearch();
                }

                _ = FindAsync(forward: modifiers == Avalonia.Input.KeyModifiers.None);
                break;
        }
    }

    // Rebuilt whenever the list changes. A document that has gone is opened as usual,
    // fails with the usual message, and leaves the list.
    // A document that has gone is opened as usual, fails with the usual message, and leaves the list.
    private async Task OpenRecentAsync(string path)
    {
        if (!await OpenFileAsync(path) && !File.Exists(path))
        {
            _recent.Remove(path);
            FillRecentMenu();
        }
    }

    private void FillRecentMenu()
    {
        _emptyWorkspace?.ShowRecent(_recent.Paths, OpenRecentAsync);
        if (_recentMenu is not null)
        {
            _recentMenu.ItemsSource = RecentItems();
        }
    }

    // New items for each menu: a control can be in only one.
    private List<Control> RecentItems()
    {
        var items = new List<Control>();
        foreach (string path in _recent.Paths)
        {
            // A text block, not a string: in a string header an underscore marks an access key, so
            // "my_file.pdf" showed as "myfile.pdf".
            string name = Path.GetFileName(path);
            var item = new MenuItem { Header = new TextBlock { Text = name } };
            AutomationProperties.SetName(item, name);
            ToolTip.SetTip(item, path);
            AutomationProperties.SetHelpText(item, path);
            item.Click += async (_, _) => await OpenRecentAsync(path);
            items.Add(item);
        }

        if (items.Count == 0)
        {
            items.Add(new MenuItem { Header = "No recent documents", IsEnabled = false });
        }
        else
        {
            items.Add(new Separator());
            var clear = new MenuItem { Header = "Clear recent history" };
            clear.Click += (_, _) =>
            {
                _recent.Clear();
                FillRecentMenu();
            };
            items.Add(clear);
        }

        return items;
    }

    /// <summary>Loads a document's outline into the sidebar. A document whose outline cannot be read shows as having none.</summary>
    private async Task LoadOutlineAsync(DocumentSession session)
    {
        _outline.Show(null);
        IReadOnlyList<OutlineItem> outline;
        try
        {
            outline = await session.GetOutlineAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException)
        {
            outline = [];
        }

        if (session == _view.Session)
        {
            _outline.Show(outline);
        }
    }

    /// <summary>
    /// Closes the document: its search, selection and worker go with it. Nothing is saved or changed,
    /// as the viewer never writes to the file it opened.
    /// </summary>
    private async Task CloseDocumentAsync()
    {
        await SettleAsync();
        if (_view.Session is not DocumentSession session || !await ConfirmDiscardAsync())
        {
            return;
        }

        // Another open document is shown in its place, the one after it if there is one.
        int index = _activeTab is null ? -1 : _tabs.IndexOf(_activeTab);
        if (index >= 0)
        {
            _tabs.RemoveAt(index);
        }

        _activeTab = null;
        if (_tabs.Count > 0)
        {
            ShowTab(_tabs[Math.Min(index, _tabs.Count - 1)]);
            session.Dispose();
            RefreshTabs();
            return;
        }

        ClearSearch();
        _searchPanel.Status = string.Empty;
        _view.SetDocument(null);
        _notice.Show(null, dismissed: false, signatures: 0);
        _outline.Show(null);
        _pages.Show(null);
        _ = LoadCommentsAsync(null);
        session.Dispose();
        _documentName = string.Empty;
        _documentSize = 0;
        StopEditing();
        AutomationProperties.SetName(_view, null);
        RefreshTabs();
        ShowMessage(null);
    }

    /// <summary>
    /// Copies the selected text, or the focused reading line's, to the clipboard, if the document
    /// allows copying (decisions for review, D1).
    /// </summary>
    private async Task CopyAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        try
        {
            if (!(await session.GetDocumentInfoAsync()).Permissions.CopyText)
            {
                ShowBriefly("This document does not allow copying text.");
                return;
            }

            string? text = await _view.GetSelectedTextAsync();
            if (text is null)
            {
                ShowBriefly("Select text to copy it.");
                return;
            }

            if (Clipboard is not { } clipboard)
            {
                ShowBriefly("We couldn't copy the text.");
                return;
            }

            await clipboard.SetTextAsync(text);

            // Otherwise, on Windows, the text is lost from the clipboard when the app closes.
            await clipboard.FlushAsync();
            ShowBriefly("Copied the selected text.");
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException)
        {
            ShowBriefly("We couldn't copy the text.");
        }
    }

    /// <summary>A status message that gives way to the usual status after a few seconds.</summary>
    private void ShowBriefly(string message)
    {
        ShowMessage(message);
        DispatcherTimer.RunOnce(() =>
        {
            if (_message == message)
            {
                ShowMessage(null);
            }
        }, TimeSpan.FromSeconds(4));
    }

    private async Task ShowPropertiesAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            ShowMessage("Open a PDF to see its properties.");
            return;
        }

        DocumentInfo info;
        try
        {
            info = await session.GetDocumentInfoAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException)
        {
            ShowMessage("We couldn't read this document's properties.");
            return;
        }

        if (session == _view.Session
            && await new PropertiesDialog(_documentName, _documentSize, session.PageSizes, info).ShowDialog<bool>(this)
            && session == _view.Session)
        {
            await EditDetailsAsync(info);
        }
    }

    private void OpenSearch()
    {
        _searchPanel.IsVisible = true;
        if (string.IsNullOrWhiteSpace(_searchPanel.Query))
        {
            _searchPanel.Status = "Enter a word or phrase to search this document.";
        }

        _searchPanel.FocusQuery();
    }

    /// <summary>
    /// Hides the search bar and its highlights. Keyboard focus moves to the line holding the current
    /// match, so a screen reader carries on reading from there.
    /// </summary>
    private async Task CloseSearchAsync()
    {
        SearchHit? hit = _view.CurrentHit;
        _searchPanel.IsVisible = false;
        ClearSearch();
        if (hit is SearchHit current)
        {
            await _view.FocusHitLineAsync(current);
        }
        else
        {
            _view.Focus();
        }
    }

    /// <summary>
    /// Moves to the next or previous match. A new query or option starts a new search, from the page
    /// in view, and moves to its first match from there. <paramref name="from"/> stands in for the
    /// match shown, as after a replacement.
    /// </summary>
    private async Task FindAsync(bool forward, SearchHit? from = null)
    {
        string query = _searchPanel.Query;
        if (string.IsNullOrWhiteSpace(query))
        {
            _searchPanel.Status = "Enter a word or phrase to search this document.";
            return;
        }

        if (_view.Session is not DocumentSession session)
        {
            _searchPanel.Status = "Open a PDF to search it.";
            return;
        }

        // A search that stopped (the worker gave up) is started again, as its message says.
        var key = (query, _searchPanel.MatchCase, _searchPanel.WholeWords);
        if (_search is null || key != _searchKey || _search.Status is SearchStatus.Failed or SearchStatus.Cancelled)
        {
            StartSearch(session, key);
        }

        DocumentSearch search = _search!;
        _findCts?.Cancel();
        var cts = new CancellationTokenSource();
        _findCts = cts;
        UpdateSearchStatus();

        SearchHit? hit;
        try
        {
            hit = await search.FindAsync(from ?? _view.CurrentHit, _view.CurrentPage, forward, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // A newer request, a new search, or a new document has taken over.
        if (cts != _findCts || search != _search)
        {
            return;
        }

        if (hit is SearchHit found)
        {
            _view.ShowHit(found);
        }

        UpdateSearchStatus();
    }

    private void StartSearch(DocumentSession session, (string Query, bool MatchCase, bool WholeWords) key)
    {
        ClearSearch();
        var search = DocumentSearch.Start(session, key.Query, key.MatchCase, key.WholeWords, _view.CurrentPage);
        _search = search;
        _searchKey = key;
        search.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            if (search == _search)
            {
                UpdateSearchStatus();
                _ = RefreshSearchResultsAsync();
            }
        }, DispatcherPriority.Background);
        _view.SetSearch(search);
    }

    private void ClearSearch()
    {
        _findCts?.Cancel();
        _findCts = null;
        _view.SetSearch(null);
        _search?.Dispose();
        _search = null;
        _ = RefreshSearchResultsAsync();
    }

    // Typing a different query clears the old highlights, which no longer match what is in the box.
    private void OnSearchQueryChanged()
    {
        if (_search is not null && _searchPanel.Query != _searchKey.Query)
        {
            ClearSearch();
            _searchPanel.Status = string.Empty;
        }

        if (string.IsNullOrWhiteSpace(_searchPanel.Query))
        {
            _searchPanel.Status = "Enter a word or phrase to search this document.";
        }
    }

    // Changing an option searches again at once, if there was a search.
    private void OnSearchOptionsChanged()
    {
        if (_search is not null)
        {
            _ = FindAsync(forward: true);
        }
    }

    private void UpdateSearchStatus()
    {
        if (_search is not DocumentSearch search)
        {
            return;
        }

        int matches = search.MatchCount;
        int? ordinal = _view.CurrentHit is SearchHit hit ? search.OrdinalOf(hit) : null;
        string text = search.Status switch
        {
            SearchStatus.Complete when matches == 0 => "No matches found. Try another search term or change the search options.",
            SearchStatus.Complete when ordinal is int position => $"Match {position:N0} of {matches:N0}.",
            SearchStatus.Complete => $"{Count(matches, "match", "matches")}.",
            SearchStatus.Searching when ordinal is int position => $"Match {position:N0} of {matches:N0} so far. Searching…",
            SearchStatus.Searching => $"{Count(matches, "match", "matches")} so far. Searching…",
            SearchStatus.Failed => $"The search stopped because the rendering process stopped. {Count(matches, "match", "matches")} found. Search again to retry.",
            _ => string.Empty,
        };

        int failed = search.FailedPages.Count;
        if (failed > 0)
        {
            text += $" {Count(failed, "page", "pages")} could not be searched.";
        }

        _searchPanel.Status = text;
    }

    private static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n:N0} {many}";

    // Spike S3: Windows prints through the worker. macOS and Linux are not built yet; the
    // planned route is in docs/research/spike-results.md (S3).
    private async Task PrintAsync()
    {
        await SettleAsync();
        if (_view.Session is not DocumentSession session)
        {
            ShowMessage("Open a PDF to print it.");
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            ShowMessage("Printing is not available on this operating system in this spike build.");
            return;
        }

        // fiypdf's own Print window, with a preview (Q55).
        PrintJob? job = await PrintDialog.AskAsync(this, session, _view.CurrentPage, _documentName);
        if (job is null)
        {
            return;
        }

        ShowMessage($"Printing {job.Pages.Count} page(s) to {job.PrinterName}…");
        try
        {
            int printed = await session.PrintAsync(job);
            ShowMessage(printed == 0 ? "Printing was cancelled." : $"Sent {printed} page(s) to {job.PrinterName}.");
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException)
        {
            ShowMessage("We couldn't print the document. Check the printer, then try again.");
        }
    }

    /// <summary>
    /// Shows the password dialog until the document opens or the user cancels. Returns the open
    /// session, or null if cancelled. Any failure other than a wrong password closes the dialog and
    /// is rethrown here, for the caller's usual messages.
    /// </summary>
    private async Task<DocumentSession?> AskPasswordAsync(byte[] data, string name, Window? owner = null)
    {
        DocumentSession? opened = null;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        var dialog = new PasswordDialog(name, async password =>
        {
            try
            {
                opened = await DocumentSession.OpenAsync(StartWorker, data, password);
                return true;
            }
            catch (PdfOpenException ex) when (ex.Error == PdfOpenError.Password)
            {
                return false;
            }
            catch (Exception ex) when (ex is PdfOpenException or WorkerException or WorkerExitedException or Win32Exception or InvalidOperationException)
            {
                failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
                return true;
            }
        });

        ShowMessage($"{name} is password-protected.");
        await dialog.ShowDialog<bool>(owner ?? this);
        failure?.Throw();
        return opened;
    }

    private static WorkerClient StartWorker() =>
        WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath())
        {
            Log = line => Trace.WriteLine($"[worker] {line}"),
        });

    private void ShowMessage(string? message)
    {
        _message = message;
        UpdateStatus();
    }

    // "Page 3 of 10", or with two pages side by side "Pages 2–3 of 10".
    private string PagesInView(DocumentSession session)
    {
        IReadOnlyList<int> pages = _view.CurrentPages;
        return pages.Count == 2
            ? $"Pages {pages[0] + 1}–{pages[1] + 1} of {session.PageSizes.Count}"
            : $"Page {_view.CurrentPage + 1} of {session.PageSizes.Count}";
    }

    // The view reports a change for every tile that arrives; the status is worked out once for each
    // round of the dispatcher, not for each.
    private bool _statusQueued;

    private void QueueStatus()
    {
        if (!_statusQueued)
        {
            _statusQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _statusQueued = false;
                UpdateStatus();
            }, DispatcherPriority.Background);
        }
    }

    private void UpdateStatus()
    {
        DocumentSession? session = _view.Session;
        if (_emptyWorkspace is not null && _emptyWorkspace.IsVisible != (session is null))
        {
            _emptyWorkspace.IsVisible = session is null;
            if (session is null)
            {
                _emptyWorkspace.ShowRecent(_recent.Paths, OpenRecentAsync);
            }
        }

        string? alert = session?.State switch
        {
            SessionState.Restarting => "The rendering process stopped. Restarting…",
            SessionState.Failed => "The rendering process stopped repeatedly. Close and reopen the document.",
            _ => null,
        };
        _announcement.Text = _message ?? alert ?? string.Empty;

        // The document's name first, so it shows in the taskbar (docs/fiypdf-plan.md, section 2).
        string title = session is null ? Product.Name : $"{_documentName} – {Product.Name}";
        if (Title != title)
        {
            Title = title;
        }

        string status = session is null
            ? "No document open."
            : $"{_documentName}{(HasUnsavedChanges ? " (edited, not saved)" : string.Empty)}   {PagesInView(session)}   {_view.Zoom:P0}";
        if (_status.Text != status)
        {
            _status.Text = status;

            // The text is measured again, but its row kept laying it out at its first width, cutting
            // it off (Avalonia 12.1.4; finding 60). Asking the row to lay out again fixes that.
            (_status.Parent as Layoutable)?.InvalidateMeasure();
        }
    }
}
