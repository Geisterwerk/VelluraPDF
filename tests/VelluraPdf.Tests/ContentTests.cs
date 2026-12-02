using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

public sealed class ContentTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>Einfarbiges, deckendes BGRA-Bild.</summary>
    private static RasterImage Solid(int w, int h, byte r, byte g, byte b)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = b; px[i + 1] = g; px[i + 2] = r; px[i + 3] = 255; }
        return new RasterImage(w, h, w * 4, px, 1);
    }

    /// <summary>Begrenzungsrahmen der „roten“ Pixel bei Maßstab 1.</summary>
    private static PdfRect? RedArea(IPdfDocument doc, int page)
    {
        var img = doc.Render(page, 1);
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
            {
                int i = y * img.Stride + x * 4;
                if (img.Pixels[i + 2] > 200 && img.Pixels[i + 1] < 60 && img.Pixels[i] < 60)
                {
                    x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
                }
            }
        return x1 < 0 ? null : new PdfRect(x0, y0, x1 + 1, y1 + 1);
    }

    [Fact]
    public void Image_is_placed_at_target_and_undo_removes_it()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 2)).Document;
        var cmd = new InsertImageCommand(0, Solid(40, 20, 255, 0, 0), new PdfRect(100, 200, 300, 300));
        cmd.Do(doc);
        var area = RedArea(doc, 0)!.Value;
        Assert.InRange(area.X0, 99, 101);
        Assert.InRange(area.Y0, 199, 201);
        Assert.InRange(area.X1, 299, 301);
        Assert.InRange(area.Y1, 299, 301);
        Assert.Single(doc.Search(0, "Seite 1 Inhalt")); // bestehender Inhalt bleibt erhalten

        cmd.Undo(doc);
        Assert.Null(RedArea(doc, 0));
        cmd.Do(doc);
        Assert.NotNull(RedArea(doc, 0));
    }

    [Fact]
    public void Image_stays_upright_on_rotated_page()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 1)).Document;
        doc.RotatePages([0], 90);
        doc.InsertImage(0, Solid(40, 10, 255, 0, 0), new PdfRect(100, 100, 300, 150));
        var area = RedArea(doc, 0)!.Value;
        Assert.True(area.Width > area.Height * 3, $"Bild liegt quer: {area}");
        Assert.InRange(area.X0, 98, 102);
        Assert.InRange(area.Y0, 98, 102);
    }

    [Fact]
    public void Text_is_searchable_saved_and_removable()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        using (var doc = _engine.Open(path).Document)
        {
            var cmd = new InsertTextCommand(0, "Freigabe erteilt\nGrüße aus Köln", new PdfPoint(100, 400), 16, new PdfColor(0, 0, 0), StandardFont.Helvetica);
            cmd.Do(doc);
            var hit = Assert.Single(doc.Search(0, "Freigabe erteilt"));
            Assert.InRange(hit.X0, 99, 103);
            Assert.InRange(hit.Y0, 398, 406);
            var second = Assert.Single(doc.Search(0, "Grüße aus Köln"));
            Assert.InRange(second.Y0 - hit.Y0, 18, 22); // Zeilenabstand 1,25 × 16

            cmd.Undo(doc);
            Assert.Empty(doc.Search(0, "Freigabe"));
            Assert.Single(doc.Search(0, "Seite 1 Inhalt"));
            cmd.Do(doc);
            doc.Save(path);
        }
        using var reopened = _engine.Open(path).Document;
        Assert.Single(reopened.Search(0, "Grüße aus Köln"));
    }

    [Fact]
    public void Removing_unknown_range_fails_cleanly()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 1)).Document;
        Assert.Throws<PdfEditException>(() => doc.RemovePageObjects(0, new PageObjectRange(50, 3)));
        Assert.Throws<PdfEditException>(() => doc.InsertText(0, "  ", new PdfPoint(10, 10), 12, default));
    }

    [Fact]
    public void Region_render_matches_full_render()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 1)).Document;
        var full = doc.Render(0, 2);
        var tile = doc.RenderRegion(0, 2, 120, 160, 300, 100);
        Assert.Equal((300, 100), (tile.Width, tile.Height));
        int diff = 0;
        for (int y = 0; y < 100; y++)
            for (int x = 0; x < 300; x++)
                for (int c = 0; c < 3; c++)
                    if (Math.Abs(tile.Pixels[y * tile.Stride + x * 4 + c] - full.Pixels[(y + 160) * full.Stride + (x + 120) * 4 + c]) > 8) diff++;
        Assert.True(diff < 50, $"{diff} abweichende Werte");
        Assert.Contains(tile.Pixels, b => b < 128); // der Ausschnitt enthält Text

        var edge = doc.RenderRegion(0, 2, full.Width - 10, full.Height - 10, 512, 512);
        Assert.Equal((10, 10), (edge.Width, edge.Height)); // am Seitenrand beschnitten
    }
}
