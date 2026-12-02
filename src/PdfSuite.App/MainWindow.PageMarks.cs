using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>Page numbers, headers and footers, and watermarks (decisions for review, Q62; copy rules §5u).</summary>
internal sealed partial class MainWindow
{
    /// <summary>Pages, Add Page Numbers… or Header &amp; Footer…: asks, then adds to every page, with Undo.</summary>
    private async Task AddHeaderFooterAsync(bool pageNumbers)
    {
        if (_view.Session is not DocumentSession session || await PageMarksDialog.AskHeaderFooterAsync(this, pageNumbers) is not HeaderFooter spec)
        {
            return;
        }

        int pages = session.PageSizes.Count;
        await ApplyVersionAsync(
            s => s.AddHeaderFooterAsync(spec),
            string.Empty,
            pageNumbers ? "We couldn't add page numbers." : "We couldn't add the header and footer.",
            ex => ex is DocumentChangeNotAllowedException ? "This document's permissions do not allow changing it." : null,
            describe: () => $"Added {(pageNumbers ? "page numbers" : "the header and footer")} to {Count(pages, "page", "pages")}. {Shortcuts.Label("Z")} undoes it.");
    }

    /// <summary>Pages, Watermark…: asks, then adds it to every page, with Undo.</summary>
    private async Task AddWatermarkAsync()
    {
        if (_view.Session is not DocumentSession session || await PageMarksDialog.AskWatermarkAsync(this) is not Watermark spec)
        {
            return;
        }

        int pages = session.PageSizes.Count;
        await ApplyVersionAsync(
            s => s.AddWatermarkAsync(spec),
            string.Empty,
            "We couldn't add the watermark.",
            ex => ex is DocumentChangeNotAllowedException ? "This document's permissions do not allow changing it." : null,
            describe: () => $"Added the watermark “{spec.Text}” to {Count(pages, "page", "pages")}. {Shortcuts.Label("Z")} undoes it.");
    }
}
