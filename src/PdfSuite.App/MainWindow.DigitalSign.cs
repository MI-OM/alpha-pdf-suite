using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Signing with a certificate (decisions for review, Q67; copy rules §5y). The worker prepares the
/// signature as an incremental update; the app signs it with the reader's key, which never leaves
/// this process; the signed document is saved at once, as a signature covers the file as saved, and
/// opened in its own tab.
/// </summary>
internal sealed partial class MainWindow
{
    private CertificateChoice? _placingCertificate;

    // Where the last file saved went, when the picker gave a local path.
    private string? _lastSavedPath;

    /// <summary>Protect, Sign with Certificate….</summary>
    private async Task SignWithCertificateAsync()
    {
        await FinishDrawingAsync();
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        DocumentInfo info;
        try
        {
            info = await session.GetDocumentInfoAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException)
        {
            ShowBriefly("We couldn't sign this document.");
            return;
        }

        if (info.Encrypted)
        {
            ShowBriefly("A password-protected document can't be signed here yet. Save a copy without its password, then sign that.");
            return;
        }

        if (await CertificateSignDialog.AskAsync(this) is not CertificateChoice choice)
        {
            return;
        }

        if (!choice.Shown)
        {
            await SignAsync(choice, _view.CurrentPage, null);
            return;
        }

        _placingCertificate = choice;
        _view.StartTool(DrawTool.Rectangle, AnnotationColor.Blue, 1);
        ShowBriefly("Drag where the signature goes, or click to place a box 2 by 1 inches. Escape cancels.");
    }

    // A box dragged or clicked while placing becomes the signature's place.
    private bool TakeCertificateDrawing(Drawing drawing)
    {
        if (_placingCertificate is not CertificateChoice choice || drawing.Kind != AnnotationKind.Rectangle)
        {
            return false;
        }

        _placingCertificate = null;
        _view.ReleaseDrawing(drawing);
        _ = SignAsync(choice, drawing.Page, drawing.Bounds);
        return true;
    }

    private async Task SignAsync(CertificateChoice choice, int page, PageRect? bounds)
    {
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        string signer = choice.Certificate.GetNameInfo(X509NameType.SimpleName, false);
        var request = new DigitalSignatureRequest(page, bounds, signer, choice.Reason, choice.Location, DateTimeOffset.Now);
        byte[] signed;
        try
        {
            PreparedSignature prepared = await session.PrepareSignatureAsync(request);
            IReadOnlyList<X509Certificate2> chain = CmsSignature.ChainOf(choice.Certificate);
            byte[] cms = await Task.Run(() => CmsSignature.Sign(prepared.SignedBytes(), choice.Certificate, chain));
            signed = prepared.Complete(cms);
        }
        catch (CryptographicException)
        {
            ShowBriefly("The certificate's key could not sign. If it is on a card or token, check it is connected and unlocked.");
            return;
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            ShowBriefly("We couldn't sign this document.");
            return;
        }

        string name = Path.GetFileNameWithoutExtension(_documentPath ?? _documentName);
        if (await SaveBytesAsync(signed, $"{(name.Length > 0 ? name : "Document")} (signed).pdf", title: "Save the signed document") is not string saved)
        {
            ShowBriefly("The signed document was not saved, so nothing was signed.");
            return;
        }

        if (_lastSavedPath is string path && await OpenFileAsync(path))
        {
            ShowBriefly($"Signed by {signer} and saved as {saved}. A change made after this shows in the Signatures panel as made after signing.");
        }
    }
}
