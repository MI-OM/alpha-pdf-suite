using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;

namespace PdfSuite.Pdf.Redaction;

/// <summary>
/// Find and Replace in a document's text (decisions for review, Q58).
/// <para>
/// PDFium finds the matches, exactly as Find does, and says which of the page's text objects each
/// character belongs to. Those objects are, in order, the page content's text-showing operators
/// (Tj, TJ, ' and "), so each match is traced to the character codes that draw it. Only the operators
/// that change are rewritten, with the replacement's codes in the same font; the rest of the page's
/// content is kept byte for byte, so spacing (Tc, Tw, Tz, kerning) and everything else stay as they
/// were. PDFium's own page rewriting is not used: it drops character and word spacing (spike results,
/// "Find and Replace").
/// </para>
/// <para>
/// The rest of the line moves by the difference in width, as in a word processor: text later in the
/// same operator moves by itself, and each later piece of text on the same baseline that is placed
/// on its own is moved with a kerning number before it, which moves nothing on any other line. Lines
/// are not re-wrapped, so a longer replacement can reach past the margin; the result counts the
/// changed pages' lines that now reach further right than any line on the page did (Q74), so the
/// reader can be told.
/// </para>
/// <para>
/// A letter the document's font cannot show (a subset font has only the letters its document used)
/// is set in the nearest standard font (Helvetica, Times or Courier), and the font switches back
/// after it. Nothing is kept unless it checks out: each operator's codes must read as PDFium reads
/// them, and PDFium must then read each changed page as the original with the replacements in place,
/// every other character where it was, and the rest of each changed line where it should be. A page
/// that fails is planned again without moving the rest of its lines, and if that fails, left as it was.
/// </para>
/// <para>
/// Not replaced: text in form XObjects; text not shown (render modes 3 and 7, such as a scanned
/// page's recognised text, whose picture would still show the old words); fonts other than one-byte
/// simple fonts and Identity-H composite fonts; and anything else that does not check out.
/// </para>
/// </summary>
public static partial class TextReplacer
{
    private const int MaxStateDepth = 256;

    // How far a character on a changed line may be from where it should now be; any other character
    // may not move at all, within rounding.
    private const double LineTolerance = 0.75;
    private const double StillTolerance = 0.01;

    /// <exception cref="DocumentChangeNotAllowedException">The document's permissions do not allow changes.</exception>
    public static TextReplaceResult Replace(PdfiumDocument document, PageSource source, TextReplaceRequest request)
    {
        ArgumentException.ThrowIfNullOrEmpty(request.Query);
        if (request.Query.Length > TextReplaceRequest.MaxLength || request.Replacement.Length > TextReplaceRequest.MaxLength)
        {
            throw new ArgumentException("The text is too long.", nameof(request));
        }

        if (request.Replacement.Any(char.IsControl))
        {
            throw new ArgumentException("The replacement cannot contain line breaks or tabs.", nameof(request));
        }

        Dictionary<string, HashSet<char>>? documentCharacters = null;
        bool InDocument(string font, char c) => (documentCharacters ??= CharactersByFont(document)).TryGetValue(font, out HashSet<char>? set) && set.Contains(c);

        using QpdfEdit edit = QpdfEdit.Open(source.Pdf, source.Password);
        if (!edit.AllowsOtherChanges && !source.OwnerAccess)
        {
            throw new DocumentChangeNotAllowedException();
        }

        edit.PushInheritedPageAttributes();
        IEnumerable<int> pages = request.Page is int only ? [only] : Enumerable.Range(0, document.PageCount);
        var plans = new List<PagePlan>();
        foreach (int pageIndex in pages.Where(p => p >= 0 && p < document.PageCount))
        {
            plans.Add(new PagePlanner(document, edit, pageIndex, request, InDocument, reflow: true).Plan());
        }

        // Each failure turns a plan that moves the rest of its lines into one that does not, or that
        // one into none, so this ends.
        byte[]? result = null;
        while (plans.Any(p => p.Content is not null))
        {
            List<PagePlan> changed = [.. plans.Where(p => p.Content is not null)];
            byte[] written = Write(source, changed);
            List<PagePlan> failed = Check(written, source.Password, changed);
            if (failed.Count == 0)
            {
                result = written;
                break;
            }

            foreach (PagePlan plan in failed)
            {
                plans[plans.IndexOf(plan)] = plan.Reflowed
                    ? new PagePlanner(document, edit, plan.Page, request, InDocument, reflow: false).Plan()
                    : plan.Abandoned();
            }
        }

        int pastMargin = result is null ? 0 : PastMargin(document, result, source.Password, [.. plans.Where(p => p.Content is not null && p.Replaced > 0).Select(p => p.Page)]);
        return new TextReplaceResult(result, plans.Sum(p => p.Replaced), plans.Sum(p => p.WithStandardFont), plans.Sum(p => p.Hidden), plans.Sum(p => p.NotReplaced), pastMargin);
    }

    // Lines on the changed pages that now reach further right than any line on the page did before:
    // a longer replacement pushed past the text's right edge, as lines are not re-wrapped (Q74).
    private static int PastMargin(PdfiumDocument before, byte[] pdf, string? password, IReadOnlyList<int> pages)
    {
        if (pages.Count == 0)
        {
            return 0;
        }

        using var after = (PdfiumDocument)new PdfiumEngine().Open(pdf, password);
        int count = 0;
        foreach (int page in pages)
        {
            IReadOnlyList<TextLine> old = before.GetTextLines(page);
            if (old.Count == 0)
            {
                continue;
            }

            double edge = old.Max(l => l.Right);
            count += after.GetTextLines(page).Count(l => l.Right > edge + 1);
        }

        return count;
    }

    private static byte[] Write(PageSource source, IReadOnlyList<PagePlan> plans)
    {
        using QpdfEdit edit = QpdfEdit.Open(source.Pdf, source.Password);
        edit.PushInheritedPageAttributes();
        foreach (PagePlan plan in plans)
        {
            QpdfObject page = edit.Page(plan.Page);
            edit.Set(page, "/Contents", edit.NewStream(plan.Content!));
            if (plan.StandardFonts.Count == 0)
            {
                continue;
            }

            QpdfObject resources = edit.Get(page, "/Resources");
            if (!edit.IsDictionary(resources))
            {
                resources = edit.NewDictionary();
                edit.Set(page, "/Resources", resources);
            }

            QpdfObject fonts = edit.Get(resources, "/Font");
            if (!edit.IsDictionary(fonts))
            {
                fonts = edit.NewDictionary();
                edit.Set(resources, "/Font", fonts);
            }

            foreach ((string key, string baseFont) in plan.StandardFonts)
            {
                if (edit.Has(fonts, "/" + key))
                {
                    continue;
                }

                QpdfObject font = edit.NewDictionary();
                edit.Set(font, "/Type", edit.NewName("/Font"));
                edit.Set(font, "/Subtype", edit.NewName("/Type1"));
                edit.Set(font, "/BaseFont", edit.NewName("/" + baseFont));
                edit.Set(font, "/Encoding", edit.NewName("/WinAnsiEncoding"));
                edit.Set(fonts, "/" + key, edit.MakeIndirect(font));
            }
        }

        return edit.Save();
    }

    // The plans whose page PDFium does not read as planned: the text, and where each character is.
    private static List<PagePlan> Check(byte[] pdf, string? password, IReadOnlyList<PagePlan> plans)
    {
        var failed = new List<PagePlan>();
        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf, password);
        foreach (PagePlan plan in plans)
        {
            PageTextObjects info = document.GetTextObjects(plan.Page);
            int n = 0;
            bool good = true;
            for (int i = 0; i < info.Text.Length && good; i++)
            {
                if (info.Owners[i] == PageTextObjects.Generated)
                {
                    continue;
                }

                if (n >= plan.Expected.Count)
                {
                    good = false;
                    break;
                }

                Expectation e = plan.Expected[n++];
                good = info.Text[i] == e.Character
                    && (double.IsNaN(e.Tolerance) || (Math.Abs(info.X[i] - e.X) <= e.Tolerance && Math.Abs(info.Y[i] - e.Y) <= e.Tolerance));
            }

            if (!good || n != plan.Expected.Count)
            {
                failed.Add(plan);
            }
        }

        return failed;
    }

    // The characters each font shows anywhere in the document; a subset font has glyphs for these.
    private static Dictionary<string, HashSet<char>> CharactersByFont(PdfiumDocument document)
    {
        var characters = new Dictionary<string, HashSet<char>>(StringComparer.Ordinal);
        for (int page = 0; page < document.PageCount; page++)
        {
            PageTextObjects info = document.GetTextObjects(page);
            for (int i = 0; i < info.Text.Length; i++)
            {
                if (info.Fonts[i] >= 0)
                {
                    string font = info.FontNames[info.Fonts[i]];
                    if (!characters.TryGetValue(font, out HashSet<char>? set))
                    {
                        characters[font] = set = [];
                    }

                    set.Add(info.Text[i]);
                }
            }
        }

        return characters;
    }

    // "ABCDEF+Name": a subset, holding only the glyphs its document used (ISO 32000-2 §9.9.2).
    [GeneratedRegex("^[A-Z]{6}\\+")]
    private static partial Regex SubsetPrefix();

    /// <summary>The standard font nearest to a font, by its name.</summary>
    internal static string StandardFontFor(string fontName)
    {
        string name = SubsetPrefix().Replace(fontName, string.Empty).ToLowerInvariant();
        bool Has(string part) => name.Contains(part, StringComparison.Ordinal);
        bool bold = Has("bold") || Has("black") || Has("heavy") || Has("demi");
        bool italic = Has("italic") || Has("oblique");
        if (Has("courier") || Has("mono") || Has("consol"))
        {
            return (bold, italic) switch { (true, true) => "Courier-BoldOblique", (true, false) => "Courier-Bold", (false, true) => "Courier-Oblique", _ => "Courier" };
        }

        bool serif = !Has("sans") && (Has("times") || Has("serif") || Has("georgia") || Has("garamond") || Has("cambria") || Has("palatino")
            || Has("book") || Has("minion") || Has("roman") || Has("cmr") || Has("lmroman"));
        if (serif)
        {
            return (bold, italic) switch { (true, true) => "Times-BoldItalic", (true, false) => "Times-Bold", (false, true) => "Times-Italic", _ => "Times-Roman" };
        }

        return (bold, italic) switch { (true, true) => "Helvetica-BoldOblique", (true, false) => "Helvetica-Bold", (false, true) => "Helvetica-Oblique", _ => "Helvetica" };
    }

    /// <summary>A character PDFium should read on a changed page, where, and how close; NaN when its place is not checked.</summary>
    private readonly record struct Expectation(char Character, double X, double Y, double Tolerance);

    /// <summary>One page's outcome: its new content (null when nothing changes), the standard fonts it adds, and what PDFium should then read.</summary>
    private sealed record PagePlan(
        int Page, byte[]? Content, IReadOnlyList<(string Key, string BaseFont)> StandardFonts, IReadOnlyList<Expectation> Expected,
        int Replaced, int WithStandardFont, int Hidden, int NotReplaced, bool Reflowed)
    {
        public PagePlan Abandoned() => this with { Content = null, Replaced = 0, WithStandardFont = 0, NotReplaced = NotReplaced + Replaced };
    }

    /// <summary>A text-showing operator PDFium makes a text object of, with the text state then in effect.</summary>
    private sealed class Show
    {
        public required Operation Operation { get; init; }

        public required int Ordinal { get; init; }

        public required string FontKey { get; init; }

        public required string FontSize { get; init; }

        public required double Size { get; init; }

        public required double CharSpacing { get; init; }

        public required double WordSpacing { get; init; }

        /// <summary>Which BT ... ET block it is in.</summary>
        public required int Block { get; init; }

        /// <summary>Whether it starts where the show before it in its block ended (no positioning between).</summary>
        public required bool Continues { get; init; }

        public List<ShowItem>? Items { get; set; }

        public bool Decoded { get; set; }

        // For each of PDFium's characters of this object, in order: its glyph and the piece of the glyph's text.
        public (int Glyph, int Piece, int Pieces)[]? Places { get; set; }

        public bool Mapped { get; set; }

        public List<ShowEdit> Edits { get; } = [];

        /// <summary>How far the show is moved along its baseline, in PDF units.</summary>
        public double Lead { get; set; }

        /// <summary>
        /// How far each kept glyph (by index) and each insertion (by the glyph it replaces) moves within
        /// the show, and the change in the show's whole width; null if a width it needs is unknown.
        /// </summary>
        public (Dictionary<int, double> Glyphs, Dictionary<int, double> Inserts, double Total)? Walk { get; set; }
    }

    private readonly record struct ShowItem(Glyph? Glyph, double Kern);

    /// <summary>Removes glyphs First to Last and puts the segments in their place.</summary>
    private sealed record ShowEdit(int First, int Last, IReadOnlyList<Segment> Segments);

    /// <summary>Codes in the show's own font, or in a standard font (its resource name and base font).</summary>
    private sealed record Segment(byte[] Codes, string? StandardKey, string? StandardFont, string Text);

    private sealed record PlannedMatch(int FirstChar, int LastChar, List<(int Show, int First, int Last)> Spans, List<Segment> Segments);

    /// <summary>A baseline with replacements on it, and how far text after each replacement moves.</summary>
    private sealed class Line(double y, double tolerance)
    {
        public double Y { get; } = y;

        public double Tolerance { get; } = tolerance;

        public bool Disabled { get; set; }

        public List<(double X, double Shift)> Shifts { get; } = [];

        public double ShiftBefore(double x) => Shifts.Where(s => s.X < x - 0.01).Sum(s => s.Shift);
    }

    private sealed class PagePlanner(PdfiumDocument document, QpdfEdit edit, int pageIndex, TextReplaceRequest request, Func<string, char, bool> inDocument, bool reflow)
    {
        private readonly Dictionary<string, FontCodec?> _codecs = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _standardKeys = new(StringComparer.Ordinal);
        private readonly List<(string Key, string BaseFont)> _standardFonts = [];
        private readonly List<Line> _lines = [];
        private PageTextObjects _info = null!;
        private List<int>[] _charsOf = [];
        private int[] _position = [];
        private int[] _twinOf = [];
        private QpdfObject _fonts;
        private bool _hasFonts;
        private HashSet<string> _fontKeys = [];

        private enum MatchOutcome
        {
            Replaced,
            Hidden,
            NotReplaced,
        }

        public PagePlan Plan()
        {
            IReadOnlyList<(int Start, int Length)> ranges = document.FindTextRanges(pageIndex, request.Query, request.MatchCase, request.WholeWords);
            if (request.Index is int index)
            {
                ranges = index >= 0 && index < ranges.Count ? [ranges[index]] : [];
            }

            PagePlan nothing = new(pageIndex, null, [], [], 0, 0, 0, 0, reflow);
            if (ranges.Count == 0)
            {
                return nothing;
            }

            _info = document.GetTextObjects(pageIndex);
            QpdfObject page = edit.Page(pageIndex);
            byte[]? content = ReadContent(page);
            List<Show>? shows = content is null ? null : FindShows(ContentParser.Parse(content), content);
            if (content is null || shows is null || shows.Count != _info.Objects.Count)
            {
                return nothing with { NotReplaced = ranges.Count };
            }

            ReadFontResources(page);
            _charsOf = new List<int>[shows.Count];
            for (int k = 0; k < shows.Count; k++)
            {
                _charsOf[k] = [];
            }

            // Each character's place among its object's characters.
            _position = new int[_info.Owners.Length];
            for (int i = 0; i < _info.Owners.Length; i++)
            {
                if (_info.Owners[i] >= 0)
                {
                    _position[i] = _charsOf[_info.Owners[i]].Count;
                    _charsOf[_info.Owners[i]].Add(i);
                }
            }

            var matches = new List<PlannedMatch>();
            int hidden = 0, notReplaced = 0;
            foreach ((int start, int length) in ranges)
            {
                switch (PlanMatch(shows, start, length, matches))
                {
                    case MatchOutcome.Hidden:
                        hidden++;
                        break;
                    case MatchOutcome.NotReplaced:
                        notReplaced++;
                        break;
                }
            }

            if (matches.Count == 0)
            {
                return nothing with { Hidden = hidden, NotReplaced = notReplaced };
            }

            FindTwins(shows);
            for (int j = 0; j < shows.Count; j++)
            {
                if (_twinOf[j] >= 0)
                {
                    shows[j].Items = Decode(shows[_twinOf[j]]);
                    shows[j].Edits.AddRange(shows[_twinOf[j]].Edits);
                }
            }

            Reflow(shows, matches);
            return new PagePlan(
                pageIndex, Rewrite(content, shows), [.. _standardFonts], Expected(shows, matches),
                matches.Count, matches.Count(m => m.Segments.Any(s => s.StandardKey is not null)), hidden, notReplaced, reflow);
        }

        private MatchOutcome PlanMatch(List<Show> shows, int start, int length, List<PlannedMatch> matches)
        {
            List<int> chars = [.. Enumerable.Range(start, length).Where(i => _info.Owners[i] != PageTextObjects.Generated)];
            if (chars.Count == 0 || chars.Any(i => _info.Owners[i] == PageTextObjects.Nested))
            {
                return MatchOutcome.NotReplaced;
            }

            if (chars.Any(i => _info.Objects[_info.Owners[i]].RenderMode is 3 or 7))
            {
                return MatchOutcome.Hidden;
            }

            // Each object the match touches, with the glyphs it covers there.
            var spans = new List<(int Show, int First, int Last)>();
            foreach (int i in chars)
            {
                int k = _info.Owners[i];
                if (!Map(shows[k]))
                {
                    return MatchOutcome.NotReplaced;
                }

                (int glyph, int piece, int pieces) = shows[k].Places![_position[i]];
                if ((i == chars[0] && piece != 0) || (i == chars[^1] && piece != pieces - 1))
                {
                    // The match starts or ends inside a ligature's letters.
                    return MatchOutcome.NotReplaced;
                }

                if (spans.Count > 0 && spans[^1].Show == k)
                {
                    if (glyph < spans[^1].Last)
                    {
                        return MatchOutcome.NotReplaced;
                    }

                    spans[^1] = (k, spans[^1].First, glyph);
                }
                else if (spans.Any(s => s.Show == k))
                {
                    return MatchOutcome.NotReplaced;
                }
                else
                {
                    spans.Add((k, glyph, glyph));
                }
            }

            if (spans.Any(s => shows[s.Show].Edits.Any(e => e.First <= s.Last && s.First <= e.Last)))
            {
                return MatchOutcome.NotReplaced;
            }

            string fontName = _info.FontNames.ElementAtOrDefault(_info.Objects[spans[0].Show].Font) ?? string.Empty;
            List<Segment>? segments = Segments(shows[spans[0].Show], fontName);
            if (segments is null)
            {
                return MatchOutcome.NotReplaced;
            }

            for (int s = 0; s < spans.Count; s++)
            {
                shows[spans[s].Show].Edits.Add(new ShowEdit(spans[s].First, spans[s].Last, s == 0 ? segments : []));
            }

            matches.Add(new PlannedMatch(chars[0], chars[^1], spans, segments));
            return MatchOutcome.Replaced;
        }

        // The replacement as runs in the show's font and, for letters it lacks, a standard font.
        private List<Segment>? Segments(Show show, string fontName)
        {
            FontCodec? codec = Codec(show.FontKey);
            if (codec is null)
            {
                return null;
            }

            bool subset = SubsetPrefix().IsMatch(fontName);
            var runs = new List<(bool Standard, StringBuilder Text)>();
            foreach (char c in request.Replacement)
            {
                // A subset font shows only letters its document uses somewhere.
                bool standard = !(codec.CanEncode(c) && (!subset || OnPage(fontName, c) || inDocument(fontName, c)));
                if (standard && !Encodings.InWinAnsi(c))
                {
                    return null;
                }

                if (runs.Count == 0 || runs[^1].Standard != standard)
                {
                    runs.Add((standard, new StringBuilder()));
                }

                runs[^1].Text.Append(c);
            }

            var segments = new List<Segment>(runs.Count);
            foreach ((bool standard, StringBuilder builder) in runs)
            {
                string text = builder.ToString();
                if (!standard)
                {
                    segments.Add(new Segment(codec.Encode(text)!, null, null, text));
                }
                else
                {
                    string baseFont = StandardFontFor(fontName);
                    segments.Add(new Segment(Encodings.EncodeWinAnsi(text)!, StandardKey(baseFont), baseFont, text));
                }
            }

            return segments;
        }

        private bool OnPage(string fontName, char c)
        {
            for (int i = 0; i < _info.Text.Length; i++)
            {
                if (_info.Text[i] == c && _info.Fonts[i] >= 0 && _info.FontNames[_info.Fonts[i]] == fontName)
                {
                    return true;
                }
            }

            return false;
        }

        // A resource name for a standard font: "FiyHelvetica" and so on, unless the page already uses
        // that name for another font.
        private string StandardKey(string baseFont)
        {
            if (_standardKeys.TryGetValue(baseFont, out string? key))
            {
                return key;
            }

            string stem = "Fiy" + baseFont.Replace("-", string.Empty, StringComparison.Ordinal);
            key = stem;
            for (int n = 2; _fontKeys.Contains(key) && !IsStandardFont(key, baseFont); n++)
            {
                key = stem + n.ToString(CultureInfo.InvariantCulture);
            }

            _standardKeys[baseFont] = key;
            _standardFonts.Add((key, baseFont));
            return key;
        }

        private bool IsStandardFont(string key, string baseFont)
        {
            QpdfObject font = _hasFonts ? edit.Get(_fonts, "/" + key) : default;
            return edit.IsDictionary(font) && edit.NameValue(edit.Get(font, "/BaseFont")) == "/" + baseFont;
        }

        // Decodes the show's glyphs and checks they read as PDFium reads the object; then each of
        // PDFium's characters knows its glyph.
        private bool Map(Show show)
        {
            if (show.Mapped)
            {
                return show.Places is not null;
            }

            show.Mapped = true;
            List<ShowItem>? items = Decode(show);
            if (items is null)
            {
                return false;
            }

            var places = new List<(int, int, int)>();
            var text = new StringBuilder();
            int glyph = 0;
            foreach (ShowItem item in items)
            {
                if (item.Glyph is not Glyph g)
                {
                    continue;
                }

                for (int p = 0; p < g.Text.Length; p++)
                {
                    places.Add((glyph, p, g.Text.Length));
                }

                text.Append(g.Text);
                glyph++;
            }

            var pdfium = new StringBuilder(_charsOf[show.Ordinal].Count);
            foreach (int i in _charsOf[show.Ordinal])
            {
                pdfium.Append(_info.Text[i]);
            }

            if (!text.Equals(pdfium))
            {
                return false;
            }

            show.Places = [.. places];
            return true;
        }

        private List<ShowItem>? Decode(Show show)
        {
            if (show.Decoded)
            {
                return show.Items;
            }

            show.Decoded = true;
            FontCodec? codec = Codec(show.FontKey);
            if (codec is null)
            {
                return null;
            }

            Operand operand = show.Operation.Operands[^1];
            var items = new List<ShowItem>();
            if (operand.Kind == OperandKind.String)
            {
                items.AddRange(codec.Decode(operand.Bytes).Select(g => new ShowItem(g, 0)));
            }
            else
            {
                foreach (Operand item in operand.Items)
                {
                    if (item.Kind == OperandKind.String)
                    {
                        items.AddRange(codec.Decode(item.Bytes).Select(g => new ShowItem(g, 0)));
                    }
                    else if (item.Kind == OperandKind.Number)
                    {
                        items.Add(new ShowItem(null, item.Number));
                    }
                }
            }

            show.Items = items;
            return items;
        }

        private FontCodec? Codec(string key)
        {
            if (!_codecs.TryGetValue(key, out FontCodec? codec))
            {
                QpdfObject font = _hasFonts ? edit.Get(_fonts, "/" + key) : default;
                codec = edit.IsDictionary(font) ? FontCodec.From(edit, font) : null;
                _codecs[key] = codec;
            }

            return codec;
        }

        // PDFium drops an object that repeats the one before at the same place (text drawn twice,
        // for example to look bold). Such a twin gets the same change and moves with its original,
        // or the old text would show.
        private void FindTwins(List<Show> shows)
        {
            _twinOf = [.. Enumerable.Repeat(-1, shows.Count)];
            for (int j = 0; j < shows.Count; j++)
            {
                if (_charsOf[j].Count > 0)
                {
                    continue;
                }

                for (int k = j - 1; k >= Math.Max(0, j - 8); k--)
                {
                    if (_charsOf[k].Count > 0 && shows[k].FontKey == shows[j].FontKey
                        && Math.Abs(_info.Objects[j].X - _info.Objects[k].X) <= 2 && Math.Abs(_info.Objects[j].Y - _info.Objects[k].Y) <= 2
                        && SameText(shows[j], shows[k]))
                    {
                        _twinOf[j] = k;
                        break;
                    }
                }
            }
        }

        private static bool SameText(Show a, Show b) =>
            Codes(a.Operation.Operands[^1]).SequenceEqual(Codes(b.Operation.Operands[^1]));

        private static IEnumerable<byte> Codes(Operand operand) =>
            operand.Kind == OperandKind.String ? operand.Bytes : operand.Items.Where(i => i.Kind == OperandKind.String).SelectMany(i => i.Bytes);

        private double Scale(Show show)
        {
            PageTextObject o = _info.Objects[show.Ordinal];
            return Math.Sqrt((o.A * o.A) + (o.B * o.B));
        }

        // How far a glyph moves the text position, in PDF units (ISO 32000-2 §9.4.4), or null when its width is unknown.
        private double? Advance(Show show, byte[] code, double? width)
        {
            if (width is not double w)
            {
                return null;
            }

            double spacing = show.CharSpacing + (code.Length == 1 && code[0] == 32 ? show.WordSpacing : 0);
            return ((w / 1000 * show.Size) + spacing) * Scale(show);
        }

        private double Kern(Show show, double number) => -number / 1000 * show.Size * Scale(show);

        private double? SegmentAdvance(Show show, Segment segment)
        {
            double total = 0;
            if (segment.StandardFont is null)
            {
                FontCodec codec = Codec(show.FontKey)!;
                for (int i = 0; i + codec.CodeLength <= segment.Codes.Length; i += codec.CodeLength)
                {
                    byte[] code = segment.Codes[i..(i + codec.CodeLength)];
                    if (Advance(show, code, codec.Width(code)) is not double advance)
                    {
                        return null;
                    }

                    total += advance;
                }

                return total;
            }

            double[] widths = PdfiumEngine.StandardFontWidths(segment.StandardFont, [.. segment.Text.Select(c => (int)c)]);
            for (int i = 0; i < widths.Length; i++)
            {
                if (double.IsNaN(widths[i]) || Advance(show, [segment.Codes[i]], widths[i]) is not double advance)
                {
                    return null;
                }

                total += advance;
            }

            return total;
        }

        // Walks an edited show as it was and as it will be: how far each kept glyph moves within the
        // show, and how much wider the show becomes. Null when a width it needs is unknown.
        private (Dictionary<int, double> Glyphs, Dictionary<int, double> Inserts, double Total)? WalkShow(Show show)
        {
            if (show.Edits.Count == 0)
            {
                return ([], [], 0);
            }

            FontCodec? codec = Codec(show.FontKey);
            if (codec is null || show.Items is null)
            {
                return null;
            }

            var moves = new Dictionary<int, double>();
            var inserts = new Dictionary<int, double>();
            double before = 0, after = 0;
            int glyph = 0;
            foreach (ShowItem item in show.Items)
            {
                if (item.Glyph is not Glyph g)
                {
                    double kern = Kern(show, item.Kern);
                    before += kern;
                    if (!show.Edits.Any(e => glyph > e.First && glyph <= e.Last))
                    {
                        after += kern;
                    }

                    continue;
                }

                foreach (ShowEdit edit in show.Edits.Where(e => e.First == glyph && e.Segments.Count > 0))
                {
                    inserts[glyph] = after - before;
                    foreach (Segment segment in edit.Segments)
                    {
                        if (SegmentAdvance(show, segment) is not double width)
                        {
                            return null;
                        }

                        after += width;
                    }
                }

                bool removed = show.Edits.Any(e => glyph >= e.First && glyph <= e.Last);
                if (removed)
                {
                    if (Advance(show, g.Code, codec.Width(g.Code)) is not double width)
                    {
                        return null;
                    }

                    before += width;
                }
                else
                {
                    moves[glyph] = after - before;

                    // A kept glyph adds the same to both, so an unknown width does not matter.
                    double width = Advance(show, g.Code, codec.Width(g.Code)) ?? 0;
                    before += width;
                    after += width;
                }

                glyph++;
            }

            return (moves, inserts, after - before);
        }

        // Decides how far each show moves so the rest of each changed line follows its replacement.
        private void Reflow(List<Show> shows, List<PlannedMatch> matches)
        {
            foreach (Show show in shows)
            {
                show.Walk = WalkShow(show);
            }

            foreach (PlannedMatch match in matches)
            {
                Show first = shows[match.Spans[0].Show];
                PageTextObject o = _info.Objects[first.Ordinal];
                double scale = Scale(first);
                double x0 = _info.X[match.FirstChar], y0 = _info.Y[match.FirstChar];
                Line line = LineAt(y0) ?? AddLine(y0, Math.Max(0.5, 0.25 * o.FontSize * scale));
                bool horizontal = scale > 0 && o.A > 0 && Math.Abs(o.B) <= 1e-3 * scale;
                if (!reflow || !horizontal || match.Spans.Any(s => shows[s.Show].Walk is null))
                {
                    line.Disabled = true;
                    continue;
                }

                int next = match.LastChar + 1;
                while (next < _info.Text.Length && _info.Owners[next] == PageTextObjects.Generated)
                {
                    next++;
                }

                if (next >= _info.Text.Length || _info.Owners[next] < 0 || Math.Abs(_info.Y[next] - y0) > line.Tolerance || _info.X[next] <= x0)
                {
                    // Nothing follows on this line.
                    continue;
                }

                double replacement = 0;
                foreach (Segment segment in match.Segments)
                {
                    replacement += SegmentAdvance(first, segment) ?? double.NaN;
                }

                double shift = replacement - (_info.X[next] - x0);
                if (double.IsNaN(shift))
                {
                    line.Disabled = true;
                    continue;
                }

                line.Shifts.Add((x0, shift));
            }

            // Each show on a changed line, after a replacement, moves by the replacements before it.
            double end = 0;
            int block = -1;
            foreach (Show show in shows)
            {
                double start = show.Continues && show.Block == block ? end : 0;
                double lead = 0;
                if (reflow && !double.IsNaN(start) && _charsOf[show.Ordinal].Count > 0 && show.Operation.Operator is "Tj" or "TJ"
                    && LineOf(show) is { Disabled: false, Shifts.Count: > 0 } line && Pin(show) is (double x, double move))
                {
                    lead = line.ShiftBefore(x) - move - start;
                }

                show.Lead = Math.Abs(lead) < 1e-6 ? 0 : lead;
                end = show.Walk is { } walk ? start + show.Lead + walk.Total : double.NaN;
                block = show.Block;
            }

            for (int j = 0; j < shows.Count; j++)
            {
                if (_twinOf[j] >= 0)
                {
                    shows[j].Lead = shows[_twinOf[j]].Lead;
                }
            }
        }

        // The first thing a show draws: where it was, and how far the show's own changes before it move it.
        private (double X, double Move)? Pin(Show show)
        {
            if (show.Edits.Count == 0)
            {
                return (_info.X[_charsOf[show.Ordinal][0]], 0);
            }

            if (show.Walk is not { } walk || show.Places is null)
            {
                return null;
            }

            // The first glyph kept or the first replacement put in, whichever the show draws first.
            int firstInsert = walk.Inserts.Count > 0 ? walk.Inserts.Keys.Min() : int.MaxValue;
            int firstKept = walk.Glyphs.Count > 0 ? walk.Glyphs.Keys.Min() : int.MaxValue;
            int glyph = Math.Min(firstInsert, firstKept);
            int place = glyph == int.MaxValue ? -1 : Array.FindIndex(show.Places, p => p.Glyph == glyph);
            if (place < 0)
            {
                return null;
            }

            return (_info.X[_charsOf[show.Ordinal][place]], glyph == firstKept ? walk.Glyphs[glyph] : walk.Inserts[glyph]);
        }

        private Line? LineOf(Show show)
        {
            PageTextObject o = _info.Objects[show.Ordinal];
            double scale = Scale(show);
            bool horizontal = scale > 0 && o.A > 0 && Math.Abs(o.B) <= 1e-3 * scale;
            return horizontal ? LineAt(_info.Y[_charsOf[show.Ordinal][0]]) : null;
        }

        private Line? LineAt(double y) => _lines.FirstOrDefault(l => Math.Abs(l.Y - y) <= l.Tolerance);

        private Line AddLine(double y, double tolerance)
        {
            var line = new Line(y, tolerance);
            _lines.Add(line);
            return line;
        }

        // What PDFium should read: every character but those replaced, each moved as planned along
        // its baseline, with the replacements' characters (whose places are not checked) in between.
        private List<Expectation> Expected(List<Show> shows, List<PlannedMatch> matches)
        {
            var insertions = matches.ToDictionary(m => m.FirstChar, m => request.Replacement);
            var removed = new HashSet<int>();
            foreach (PlannedMatch match in matches)
            {
                foreach ((int k, int first, int last) in match.Spans)
                {
                    foreach (int i in _charsOf[k])
                    {
                        int glyph = shows[k].Places![_position[i]].Glyph;
                        if (glyph >= first && glyph <= last)
                        {
                            removed.Add(i);
                        }
                    }
                }
            }

            // How far each show starts from where it did, following continued shows.
            double[] starts = new double[shows.Count];
            double end = 0;
            int block = -1;
            foreach (Show show in shows)
            {
                starts[show.Ordinal] = show.Continues && show.Block == block ? end : 0;
                end = show.Walk is { } walk ? starts[show.Ordinal] + show.Lead + walk.Total : double.NaN;
                block = show.Block;
            }

            var expected = new List<Expectation>(_info.Text.Length);
            for (int i = 0; i < _info.Text.Length; i++)
            {
                if (insertions.TryGetValue(i, out string? replacement))
                {
                    expected.AddRange(replacement.Select(c => new Expectation(c, 0, 0, double.NaN)));
                }

                int k = _info.Owners[i];
                if (k == PageTextObjects.Generated || removed.Contains(i))
                {
                    continue;
                }

                double move = 0;
                if (k >= 0)
                {
                    Show show = shows[k];
                    double within = show.Edits.Count == 0 ? 0
                        : show.Walk is { } walk && show.Places is not null && walk.Glyphs.TryGetValue(show.Places[_position[i]].Glyph, out double m) ? m
                        : double.NaN;
                    move = starts[k] + show.Lead + within;
                }

                PageTextObject o = k >= 0 ? _info.Objects[k] : default;
                double scale = k >= 0 ? Math.Sqrt((o.A * o.A) + (o.B * o.B)) : 1;
                (double dx, double dy) = k >= 0 && scale > 0 ? (o.A / scale, o.B / scale) : (1, 0);
                double tolerance = double.IsNaN(move) ? double.NaN : Math.Abs(move) < 1e-9 ? StillTolerance : LineTolerance;
                expected.Add(new Expectation(_info.Text[i], _info.X[i] + (move * dx), _info.Y[i] + (move * dy), tolerance));
            }

            return expected;
        }

        // The content with each changed operator written anew; everything between is copied as it was.
        private byte[] Rewrite(byte[] content, List<Show> shows)
        {
            var output = new List<byte>(content.Length + 256);
            int copied = 0;
            foreach (Show show in shows.Where(s => s.Edits.Count > 0 || s.Lead != 0).OrderBy(s => s.Operation.Start))
            {
                output.AddRange(content.AsSpan(copied, show.Operation.Start - copied));
                output.AddRange(Encoding.Latin1.GetBytes(Write(show, content)));
                copied = show.Operation.End;
            }

            output.AddRange(content.AsSpan(copied));
            return [.. output];
        }

        private string Write(Show show, byte[] content)
        {
            // The lead as a kerning number: positive numbers move text back (ISO 32000-2 §9.4.3).
            double units = Scale(show) * show.Size;
            string? lead = show.Lead != 0 && units > 0 ? Format(-show.Lead * 1000 / units) : null;
            Operand operand = show.Operation.Operands[^1];
            if (show.Edits.Count == 0)
            {
                // Only moved: the operator's own text, with the kerning number before it.
                string inner = operand.Kind == OperandKind.Array
                    ? Raw(content, operand.Start + 1, operand.End - 1)
                    : Raw(content, operand.Start, operand.End);
                return $"[{lead} {inner}] TJ";
            }

            var text = new StringBuilder();
            IReadOnlyList<Operand> operands = show.Operation.Operands;
            if (show.Operation.Operator == "'")
            {
                text.Append("T* ");
            }
            else if (show.Operation.Operator == "\"")
            {
                text.Append(Raw(content, operands[0].Start, operands[0].End)).Append(" Tw ")
                    .Append(Raw(content, operands[1].Start, operands[1].End)).Append(" Tc T* ");
            }

            var parts = new List<string>();
            if (lead is not null)
            {
                parts.Add(lead);
            }

            var hex = new List<byte>();
            bool wroteAny = false;
            void FlushHex()
            {
                if (hex.Count > 0)
                {
                    parts.Add("<" + Convert.ToHexString([.. hex]) + ">");
                    hex.Clear();
                }
            }

            void FlushArray()
            {
                FlushHex();
                if (parts.Count > 0)
                {
                    text.Append('[').AppendJoin(' ', parts).Append("] TJ ");
                    parts.Clear();
                    wroteAny = true;
                }
            }

            int glyph = 0;
            foreach (ShowItem item in show.Items!)
            {
                if (item.Glyph is not Glyph g)
                {
                    // A number between two glyphs of the same match goes with the match.
                    if (!show.Edits.Any(e => glyph > e.First && glyph <= e.Last))
                    {
                        FlushHex();
                        parts.Add(Format(item.Kern));
                    }

                    continue;
                }

                foreach (ShowEdit edit in show.Edits.Where(e => e.First == glyph))
                {
                    foreach (Segment segment in edit.Segments)
                    {
                        if (segment.StandardKey is null)
                        {
                            hex.AddRange(segment.Codes);
                        }
                        else
                        {
                            FlushArray();
                            text.Append('/').Append(segment.StandardKey).Append(' ').Append(show.FontSize).Append(" Tf <")
                                .Append(Convert.ToHexString(segment.Codes)).Append("> Tj /").Append(show.FontKey).Append(' ').Append(show.FontSize).Append(" Tf ");
                            wroteAny = true;
                        }
                    }
                }

                if (!show.Edits.Any(e => glyph >= e.First && glyph <= e.Last))
                {
                    hex.AddRange(g.Code);
                }

                glyph++;
            }

            FlushArray();
            if (!wroteAny)
            {
                text.Append("[] TJ ");
            }

            return text.ToString();
        }

        private static string Raw(byte[] content, int start, int end) => Encoding.Latin1.GetString(content, start, end - start);

        private static string Format(double value) => value.ToString("0.#####", CultureInfo.InvariantCulture);

        // The text-showing operators PDFium makes a text object of, in order, each with the text state
        // then in effect: a font must have been set, Tj, ' and " need a non-empty string, and TJ needs a
        // string in its array. Null if q and Q nest too deep to follow.
        private static List<Show>? FindShows(List<Operation> operations, byte[] content)
        {
            var shows = new List<Show>();
            var stack = new Stack<TextState>();
            var state = new TextState(null, "0", 0, 0, 0);
            int block = -1;
            bool positioned = true;
            foreach (Operation operation in operations)
            {
                IReadOnlyList<Operand> o = operation.Operands;
                switch (operation.Operator)
                {
                    case "q":
                        if (stack.Count >= MaxStateDepth)
                        {
                            return null;
                        }

                        stack.Push(state);
                        break;
                    case "Q":
                        if (stack.Count > 0)
                        {
                            state = stack.Pop();
                        }

                        break;
                    case "BT":
                        block++;
                        positioned = true;
                        break;
                    case "ET" or "Td" or "TD" or "Tm" or "T*":
                        positioned = true;
                        break;
                    case "Tf" when o.Count >= 2 && o[^2].Kind == OperandKind.Name && o[^1].Kind == OperandKind.Number:
                        state = state with { FontKey = o[^2].Name, SizeText = Raw(content, o[^1].Start, o[^1].End), Size = o[^1].Number };
                        break;
                    case "Tc" when o.Count >= 1 && o[^1].Kind == OperandKind.Number:
                        state = state with { CharSpacing = o[^1].Number };
                        break;
                    case "Tw" when o.Count >= 1 && o[^1].Kind == OperandKind.Number:
                        state = state with { WordSpacing = o[^1].Number };
                        break;
                    case "Tj" or "'" or "\"" or "TJ":
                        if (operation.Operator == "\"" && o.Count == 3 && o[0].Kind == OperandKind.Number && o[1].Kind == OperandKind.Number)
                        {
                            state = state with { WordSpacing = o[0].Number, CharSpacing = o[1].Number };
                        }

                        bool movesFirst = operation.Operator is "'" or "\"";
                        if (state.FontKey is not null && CreatesObject(operation))
                        {
                            shows.Add(new Show
                            {
                                Operation = operation,
                                Ordinal = shows.Count,
                                FontKey = state.FontKey,
                                FontSize = state.SizeText,
                                Size = state.Size,
                                CharSpacing = state.CharSpacing,
                                WordSpacing = state.WordSpacing,
                                Block = block,
                                Continues = !positioned && !movesFirst,
                            });
                        }

                        positioned = false;
                        break;
                }
            }

            return shows;
        }

        private static bool CreatesObject(Operation operation)
        {
            IReadOnlyList<Operand> o = operation.Operands;
            return operation.Operator switch
            {
                "Tj" or "'" => o.Count >= 1 && o[^1].Kind == OperandKind.String && o[^1].Bytes.Length > 0,
                "\"" => o.Count == 3 && o[^1].Kind == OperandKind.String && o[^1].Bytes.Length > 0,
                _ => o.Count >= 1 && o[^1].Kind == OperandKind.Array && o[^1].Items.Any(i => i.Kind == OperandKind.String),
            };
        }

        private byte[]? ReadContent(QpdfObject page)
        {
            QpdfObject contents = edit.Get(page, "/Contents");
            IEnumerable<QpdfObject> streams = edit.IsStream(contents) ? [contents] : edit.IsArray(contents) ? edit.Items(contents).Where(edit.IsStream) : [];
            var data = new List<byte>();
            try
            {
                foreach (QpdfObject stream in streams)
                {
                    data.AddRange(edit.StreamData(stream));
                    data.Add((byte)'\n');
                }
            }
            catch (QpdfException)
            {
                return null;
            }

            return [.. data];
        }

        private void ReadFontResources(QpdfObject page)
        {
            QpdfObject resources = edit.Get(page, "/Resources");
            _fonts = edit.IsDictionary(resources) ? edit.Get(resources, "/Font") : default;
            _hasFonts = edit.IsDictionary(_fonts);
            _fontKeys = _hasFonts ? [.. edit.Keys(_fonts).Select(k => k.TrimStart('/'))] : [];
        }

        private readonly record struct TextState(string? FontKey, string SizeText, double Size, double CharSpacing, double WordSpacing);
    }
}
