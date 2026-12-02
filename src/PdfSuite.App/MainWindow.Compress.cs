using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Compress PDF (decisions for review, Q70 and Q76; copy rules §5z2): a smaller copy of the document,
/// saved under a name the reader chooses ("report (compressed).pdf" at first) and opened in its own
/// tab, as Acrobat's Reduce File Size does; the document itself stays as it is. Nothing is saved when
/// the copy would not be smaller.
/// </summary>
internal sealed partial class MainWindow
{
    /// <summary>File, Compress PDF….</summary>
    private async Task CompressAsync()
    {
        await FinishDrawingAsync();
        if (_view.Session is not DocumentSession session || _currentData is not byte[] before)
        {
            return;
        }

        if (await CompressDialog.AskAsync(this, before.LongLength) is not CompressionStrength strength)
        {
            return;
        }

        ShowMessage("Making a compressed copy…");
        CompressionResult result;
        try
        {
            result = await session.CompressAsync(strength);
        }
        catch (DocumentChangeNotAllowedException)
        {
            ShowBriefly("This document's permissions do not allow changing it.");
            return;
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            ShowBriefly("We couldn't compress this document.");
            return;
        }

        long after = result.Pdf.LongLength;
        if (after >= before.LongLength)
        {
            ShowBriefly("This document is already as small as fiypdf can make it with that choice, so no copy was saved.");
            return;
        }

        int percent = (int)Math.Round(100.0 * (before.LongLength - after) / before.LongLength);
        string pictures = result.Pictures switch
        {
            0 => string.Empty,
            1 => " One picture was made smaller.",
            int n => $" {n} pictures were made smaller.",
        };
        string stem = Path.GetFileNameWithoutExtension(_documentPath ?? _documentName);
        _lastSavedPath = null;
        if (await SaveBytesAsync(result.Pdf, $"{(stem.Length > 0 ? stem : "Document")} (compressed).pdf", title: "Save the compressed copy") is not string saved)
        {
            ShowBriefly("The compressed copy was not saved. This document is unchanged.");
            return;
        }

        string message = $"Saved a compressed copy as {saved}: {AttachmentsPanel.SizeText(before.LongLength)} down to {AttachmentsPanel.SizeText(after)}, {percent}% smaller.{pictures} The original is unchanged.";
        if (_lastSavedPath is string path)
        {
            await OpenFileAsync(path);
        }

        ShowBriefly(message);
    }
}
