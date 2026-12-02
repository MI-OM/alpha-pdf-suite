using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Areas marked for redaction (decisions for review, Q60), drawn over the page as red outlines with a
/// light red fill until they are applied. They are the window's; this only draws them.
/// </summary>
internal sealed partial class DocumentView
{
    private static readonly IBrush RedactionBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x40, 0xD1, 0x1A, 0x1A));
    private static readonly IPen RedactionPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xC4, 0x1E, 0x1E)), 2);

    private IReadOnlyList<RedactionArea> _redactionMarks = [];

    /// <summary>The areas marked for redaction in the document shown.</summary>
    public void SetRedactionMarks(IReadOnlyList<RedactionArea> marks)
    {
        _redactionMarks = marks;
        InvalidateVisual();
    }

    private void DrawRedactionMarks(DrawingContext context, int page, Rect pageRect)
    {
        double scale = DipsPerPoint * _zoom;
        foreach (RedactionArea mark in _redactionMarks)
        {
            if (mark.PageIndex != page)
            {
                continue;
            }

            var rect = new Rect(
                pageRect.X + (mark.Rect.Left * scale),
                pageRect.Y + (mark.Rect.Top * scale),
                Math.Max(1, (mark.Rect.Right - mark.Rect.Left) * scale),
                Math.Max(1, (mark.Rect.Bottom - mark.Rect.Top) * scale));
            if (rect.Intersects(new Rect(Bounds.Size)))
            {
                context.DrawRectangle(RedactionBrush, RedactionPen, rect);
            }
        }
    }
}
