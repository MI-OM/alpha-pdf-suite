using Avalonia.Controls;
using Avalonia.Input;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// The menu bar (docs/04-UI-COPY-AND-PRODUCT-RULES.md §3; Windows release plan, features item 1):
/// File, Edit, View, Document, Annotate and Help, with access keys (Alt+F and so on) and each
/// command's shortcut shown beside it. Every item runs the same code as its toolbar button, and only
/// commands that exist are listed. Items that need a document are unavailable without one.
/// </summary>
internal sealed partial class MainWindow
{
    private readonly List<(MenuItem Item, Func<bool> Enabled)> _menuStates = [];
    private MenuItem? _recentMenu;

    private Menu BuildMenuBar()
    {
        bool Open() => _view.Session is not null;
        KeyModifiers shift = Shortcuts.Command | KeyModifiers.Shift;

        _recentMenu = new MenuItem { Header = "Open _Recent" };
        MenuItem file = Top("_File",
            Item("_Open PDF…", PickAndOpenAsync, Shortcuts.Gesture(Key.O)),
            _recentMenu,
            Item("Create PDF from Office _File…", CreatePdfFromOfficeAsync),
            new Separator(),
            Item("_Save a Copy…", async () => await SaveCopyAsync(), new KeyGesture(Key.S, shift), Open),
            Item("Compress P_DF…", CompressAsync, null, Open),
            Item("Compare _with Older Version…", CompareAsync, null, Open),
            Item("_Merge PDFs…", MergeFilesAsync),
            Item("_Export Pages as Images…", ExportImagesAsync, null, Open),
            Item("Export to _Word…", ExportToWordAsync, null, Open),
            new Separator(),
            Item("_Print…", PrintAsync, Shortcuts.Gesture(Key.P), Open),
            Item("Document Propert_ies", ShowPropertiesAsync, Shortcuts.Gesture(Key.D), Open),
            new Separator(),
            Item("_Close Document", CloseDocumentAsync, Shortcuts.Gesture(Key.W), Open),

            // Each platform's own word for leaving the app.
            Item(OperatingSystem.IsMacOS() ? "_Quit" : "E_xit", () =>
            {
                Close();
                return Task.CompletedTask;
            }));
        file.SubmenuOpened += (_, _) => FillRecentMenu();

        MenuItem edit = Top("_Edit",
            Item("_Undo", UndoAsync, Shortcuts.Gesture(Key.Z), () => Open() && _undo.Count > 0),
            Item("_Redo", RedoAsync, Shortcuts.Gesture(Key.Y), () => Open() && _redo.Count > 0),
            new Separator(),
            Item("_Copy", CopyAsync, Shortcuts.Gesture(Key.C), Open),
            Item("Select _All", () => _view.SelectAllOnPageAsync(), Shortcuts.Gesture(Key.A), Open),
            new Separator(),
            Item("_Find…", Run(OpenSearch), Shortcuts.Gesture(Key.F), Open),
            Item("R_eplace…", Run(OpenReplace), Shortcuts.Gesture(Key.H), Open),
            Item("_Search Results", ShowSearchResultsAsync, null, Open),
            Item("Edit _Text…", EditTextAsync, Shortcuts.Gesture(Key.E), Open),
            Item("Recognize Te_xt (OCR)…", RecognizeTextAsync, null, Open),
            PrepareFormMenu(Open),
            new Separator(),
            Item("Pre_ferences…", ShowPreferencesAsync));

        MenuItem view = Top("_View",
            Item("Zoom _In", Run(() => _view.SetZoom(_view.Zoom * 1.25)), Shortcuts.Gesture(Key.OemPlus), Open),
            Item("Zoom _Out", Run(() => _view.SetZoom(_view.Zoom * 0.8)), Shortcuts.Gesture(Key.OemMinus), Open),
            Item("_Actual Size", Run(() => _view.SetZoom(1)), Shortcuts.Gesture(Key.D1), Open),
            Item("Fit _Width", Run(_view.FitWidth), Shortcuts.Gesture(Key.D2), Open),
            Item("Fit _Page", Run(_view.FitPage), Shortcuts.Gesture(Key.D0), Open),
            PageLayoutMenu(Open),
            Item("_Full Screen", Run(ToggleFullScreen), new KeyGesture(Key.F11), Open),
            new Separator(),
            Item("_Go to Page…", Run(_navigation.FocusPageNumber), Shortcuts.Gesture(Key.G), Open),
            Item("Pa_nels", Run(ToggleSidebar)),
            _hideCommentsItem,
            new Separator(),
            Item("_Next Document", Run(() => CycleTabs(1)), new KeyGesture(Key.Tab, KeyModifiers.Control), () => _tabs.Count > 1),
            Item("P_revious Document", Run(() => CycleTabs(-1)), new KeyGesture(Key.Tab, KeyModifiers.Control | KeyModifiers.Shift), () => _tabs.Count > 1));

        // Pages and Protect, as the command bar's tool sets (Q50).
        MenuItem pages = Top("_Pages",
            Item("Rotate _Left", () => RotateAsync(-1), null, Open),
            Item("Rotate _Right", () => RotateAsync(1), null, Open),
            new Separator(),
            Item("_Insert Pages…", InsertPagesAsync, null, Open),
            Item("Insert _Blank Page", InsertBlankPageAsync, null, Open),
            Item("D_uplicate Pages", DuplicatePagesAsync, null, Open),
            Item("_Delete Page", DeletePagesAsync, null, Open),
            new Separator(),
            Item("Add Boo_kmark…", () => AddBookmarkAsync(after: null), null, Open),
            Item("Add Page _Numbers…", () => AddHeaderFooterAsync(pageNumbers: true), null, Open),
            Item("_Header && Footer…", () => AddHeaderFooterAsync(pageNumbers: false), null, Open),
            Item("_Watermark…", AddWatermarkAsync, null, Open),
            new Separator(),
            Item("_Extract Pages…", ExtractPagesAsync, null, Open),
            Item("_Split PDF…", SplitDocumentAsync, null, Open),
            Item("_Merge PDFs…", MergeFilesAsync),
            Item("Create PDF from Ima_ges…", CreatePdfFromImagesAsync));

        MenuItem protect = Top("Pro_tect",
            Item("_Fill In Form…", ShowFormAsync, null, Open),
            Item("Flatten F_orm…", FlattenFormAsync, null, Open),
            Item("S_ign…", SignAsync, null, Open),
            Item("Sign with _Certificate…", SignWithCertificateAsync, null, Open),
            Item("Si_gnatures…", ShowSignaturesAsync, null, Open),
            new Separator(),
            Item("Mark for _Redaction", MarkForRedactionAsync, null, Open),
            Item("Mark Search _Results for Redaction", MarkSearchResultsAsync, null, Open),
            Item("_Apply Redactions…", ApplyRedactionsAsync, null, Open),
            Item("_Clear Redaction Marks", ClearRedactionMarksAsync, null, Open),
            new Separator(),
            Item("Remo_ve Hidden Information…", RemoveHiddenInformationAsync, null, Open),
            Item("Attac_hments…", ShowAttachmentsAsync, null, Open),
            Item("Attach _File…", AttachFilesAsync, null, Open),
            new Separator(),
            Item("Edit _Details…", EditDetailsFromMenuAsync, null, Open),
            Item("Document _Properties", ShowPropertiesAsync, Shortcuts.Gesture(Key.D), Open));

        MenuItem annotate = Top("_Annotate",
            Item("_Highlight", () => MarkUpAsync(AnnotationKind.Highlight), null, Open),
            Item("_Underline", () => MarkUpAsync(AnnotationKind.Underline), null, Open),
            Item("_Strikethrough", () => MarkUpAsync(AnnotationKind.StrikeOut), null, Open),
            Item("S_quiggly Underline", () => MarkUpAsync(AnnotationKind.Squiggly), null, Open),
            Item("Add _Note…", AddNoteAsync, null, Open),
            Item("Add Si_gnature…", SignAsync, null, Open),
            new Separator(),
            Item("Draw _Rectangle", () => ChooseToolAsync(DrawTool.Rectangle), null, Open),
            Item("Draw _Ellipse", () => ChooseToolAsync(DrawTool.Ellipse), null, Open),
            Item("Draw Li_ne", () => ChooseToolAsync(DrawTool.Line), null, Open),
            Item("Draw _Arrow", () => ChooseToolAsync(DrawTool.Arrow), null, Open),
            Item("Draw _Freehand", () => ChooseToolAsync(DrawTool.Freehand), null, Open),
            Item("Add Text _Box…", () => ChooseToolAsync(DrawTool.TextBox), null, Open),
            Item("Add _Callout…", () => ChooseToolAsync(DrawTool.Callout), null, Open),
            Item("Summari_ze Comments", SummarizeCommentsAsync, null, Open),
            StampMenu("Add S_tamp", Open),
            LineWidthMenu("_Line Width", Open),
            Item("F_inish Drawing", FinishDrawingAsync, null, () => _view.Tool != DrawTool.None),
            new Separator(),
            Item("Show _Comments", Run(ShowCommentsTab), null, Open),
            Item("Flatten Co_mments…", FlattenCommentsAsync, null, Open));

        MenuItem help = Top("_Help",
            Item("_Keyboard Shortcuts", () => new ShortcutsDialog().ShowDialog(this)),
            new Separator(),
            Item("Report a _Bug", () => OpenLinkAsync(ProjectLinks.Issues)),
            Item("Report a Security _Vulnerability", () => OpenLinkAsync(ProjectLinks.SecurityPolicy)),
            new Separator(),
            Item("_About", ShowAboutAsync));

        return new Menu { ItemsSource = new[] { file, edit, view, annotate, pages, protect, help } };
    }

    // View, Page Layout (Q40): one page to a row, two, or two after a cover page; the one in use is checked.
    private MenuItem PageLayoutMenu(Func<bool> enabled)
    {
        (string Header, PageArrangement Arrangement)[] choices =
        [
            ("_One Page", PageArrangement.OnePage),
            ("_Two Pages", PageArrangement.TwoPages),
            ("Two Pages with _Cover", PageArrangement.TwoPagesWithCover),
        ];
        var items = choices.Select(c => new MenuItem { Header = c.Header, ToggleType = MenuItemToggleType.Radio, GroupName = "PageLayout", IsChecked = _view.Arrangement == c.Arrangement }).ToList();
        for (int i = 0; i < items.Count; i++)
        {
            PageArrangement arrangement = choices[i].Arrangement;
            items[i].Click += (_, _) => SetArrangement(arrangement);
        }

        // Checked as it opens: the command bar's Page Layout button changes it too.
        var menu = new MenuItem { Header = "Page _Layout", ItemsSource = items };
        menu.SubmenuOpened += (_, _) =>
        {
            for (int j = 0; j < items.Count; j++)
            {
                items[j].IsChecked = _view.Arrangement == choices[j].Arrangement;
            }
        };
        _menuStates.Add((menu, enabled));
        return menu;
    }

    // A submenu of the line widths, available when its condition holds.
    private MenuItem LineWidthMenu(string header, Func<bool> enabled)
    {
        var menu = new MenuItem { Header = header, ItemsSource = LineWidthItems() };
        _menuStates.Add((menu, enabled));
        return menu;
    }

    // A submenu of the stamps, available when its condition holds.
    private MenuItem StampMenu(string header, Func<bool> enabled)
    {
        var menu = new MenuItem { Header = header, ItemsSource = StampItems() };
        _menuStates.Add((menu, enabled));
        return menu;
    }

    private MenuItem Top(string header, params Control[] items)
    {
        var top = new MenuItem { Header = header, ItemsSource = items };

        // Availability is worked out as the menu opens, so it is never stale.
        top.SubmenuOpened += (_, _) =>
        {
            foreach (var (item, enabled) in _menuStates)
            {
                item.IsEnabled = enabled();
            }
        };
        return top;
    }

    private MenuItem Item(string header, Func<Task> action, KeyGesture? gesture = null, Func<bool>? enabled = null)
    {
        var item = new MenuItem { Header = header, InputGesture = gesture };
        item.Click += async (_, _) => await action();
        if (enabled is not null)
        {
            _menuStates.Add((item, enabled));
        }

        return item;
    }

    private static Func<Task> Run(Action action) => () =>
    {
        action();
        return Task.CompletedTask;
    };

    private void ToggleSidebar()
    {
        _sidebar.IsVisible = !_sidebar.IsVisible;
        if (_sidebar.IsVisible && _view.Session is not null)
        {
            _pages.Select([_view.CurrentPage]);
        }

        OnSidebarChanged();
    }

    private void ShowCommentsTab()
    {
        _sidebar.IsVisible = true;
        _sidebar.SelectedIndex = CommentsTab;
        OnSidebarChanged();
    }

    private async Task EditDetailsFromMenuAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        try
        {
            DocumentInfo info = await session.GetDocumentInfoAsync();
            if (!info.Permissions.Modify)
            {
                ShowBriefly("This document's permissions do not allow changing its details.");
                return;
            }

            await EditDetailsAsync(info);
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException)
        {
            ShowMessage("We couldn't read this document's properties.");
        }
    }

    private Task ShowAboutAsync() => new AboutDialog(_view.Session).ShowDialog(this);

    /// <summary>Edit, Preferences (Q31). Turning off the recent list clears it.</summary>
    private async Task ShowPreferencesAsync()
    {
        void ClearRecent()
        {
            _recent.Clear();
            FillRecentMenu();
        }

        if (!await new PreferencesDialog(_preferences, ClearRecent).ShowDialog<bool>(this))
        {
            return;
        }

        if (!_preferences.RememberRecent)
        {
            ClearRecent();
        }

        Appearance.Apply(_preferences.Theme);
        ShowBriefly(_preferences.Save()
            ? "Preferences saved."
            : "We couldn't save your preferences. They apply until you close the app.");
    }

    /// <summary>Opens a web page in the reader's browser. The app itself makes no network request.</summary>
    private async Task OpenLinkAsync(Uri link)
    {
        if (!await Launcher.LaunchUriAsync(link))
        {
            ShowBriefly($"We couldn't open your web browser. The address is {link}");
        }
    }
}
