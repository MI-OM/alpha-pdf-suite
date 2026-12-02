using System.Diagnostics;
using System.Text;
using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;

namespace PdfSuite.Spike.Tests;

/// <summary>
/// The roadmap's gates ask for an independent viewer: "Annotations display correctly in at least one
/// independent viewer" (Milestone 2) and "Metadata edits ... are visible in an independent viewer"
/// (Milestone 3). Poppler shares no code with PDFium or qpdf, so its pdftoppm and pdfinfo read the
/// files this project writes as another application would.
/// - CI installs Poppler on Ubuntu and sets PDF_SUITE_REQUIRE_POPPLER, so there a missing Poppler
///   fails the test instead of skipping it. Elsewhere it is skipped without Poppler.
/// </summary>
public sealed class IndependentViewerTests
{
    private const string Heading = "Simple text page 1";
    private static readonly DateTimeOffset When = new(2026, 12, 1, 12, 30, 0, TimeSpan.Zero);

    private readonly PdfiumEngine _pdfium = new();

    [Fact]
    public void Comments_AreDrawnByPoppler_FromTheirAppearanceStreams()
    {
        string pdftoppm = Tool("pdftoppm");
        byte[] source = Fixtures.SimpleText();
        PageRect heading, line;
        Func<int, PageGeometry> geometry;
        using (IPdfDocument document = _pdfium.Open(source))
        {
            PageCharacters characters = document.GetCharacters(0);
            int start = characters.Text.IndexOf(Heading, StringComparison.Ordinal);
            heading = Union(TextSelection.Highlight(characters, start, start + Heading.Length));
            int second = characters.Text.IndexOf('\n', start) + 1;
            int end = characters.Text.IndexOf('\n', second);
            line = Union(TextSelection.Highlight(characters, second, end < 0 ? characters.Count : end));
            PageGeometry[] pages = [.. Enumerable.Range(0, document.PageCount).Select(document.GetPageGeometry)];
            geometry = page => pages[page];
        }

        byte[] annotated = QpdfAnnotations.Apply(new PageSource(source), [
            new AddTextMarkup(0, AnnotationKind.Highlight, [heading], AnnotationColor.Yellow),
            new AddTextMarkup(0, AnnotationKind.StrikeOut, [line], AnnotationColor.Red),
            new AddNote(0, 500, 30, AnnotationColor.Blue, "A note"),
            new AddShape(0, AnnotationKind.Rectangle, new PageRect(100, 500, 200, 560), AnnotationColor.Red, 4),
            new AddShape(0, AnnotationKind.Ellipse, new PageRect(250, 500, 350, 560), AnnotationColor.Blue, 4),
            new AddInk(0, [[new PagePoint(400, 530), new PagePoint(500, 530)]], AnnotationColor.Red, 6),
            new AddTextBox(0, new PageRect(440, 600, 600, 600), "WWWW", AnnotationColor.Blue),
            new AddStamp(0, StampKind.Draft, 440, 650),
        ], geometry, When, AnnotationTests.Fonts.Value);

        Image before = Render(pdftoppm, source), after = Render(pdftoppm, annotated);

        // The highlight: yellow under the heading, which stays dark on top of it; none before.
        Assert.DoesNotContain(before.Pixels(heading), IsYellow);
        Assert.Contains(after.Pixels(heading), IsYellow);
        Assert.Contains(after.Pixels(heading), IsDark);

        // The strikethrough: red across the line.
        Assert.DoesNotContain(before.Pixels(line), IsRed);
        Assert.Contains(after.Pixels(line), IsRed);

        // The note's icon, where it was put, in its colour.
        var note = new PageRect(500, 30, 500 + AddNote.IconSize, 30 + AddNote.IconSize);
        Assert.DoesNotContain(before.Pixels(note), IsBlue);
        Assert.Contains(after.Pixels(note), IsBlue);

        // The rectangle's and the ellipse's outlines, and the drawing's stroke, where they were drawn.
        var rectangle = new PageRect(100, 500, 200, 560);
        Assert.DoesNotContain(before.Pixels(rectangle), IsRed);
        Assert.Contains(after.Pixels(new PageRect(100, 520, 104, 540)), IsRed);
        Assert.DoesNotContain(after.Pixels(new PageRect(120, 520, 180, 540)), IsRed);
        Assert.Contains(after.Pixels(new PageRect(250, 520, 254, 540)), IsBlue);
        Assert.DoesNotContain(after.Pixels(new PageRect(250, 500, 254, 504)), IsBlue);
        Assert.Contains(after.Pixels(new PageRect(420, 528, 480, 532)), IsRed);

        // The text box, in the page's empty right margin: its blue border, and "WWWW" in black as
        // wide as Helvetica's widths say, 45.3 points at 12 points, from 4 points inside the box.
        var textBox = new PageRect(440, 600, 600, 600 + (2 * AddTextBox.Padding) + 14.4);
        Assert.DoesNotContain(before.Pixels(textBox), IsBlue);
        Assert.DoesNotContain(before.Pixels(textBox), IsDark);
        Assert.Contains(after.Pixels(textBox), IsBlue);
        double[] darkX = [.. after.Points(new PageRect(442, 602, 598, textBox.Bottom - 2)).Where(p => IsDark(p.Colour)).Select(p => p.X)];
        Assert.NotEmpty(darkX);
        Assert.InRange(darkX.Min(), 443, 446);
        Assert.InRange(darkX.Max() - darkX.Min(), 43, 47);

        // The stamp, below it in the margin: blue, its border and its label.
        var stamp = new PageRect(440, 650, 515, 676);
        Assert.DoesNotContain(before.Pixels(stamp), IsBlue);
        Assert.True(after.Pixels(stamp).Count(IsBlue) > 300, "The stamp should be drawn in blue.");
    }

    [Fact]
    public void FlattenedComments_AreDrawnByPoppler_AsTheCommentsWere()
    {
        string pdftoppm = Tool("pdftoppm");
        byte[] annotated = FlattenTests.Annotate(Fixtures.SimpleText());
        byte[] flattened = QpdfFlatten.FlattenComments(new PageSource(annotated)).Pdf;
        Image before = Render(pdftoppm, annotated), after = Render(pdftoppm, flattened);
        Assert.Equal((before.Width, before.Height), (after.Width, after.Height));

        // At most 1 pixel in 500 off by more than a little, as edges may be smoothed differently.
        int differ = 0;
        for (int i = 0; i < before.Rgb.Length; i += 3)
        {
            int delta = Math.Max(Math.Abs(before.Rgb[i] - after.Rgb[i]), Math.Max(Math.Abs(before.Rgb[i + 1] - after.Rgb[i + 1]), Math.Abs(before.Rgb[i + 2] - after.Rgb[i + 2])));
            differ += delta > 48 ? 1 : 0;
        }

        Assert.True(differ <= before.Rgb.Length / 3 / 500, $"{differ} pixels differ.");
        Assert.Contains(after.Pixels(new PageRect(100, 300, 104, 380)), IsBlue);
    }

    [Fact]
    public void EditedDetails_AreReadByPoppler_FromTheInformationAndTheXmp()
    {
        string pdfinfo = Tool("pdfinfo");
        byte[] edited = QpdfMetadata.EditDetails(
            new PageSource(Fixtures.CanaryDocumentLevel()), new DocumentDetails("Independent title", "Independent author", "A subject", "one, two"), When);

        string path = Temp(edited);
        string info = Run(pdfinfo, path);
        Assert.Matches(@"(?m)^Title:\s+Independent title\s*$", info);
        Assert.Matches(@"(?m)^Author:\s+Independent author\s*$", info);
        Assert.Matches(@"(?m)^Subject:\s+A subject\s*$", info);
        Assert.Matches(@"(?m)^Keywords:\s+one, two\s*$", info);

        // pdfinfo -meta prints the XMP as the file holds it.
        string xmp = Run(pdfinfo, "-meta", path);
        Assert.Contains("Independent title", xmp, StringComparison.Ordinal);
        Assert.Contains("Independent author", xmp, StringComparison.Ordinal);
        Assert.DoesNotContain("CANARY-09", xmp, StringComparison.Ordinal);
    }

    private static bool IsYellow((byte R, byte G, byte B) p) => p.R > 200 && p.G > 170 && p.B < 90;

    private static bool IsRed((byte R, byte G, byte B) p) => p.R > 150 && p.G < 90 && p.B < 90;

    private static bool IsBlue((byte R, byte G, byte B) p) => p.B > 150 && p.R < 120 && p.G < 160;

    private static bool IsDark((byte R, byte G, byte B) p) => p.R < 90 && p.G < 90 && p.B < 90;

    // The first page at 144 dpi, two pixels a point, so thin lines cover whole pixels.
    private static Image Render(string pdftoppm, byte[] pdf)
    {
        string input = Temp(pdf);
        string prefix = Path.Combine(Path.GetDirectoryName(input)!, "page");
        Run(pdftoppm, "-r", "144", "-f", "1", "-l", "1", "-singlefile", input, prefix);
        return Image.ReadPpm(File.ReadAllBytes(prefix + ".ppm"));
    }

    // Poppler's tool on PATH; skipped where it is not installed, unless CI says it must be.
    private static string Tool(string name)
    {
        string file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        string? found = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, file))
            .FirstOrDefault(File.Exists);
        if (found is null && Environment.GetEnvironmentVariable("PDF_SUITE_REQUIRE_POPPLER") == "1")
        {
            Assert.Fail($"Poppler's {name} is required here (PDF_SUITE_REQUIRE_POPPLER=1) but is not on PATH.");
        }

        Assert.SkipUnless(found is not null, $"Needs Poppler's {name} on PATH.");
        return found!;
    }

    private static string Run(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8 };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(60_000), $"{Path.GetFileName(tool)} did not finish.");
        Assert.True(process.ExitCode == 0, $"{Path.GetFileName(tool)} exited with {process.ExitCode}: {error.Result}");
        return output;
    }

    private static string Temp(byte[] pdf)
    {
        string directory = Path.Combine(Path.GetTempPath(), "pdf-suite-poppler-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "document.pdf");
        File.WriteAllBytes(path, pdf);
        return path;
    }

    private static PageRect Union(IReadOnlyList<PageRect> rects) => new(
        rects.Min(r => r.Left), rects.Min(r => r.Top), rects.Max(r => r.Right), rects.Max(r => r.Bottom));

    private sealed record Image(int Width, int Height, byte[] Rgb)
    {
        // Binary PPM (P6): "P6", width, height and the maximum value as text, one white-space
        // character, then the pixels as RGB bytes. Comments start with '#'.
        public static Image ReadPpm(byte[] data)
        {
            int position = 0;
            string Token()
            {
                while (position < data.Length && (char.IsWhiteSpace((char)data[position]) || data[position] == '#'))
                {
                    if (data[position] == '#')
                    {
                        while (position < data.Length && data[position] != '\n')
                        {
                            position++;
                        }
                    }
                    else
                    {
                        position++;
                    }
                }

                int start = position;
                while (position < data.Length && !char.IsWhiteSpace((char)data[position]))
                {
                    position++;
                }

                return Encoding.ASCII.GetString(data, start, position - start);
            }

            Assert.Equal("P6", Token());
            int width = int.Parse(Token(), System.Globalization.CultureInfo.InvariantCulture);
            int height = int.Parse(Token(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal("255", Token());
            position++;
            Assert.True(data.Length - position >= width * height * 3, "The image is shorter than its header says.");
            return new Image(width, height, data[position..(position + (width * height * 3))]);
        }

        // The pixels of an area given in points, at two pixels a point.
        public IEnumerable<(byte R, byte G, byte B)> Pixels(PageRect area) => Points(area).Select(p => p.Colour);

        // The same, with where each pixel is, in points.
        public IEnumerable<(double X, double Y, (byte R, byte G, byte B) Colour)> Points(PageRect area)
        {
            int left = Math.Max(0, (int)Math.Floor(area.Left * 2)), top = Math.Max(0, (int)Math.Floor(area.Top * 2));
            int right = Math.Min(Width, (int)Math.Ceiling(area.Right * 2)), bottom = Math.Min(Height, (int)Math.Ceiling(area.Bottom * 2));
            for (int y = top; y < bottom; y++)
            {
                for (int x = left; x < right; x++)
                {
                    int i = ((y * Width) + x) * 3;
                    yield return (x / 2.0, y / 2.0, (Rgb[i], Rgb[i + 1], Rgb[i + 2]));
                }
            }
        }
    }
}
