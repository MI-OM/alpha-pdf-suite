using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Following links (decisions for review, Q35; copy rules §5i).
/// - A link to a page of this document goes there; from the keyboard, reading carries on from it.
/// - A web or email address opens in the reader's own browser or mail program only after they
///   confirm, shown in full, ASCII only, with the website or recipient named on its own.
/// - Anything else (another file, a program, a script, an address of another kind) is not followed,
///   and the reader is told so.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task FollowLinksAsync(IReadOnlyList<PageLink> links, bool fromKeyboard)
    {
        if (links.Count == 0 || (links.Count == 1 ? links[0] : await ChooseLinkAsync(links)) is not PageLink link)
        {
            return;
        }

        switch (link.Kind)
        {
            case LinkKind.GoTo when link.TargetPage is int page:
                if (fromKeyboard)
                {
                    await _view.FocusPagePointAsync(page, link.TargetTop);
                }
                else
                {
                    _view.ShowPagePoint(page, link.TargetTop);
                }

                ShowBriefly($"Went to page {page + 1}.");
                break;
            case LinkKind.Address when LinkAddress.Openable(link.Address) is Uri address:
                await ConfirmAndOpenAsync(address);
                break;
            case LinkKind.Address:
                ShowBriefly($"This link was not followed: “{Shorten(link.Address)}” is not a web or email address this app opens.");
                break;
            default:
                ShowBriefly("This link was not followed. It would open another file or run something, which this app does not do.");
                break;
        }
    }

    // Several links on one line: the reader chooses, by where each goes.
    private async Task<PageLink?> ChooseLinkAsync(IReadOnlyList<PageLink> links)
    {
        PageLink[] offered = [.. links.Take(3)];
        string[] answers = [.. offered.Select(l => char.ToUpperInvariant(ReadingLine.Target(l)[0]) + ReadingLine.Target(l)[1..]), "Cancel"];
        int choice = await ChoiceDialog.AskAsync(this, "Follow which link?", "This line has more than one link.", answers, defaultIndex: 0, cancelIndex: answers.Length - 1);
        return choice >= 0 && choice < offered.Length ? offered[choice] : null;
    }

    private async Task ConfirmAndOpenAsync(Uri address)
    {
        string shown = LinkAddress.Shown(address), destination = LinkAddress.Destination(address);
        bool mail = address.Scheme == "mailto";
        string body = mail
            ? $"It opens your email program to write to {destination}:\n\n{shown}"
            : $"It opens in your web browser, on the website {destination}:\n\n{shown}";

        // Cancel is the default, so Enter alone opens nothing.
        if (await ChoiceDialog.AskAsync(this, "Open this link?", body, ["Open Link", "Cancel"], defaultIndex: 1, cancelIndex: 1) != 0)
        {
            return;
        }

        await OpenLinkAsync(new Uri(shown));
        ShowBriefly(mail ? $"Opened your email program, to write to {destination}." : $"Opened {destination} in your web browser.");
    }

    // Untrusted text, shortened for a message, without control characters.
    private static string Shorten(string text)
    {
        string clean = new([.. text.Where(c => !char.IsControl(c))]);
        return clean.Length <= 80 ? clean : clean[..80] + "…";
    }
}
