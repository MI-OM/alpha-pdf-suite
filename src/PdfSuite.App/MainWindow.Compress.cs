using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>
/// Compress PDF (decisions for review, Q70; copy rules §5z2): the document made smaller as a new
/// version, with Undo, saved when the reader saves. Nothing changes when it would not be smaller.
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

        ShowMessage("Compressing this document…");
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
            ShowBriefly("This document is already as small as fiypdf can make it with that choice, so nothing was changed.");
            return;
        }

        int percent = (int)Math.Round(100.0 * (before.LongLength - after) / before.LongLength);
        string pictures = result.Pictures switch
        {
            0 => string.Empty,
            1 => " One picture was made smaller.",
            int n => $" {n} pictures were made smaller.",
        };
        await ApplyVersionAsync(
            _ => Task.FromResult(result.Pdf),
            $"Compressed from {AttachmentsPanel.SizeText(before.LongLength)} to {AttachmentsPanel.SizeText(after)}, {percent}% smaller.{pictures} Save to keep it; {Shortcuts.Label("Z")} undoes it.",
            "We couldn't compress this document.",
            _ => null);
    }
}
