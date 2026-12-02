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
    private const int SignaturesTab = 4;
    private readonly SignaturesPanel _signaturesPanel = new();
    private DocumentSession? _signaturesFor;

    /// <summary>Protect, Signatures…: shows the Signatures panel (Q53).</summary>
    private Task ShowSignaturesAsync()
    {
        ShowPanel(SignaturesTab);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Reads the signatures of the version shown into the panel, so a signed version is cut from these
    /// bytes; a later document wins.
    /// </summary>
    private async Task LoadSignaturesPanelAsync(DocumentSession? session)
    {
        _signaturesFor = session;
        if (session is null)
        {
            _signaturesPanel.Show(null, null);
            return;
        }

        IReadOnlyList<DocumentSignature> signatures;
        try
        {
            signatures = await session.GetSignaturesAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            if (_signaturesFor == session)
            {
                _signaturesPanel.Show([], null);
                ShowBriefly("We couldn't read this document's signatures.");
            }

            return;
        }

        if (_signaturesFor == session)
        {
            byte[] data = session.Data.ToArray();
            string name = Path.GetFileNameWithoutExtension(_documentName);
            _signaturesPanel.Show(signatures, signature => ViewSignedVersionAsync(data, name, signature));
        }
    }

    /// <summary>
    /// Opens the document as it was when a signature was made (decisions for review, Q44): the file's
    /// first bytes, up to the end of the signed range, which are the revision that was signed. It opens
    /// in a new tab, not saved anywhere.
    /// </summary>
    private async Task ViewSignedVersionAsync(byte[] data, string name, DocumentSignature signature)
    {
        if (signature.SignedLength <= 0 || signature.SignedLength > data.LongLength)
        {
            return;
        }

        string title = $"{name} (signed version {signature.Index + 1}).pdf";
        if (await OpenAsync(data[..(int)signature.SignedLength], title, path: null))
        {
            string who = signature.Signer.Length > 0 ? $" by {signature.Signer}" : string.Empty;
            ShowBriefly($"Opened the document as it was when signed{who}. It is not saved anywhere.");
        }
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
