using Avalonia;
using Avalonia.Input;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Links on the page (decisions for review, Q35). A click on one, without a drag, asks the window to
/// follow it; the pointer shows a hand over it. From the keyboard, a line being read that has links
/// says so, and Enter or a screen reader's activate command follows them. Nothing is followed here:
/// the window decides, and asks before opening an address.
/// </summary>
internal sealed partial class DocumentView
{
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    private readonly Dictionary<int, IReadOnlyList<PageLink>> _links = [];
    private readonly HashSet<int> _linkRequests = [];
    private PageLink? _pressedLink;

    /// <summary>Raised to follow links: one clicked, or those on the line being read. True when from the keyboard.</summary>
    public event Action<IReadOnlyList<PageLink>, bool>? LinkActivated;

    /// <summary>Goes to a point on a page and reads from the first line at or below it, for keyboard users.</summary>
    public async Task FocusPagePointAsync(int page, double? top)
    {
        IReadOnlyList<TextLine> lines = await GetTextLinesAsync(page) ?? [];
        int index = top is double y ? lines.ToList().FindIndex(l => l.Bottom >= y) : 0;
        await FocusPositionAsync(page, Math.Max(0, index));
    }

    /// <summary>The links of the line being read, if any, followed as if activated.</summary>
    internal void ActivateLine(ReadingLine line)
    {
        if (line.Links.Count > 0)
        {
            LinkActivated?.Invoke(line.Links, true);
        }
    }

    private void ClearLinks()
    {
        _links.Clear();
        _linkRequests.Clear();
        _pressedLink = null;
    }

    /// <summary>A page's links, from the cache or the worker; none if they could not be read.</summary>
    private async Task<IReadOnlyList<PageLink>> LinksAsync(int page)
    {
        if (_links.TryGetValue(page, out IReadOnlyList<PageLink>? cached))
        {
            return cached;
        }

        DocumentSession? session = _session;
        if (session is null)
        {
            return [];
        }

        try
        {
            IReadOnlyList<PageLink> links = await session.GetLinksAsync(page);
            if (session == _session)
            {
                _links[page] = links;
            }

            return links;
        }
        catch (Exception ex) when (ex is WorkerException or InvalidDataException)
        {
            if (session == _session)
            {
                _links[page] = [];
            }

            return [];
        }
        catch (Exception ex) when (ex is WorkerExitedException or OperationCanceledException)
        {
            return [];
        }
    }

    // The link under a point on a page, if that page's links are known; asks for them otherwise.
    private PageLink? LinkAt(int page, Point at)
    {
        if (!_links.TryGetValue(page, out IReadOnlyList<PageLink>? links))
        {
            if (_linkRequests.Add(page))
            {
                _ = LoadLinksAsync(page);
            }

            return null;
        }

        // The last one drawn is on top, as viewers hit-test.
        for (int i = links.Count - 1; i >= 0; i--)
        {
            if (links[i].Bounds.Contains(at.X, at.Y))
            {
                return links[i];
            }
        }

        return null;
    }

    private async Task LoadLinksAsync(int page)
    {
        try
        {
            await LinksAsync(page);
        }
        finally
        {
            _linkRequests.Remove(page);
        }
    }

    // While no tool is chosen, a hand over a link.
    private void ShowLinkCursor(Point position)
    {
        if (_tool != DrawTool.None || _dragging || _commentDrag is not null)
        {
            return;
        }

        bool overLink = (PageAt(position, clamp: false) is (int page, Point at) && LinkAt(page, at) is not null) || OverField(position);
        Cursor? wanted = ClickToEdit ? TextCursor : overLink ? HandCursor : Cursor.Default;
        if (Cursor != wanted)
        {
            Cursor = wanted;
        }
    }

    private void PressLink(int page, Point at) => _pressedLink = LinkAt(page, at);

    // A click that selected nothing, released on the link it pressed, follows it.
    private void ReleaseLink(Point position)
    {
        PageLink? pressed = _pressedLink;
        _pressedLink = null;
        if (pressed is not null && !HasSelection && PageAt(position, clamp: false) is (int page, Point at) && LinkAt(page, at) == pressed)
        {
            LinkActivated?.Invoke([pressed], false);
        }
    }

    // The links a line of text overlaps: across, and for more than half the line's height.
    internal static IReadOnlyList<PageLink> LinksOn(TextLine line, IReadOnlyList<PageLink> links) =>
    [
        .. links.Where(l =>
        {
            double overlap = Math.Min(l.Bounds.Bottom, line.Bottom) - Math.Max(l.Bounds.Top, line.Top);
            return l.Bounds.Right > line.Left && l.Bounds.Left < line.Right && overlap > (line.Bottom - line.Top) / 2;
        }),
    ];
}
