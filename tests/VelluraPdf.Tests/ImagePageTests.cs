using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Neue Seiten aus Bildern: Seitengröße, EXIF-Ausrichtung, Einfügen und Rückgängig.</summary>
public sealed class ImagePageTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>40 × 20 Pixel: linke Hälfte rot, rechte Hälfte blau.</summary>
    private static RasterImage RedBlue()
    {
        const int w = 40, h = 20;
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                bool red = x < w / 2;
                px[i] = (byte)(red ? 0 : 255); px[i + 1] = 0; px[i + 2] = (byte)(red ? 255 : 0); px[i + 3] = 255;
            }
        return new RasterImage(w, h, w * 4, px, 1);
    }

    private static ImagePage Page(RasterImage img, int orientation)
    {
        var (w, h) = ImagePage.SwapsSides(orientation) ? (img.Height, img.Width) : (img.Width, img.Height);
        var (pw, ph) = ImagePages.PageSize(w, h);
        return new ImagePage("test.png", null, img, img.Width, img.Height, orientation, pw, ph);
    }

    /// <summary>Farbe an einer relativen Stelle der Seite: 'r', 'b' oder '?'.</summary>
    private static char ColorAt(IPdfDocument doc, int page, double fx, double fy)
    {
        var img = doc.Render(page, 0.5);
        int x = (int)(fx * (img.Width - 1)), y = (int)(fy * (img.Height - 1));
        int i = y * img.Stride + x * 4;
        byte b = img.Pixels[i], r = img.Pixels[i + 2];
        return r > 200 && b < 60 ? 'r' : b > 200 && r < 60 ? 'b' : '?';
    }

    [Fact]
    public void Page_size_fits_a4_in_the_orientation_of_the_image()
    {
        var (w, h) = ImagePages.PageSize(4000, 3000);       // quer, 4:3 – stößt an die kurze A4-Seite
        Assert.Equal(ImagePages.A4Short, h, 2);
        Assert.Equal(ImagePages.A4Short * 4 / 3, w, 2);
        (w, h) = ImagePages.PageSize(3000, 1000);           // sehr breit – stößt an die lange A4-Seite
        Assert.Equal(ImagePages.A4Long, w, 2);
        Assert.Equal(ImagePages.A4Long / 3, h, 2);
        (w, h) = ImagePages.PageSize(1000, 2000);           // hoch und schmaler als A4
        Assert.Equal(ImagePages.A4Long, h, 2);
        Assert.Equal(ImagePages.A4Long / 2, w, 2);
        (w, h) = ImagePages.PageSize(100, 100);             // klein: wird auf die kurze A4-Seite vergrößert
        Assert.Equal(ImagePages.A4Short, w, 2);
        Assert.Equal(ImagePages.A4Short, h, 2);
    }

    [Theory]
    [InlineData(1, false, 'r', 'b', 'r', 'b')]   // links rot, rechts blau
    [InlineData(3, false, 'b', 'r', 'b', 'r')]   // 180°
    [InlineData(6, true, 'r', 'r', 'b', 'b')]    // 90° im Uhrzeigersinn: links -> oben
    [InlineData(8, true, 'b', 'b', 'r', 'r')]    // 90° gegen den Uhrzeigersinn: links -> unten
    [InlineData(2, false, 'b', 'r', 'b', 'r')]   // gespiegelt
    public void Exif_orientation_shows_the_image_upright(int orientation, bool portrait,
        char topLeft, char topRight, char bottomLeft, char bottomRight)
    {
        var snap = _engine.CreateImagePages([Page(RedBlue(), orientation)]);
        var file = _tmp.File($"o{orientation}.pdf");
        _engine.WriteSnapshot(snap, file);
        using var doc = _engine.Open(file).Document;
        var info = doc.GetPageInfos()[0];
        Assert.Equal(portrait, info.Height > info.Width);
        Assert.Equal(topLeft, ColorAt(doc, 0, 0.1, 0.1));
        Assert.Equal(topRight, ColorAt(doc, 0, 0.9, 0.1));
        Assert.Equal(bottomLeft, ColorAt(doc, 0, 0.1, 0.9));
        Assert.Equal(bottomRight, ColorAt(doc, 0, 0.9, 0.9));
    }

    [Fact]
    public void Image_pages_are_inserted_as_one_step_and_undo_removes_them()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 3)).Document;
        var snap = _engine.CreateImagePages([Page(RedBlue(), 1), Page(RedBlue(), 6)]);
        var cmd = new InsertPagesCommand(snap, 1, "a.png", "2 Bilder einfügen");
        Assert.Equal("2 Bilder einfügen", cmd.Label);
        cmd.Do(doc);
        Assert.Equal(5, doc.PageCount);
        Assert.Equal('r', ColorAt(doc, 1, 0.1, 0.5));
        Assert.Equal('r', ColorAt(doc, 2, 0.5, 0.1));
        Assert.Single(doc.Search(0, "Seite 1 Inhalt"));
        Assert.Single(doc.Search(3, "Seite 2 Inhalt"));
        cmd.Undo(doc);
        Assert.Equal(3, doc.PageCount);
        Assert.Single(doc.Search(1, "Seite 2 Inhalt"));
    }

    // ------------------------------------------------------------------ JPEG-Kopf
    /// <summary>JPEG-Kopf ohne Bilddaten: SOI, optional EXIF (APP1) mit Ausrichtung, SOFn.</summary>
    private static byte[] JpegHeader(int width, int height, int components, int? orientation, bool bigEndian = false, byte sof = 0xC0)
    {
        var d = new List<byte> { 0xFF, 0xD8 };
        if (orientation is { } o)
        {
            byte[] U16(int v) => bigEndian ? [(byte)(v >> 8), (byte)v] : [(byte)v, (byte)(v >> 8)];
            byte[] U32(int v) => bigEndian ? [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v] : [(byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24)];
            var tiff = new List<byte>();
            tiff.AddRange(bigEndian ? "MM"u8.ToArray() : "II"u8.ToArray());
            tiff.AddRange(U16(42)); tiff.AddRange(U32(8));
            tiff.AddRange(U16(2));                                                         // zwei Einträge
            tiff.AddRange(U16(0x010F)); tiff.AddRange(U16(2)); tiff.AddRange(U32(4)); tiff.AddRange(U32(0)); // Hersteller (egal)
            tiff.AddRange(U16(0x0112)); tiff.AddRange(U16(3)); tiff.AddRange(U32(1)); tiff.AddRange(U16(o)); tiff.AddRange(U16(0));
            tiff.AddRange(U32(0));
            var app1 = "Exif\0\0"u8.ToArray().Concat(tiff).ToArray();
            d.AddRange([0xFF, 0xE1, (byte)((app1.Length + 2) >> 8), (byte)(app1.Length + 2)]);
            d.AddRange(app1);
        }
        d.AddRange([0xFF, 0xDB, 0x00, 0x04, 0x00, 0x00]);                                   // DQT (gekürzt, wird übersprungen)
        d.AddRange([0xFF, sof, 0x00, 0x08, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)components]);
        d.AddRange([0xFF, 0xD9]);
        return d.ToArray();
    }

    [Fact]
    public void Jpeg_header_gives_size_components_and_exif_orientation()
    {
        Assert.Equal(new ImagePages.JpegInfo(4032, 3024, 3, 6), ImagePages.ReadJpeg(JpegHeader(4032, 3024, 3, 6)));
        Assert.Equal(new ImagePages.JpegInfo(4032, 3024, 3, 8), ImagePages.ReadJpeg(JpegHeader(4032, 3024, 3, 8, bigEndian: true)));
        Assert.Equal(new ImagePages.JpegInfo(800, 600, 1, 1), ImagePages.ReadJpeg(JpegHeader(800, 600, 1, null)));
        Assert.Equal(4, ImagePages.ReadJpeg(JpegHeader(800, 600, 4, 1, sof: 0xC2))!.Value.Components); // progressiv, CMYK
        Assert.Null(ImagePages.ReadJpeg(JpegHeader(800, 600, 3, 1, sof: 0xC3)));          // verlustfrei: nicht direkt einbetten
        Assert.Null(ImagePages.ReadJpeg("\x89PNG\r\n\x1a\n"u8.ToArray()));
        Assert.Null(ImagePages.ReadJpeg([0xFF, 0xD8, 0xFF]));                               // abgeschnitten
    }

    [Fact]
    public void Non_jpeg_files_go_through_the_decoder_and_unreadable_ones_give_a_clear_message()
    {
        var png = _tmp.File("bild.png");
        File.WriteAllBytes(png, [0x89, 0x50, 0x4E, 0x47]);
        var page = ImagePages.Load(png, _ => RedBlue());
        Assert.Null(page.Jpeg);
        Assert.Equal((40, 20, 1), (page.PixelWidth, page.PixelHeight, page.Orientation));
        Assert.True(page.PageWidth > page.PageHeight);

        var e = Assert.Throws<PdfEditException>(() => ImagePages.Load(png, _ => throw new InvalidDataException("„bild.png“ ist kein unterstütztes Bild.")));
        Assert.Contains("bild.png", e.Message);
        e = Assert.Throws<PdfEditException>(() => ImagePages.Load(_tmp.File("fehlt.jpg"), _ => RedBlue()));
        Assert.Contains("fehlt.jpg", e.Message);
        Assert.True(ImagePages.IsImage("Foto.JPG"));
        Assert.False(ImagePages.IsImage("a.pdf"));
    }
}
