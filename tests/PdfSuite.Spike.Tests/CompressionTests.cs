using System.Text;
using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;
using PdfSuite.Pdf.Worker;

namespace PdfSuite.Spike.Tests;

/// <summary>Compress PDF (decisions for review, Q70).</summary>
public sealed class CompressionTests
{
    private static readonly SkiaPictureRecoder Recoder = new();

    [Fact]
    public void ASharpPicture_IsMadeSmaller_AndLooksTheSame()
    {
        // 2400 by 1600 pixels at 300 dpi: a page 8 by 5.33 inches. At 150 pixels an inch it needs 1200.
        byte[] pdf = QpdfImages.Build([new ImageInput(Photo(2400, 1600, 3), ImageEncoding.Rgb, 2400, 1600, 300, 0)]);

        CompressionResult result = QpdfCompress.Compress(new PageSource(pdf), CompressionStrength.Balanced, Recoder);

        Assert.Equal(1, result.Pictures);
        Assert.True(result.Pdf.Length * 3 < pdf.Length, $"{pdf.Length} bytes became {result.Pdf.Length}.");
        var (width, height, filter, colourSpace) = OnlyPicture(result.Pdf);
        Assert.Equal((1200, 800, "/DCTDecode", "/DeviceRGB"), (width, height, filter, colourSpace));
        Assert.True(Difference(pdf, result.Pdf) < 6, "The page should look the same.");
    }

    [Fact]
    public void KeepQuality_ChangesNoPicture_ButPacksTheRest()
    {
        byte[] picture = Photo(1200, 800, 3);
        byte[] pdf = Uncompressed(QpdfImages.Build([new ImageInput(picture, ImageEncoding.Rgb, 1200, 800, 150, 0)]));

        CompressionResult result = QpdfCompress.Compress(new PageSource(pdf), CompressionStrength.KeepQuality, Recoder);

        Assert.Equal(0, result.Pictures);
        Assert.True(result.Streams >= 1);
        Assert.True(result.Pdf.Length < pdf.Length, $"{pdf.Length} bytes became {result.Pdf.Length}.");
        using QpdfEdit edit = QpdfEdit.Open(result.Pdf);
        QpdfObject stream = Pictures(edit).Single();
        Assert.Equal(picture, edit.DecodedStreamData(stream, out bool decoded));
        Assert.True(decoded);
        Assert.Equal(0, Difference(pdf, result.Pdf));
    }

    [Fact]
    public void TextPages_KeepTheirText_AndGetSmaller()
    {
        byte[] pdf = Uncompressed(Fixtures.SimpleText());

        CompressionResult result = QpdfCompress.Compress(new PageSource(pdf), CompressionStrength.Smallest, Recoder);

        Assert.True(result.Pdf.Length < pdf.Length, $"{pdf.Length} bytes became {result.Pdf.Length}.");
        using var before = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        using var after = (PdfiumDocument)new PdfiumEngine().Open(result.Pdf);
        Assert.Equal(before.PageCount, after.PageCount);
        for (int page = 0; page < before.PageCount; page++)
        {
            Assert.Equal(before.GetPageText(page), after.GetPageText(page));
        }

        Assert.Contains("/ObjStm", Encoding.Latin1.GetString(result.Pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void GrayPictures_StayGray_AndJpegs_AreResampled()
    {
        byte[] gray = QpdfImages.Build([new ImageInput(Photo(2000, 2000, 3), ImageEncoding.Rgb, 2000, 2000, 300, 0)]);
        gray = WithColourSpace(gray, "/DeviceGray");
        byte[] jpeg = Jpeg(Photo(2400, 1600, 3), 2400, 1600, 95);
        byte[] fromJpeg = QpdfImages.Build([new ImageInput(jpeg, ImageEncoding.Jpeg, 2400, 1600, 300, 0)]);

        CompressionResult grayResult = QpdfCompress.Compress(new PageSource(gray), CompressionStrength.Balanced, Recoder);
        CompressionResult jpegResult = QpdfCompress.Compress(new PageSource(fromJpeg), CompressionStrength.Balanced, Recoder);

        Assert.Equal((1000, 1000, "/DCTDecode", "/DeviceGray"), OnlyPicture(grayResult.Pdf));
        Assert.Equal(1, JpegInfo.Read(PictureBytes(grayResult.Pdf))?.Components);
        Assert.Equal((1200, 800, "/DCTDecode", "/DeviceRGB"), OnlyPicture(jpegResult.Pdf));
        Assert.True(jpegResult.Pdf.Length < fromJpeg.Length);
        Assert.True(Difference(gray, grayResult.Pdf) < 6, "The gray page should look the same.");
        Assert.True(Difference(fromJpeg, jpegResult.Pdf) < 6, "The JPEG page should look the same.");
    }

    [Fact]
    public void PicturesNotSafeToChange_AreLeftAlone()
    {
        byte[] pdf = QpdfImages.Build([new ImageInput(Photo(2400, 1600, 3), ImageEncoding.Rgb, 2400, 1600, 300, 0)]);
        byte[] inverted;
        using (QpdfEdit edit = QpdfEdit.Open(pdf))
        {
            QpdfObject dictionary = edit.StreamDictionary(Pictures(edit).Single());
            QpdfObject decode = edit.NewArray();
            foreach (int value in new[] { 1, 0, 1, 0, 1, 0 })
            {
                edit.Append(decode, edit.NewInteger(value));
            }

            edit.Set(dictionary, "/Decode", decode);
            inverted = edit.Save();
        }

        CompressionResult result = QpdfCompress.Compress(new PageSource(inverted), CompressionStrength.Smallest, Recoder);

        Assert.Equal(0, result.Pictures);
        Assert.Equal(2400, OnlyPicture(result.Pdf).Width);
    }

    [Fact]
    public void APasswordProtectedDocument_StaysProtected()
    {
        byte[] plain = QpdfImages.Build([new ImageInput(Photo(2400, 1600, 3), ImageEncoding.Rgb, 2400, 1600, 300, 0)]);
        byte[] encrypted = QpdfStructure.Encrypt(plain, "user-pass", "owner-pass", new PdfPermissions(Modify: true));

        CompressionResult result = QpdfCompress.Compress(new PageSource(encrypted, "user-pass"), CompressionStrength.Balanced, Recoder);

        Assert.Equal(1, result.Pictures);
        Assert.True(QpdfStructure.IsEncrypted(result.Pdf));
        Assert.ThrowsAny<Exception>(() => new PdfiumEngine().Open(result.Pdf).Dispose());
        using var document = new PdfiumEngine().Open(result.Pdf, "user-pass");
        Assert.Equal(1, document.PageCount);

        // Without the right to change it, and without its owner password, it is refused.
        byte[] locked = QpdfStructure.Encrypt(plain, "user-pass", "owner-pass", new PdfPermissions());
        Assert.Throws<DocumentChangeNotAllowedException>(() => QpdfCompress.Compress(new PageSource(locked, "user-pass"), CompressionStrength.Balanced, Recoder));
    }

    [Fact]
    public void APdfA1Document_GetsNoObjectStreams()
    {
        byte[] pdf;
        using (QpdfEdit edit = QpdfEdit.Open(Fixtures.SimpleText()))
        {
            QpdfObject metadata = edit.MakeIndirect(edit.NewStream(Encoding.UTF8.GetBytes(
                """<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description rdf:about="" xmlns:pdfaid="http://www.aiim.org/pdfa/ns/id/" pdfaid:part="1" pdfaid:conformance="B"/></rdf:RDF></x:xmpmeta>""")));
            edit.Set(edit.StreamDictionary(metadata), "/Type", edit.NewName("/Metadata"));
            edit.Set(edit.StreamDictionary(metadata), "/Subtype", edit.NewName("/XML"));
            edit.Set(edit.Root, "/Metadata", metadata);
            pdf = edit.Save();
        }

        CompressionResult result = QpdfCompress.Compress(new PageSource(pdf), CompressionStrength.Balanced, Recoder);

        Assert.DoesNotContain("/ObjStm", Encoding.Latin1.GetString(result.Pdf), StringComparison.Ordinal);
        Assert.Contains("pdfaid:part=\"1\"", Encoding.Latin1.GetString(result.Pdf), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheWorker_Compresses_AndSaysWhatItDid()
    {
        byte[] pdf = QpdfImages.Build([new ImageInput(Photo(2400, 1600, 3), ImageEncoding.Rgb, 2400, 1600, 300, 0)]);
        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, pdf, null, Ct);

        CompressionResult result = await session.CompressAsync(CompressionStrength.Balanced, Ct);

        Assert.Equal(1, result.Pictures);
        Assert.Equal((1200, 800, "/DCTDecode", "/DeviceRGB"), OnlyPicture(result.Pdf));
    }

    // A photo-like picture: smooth gradients with a little grain, which JPEG suits and Flate does not.
    private static byte[] Photo(int width, int height, int components)
    {
        byte[] samples = new byte[width * height * components];
        uint seed = 12345;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                seed = (seed * 1664525) + 1013904223;
                int grain = (int)(seed >> 28) - 8;
                int i = ((y * width) + x) * components;
                double u = (double)x / width, v = (double)y / height;
                samples[i] = Clamp((255 * (0.5 + (0.4 * Math.Sin((u * 6) + (v * 3))))) + grain);
                if (components == 3)
                {
                    samples[i + 1] = Clamp((255 * v) + grain);
                    samples[i + 2] = Clamp((255 * (1 - u)) + grain);
                }
            }
        }

        return samples;
    }

    private static byte Clamp(double value) => (byte)Math.Clamp((int)Math.Round(value), 0, 255);

    private static byte[] Jpeg(byte[] rgb, int width, int height, int quality) =>
        Recoder.Recode(new PictureToRecode(width, height, 3, rgb, false, width, height, quality)) ?? throw new InvalidOperationException("No JPEG.");

    // The same document with every stream stored without compression.
    private static byte[] Uncompressed(byte[] pdf) => QpdfStructure.Rewrite(pdf, inspectable: true);

    private static byte[] WithColourSpace(byte[] pdf, string colourSpace)
    {
        using QpdfEdit edit = QpdfEdit.Open(pdf);
        QpdfObject stream = Pictures(edit).Single();
        QpdfObject dictionary = edit.StreamDictionary(stream);
        int width = edit.IntValue(edit.Get(dictionary, "/Width")), height = edit.IntValue(edit.Get(dictionary, "/Height"));
        byte[] samples = edit.DecodedStreamData(stream, out _);
        if (colourSpace == "/DeviceGray" && samples.Length == width * height * 3)
        {
            samples = [.. Enumerable.Range(0, width * height).Select(i => samples[i * 3])];
        }

        edit.ReplaceStreamData(stream, samples);
        edit.Set(dictionary, "/ColorSpace", edit.NewName(colourSpace));
        return edit.Save();
    }

    private static IEnumerable<QpdfObject> Pictures(QpdfEdit edit) =>
        edit.AllObjects().Where(o => edit.IsStream(o) && edit.NameValue(edit.Get(edit.StreamDictionary(o), "/Subtype")) == "/Image").ToList();

    private static (int Width, int Height, string? Filter, string? ColourSpace) OnlyPicture(byte[] pdf)
    {
        using QpdfEdit edit = QpdfEdit.OpenEverything(pdf);
        QpdfObject dictionary = edit.StreamDictionary(Pictures(edit).Single());
        return (edit.IntValue(edit.Get(dictionary, "/Width")), edit.IntValue(edit.Get(dictionary, "/Height")),
            edit.NameValue(edit.Get(dictionary, "/Filter")), edit.NameValue(edit.Get(dictionary, "/ColorSpace")));
    }

    private static byte[] PictureBytes(byte[] pdf)
    {
        using QpdfEdit edit = QpdfEdit.OpenEverything(pdf);
        return edit.RawStreamData(Pictures(edit).Single());
    }

    // The mean difference, 0 to 255, between the first pages drawn at a quarter of their size.
    private static double Difference(byte[] a, byte[] b)
    {
        using var first = (PdfiumDocument)new PdfiumEngine().Open(a);
        using var second = (PdfiumDocument)new PdfiumEngine().Open(b);
        PageSize size = first.GetPageSize(0);
        var region = new PixelRegion(0, 0, (int)(size.Width / 4), (int)(size.Height / 4));
        byte[] one = new byte[region.Width * region.Height * 4], two = new byte[one.Length];
        first.RenderRegion(0, 0.25, region, one);
        second.RenderRegion(0, 0.25, region, two);
        long total = 0;
        for (int i = 0; i < one.Length; i++)
        {
            total += Math.Abs(one[i] - two[i]);
        }

        return (double)total / one.Length;
    }

    private static WorkerClient StartWorker() => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
