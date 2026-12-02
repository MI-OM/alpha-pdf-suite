using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;

namespace PdfSuite.Spike.Tests;

/// <summary>Pages made from images (decisions for review, Q63).</summary>
public sealed class ImagePagesTests
{
    [Theory]
    [InlineData(false, 6)]
    [InlineData(true, 8)]
    public void AJpegHeader_GivesItsSize_Resolution_AndOrientation(bool bigEndian, int orientation)
    {
        byte[] jpeg = JpegHeader(640, 480, 3, dpi: 300, orientation, bigEndian);

        Assert.Equal(new JpegInfo(640, 480, 3, 300, orientation), JpegInfo.Read(jpeg));
        Assert.Equal(orientation == 6 ? 1 : 3, JpegInfo.TurnsFor(orientation));
        Assert.Null(JpegInfo.TurnsFor(2));
        Assert.Null(JpegInfo.Read("not a jpeg"u8));
        Assert.Null(JpegInfo.Read(jpeg.AsSpan(0, 30)));
    }

    [Fact]
    public void RgbImages_BecomePagesOfTheirSize_TurnedAsAsked()
    {
        // 200 by 100 pixels at 100 dpi: 144 by 72 points. Left half red, right half blue.
        byte[] pixels = new byte[200 * 100 * 3];
        for (int y = 0; y < 100; y++)
        {
            for (int x = 0; x < 200; x++)
            {
                int i = ((y * 200) + x) * 3;
                (pixels[i], pixels[i + 1], pixels[i + 2]) = x < 100 ? ((byte)255, (byte)0, (byte)0) : ((byte)0, (byte)0, (byte)255);
            }
        }

        byte[] pdf = QpdfImages.Build([new ImageInput(pixels, ImageEncoding.Rgb, 200, 100, 100, 0), new ImageInput(pixels, ImageEncoding.Rgb, 200, 100, 100, 1)]);

        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        Assert.Equal(2, document.PageCount);
        Assert.Equal(new PageSize(144, 72), document.GetPageSize(0));
        Assert.Equal(new PageSize(72, 144), document.GetPageSize(1));
        byte[] left = Pixel(document, 0, 20, 36), right = Pixel(document, 0, 124, 36);
        Assert.True(left[2] > 200 && left[0] < 60, "The left of the first page should be red.");
        Assert.True(right[0] > 200 && right[2] < 60, "The right of the first page should be blue.");

        // A quarter turn clockwise puts the image's left (red) at the top.
        byte[] top = Pixel(document, 1, 36, 20);
        Assert.True(top[2] > 200 && top[0] < 60, "The top of the turned page should be red.");
        Assert.Throws<ArgumentException>(() => QpdfImages.Build([new ImageInput(pixels[..30], ImageEncoding.Rgb, 200, 100, 100, 0)]));
    }

    [Fact]
    public void AJpeg_GoesInAsItIs_AndIsDrawn()
    {
        string? path = new[] { @"C:\Windows\Web\Wallpaper\Windows\img0.jpg", @"C:\Windows\Web\Screen\img100.jpg" }.FirstOrDefault(File.Exists);
        Assert.SkipWhen(path is null, "Needs a JPEG from Windows' wallpapers.");
        byte[] jpeg = File.ReadAllBytes(path!);
        JpegInfo info = JpegInfo.Read(jpeg) ?? throw new InvalidOperationException("Not a JPEG.");

        byte[] pdf = QpdfImages.Build([new ImageInput(jpeg, ImageEncoding.Jpeg, info.Width, info.Height, info.Dpi, 0)]);

        Assert.True(pdf.Length < jpeg.Length + 4096, "The JPEG should not be decoded and stored again.");
        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        PageSize size = document.GetPageSize(0);
        Assert.True(Math.Max(size.Width, size.Height) <= ImageInput.MaxPageSide + 0.01);
        byte[] middle = Pixel(document, 0, size.Width / 2, size.Height / 2);
        Assert.False(middle[0] == 255 && middle[1] == 255 && middle[2] == 255, "The image should be drawn.");
    }

    private static byte[] Pixel(PdfiumDocument document, int page, double x, double y)
    {
        byte[] bgra = new byte[4];
        document.RenderRegion(page, 1, new PixelRegion((int)x, (int)y, 1, 1), bgra);
        return bgra;
    }

    // SOI, JFIF (dots per inch), Exif with an orientation, a baseline start-of-frame, start of scan.
    private static byte[] JpegHeader(int width, int height, int components, int dpi, int orientation, bool bigEndian)
    {
        var bytes = new List<byte> { 0xFF, 0xD8 };
        bytes.AddRange([0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 1, (byte)(dpi >> 8), (byte)dpi, (byte)(dpi >> 8), (byte)dpi, 0, 0]);
        byte[] tiff = bigEndian
            ? [(byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0]
            : [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0];
        int app1 = 2 + 6 + tiff.Length;
        bytes.AddRange([0xFF, 0xE1, (byte)(app1 >> 8), (byte)app1, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0]);
        bytes.AddRange(tiff);
        int sof = 8 + (3 * components);
        bytes.AddRange([0xFF, 0xC0, (byte)(sof >> 8), (byte)sof, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)components]);
        for (int c = 0; c < components; c++)
        {
            bytes.AddRange([(byte)(c + 1), 0x11, 0]);
        }

        bytes.AddRange([0xFF, 0xDA, 0x00, 0x08, 1, 1, 0, 0, 63, 0, 0xFF, 0xD9]);
        return [.. bytes];
    }
}
