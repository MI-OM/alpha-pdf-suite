using System.Runtime.InteropServices;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium.Native;

namespace PdfSuite.Pdf.Pdfium;

/// <summary>Page object types, matching PDFium's FPDF_PAGEOBJ_* values.</summary>
public enum PdfiumObjectKind
{
    Text = 1,
    Path = 2,
    Image = 3,
    Shading = 4,
    Form = 5,
}

/// <summary>
/// A text object a page's own content draws: its font (an index into <see cref="PageTextObjects.FontNames"/>),
/// whether that font is embedded, its text rendering mode, its font size, and its matrix from text space
/// to PDF space (A, B, C, D, with the origin X, Y), which includes horizontal scaling.
/// </summary>
public readonly record struct PageTextObject(int Font, bool Embedded, int RenderMode, double FontSize, double A, double B, double C, double D, double X, double Y);

/// <summary>
/// A page's characters as PDFium extracts them (<see cref="PdfiumDocument.GetTextObjects"/>): for each
/// character in <see cref="Text"/>, the text object it comes from, that object's font, and the
/// character's origin in PDF space.
/// </summary>
public sealed record PageTextObjects(string Text, int[] Owners, int[] Fonts, double[] X, double[] Y, IReadOnlyList<string> FontNames, IReadOnlyList<PageTextObject> Objects)
{
    /// <summary>A space or line break PDFium adds between pieces of text.</summary>
    public const int Generated = -1;

    /// <summary>Text drawn by a form XObject, not by the page's own content.</summary>
    public const int Nested = -2;
}

/// <summary>Works out which optional-content layers are off by default, from the document's bytes.</summary>
public delegate IReadOnlySet<string> HiddenLayerFinder(ReadOnlySpan<byte> pdf);

public sealed unsafe partial class PdfiumDocument : IPdfDocument
{
    // Loading a page parses its content, so recently used pages stay loaded. Tiles of the
    // same page arrive in bursts; a handful of pages covers a screenful at any zoom.
    private const int LoadedPageCapacity = 8;

    private readonly List<(int Index, nint Page)> _loadedPages = new(LoadedPageCapacity);
    private readonly int _length;
    private nint _document;
    private void* _buffer;
    private IReadOnlySet<string>? _hiddenLayers;

    internal PdfiumDocument(nint document, void* buffer, int length)
    {
        _document = document;
        _buffer = buffer;
        _length = length;
    }

    /// <summary>
    /// Finds the names of the layers that are off when the document opens. Text in those layers is
    /// left out of <see cref="GetTextLines"/>, so a screen reader does not read what a sighted user
    /// cannot see (spike finding 32). PDFium has no API for layer visibility, so the caller supplies
    /// this, for example by reading /OCProperties with qpdf. It runs at most once, and only when a
    /// text line meets a layer. Without it, every layer counts as visible. The other text APIs keep
    /// hidden text, because redaction must find it.
    /// </summary>
    public HiddenLayerFinder? FindHiddenLayers { get; set; }

    /// <summary>The document's bytes as opened, for the structural engine. Valid until the document is disposed.</summary>
    public ReadOnlySpan<byte> Data
    {
        get
        {
            ThrowIfDisposed();
            return new ReadOnlySpan<byte>(_buffer, _length);
        }
    }

    public int PageCount
    {
        get
        {
            lock (PdfiumLibrary.Sync)
            {
                ThrowIfDisposed();
                return PdfiumNative.FPDF_GetPageCount(_document);
            }
        }
    }

    public PageSize GetPageSize(int pageIndex)
    {
        lock (PdfiumLibrary.Sync)
        {
            ThrowIfInvalidPage(pageIndex);
            FS_SIZEF size;
            if (PdfiumNative.FPDF_GetPageSizeByIndexF(_document, pageIndex, &size) == 0)
            {
                throw new InvalidOperationException($"PDFium could not read the size of page {pageIndex}.");
            }

            return new PageSize(size.Width, size.Height);
        }
    }

    public PageGeometry GetPageGeometry(int pageIndex)
    {
        lock (PdfiumLibrary.Sync)
        {
            return Geometry(GetLoadedPage(pageIndex));
        }
    }

    // PDFium reports text, and takes annotation positions, in PDF space; everything above it uses the page as shown.
    private static PageGeometry Geometry(nint page)
    {
        FS_RECTF box;
        if (PdfiumNative.FPDF_GetPageBoundingBox(page, &box) == 0)
        {
            throw new InvalidOperationException("PDFium could not read the page's box.");
        }

        return new PageGeometry(box.Left, box.Bottom, box.Right, box.Top, PdfiumNative.FPDFPage_GetRotation(page));
    }

    public string GetPageText(int pageIndex)
    {
        lock (PdfiumLibrary.Sync)
        {
            ThrowIfInvalidPage(pageIndex);
            nint textPage = PdfiumNative.FPDFText_LoadPage(GetLoadedPage(pageIndex));
            if (textPage == 0)
            {
                throw new InvalidOperationException($"PDFium could not extract text from page {pageIndex}.");
            }

            try
            {
                int count = PdfiumNative.FPDFText_CountChars(textPage);
                if (count <= 0)
                {
                    return string.Empty;
                }

                // FPDFText_GetText writes a terminating NUL and returns the count including it.
                var buffer = new char[count + 1];
                fixed (char* p = buffer)
                {
                    int written = PdfiumNative.FPDFText_GetText(textPage, 0, count, p);
                    return new string(buffer, 0, Math.Max(written - 1, 0));
                }
            }
            finally
            {
                PdfiumNative.FPDFText_ClosePage(textPage);
            }
        }
    }

    public IReadOnlyList<TextLine> GetTextLines(int pageIndex)
    {
        lock (PdfiumLibrary.Sync)
        {
            PageGeometry geometry = Geometry(GetLoadedPage(pageIndex));
            nint textPage = PdfiumNative.FPDFText_LoadPage(GetLoadedPage(pageIndex));
            if (textPage == 0)
            {
                throw new InvalidOperationException($"PDFium could not extract text from page {pageIndex}.");
            }

            try
            {
                int count = PdfiumNative.FPDFText_CountChars(textPage);
                if (count <= 0)
                {
                    return [];
                }

                var text = new char[count + 1];
                fixed (char* p = text)
                {
                    PdfiumNative.FPDFText_GetText(textPage, 0, count, p);
                }

                // PDFium separates the lines it detects with generated "\r\n" characters. Indexes
                // into this text are character indexes in the text page, which the rectangle calls use.
                // (A character outside the Basic Multilingual Plane would shift them; acceptable for the spike.)
                bool[]? hidden = FindHiddenCharacters(textPage, count);
                int[]? ranks = ReadingRanks(GetLoadedPage(pageIndex), textPage, count);
                var lines = new List<(TextLine Line, int Rank)>();
                int start = 0, previousRank = -1;
                for (int i = 0; i <= count; i++)
                {
                    if (i < count && text[i] is not ('\r' or '\n'))
                    {
                        continue;
                    }

                    if (i > start && VisibleLine(textPage, text, start, i, hidden, geometry) is { } line)
                    {
                        // A line with no tagged text, such as an artifact, stays after the tagged line before it.
                        int rank = ranks is null ? -1 : LineRank(ranks, hidden, start, i);
                        previousRank = rank >= 0 ? rank : previousRank;
                        lines.Add((line, previousRank));
                    }

                    start = i + 1;
                }

                // A tagged page is read in its structure tree's order (spike finding 16). The sort
                // is stable, so lines of the same marked content keep their order on the page.
                return ranks is null ? [.. lines.Select(l => l.Line)] : [.. lines.OrderBy(l => l.Rank).Select(l => l.Line)];
            }
            finally
            {
                PdfiumNative.FPDFText_ClosePage(textPage);
            }
        }
    }

    /// <summary>
    /// The runs of text whose characters sit inside <paramref name="area"/> (character centres
    /// inside the rectangle), split wherever a character outside it or a line break intervenes.
    /// Redaction uses this to learn what text an area covers before it is removed.
    /// </summary>
    public IReadOnlyList<string> GetTextInArea(int pageIndex, PageRect area)
    {
        lock (PdfiumLibrary.Sync)
        {
            PageGeometry geometry = Geometry(GetLoadedPage(pageIndex));
            nint textPage = PdfiumNative.FPDFText_LoadPage(GetLoadedPage(pageIndex));
            if (textPage == 0)
            {
                throw new InvalidOperationException($"PDFium could not extract text from page {pageIndex}.");
            }

            try
            {
                var runs = new List<string>();
                var current = new System.Text.StringBuilder();
                int count = PdfiumNative.FPDFText_CountChars(textPage);
                for (int i = 0; i <= count; i++)
                {
                    bool inside = false;
                    char c = '\0';
                    if (i < count)
                    {
                        c = (char)PdfiumNative.FPDFText_GetUnicode(textPage, i);
                        double left, right, bottom, top;
                        if (c is not ('\r' or '\n') && PdfiumNative.FPDFText_GetCharBox(textPage, i, &left, &right, &bottom, &top) != 0)
                        {
                            var (x, y) = geometry.ToDisplay((left + right) / 2, (top + bottom) / 2);
                            inside = area.Contains(x, y);
                        }
                    }

                    if (inside)
                    {
                        current.Append(c);
                    }
                    else if (current.Length > 0)
                    {
                        string run = current.ToString().Trim();
                        if (run.Count(ch => !char.IsWhiteSpace(ch)) >= 2)
                        {
                            runs.Add(run);
                        }

                        current.Clear();
                    }
                }

                return runs;
            }
            finally
            {
                PdfiumNative.FPDFText_ClosePage(textPage);
            }
        }
    }

    public IReadOnlyList<TextMatch> FindText(int pageIndex, string query, bool matchCase = false, bool wholeWord = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(query);
        lock (PdfiumLibrary.Sync)
        {
            PageGeometry geometry = Geometry(GetLoadedPage(pageIndex));
            nint textPage = PdfiumNative.FPDFText_LoadPage(GetLoadedPage(pageIndex));
            if (textPage == 0)
            {
                throw new InvalidOperationException($"PDFium could not extract text from page {pageIndex}.");
            }

            try
            {
                int count = PdfiumNative.FPDFText_CountChars(textPage);
                bool[]? hidden = count > 0 ? FindHiddenCharacters(textPage, count) : null;
                var matches = new List<TextMatch>();
                foreach ((int start, int length) in SearchRanges(textPage, count, hidden, query, matchCase, wholeWord))
                {
                    var text = new char[length + 1];
                    fixed (char* p = text)
                    {
                        PdfiumNative.FPDFText_GetText(textPage, start, length, p);
                    }

                    matches.Add(new TextMatch(new string(text, 0, length), Rectangles(textPage, start, length, geometry)));
                }

                return matches;
            }
            finally
            {
                PdfiumNative.FPDFText_ClosePage(textPage);
            }
        }
    }

    /// <summary>
    /// Where the matches <see cref="FindText"/> finds are, as character ranges of the page's text in
    /// <see cref="GetTextObjects"/>, in the same order (decisions for review, Q58).
    /// </summary>
    public IReadOnlyList<(int Start, int Length)> FindTextRanges(int pageIndex, string query, bool matchCase = false, bool wholeWord = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(query);
        lock (PdfiumLibrary.Sync)
        {
            nint textPage = PdfiumNative.FPDFText_LoadPage(GetLoadedPage(pageIndex));
            if (textPage == 0)
            {
                throw new InvalidOperationException($"PDFium could not extract text from page {pageIndex}.");
            }

            try
            {
                int count = PdfiumNative.FPDFText_CountChars(textPage);
                bool[]? hidden = count > 0 ? FindHiddenCharacters(textPage, count) : null;
                return SearchRanges(textPage, count, hidden, query, matchCase, wholeWord);
            }
            finally
            {
                PdfiumNative.FPDFText_ClosePage(textPage);
            }
        }
    }

    /// <summary>
    /// The page's characters as PDFium reads them, each with the text object it comes from: its place
    /// among the text objects drawn by the page's own content, <see cref="PageTextObjects.Generated"/>
    /// for a space or line break PDFium adds, or <see cref="PageTextObjects.Nested"/> for text inside a
    /// form XObject. Text replacement maps these to the content stream's text operators (Q58).
    /// </summary>
    public PageTextObjects GetTextObjects(int pageIndex)
    {
        lock (PdfiumLibrary.Sync)
        {
            nint page = GetLoadedPage(pageIndex);
            var ordinals = new Dictionary<nint, int>();
            var objects = new List<PageTextObject>();
            var fonts = new List<string>();
            var fontIndex = new Dictionary<nint, int>();
            int total = PdfiumNative.FPDFPage_CountObjects(page);
            for (int i = 0; i < total; i++)
            {
                nint item = PdfiumNative.FPDFPage_GetObject(page, i);
                if (item == 0 || PdfiumNative.FPDFPageObj_GetType(item) != (int)PdfiumObjectKind.Text)
                {
                    continue;
                }

                FS_MATRIX matrix;
                if (PdfiumNative.FPDFPageObj_GetMatrix(item, &matrix) == 0)
                {
                    matrix = default;
                }

                float size = 0;
                if (PdfiumNative.FPDFTextObj_GetFontSize(item, &size) == 0)
                {
                    size = 0;
                }

                ordinals[item] = objects.Count;
                nint font = PdfiumNative.FPDFTextObj_GetFont(item);
                bool embedded = font != 0 && PdfiumNative.FPDFFont_GetIsEmbedded(font) == 1;
                objects.Add(new PageTextObject(
                    FontOf(font, fonts, fontIndex), embedded, PdfiumNative.FPDFTextObj_GetTextRenderMode(item), size,
                    matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F));
            }

            nint textPage = PdfiumNative.FPDFText_LoadPage(page);
            if (textPage == 0)
            {
                throw new InvalidOperationException($"PDFium could not extract text from page {pageIndex}.");
            }

            try
            {
                int count = Math.Max(PdfiumNative.FPDFText_CountChars(textPage), 0);
                var text = new char[count];
                int[] owners = new int[count], charFonts = new int[count];
                double[] xs = new double[count], ys = new double[count];
                for (int i = 0; i < count; i++)
                {
                    double x = 0, y = 0;
                    PdfiumNative.FPDFText_GetCharOrigin(textPage, i, &x, &y);
                    (xs[i], ys[i]) = (x, y);
                    uint unicode = PdfiumNative.FPDFText_GetUnicode(textPage, i);
                    text[i] = unicode <= char.MaxValue ? (char)unicode : '\uFFFD';
                    nint owner = PdfiumNative.FPDFText_GetTextObject(textPage, i);
                    owners[i] = owner == 0 ? PageTextObjects.Generated : ordinals.TryGetValue(owner, out int ordinal) ? ordinal : PageTextObjects.Nested;
                    charFonts[i] = owner == 0 ? -1 : FontOf(PdfiumNative.FPDFTextObj_GetFont(owner), fonts, fontIndex);
                }

                return new PageTextObjects(new string(text), owners, charFonts, xs, ys, fonts, objects);
            }
            finally
            {
                PdfiumNative.FPDFText_ClosePage(textPage);
            }
        }
    }

    private static int FontOf(nint font, List<string> names, Dictionary<nint, int> known)
    {
        if (font == 0)
        {
            return -1;
        }

        if (!known.TryGetValue(font, out int index))
        {
            var buffer = new byte[256];
            string name;
            fixed (byte* bytes = buffer)
            {
                nuint length = PdfiumNative.FPDFFont_GetBaseFontName(font, bytes, (nuint)buffer.Length);
                name = length is > 1 and <= 256 ? System.Text.Encoding.UTF8.GetString(buffer, 0, (int)length - 1) : string.Empty;
            }

            index = names.IndexOf(name);
            if (index < 0)
            {
                index = names.Count;
                names.Add(name);
            }

            known[font] = index;
        }

        return index;
    }

    // PDFium's matches, without any that touch text in a hidden layer (finding 32).
    private static List<(int Start, int Length)> SearchRanges(nint textPage, int count, bool[]? hidden, string query, bool matchCase, bool wholeWord)
    {
        uint flags = (matchCase ? PdfiumNative.FPDF_MATCHCASE : 0) | (wholeWord ? PdfiumNative.FPDF_MATCHWHOLEWORD : 0);
        var ranges = new List<(int Start, int Length)>();
        nint search;
        fixed (char* q = query)
        {
            search = PdfiumNative.FPDFText_FindStart(textPage, q, new CULong(flags), 0);
        }

        if (search == 0)
        {
            return ranges;
        }

        try
        {
            while (PdfiumNative.FPDFText_FindNext(search) != 0)
            {
                int start = PdfiumNative.FPDFText_GetSchResultIndex(search);
                int length = PdfiumNative.FPDFText_GetSchCount(search);
                if (length <= 0 || start < 0 || start + length > count
                    || (hidden is not null && Array.IndexOf(hidden, true, start, length) >= 0))
                {
                    continue;
                }

                ranges.Add((start, length));
            }
        }
        finally
        {
            PdfiumNative.FPDFText_FindClose(search);
        }

        return ranges;
    }

    public PageCharacters GetCharacters(int pageIndex)
    {
        lock (PdfiumLibrary.Sync)
        {
            PageGeometry geometry = Geometry(GetLoadedPage(pageIndex));
            nint textPage = PdfiumNative.FPDFText_LoadPage(GetLoadedPage(pageIndex));
            if (textPage == 0)
            {
                throw new InvalidOperationException($"PDFium could not extract text from page {pageIndex}.");
            }

            try
            {
                int count = PdfiumNative.FPDFText_CountChars(textPage);
                if (count <= 0)
                {
                    return PageCharacters.Empty;
                }

                bool[]? hidden = FindHiddenCharacters(textPage, count);
                var text = new System.Text.StringBuilder(count);
                var boxes = new List<PageRect>(count);
                for (int i = 0; i < count; i++)
                {
                    char c = (char)PdfiumNative.FPDFText_GetUnicode(textPage, i);

                    // PDFium marks the lines it detects with a generated "\r\n"; one '\n' is kept.
                    if ((hidden is not null && hidden[i]) || c == '\r' || c == '\0')
                    {
                        continue;
                    }

                    if (c == '\n')
                    {
                        if (text.Length > 0 && text[^1] != '\n')
                        {
                            text.Append('\n');
                            boxes.Add(default);
                        }

                        continue;
                    }

                    FS_RECTF box;
                    bool found = PdfiumNative.FPDFText_GetLooseCharBox(textPage, i, &box) != 0 && box.Right > box.Left && box.Top > box.Bottom;
                    text.Append(c);
                    boxes.Add(found ? geometry.ToDisplay(box.Left, box.Bottom, box.Right, box.Top) : default);
                }

                return new PageCharacters(text.ToString(), boxes);
            }
            finally
            {
                PdfiumNative.FPDFText_ClosePage(textPage);
            }
        }
    }

    /// <summary>
    /// A page's text, line by line in reading order, each in runs of one size and style, and the
    /// pictures drawn on it at its top level (decisions for review, Q79). Text that is not shown
    /// (render mode 3, such as recognized text over a scan) is left out, as the scan's picture is in.
    /// </summary>
    public PageContent GetPageContent(int pageIndex)
    {
        lock (PdfiumLibrary.Sync)
        {
            nint page = GetLoadedPage(pageIndex);
            PageGeometry geometry = Geometry(page);
            var lines = new List<PageTextLine>();
            nint textPage = PdfiumNative.FPDFText_LoadPage(page);
            if (textPage != 0)
            {
                try
                {
                    int count = PdfiumNative.FPDFText_CountChars(textPage);
                    bool[]? hidden = count > 0 ? FindHiddenCharacters(textPage, count) : null;
                    var runs = new List<PageRun>();
                    var run = new System.Text.StringBuilder();
                    (double Size, bool Bold, bool Italic) style = default;
                    double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;

                    void EndRun()
                    {
                        if (run.Length > 0)
                        {
                            runs.Add(new PageRun(run.ToString(), style.Size, style.Bold, style.Italic));
                            run.Clear();
                        }
                    }

                    void EndLine()
                    {
                        EndRun();
                        if (runs.Count > 0 && string.Concat(runs.Select(r => r.Text)).Trim().Length > 0 && left <= right)
                        {
                            lines.Add(new PageTextLine(new PageRect(left, top, right, bottom), [.. runs]));
                        }

                        runs.Clear();
                        left = top = double.MaxValue;
                        right = bottom = double.MinValue;
                    }

                    for (int i = 0; i < count; i++)
                    {
                        char c = (char)PdfiumNative.FPDFText_GetUnicode(textPage, i);
                        if (hidden is not null && hidden[i])
                        {
                            continue;
                        }

                        if (c == '\n')
                        {
                            EndLine();
                            continue;
                        }

                        if (c is '\r' or '\0')
                        {
                            continue;
                        }

                        int flags = 0;
                        PdfiumNative.FPDFText_GetFontInfo(textPage, i, null, new CULong(0), &flags);
                        int weight = PdfiumNative.FPDFText_GetFontWeight(textPage, i);
                        double size = Math.Round(PdfiumNative.FPDFText_GetFontSize(textPage, i), 1);
                        var now = (size > 0 ? size : style.Size, weight >= 600 || (flags & 0x40000) != 0, (flags & 0x40) != 0);
                        if (char.IsWhiteSpace(c) && run.Length > 0)
                        {
                            // A space keeps the style around it.
                            run.Append(' ');
                            continue;
                        }

                        if (now != style)
                        {
                            EndRun();
                            style = now;
                        }

                        run.Append(c);
                        FS_RECTF box;
                        if (PdfiumNative.FPDFText_GetLooseCharBox(textPage, i, &box) != 0 && box.Right > box.Left && box.Top > box.Bottom)
                        {
                            PageRect shown = geometry.ToDisplay(box.Left, box.Bottom, box.Right, box.Top);
                            left = Math.Min(left, shown.Left);
                            top = Math.Min(top, shown.Top);
                            right = Math.Max(right, shown.Right);
                            bottom = Math.Max(bottom, shown.Bottom);
                        }
                    }

                    EndLine();
                }
                finally
                {
                    PdfiumNative.FPDFText_ClosePage(textPage);
                }
            }

            return new PageContent(GetPageSize(pageIndex), lines, Pictures(page, geometry));
        }
    }

    // The page's top-level pictures, in the order drawn, each with its own pixels as BGRA.
    private static List<PagePicture> Pictures(nint page, PageGeometry geometry)
    {
        var pictures = new List<PagePicture>();
        int objects = PdfiumNative.FPDFPage_CountObjects(page);
        for (int i = 0; i < objects && pictures.Count < PageContent.MaxPictures; i++)
        {
            nint item = PdfiumNative.FPDFPage_GetObject(page, i);
            if (PdfiumNative.FPDFPageObj_GetType(item) != 3)
            {
                continue;
            }

            float l, b, r, t;
            if (PdfiumNative.FPDFPageObj_GetBounds(item, &l, &b, &r, &t) == 0 || r - l < 12 || t - b < 12)
            {
                continue;
            }

            nint bitmap = PdfiumNative.FPDFImageObj_GetBitmap(item);
            if (bitmap == 0)
            {
                continue;
            }

            try
            {
                int width = PdfiumNative.FPDFBitmap_GetWidth(bitmap), height = PdfiumNative.FPDFBitmap_GetHeight(bitmap);
                int format = PdfiumNative.FPDFBitmap_GetFormat(bitmap), stride = PdfiumNative.FPDFBitmap_GetStride(bitmap);
                if (width <= 0 || height <= 0 || (long)width * height > PageContent.MaxPicturePixels || format is < 1 or > 4)
                {
                    continue;
                }

                byte* pixels = (byte*)PdfiumNative.FPDFBitmap_GetBuffer(bitmap);
                byte[] bgra = new byte[width * height * 4];
                for (int y = 0; y < height; y++)
                {
                    byte* row = pixels + ((long)y * stride);
                    for (int x = 0; x < width; x++)
                    {
                        int o = ((y * width) + x) * 4;
                        switch (format)
                        {
                            case 1:
                                bgra[o] = bgra[o + 1] = bgra[o + 2] = row[x];
                                bgra[o + 3] = 255;
                                break;
                            case 2:
                                bgra[o] = row[x * 3];
                                bgra[o + 1] = row[(x * 3) + 1];
                                bgra[o + 2] = row[(x * 3) + 2];
                                bgra[o + 3] = 255;
                                break;
                            default:
                                bgra[o] = row[x * 4];
                                bgra[o + 1] = row[(x * 4) + 1];
                                bgra[o + 2] = row[(x * 4) + 2];
                                bgra[o + 3] = format == 4 ? row[(x * 4) + 3] : (byte)255;
                                break;
                        }
                    }
                }

                pictures.Add(new PagePicture(geometry.ToDisplay(l, b, r, t), width, height, bgra));
            }
            finally
            {
                PdfiumNative.FPDFBitmap_Destroy(bitmap);
            }
        }

        return pictures;
    }

    // The text rectangles of a character range, as they appear on the page as shown.
    private static PageRect[] Rectangles(nint textPage, int start, int count, PageGeometry geometry)
    {
        int rects = PdfiumNative.FPDFText_CountRects(textPage, start, count);
        var result = new List<PageRect>(Math.Max(rects, 0));
        for (int r = 0; r < rects; r++)
        {
            double left, top, right, bottom;
            if (PdfiumNative.FPDFText_GetRect(textPage, r, &left, &top, &right, &bottom) != 0)
            {
                result.Add(geometry.ToDisplay(left, bottom, right, top));
            }
        }

        return [.. result];
    }

    // A line made of the characters in [start, end) that are not hidden: usually all of them, as
    // one run. Hidden characters split the line into runs, whose text and bounds are joined.
    private static TextLine? VisibleLine(nint textPage, char[] text, int start, int end, bool[]? hidden, PageGeometry geometry)
    {
        var visible = new System.Text.StringBuilder();
        (double Left, double Top, double Right, double Bottom)? bounds = null;
        int run = start;
        for (int k = start; k <= end; k++)
        {
            if (k < end && hidden?[k] != true)
            {
                continue;
            }

            if (k > run)
            {
                visible.Append(text, run, k - run);
                if (TryGetBounds(textPage, run, k - run, geometry) is { } b)
                {
                    bounds = bounds is { } u
                        ? (Math.Min(u.Left, b.Left), Math.Min(u.Top, b.Top), Math.Max(u.Right, b.Right), Math.Max(u.Bottom, b.Bottom))
                        : b;
                }
            }

            run = k + 1;
        }

        string lineText = visible.ToString().Trim();
        return lineText.Length > 0 && bounds is { } r ? new TextLine(lineText, r.Left, r.Top, r.Right, r.Bottom) : null;
    }

    // For a tagged page, each character's place in reading order: the position of its marked
    // content in a depth-first walk of the page's structure tree, or -1 for untagged characters.
    // Null when the page has no structure tree with marked content. Untagged pages keep the
    // engine's order, which is the order the file draws them.
    private static int[]? ReadingRanks(nint page, nint textPage, int count)
    {
        nint tree = PdfiumNative.FPDF_StructTree_GetForPage(page);
        if (tree == 0)
        {
            return null;
        }

        try
        {
            var rankOfContent = new Dictionary<int, int>();
            int children = PdfiumNative.FPDF_StructTree_CountChildren(tree);
            for (int c = 0; c < children; c++)
            {
                WalkStructure(PdfiumNative.FPDF_StructTree_GetChildAtIndex(tree, c), rankOfContent, depth: 0);
            }

            if (rankOfContent.Count == 0)
            {
                return null;
            }

            var ranks = new int[count];
            var byObject = new Dictionary<nint, int>();
            for (int k = 0; k < count; k++)
            {
                nint textObject = PdfiumNative.FPDFText_GetTextObject(textPage, k);
                if (textObject == 0)
                {
                    ranks[k] = -1;
                    continue;
                }

                if (!byObject.TryGetValue(textObject, out int rank))
                {
                    int content = PdfiumNative.FPDFPageObj_GetMarkedContentID(textObject);
                    rank = content >= 0 && rankOfContent.TryGetValue(content, out int found) ? found : -1;
                    byObject[textObject] = rank;
                }

                ranks[k] = rank;
            }

            return ranks;
        }
        finally
        {
            PdfiumNative.FPDF_StructTree_Close(tree);
        }
    }

    // Records marked-content IDs in the order a reader meets them. The depth limit guards against
    // malformed trees.
    private static void WalkStructure(nint element, Dictionary<int, int> rankOfContent, int depth)
    {
        if (element == 0 || depth > 256)
        {
            return;
        }

        int children = PdfiumNative.FPDF_StructElement_CountChildren(element);
        for (int i = 0; i < children; i++)
        {
            nint child = PdfiumNative.FPDF_StructElement_GetChildAtIndex(element, i);
            if (child != 0)
            {
                WalkStructure(child, rankOfContent, depth + 1);
            }
            else if (PdfiumNative.FPDF_StructElement_GetChildMarkedContentID(element, i) is int content and >= 0)
            {
                rankOfContent.TryAdd(content, rankOfContent.Count);
            }
        }
    }

    // The earliest reading position of the line's visible characters, or -1 if none is tagged.
    private static int LineRank(int[] ranks, bool[]? hidden, int start, int end)
    {
        int best = -1;
        for (int k = start; k < end; k++)
        {
            if (ranks[k] >= 0 && hidden?[k] != true && (best < 0 || ranks[k] < best))
            {
                best = ranks[k];
            }
        }

        return best;
    }

    // Which characters are in a layer that is off by default, or null when none are. Characters
    // PDFium generates, such as line breaks, have no text object and count as visible.
    private bool[]? FindHiddenCharacters(nint textPage, int count)
    {
        if (FindHiddenLayers is null)
        {
            return null;
        }

        bool[]? hidden = null;
        var byObject = new Dictionary<nint, bool>();
        for (int k = 0; k < count; k++)
        {
            nint textObject = PdfiumNative.FPDFText_GetTextObject(textPage, k);
            if (textObject == 0)
            {
                continue;
            }

            if (!byObject.TryGetValue(textObject, out bool isHidden))
            {
                isHidden = InHiddenLayer(textObject);
                byObject[textObject] = isHidden;
            }

            if (isHidden)
            {
                hidden ??= new bool[count];
                hidden[k] = true;
            }
        }

        return hidden;
    }

    // "/OC /Layer BDC ... EMC" gives the objects inside an "OC" mark whose parameters are the
    // layer's dictionary, so its /Name is readable. Not covered, and so counted as visible:
    // membership dictionaries (OCMDs), which have no /Name; form XObjects and images hidden by their
    // own /OC entry; and two layers that share a name, one of them on (the finder leaves such names out).
    private bool InHiddenLayer(nint pageObject)
    {
        int marks = PdfiumNative.FPDFPageObj_CountMarks(pageObject);
        for (int m = 0; m < marks; m++)
        {
            nint mark = PdfiumNative.FPDFPageObj_GetMark(pageObject, new CULong((uint)m));
            if (mark == 0 || MarkText(mark, key: null) != "OC" || MarkText(mark, key: "Name") is not { } layer)
            {
                continue;
            }

            _hiddenLayers ??= FindHiddenLayers!(new ReadOnlySpan<byte>(_buffer, _length));
            if (_hiddenLayers.Contains(layer))
            {
                return true;
            }
        }

        return false;
    }

    // The mark's name (key null) or one of its string parameters, or null if there is none.
    private static string? MarkText(nint mark, string? key)
    {
        CULong size;
        int found = key is null
            ? PdfiumNative.FPDFPageObjMark_GetName(mark, null, default, &size)
            : PdfiumNative.FPDFPageObjMark_GetParamStringValue(mark, key, null, default, &size);
        if (found == 0 || size.Value < 2)
        {
            return null;
        }

        var buffer = new char[(int)size.Value / 2];
        fixed (char* p = buffer)
        {
            found = key is null
                ? PdfiumNative.FPDFPageObjMark_GetName(mark, p, size, &size)
                : PdfiumNative.FPDFPageObjMark_GetParamStringValue(mark, key, p, size, &size);
        }

        return found == 0 ? null : new string(buffer).TrimEnd('\0');
    }

    /// <summary>Union of the text rectangles of a character range, as it appears on the page as shown.</summary>
    private static (double Left, double Top, double Right, double Bottom)? TryGetBounds(nint textPage, int start, int count, PageGeometry geometry)
    {
        int rects = PdfiumNative.FPDFText_CountRects(textPage, start, count);
        double left = double.MaxValue, top = double.MinValue, right = double.MinValue, bottom = double.MaxValue;
        for (int r = 0; r < rects; r++)
        {
            double rl, rt, rr, rb;
            if (PdfiumNative.FPDFText_GetRect(textPage, r, &rl, &rt, &rr, &rb) == 0)
            {
                continue;
            }

            left = Math.Min(left, rl);
            right = Math.Max(right, rr);
            top = Math.Max(top, rt);
            bottom = Math.Min(bottom, rb);
        }

        if (left > right)
        {
            return null;
        }

        PageRect shown = geometry.ToDisplay(left, bottom, right, top);
        return (shown.Left, shown.Top, shown.Right, shown.Bottom);
    }

    public void RenderRegion(int pageIndex, double pixelsPerPoint, PixelRegion region, Span<byte> bgra) =>
        RenderRegion(pageIndex, pixelsPerPoint, region, bgra, annotations: true);

    /// <summary>As <see cref="RenderRegion(int, double, PixelRegion, Span{byte})"/>; without <paramref name="annotations"/>, comments are left out (Q81) and form fields still drawn.</summary>
    public void RenderRegion(int pageIndex, double pixelsPerPoint, PixelRegion region, Span<byte> bgra, bool annotations)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelsPerPoint);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(region.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(region.Height);
        int stride = region.Width * 4;
        ArgumentOutOfRangeException.ThrowIfLessThan(bgra.Length, stride * region.Height, nameof(bgra));

        lock (PdfiumLibrary.Sync)
        {
            var (pageWidth, pageHeight) = GetPageSize(pageIndex).ToPixels(pixelsPerPoint);
            nint page = GetLoadedPage(pageIndex);
            fixed (byte* pixels = bgra)
            {
                nint bitmap = PdfiumNative.FPDFBitmap_CreateEx(
                    region.Width, region.Height, PdfiumNative.FPDFBitmap_BGRA, pixels, stride);
                if (bitmap == 0)
                {
                    throw new InvalidOperationException("PDFium could not wrap the render buffer.");
                }

                try
                {
                    // Rendering the whole scaled page offset by the region's origin makes
                    // PDFium draw only the part that falls inside the bitmap.
                    PdfiumNative.FPDFBitmap_FillRect(bitmap, 0, 0, region.Width, region.Height, new CULong(0xFFFFFFFF));
                    PdfiumNative.FPDF_RenderPageBitmap(
                        bitmap, page, -region.Left, -region.Top, pageWidth, pageHeight, 0, annotations ? PdfiumNative.FPDF_ANNOT : 0);
                    if (_form != 0)
                    {
                        // Form fields, which the call above leaves out (Q59).
                        PdfiumNative.FPDF_FFLDraw(_form, bitmap, page, -region.Left, -region.Top, pageWidth, pageHeight, 0, PdfiumNative.FPDF_ANNOT);
                    }
                }
                finally
                {
                    PdfiumNative.FPDFBitmap_Destroy(bitmap);
                }
            }
        }
    }

    /// <summary>
    /// Draws a page onto a Windows device context, such as a printer's, as GDI drawing commands.
    /// The rectangle is in device units; rotate is in quarter turns clockwise.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void RenderToDeviceContext(nint deviceContext, int pageIndex, int x, int y, int width, int height, int rotate)
    {
        lock (PdfiumLibrary.Sync)
        {
            nint page = GetLoadedPage(pageIndex);
            PdfiumNative.FPDF_RenderPage(
                deviceContext, page, x, y, width, height, rotate, PdfiumNative.FPDF_ANNOT | PdfiumNative.FPDF_PRINTING);
        }
    }

    /// <summary>Counts the top-level page objects of every kind.</summary>
    public int CountObjects(int pageIndex)
    {
        lock (PdfiumLibrary.Sync)
        {
            ThrowIfInvalidPage(pageIndex);
            return PdfiumNative.FPDFPage_CountObjects(GetLoadedPage(pageIndex));
        }
    }

    /// <summary>Counts the top-level page objects of one kind. Used by fixture tests.</summary>
    public int CountObjects(int pageIndex, PdfiumObjectKind kind)
    {
        lock (PdfiumLibrary.Sync)
        {
            ThrowIfInvalidPage(pageIndex);
            nint page = GetLoadedPage(pageIndex);
            int matches = 0;
            int total = PdfiumNative.FPDFPage_CountObjects(page);
            for (int i = 0; i < total; i++)
            {
                if (PdfiumNative.FPDFPageObj_GetType(PdfiumNative.FPDFPage_GetObject(page, i)) == (int)kind)
                {
                    matches++;
                }
            }

            return matches;
        }
    }

    public int CountAnnotations(int pageIndex)
    {
        lock (PdfiumLibrary.Sync)
        {
            ThrowIfInvalidPage(pageIndex);
            return PdfiumNative.FPDFPage_GetAnnotCount(GetLoadedPage(pageIndex));
        }
    }

    /// <summary>A document information value such as "Title" or "Author"; empty if absent.</summary>
    public string GetMetadata(string tag)
    {
        lock (PdfiumLibrary.Sync)
        {
            ThrowIfDisposed();
            int needed = (int)PdfiumNative.FPDF_GetMetaText(_document, tag, null, new CULong(0)).Value;
            if (needed <= 2)
            {
                return string.Empty;
            }

            var buffer = new char[needed / 2];
            fixed (char* p = buffer)
            {
                PdfiumNative.FPDF_GetMetaText(_document, tag, p, new CULong((uint)needed));
            }

            return new string(buffer, 0, buffer.Length - 1);
        }
    }

    public DocumentInfo GetDocumentInfo()
    {
        var metadata = new Dictionary<string, string>();
        foreach (string key in DocumentInfo.Keys)
        {
            string value = GetMetadata(key);
            if (value.Length > 0)
            {
                metadata[key] = value;
            }
        }

        lock (PdfiumLibrary.Sync)
        {
            ThrowIfDisposed();
            int version = 0;
            string? pdfVersion = PdfiumNative.FPDF_GetFileVersion(_document, &version) != 0 && version > 0
                ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{version / 10}.{version % 10}")
                : null;
            bool encrypted = PdfiumNative.FPDF_GetSecurityHandlerRevision(_document) >= 0;

            // CULong is 64-bit on Linux and macOS; the permission bits are the low 32.
            uint bits = unchecked((uint)PdfiumNative.FPDF_GetDocPermissions(_document).Value);
            PdfPermissions permissions = encrypted ? DocumentInfo.FromPermissionBits(bits) : DocumentInfo.AllPermitted;
            bool tagged = PdfiumNative.FPDFCatalog_IsTagged(_document) != 0;
            return new DocumentInfo(metadata, pdfVersion, encrypted, permissions, tagged);
        }
    }

    public IReadOnlyList<OutlineItem> GetOutline()
    {
        lock (PdfiumLibrary.Sync)
        {
            ThrowIfDisposed();
            int budget = OutlineItem.MaxItems;
            return OutlineChildren(0, 0, ref budget, []);
        }
    }

    private List<OutlineItem> OutlineChildren(nint parent, int depth, ref int budget, HashSet<nint> visited)
    {
        var items = new List<OutlineItem>();
        if (depth >= OutlineItem.MaxDepth)
        {
            return items;
        }

        for (nint bookmark = PdfiumNative.FPDFBookmark_GetFirstChild(_document, parent);
             bookmark != 0 && budget > 0 && visited.Add(bookmark);
             bookmark = PdfiumNative.FPDFBookmark_GetNextSibling(_document, bookmark))
        {
            budget--;
            var (page, top) = BookmarkTarget(bookmark);
            items.Add(new OutlineItem(BookmarkTitle(bookmark), page, top, OutlineChildren(bookmark, depth + 1, ref budget, visited)));
        }

        return items;
    }

    private static string BookmarkTitle(nint bookmark)
    {
        int needed = (int)Math.Min(PdfiumNative.FPDFBookmark_GetTitle(bookmark, null, new CULong(0)).Value, 64 * 1024);
        if (needed <= 2)
        {
            return string.Empty;
        }

        var buffer = new char[needed / 2];
        fixed (char* p = buffer)
        {
            PdfiumNative.FPDFBookmark_GetTitle(bookmark, p, new CULong((uint)needed));
        }

        return new string(buffer, 0, buffer.Length - 1).Trim();
    }

    // Only destinations in this document: a go-to action's, or for an entry without an action its
    // own. Any other action, such as a link to a website, has no target here. FPDFBookmark_GetDest
    // alone also returns the destination of an entry pointing into another file (finding 59).
    private (int? Page, double? Top) BookmarkTarget(nint bookmark)
    {
        nint action = PdfiumNative.FPDFBookmark_GetAction(bookmark);
        nint destination = action == 0
            ? PdfiumNative.FPDFBookmark_GetDest(_document, bookmark)
            : PdfiumNative.FPDFAction_GetType(action).Value == PdfiumNative.PDFACTION_GOTO ? PdfiumNative.FPDFAction_GetDest(_document, action) : 0;

        if (destination == 0)
        {
            return (null, null);
        }

        int page = PdfiumNative.FPDFDest_GetDestPageIndex(_document, destination);
        if (page < 0 || page >= PdfiumNative.FPDF_GetPageCount(_document))
        {
            return (null, null);
        }

        int hasX, hasY, hasZoom;
        float x, y, zoom;
        double? top = null;
        if (PdfiumNative.FPDFDest_GetLocationInPage(destination, &hasX, &hasY, &hasZoom, &x, &y, &zoom) != 0 && hasY != 0)
        {
            double height = GetPageSize(page).Height;
            top = Math.Clamp(height - y, 0, height);
        }

        return (page, top);
    }

    public IReadOnlyList<RawSignature> GetSignatures()
    {
        lock (PdfiumLibrary.Sync)
        {
            ThrowIfDisposed();
            int count = Math.Min(PdfiumNative.FPDF_GetSignatureCount(_document), DocumentSignature.MaxListed);
            var signatures = new List<RawSignature>(Math.Max(count, 0));
            for (int i = 0; i < count; i++)
            {
                nint signature = PdfiumNative.FPDF_GetSignatureObject(_document, i);
                if (signature == 0)
                {
                    continue;
                }

                byte[] contents = Bytes((b, l) => PdfiumNative.FPDFSignatureObj_GetContents(signature, (byte*)b, l), 16 * 1024 * 1024);
                int ranges = (int)Math.Min(PdfiumNative.FPDFSignatureObj_GetByteRange(signature, null, new CULong(0)).Value, 64);
                int[] range = new int[ranges];
                fixed (int* r = range)
                {
                    PdfiumNative.FPDFSignatureObj_GetByteRange(signature, r, new CULong((uint)ranges));
                }

                string subFilter = Ascii(Bytes((b, l) => PdfiumNative.FPDFSignatureObj_GetSubFilter(signature, (byte*)b, l), 1024));
                string time = Ascii(Bytes((b, l) => PdfiumNative.FPDFSignatureObj_GetTime(signature, (byte*)b, l), 1024));
                byte[] reason = Bytes((b, l) => PdfiumNative.FPDFSignatureObj_GetReason(signature, (byte*)b, l), 64 * 1024);
                string reasonText = System.Text.Encoding.Unicode.GetString(reason).TrimEnd('\0');
                signatures.Add(new RawSignature(contents, [.. range.Select(n => (long)n)], subFilter, reasonText.Length <= 1_000 ? reasonText : reasonText[..1_000], time));
            }

            return signatures;
        }
    }

    // A value PDFium writes into a buffer after saying how long it is; none past the limit.
    private static byte[] Bytes(Func<nint, CULong, CULong> read, int limit)
    {
        int length = (int)Math.Min(read(0, new CULong(0)).Value, (ulong)limit);
        byte[] buffer = new byte[Math.Max(length, 0)];
        fixed (byte* b = buffer)
        {
            if (length > 0)
            {
                read((nint)b, new CULong((uint)length));
            }
        }

        return buffer;
    }

    private static string Ascii(byte[] bytes) => System.Text.Encoding.ASCII.GetString(bytes).TrimEnd('\0');

    public IReadOnlyList<PageLink> GetLinks(int pageIndex)
    {
        lock (PdfiumLibrary.Sync)
        {
            ThrowIfDisposed();
            nint page = GetLoadedPage(pageIndex);
            PageGeometry geometry = Geometry(page);
            var links = new List<PageLink>();
            int position = 0;
            nint link;
            while (links.Count < PageLink.MaxPerPage && PdfiumNative.FPDFLink_Enumerate(page, &position, &link) != 0)
            {
                FS_RECTF rect;
                if (link == 0 || PdfiumNative.FPDFLink_GetAnnotRect(link, &rect) == 0
                    || !float.IsFinite(rect.Left + rect.Top + rect.Right + rect.Bottom))
                {
                    continue;
                }

                PageRect bounds = geometry.ToDisplay(
                    Math.Min(rect.Left, rect.Right), Math.Min(rect.Bottom, rect.Top), Math.Max(rect.Left, rect.Right), Math.Max(rect.Bottom, rect.Top));
                if (bounds.Right - bounds.Left > 0 && bounds.Bottom - bounds.Top > 0)
                {
                    links.Add(LinkOf(link, bounds));
                }
            }

            return links;
        }
    }

    // A link's action decides what it does; only a link without one uses its own destination.
    // FPDFLink_GetDest alone also returns the destination of a link to another file, which names a
    // page of that file, not of this one (finding 59).
    private PageLink LinkOf(nint link, PageRect bounds)
    {
        nint action = PdfiumNative.FPDFLink_GetAction(link);
        uint type = action == 0 ? 0 : (uint)PdfiumNative.FPDFAction_GetType(action).Value;
        nint destination = action == 0
            ? PdfiumNative.FPDFLink_GetDest(_document, link)
            : type == PdfiumNative.PDFACTION_GOTO ? PdfiumNative.FPDFAction_GetDest(_document, action) : 0;

        if (destination != 0 && DestinationTarget(destination) is { } target)
        {
            return new PageLink(bounds, LinkKind.GoTo, target.Page, target.Top, string.Empty);
        }

        if (type == PdfiumNative.PDFACTION_URI)
        {
            int needed = (int)Math.Min(PdfiumNative.FPDFAction_GetURIPath(_document, action, null, new CULong(0)).Value, LinkAddress.MaxLength + 1);
            if (needed > 1)
            {
                var buffer = new byte[needed];
                fixed (byte* p = buffer)
                {
                    PdfiumNative.FPDFAction_GetURIPath(_document, action, p, new CULong((uint)needed));
                }

                // Longer than the longest address considered: kept too long, so it is not opened.
                string address = System.Text.Encoding.UTF8.GetString(buffer, 0, needed - 1);
                return new PageLink(bounds, LinkKind.Address, null, null, address);
            }
        }

        return new PageLink(bounds, LinkKind.Other, null, null, string.Empty);
    }

    // The page a destination names, and the point on it as shown, if it gives one.
    private (int Page, double? Top)? DestinationTarget(nint destination)
    {
        int page = PdfiumNative.FPDFDest_GetDestPageIndex(_document, destination);
        if (page < 0 || page >= PdfiumNative.FPDF_GetPageCount(_document))
        {
            return null;
        }

        int hasX, hasY, hasZoom;
        float x, y, zoom;
        if (PdfiumNative.FPDFDest_GetLocationInPage(destination, &hasX, &hasY, &hasZoom, &x, &y, &zoom) == 0 || hasY == 0 || !float.IsFinite(y))
        {
            return (page, null);
        }

        PageGeometry target = Geometry(GetLoadedPage(page));
        double left = hasX != 0 && float.IsFinite(x) ? x : target.Left;
        (double _, double top) = target.ToDisplay(left, y);
        return (page, Math.Clamp(top, 0, target.DisplaySize.Height));
    }

    public int AttachmentCount
    {
        get
        {
            lock (PdfiumLibrary.Sync)
            {
                ThrowIfDisposed();
                return PdfiumNative.FPDFDoc_GetAttachmentCount(_document);
            }
        }
    }

    public void Dispose()
    {
        lock (PdfiumLibrary.Sync)
        {
            foreach (var (_, page) in _loadedPages)
            {
                ClosePage(page);
            }

            _loadedPages.Clear();
            CloseForm();

            if (_document != 0)
            {
                PdfiumNative.FPDF_CloseDocument(_document);
                _document = 0;
            }

            if (_buffer != null)
            {
                NativeMemory.Free(_buffer);
                _buffer = null;
            }
        }
    }

    /// <summary>Returns a loaded page, most recently used last. Caller holds Sync.</summary>
    private nint GetLoadedPage(int pageIndex)
    {
        ThrowIfInvalidPage(pageIndex);
        int found = _loadedPages.FindIndex(p => p.Index == pageIndex);
        if (found >= 0)
        {
            var entry = _loadedPages[found];
            _loadedPages.RemoveAt(found);
            _loadedPages.Add(entry);
            return entry.Page;
        }

        nint form = ViewForm();
        nint page = PdfiumNative.FPDF_LoadPage(_document, pageIndex);
        if (page == 0)
        {
            throw new InvalidOperationException($"PDFium could not load page {pageIndex}.");
        }

        if (form != 0)
        {
            PdfiumNative.FORM_OnAfterLoadPage(page, form);
        }

        if (_loadedPages.Count == LoadedPageCapacity)
        {
            ClosePage(_loadedPages[0].Page);
            _loadedPages.RemoveAt(0);
        }

        _loadedPages.Add((pageIndex, page));
        return page;
    }

    private void ThrowIfInvalidPage(int pageIndex)
    {
        ThrowIfDisposed();
        int count = PdfiumNative.FPDF_GetPageCount(_document);
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, count);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_document == 0, this);
}
