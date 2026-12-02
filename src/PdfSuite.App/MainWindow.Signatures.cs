using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Signatures (decisions for review, Q42; copy rules §5m): Document, Signatures… lists them with their
/// state, and the first change to a signed document asks first, because every change here writes a new
/// version in which the signatures no longer match.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task ShowSignaturesAsync()
    {
        if (_view.Session is null || await SignaturesOfShownAsync() is not IReadOnlyList<DocumentSignature> signatures)
        {
            return;
        }

        await new SignaturesDialog(signatures).ShowDialog(this);
    }

    // The shown document's signatures, read once for its tab.
    private async Task<IReadOnlyList<DocumentSignature>?> SignaturesOfShownAsync()
    {
        if (_activeTab is DocumentTab { Signatures: { } known })
        {
            return known;
        }

        if (_view.Session is not DocumentSession session)
        {
            return null;
        }

        try
        {
            IReadOnlyList<DocumentSignature> signatures = await session.GetSignaturesAsync();
            if (_activeTab is DocumentTab tab && _view.Session == session)
            {
                tab.Signatures = signatures;
            }

            return signatures;
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            ShowBriefly("We couldn't read this document's signatures.");
            return null;
        }
    }

    /// <summary>
    /// Before the first change to a signed document: asks, as the change breaks its signatures. True
    /// when it may go ahead. The file opened keeps its signatures; only the new version loses them.
    /// </summary>
    private async Task<bool> ConfirmChangeToSignedAsync()
    {
        if (_activeTab is not DocumentTab tab || tab.SignedChangeAccepted)
        {
            return true;
        }

        if (await SignaturesOfShownAsync() is not { Count: > 0 } signatures)
        {
            return true;
        }

        string count = signatures.Count == 1 ? "a signature" : $"{signatures.Count} signatures";
        string them = signatures.Count == 1 ? "it no longer matches, so apps will show it" : "they no longer match, so apps will show them";
        bool change = await ChoiceDialog.AskAsync(this, "Change a signed document?",
            $"This document has {count}. Any change makes a new version in which {them} as broken. The file you opened is not changed.",
            ["Change It", "Cancel"], defaultIndex: 1, cancelIndex: 1) == 0;
        tab.SignedChangeAccepted = change;
        return change;
    }
}
