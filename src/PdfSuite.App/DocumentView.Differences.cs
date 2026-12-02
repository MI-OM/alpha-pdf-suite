using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Differences from an older version, marked on the pages (decisions for review, Q72): added words
/// tinted green, changed words amber, and where words were removed, a red bar beside the word next
/// to the place. The Compare window lists the same changes in words, so colour is not the only cue.
/// Marks belong to one version of the document and go when it changes.
/// </summary>
internal sealed partial class DocumentView
{
    private static readonly IBrush AddedBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x55, 0x2E, 0x9E, 0x44));
    private static readonly IBrush ChangedBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x60, 0xF2, 0xA9, 0x00));
    private static readonly IBrush RemovedBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28));

    private IReadOnlyList<DocumentChange> _differences = [];

    /// <summary>Marks changes on the pages of the version shown; an empty list clears them.</summary>
    public void ShowDifferences(IReadOnlyList<DocumentChange> changes)
    {
        _differences = changes;
        InvalidateVisual();
    }

    private void DrawDifferences(DrawingContext context, int page, Rect pageRect)
    {
        if (_differences.Count == 0)
        {
            return;
        }

        double scale = DipsPerPoint * _zoom;
        Rect Place(PageRect box) => new(pageRect.X + (box.Left * scale), pageRect.Y + (box.Top * scale), (box.Right - box.Left) * scale, (box.Bottom - box.Top) * scale);
        foreach (DocumentChange change in _differences)
        {
            if (change.After.Count > 0)
            {
                IBrush brush = change.Kind == ChangeKind.Added ? AddedBrush : ChangedBrush;
                foreach (ComparedWord word in change.After)
                {
                    if (word.Page == page && word.Box.Right > word.Box.Left)
                    {
                        context.FillRectangle(brush, Place(word.Box));
                    }
                }
            }
            else if (change.AnchorAfter is { } anchor && anchor.Page == page && anchor.Box.Right > anchor.Box.Left)
            {
                Rect at = Place(anchor.Box);
                double x = change.AnchorIsBefore ? at.Right + 2 : at.Left - 4;
                context.FillRectangle(RemovedBrush, new Rect(x, at.Top - 2, 2.5, at.Height + 4));
            }
        }
    }
}
