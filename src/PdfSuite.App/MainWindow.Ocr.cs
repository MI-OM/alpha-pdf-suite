using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;
using PdfSuite.Pdf.Worker;

namespace PdfSuite.App;

/// <summary>
/// Recognize Text (decisions for review, Q71; copy rules §5z3): Windows' own text recognition reads
/// the pages that have no text, page by page, and the words are added as invisible text, as a new
/// version with Undo. Nothing leaves the computer.
/// </summary>
internal sealed partial class MainWindow
{
    // A document whose first pages have no text is most likely scanned: say how to make its words
    // searchable, as Acrobat offers to.
    private async Task SuggestRecognizingTextAsync(DocumentSession session)
    {
        if (!WindowsOcr.IsSupported)
        {
            return;
        }

        try
        {
            for (int page = 0; page < Math.Min(2, session.PageSizes.Count); page++)
            {
                if ((await session.GetTextLinesAsync(page)).Any(l => !string.IsNullOrWhiteSpace(l.Text)))
                {
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            return;
        }

        if (_view.Session == session)
        {
            ShowBriefly("This document looks scanned, so its words can't be searched yet. Edit, Recognize Text… reads them.");
        }
    }

    /// <summary>Edit, Recognize Text….</summary>
    private async Task RecognizeTextAsync()
    {
        await FinishDrawingAsync();
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        if (!WindowsOcr.IsSupported)
        {
            ShowBriefly("Recognizing text needs Windows 10 or later.");
            return;
        }

        IReadOnlyList<(string Tag, string Name)> languages;
        List<int> pages = [];
        try
        {
            languages = await Task.Run(WindowsOcr.Languages);
            for (int page = 0; page < session.PageSizes.Count; page++)
            {
                IReadOnlyList<TextLine> lines = await session.GetTextLinesAsync(page);
                if (lines.All(l => string.IsNullOrWhiteSpace(l.Text)))
                {
                    pages.Add(page);
                }
            }
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or InvalidOperationException or OperationCanceledException)
        {
            ShowBriefly("We couldn't recognize text in this document.");
            return;
        }

        if (languages.Count == 0)
        {
            ShowBriefly("Windows has no text recognition languages installed. Add a language with its optical character recognition in Windows Settings, Time & language.");
            return;
        }

        if (pages.Count == 0)
        {
            ShowBriefly("Every page already has text, so there is nothing to recognize.");
            return;
        }

        if (await RecognizeTextDialog.AskAsync(this, pages.Count, session.PageSizes.Count, languages) is not string language)
        {
            return;
        }

        var found = new List<PageWords>();
        string? used = null;
        try
        {
            for (int i = 0; i < pages.Count; i++)
            {
                ShowMessage(pages.Count == 1 ? "Recognizing text…" : $"Recognizing text: page {pages[i] + 1}, {i + 1} of {pages.Count}…");
                RecognizedPage result = await session.RecognizeTextAsync(pages[i], language);
                used ??= result.Language;
                if (result.Words.Count > 0)
                {
                    found.Add(new PageWords(pages[i], result.Words));
                }
            }
        }
        catch (OcrUnavailableException ex)
        {
            ShowBriefly(ex.Message);
            return;
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            ShowBriefly("We couldn't recognize text in this document.");
            return;
        }

        if (found.Count == 0)
        {
            ShowBriefly(pages.Count == 1 ? "No text was found on that page." : $"No text was found on those {pages.Count} pages.");
            return;
        }

        int words = found.Sum(p => p.Words.Count);
        string name = languages.FirstOrDefault(l => string.Equals(l.Tag, used ?? language, StringComparison.OrdinalIgnoreCase)).Name ?? language;
        string where = found.Count == 1 ? $"page {found[0].PageIndex + 1}" : $"{found.Count} pages";
        await ApplyVersionAsync(
            s => s.AddTextLayerAsync(found),
            $"Recognized {words} words on {where}, in {name}. They can now be found, selected and copied. Save to keep them; {Shortcuts.Label("Z")} undoes it.",
            "We couldn't add the recognized text to this document.",
            ex => ex is DocumentChangeNotAllowedException ? "This document's permissions do not allow changing it." : null);
    }
}
