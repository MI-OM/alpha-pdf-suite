using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>The Search Results panel (decisions for review, Q64).</summary>
internal sealed partial class MainWindow
{
    private const int ResultsTab = 6;
    private readonly SearchResultsPanel _resultsPanel = new();
    private DocumentSearch? _resultsFor;
    private SearchStatus _resultsStatus;

    /// <summary>Opens the panel, starting the search in the find box if there is none yet.</summary>
    private async Task ShowSearchResultsAsync()
    {
        ShowPanel(ResultsTab);
        if (_search is null && !string.IsNullOrWhiteSpace(_searchPanel.Query))
        {
            await FindAsync(forward: true);
        }

        await RefreshSearchResultsAsync();
    }

    /// <summary>
    /// Lists the current search's matches, each with the line it is on, when the panel is showing and
    /// the search has moved on since it was last listed.
    /// </summary>
    private async Task RefreshSearchResultsAsync()
    {
        if (!_sidebar.IsVisible || _sidebar.SelectedIndex != ResultsTab)
        {
            return;
        }

        DocumentSearch? search = _search;
        if (search is null || _view.Session is not DocumentSession session)
        {
            _resultsFor = null;
            _resultsPanel.Show(null, string.Empty, 0, []);
            return;
        }

        if (search == _resultsFor && search.Status == _resultsStatus && search.Status != SearchStatus.Searching)
        {
            return;
        }

        _resultsFor = search;
        _resultsStatus = search.Status;
        string query = _searchKey.Query;
        if (search.Status == SearchStatus.Searching)
        {
            _resultsPanel.Show(search, query, search.MatchCount, []);
            return;
        }

        var entries = new List<SearchResultsPanel.Entry>();
        var lines = new Dictionary<int, IReadOnlyList<TextLine>>();
        for (int page = 0; page < search.PageCount && entries.Count < SearchResultsPanel.MaxListed; page++)
        {
            IReadOnlyList<TextMatch>? matches = search.MatchesOn(page);
            if (matches is not { Count: > 0 })
            {
                continue;
            }

            if (!lines.TryGetValue(page, out IReadOnlyList<TextLine>? pageLines))
            {
                try
                {
                    pageLines = await session.GetTextLinesAsync(page);
                }
                catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException)
                {
                    pageLines = [];
                }

                lines[page] = pageLines;
            }

            for (int i = 0; i < matches.Count && entries.Count < SearchResultsPanel.MaxListed; i++)
            {
                entries.Add(new SearchResultsPanel.Entry(new SearchHit(page, i, matches[i]), LineOf(matches[i], pageLines)));
            }
        }

        if (search == _search)
        {
            _resultsPanel.Show(search, query, search.MatchCount, entries);
        }
    }

    // The text of the line a match is on, or the match itself when no line holds it.
    private static string LineOf(TextMatch match, IReadOnlyList<TextLine> lines)
    {
        if (match.Bounds.Count == 0)
        {
            return match.Text;
        }

        PageRect first = match.Bounds[0];
        double y = (first.Top + first.Bottom) / 2, x = (first.Left + first.Right) / 2;
        TextLine? line = lines.FirstOrDefault(l => l.Top <= y && y <= l.Bottom && l.Left - 1 <= x && x <= l.Right + 1);
        string text = (line?.Text ?? match.Text).Trim();
        return text.Length > 200 ? text[..200] + "…" : text;
    }

    private void ChooseSearchResult(SearchHit hit)
    {
        if (_search is null)
        {
            return;
        }

        _view.ShowHit(hit);
        UpdateSearchStatus();
    }
}
