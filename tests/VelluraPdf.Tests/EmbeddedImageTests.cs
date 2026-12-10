using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Eingebettete Bilder auslesen (Engine) und Dateinamen für den Bild-Export (Core).</summary>
public sealed class EmbeddedImageTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>Bild mit linker Hälfte rot, rechter Hälfte blau.</summary>
    private static RasterImage RedBlue(int w, int h)
    {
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

    [Fact]
    public void Images_come_out_at_original_size_with_their_pixels()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 3, outline: false);
        using var doc = _engine.Open(path).Document;
        var img = RedBlue(60, 30);
        doc.InsertImage(0, img, new PdfRect(100, 100, 400, 250));  // groß dargestellt – Größe zählt nicht
        doc.InsertImage(1, img, new PdfRect(50, 50, 80, 65));      // dasselbe Bild klein
        doc.InsertImage(1, RedBlue(8, 8), new PdfRect(300, 300, 340, 340)); // zu klein (Symbol)

        Assert.Empty(doc.GetEmbeddedImages(2));
        var a = Assert.Single(doc.GetEmbeddedImages(0));
        var b = Assert.Single(doc.GetEmbeddedImages(1));
        Assert.Equal((60, 30), (a.Width, a.Height));
        Assert.Null(a.Jpeg);
        Assert.Equal(a.Key, b.Key); // gleiche Daten → wird beim Export nur einmal gespeichert
        Assert.Equal(2, doc.GetEmbeddedImages(1, minSide: 4).Count);

        var px = a.Pixels!;
        Assert.Equal((0, 0, 255), (px.Pixels[15 * px.Stride + 2 * 4], px.Pixels[15 * px.Stride + 2 * 4 + 1], px.Pixels[15 * px.Stride + 2 * 4 + 2]));
        Assert.Equal((255, 0, 0), (px.Pixels[15 * px.Stride + 50 * 4], px.Pixels[15 * px.Stride + 50 * 4 + 1], px.Pixels[15 * px.Stride + 50 * 4 + 2]));
        Assert.Equal(255, px.Pixels[3]);
    }

    [Fact]
    public void Image_file_names_and_existing_files()
    {
        Assert.Equal("Bericht_Seite003_Bild2.jpg", ExportPlanner.ImageFileName("Bericht", 12, 2, 2, "jpg"));
        Assert.Equal("a_b_Seite0010_Bild1.png", ExportPlanner.ImageFileName("a/b", 1500, 9, 1, "png"));

        var folder = _tmp.Path;
        File.WriteAllText(Path.Combine(folder, "Bericht_Seite001_Bild1.jpg"), "");
        File.WriteAllText(Path.Combine(folder, "Bericht_Seite012_Bild3.png"), "");
        File.WriteAllText(Path.Combine(folder, "Bericht_Seite001.png"), "");   // Seitenexport, nicht betroffen
        File.WriteAllText(Path.Combine(folder, "Anderes_Seite001_Bild1.png"), "");
        Assert.Equal(["Bericht_Seite001_Bild1.jpg", "Bericht_Seite012_Bild3.png"], ExportPlanner.ExistingImageFiles(folder, "Bericht"));
        Assert.Empty(ExportPlanner.ExistingImageFiles(Path.Combine(folder, "fehlt"), "Bericht"));

        var part = Assert.Single(ExportPlanner.Plan(ExportFormat.Images, 5, "2-3", folder, "Bericht"));
        Assert.Equal([1, 2], part.Pages);
    }
}
