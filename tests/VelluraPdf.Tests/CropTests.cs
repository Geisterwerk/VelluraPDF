using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Seiten zuschneiden (Engine, Befehl) und weiße Ränder erkennen (Core).</summary>
public sealed class CropTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    private static PageInfo Info(IPdfDocument doc, int page) => doc.GetPageInfos()[page];

    [Fact]
    public void Margins_shrink_the_visible_page_and_survive_saving()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 2, outline: false);
        double w, h;
        using (var doc = _engine.Open(path).Document)
        {
            (w, h) = (Info(doc, 0).Width, Info(doc, 0).Height);
            var textBefore = doc.GetPageText(0).Rects[0];
            Assert.False(doc.IsCropped(0));

            doc.CropPages([0], new PageMargins(100, 50, 20, 10));
            Assert.Equal(w - 60, Info(doc, 0).Width, 1);
            Assert.Equal(h - 120, Info(doc, 0).Height, 1);
            Assert.Equal(w, Info(doc, 1).Width, 1);
            Assert.True(doc.IsCropped(0));
            Assert.False(doc.IsCropped(1));

            // Anzeige-Koordinaten verschieben sich um den linken und oberen Rand
            var textAfter = doc.GetPageText(0).Rects[0];
            Assert.Equal(textBefore.X0 - 10, textAfter.X0, 1);
            Assert.Equal(textBefore.Y0 - 100, textAfter.Y0, 1);
            doc.Save(path);
        }
        using (var doc = _engine.Open(path).Document)
        {
            Assert.Equal(w - 60, Info(doc, 0).Width, 1);
            Assert.Equal(h - 120, Info(doc, 0).Height, 1);
            Assert.True(doc.IsCropped(0));
        }
    }

    [Fact]
    public void Margins_follow_the_displayed_orientation_of_rotated_pages()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 1, outline: false);
        using var doc = _engine.Open(path).Document;
        doc.RotatePages([0], 90);
        var (w, h) = (Info(doc, 0).Width, Info(doc, 0).Height);
        Assert.True(w > h); // quer angezeigt

        doc.CropPages([0], new PageMargins(Top: 100, Right: 0, Bottom: 0, Left: 30));
        Assert.Equal(w - 30, Info(doc, 0).Width, 1);
        Assert.Equal(h - 100, Info(doc, 0).Height, 1);
        Assert.Equal(90, Info(doc, 0).Rotation);
    }

    [Fact]
    public void Command_undo_redo_and_removing_the_crop()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 3, outline: false);
        using var doc = _engine.Open(path).Document;
        var (w, h) = (Info(doc, 1).Width, Info(doc, 1).Height);

        var crop = new CropPagesCommand([1, 2], new PageMargins(20, 20, 20, 20));
        crop.Do(doc);
        Assert.Equal(w - 40, Info(doc, 2).Width, 1);
        crop.Do(doc); // zweimal = weiter verkleinert (Ränder beziehen sich auf den sichtbaren Bereich)
        Assert.Equal(w - 80, Info(doc, 2).Width, 1);
        crop.Undo(doc);
        Assert.Equal(w - 40, Info(doc, 2).Width, 1);

        var uncrop = new CropPagesCommand([1, 2], null);
        uncrop.Do(doc);
        Assert.Equal(w, Info(doc, 1).Width, 1);
        Assert.Equal(h, Info(doc, 2).Height, 1);
        Assert.False(doc.IsCropped(2));
        uncrop.Undo(doc);
        Assert.Equal(h - 40, Info(doc, 1).Height, 1);
    }

    [Fact]
    public void Too_large_margins_change_nothing()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 2, outline: false);
        using var doc = _engine.Open(path).Document;
        var w = Info(doc, 0).Width;
        Assert.Throws<PdfEditException>(() => doc.CropPages([0, 1], new PageMargins(0, w / 2, 0, w / 2 - 10)));
        Assert.False(doc.IsCropped(0));
        Assert.False(doc.IsCropped(1));
    }

    // ------------------------------------------------------------------ Weiße Ränder erkennen
    private static RasterImage White(int w, int h, double scale)
    {
        var px = new byte[w * h * 4];
        Array.Fill(px, (byte)255);
        return new RasterImage(w, h, w * 4, px, scale);
    }

    private static void Dot(RasterImage img, int x, int y)
    {
        int i = y * img.Stride + x * 4;
        img.Pixels[i] = img.Pixels[i + 1] = img.Pixels[i + 2] = 0;
    }

    [Fact]
    public void Content_box_becomes_margins_with_padding()
    {
        var img = White(200, 300, scale: 2); // 100 × 150 pt
        Dot(img, 40, 60);
        Dot(img, 159, 239);
        var m = CropPlanner.DetectMargins(img, padding: 5)!;
        Assert.Equal(60 / 2.0 - 5, m.Top, 3);
        Assert.Equal(40 / 2.0 - 5, m.Left, 3);
        Assert.Equal((199 - 159) / 2.0 - 5, m.Right, 3);
        Assert.Equal((299 - 239) / 2.0 - 5, m.Bottom, 3);
    }

    [Fact]
    public void Light_gray_noise_and_empty_pages_are_ignored()
    {
        var img = White(50, 50, scale: 1);
        int i = 10 * img.Stride + 10 * 4;
        img.Pixels[i] = img.Pixels[i + 1] = img.Pixels[i + 2] = 245; // fast weiß
        Assert.Null(CropPlanner.DetectMargins(img));

        Dot(img, 0, 0); // Inhalt am Rand: Rand 0, nicht negativ
        var m = CropPlanner.DetectMargins(img)!;
        Assert.Equal(0, m.Top);
        Assert.Equal(0, m.Left);
    }

    [Fact]
    public void A_single_thin_line_still_leaves_the_minimum_size()
    {
        var img = White(100, 200, scale: 1);
        for (int x = 10; x < 90; x++) Dot(img, x, 50); // 1 pt hohe Linie
        var m = CropPlanner.DetectMargins(img, padding: 2)!;
        Assert.True(CropPlanner.Fits(m, 100, 200));
        Assert.True(m.Top < 50 && 200 - m.Bottom > 50); // Linie bleibt sichtbar
        Assert.Equal(50 - m.Top, 200 - m.Bottom - 51, 1); // gleich viel Platz über und unter der Linie
    }

    [Fact]
    public void Millimeters_and_fit_check()
    {
        Assert.Equal(595.28, CropPlanner.ToPoints(210), 1);
        Assert.Equal(10, CropPlanner.ToMm(CropPlanner.ToPoints(10)), 6);
        Assert.True(CropPlanner.Fits(new PageMargins(10, 10, 10, 10), 100, 100));
        Assert.False(CropPlanner.Fits(new PageMargins(40, 0, 40, 0), 100, 100));
    }
}
