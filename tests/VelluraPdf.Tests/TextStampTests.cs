using System.Globalization;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Wasserzeichen und Kopf-/Fußzeilen: Planung (Core) und Schreiben in die Seite (Engine).</summary>
public sealed class TextStampTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();
    private static readonly PdfColor Red = new(220, 0, 0);
    private static readonly PdfColor Black = new(0, 0, 0);

    public void Dispose() => _tmp.Dispose();

    private static PdfRect LineContaining(IPdfDocument doc, int page, string text)
    {
        var span = doc.GetPageText(page);
        var lines = span.Text.Split('\n');
        int i = Array.FindIndex(lines, l => l.Contains(text));
        Assert.True(i >= 0, $"„{text}“ nicht gefunden in: {span.Text}");
        return span.Rects[i];
    }

    [Fact]
    public void Footer_and_header_land_at_the_chosen_edge()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 3, outline: false);
        using var doc = _engine.Open(path).Document;
        var sizes = doc.GetPageInfos();
        var footer = new HeaderFooterSettings("Seite {seite} von {seiten}", HeaderPosition.BottomCenter, 10, 30, 1, Black);
        var plan = StampPlanner.Plan([0, 1, 2], sizes, null, footer, new DateTime(2026, 12, 10), "a.pdf");
        new AddTextStampsCommand(plan, "x").Do(doc);

        var (w, h) = (sizes[2].Width, sizes[2].Height);
        var r = LineContaining(doc, 2, "Seite 3 von 3");
        Assert.Equal(w / 2, (r.X0 + r.X1) / 2, 0);
        Assert.InRange(r.Y1, h - 30 - 1, h - 30 + 4);   // Grundlinie ≈ 30 pt über dem unteren Rand (Unterlängen etwas darunter)

        var header = new HeaderFooterSettings("{datei}", HeaderPosition.TopRight, 10, 30, 1, Black);
        new AddTextStampsCommand(StampPlanner.Plan([0], sizes, null, header, DateTime.Today, "Bericht.pdf"), "x").Do(doc);
        var t = LineContaining(doc, 0, "Bericht.pdf");
        Assert.Equal(w - 30, t.X1, 0);
        Assert.InRange(t.Y0, 29, 34);
    }

    [Fact]
    public void Watermark_is_centered_semi_transparent_and_undo_removes_it()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 2, outline: false);
        using var doc = _engine.Open(path).Document;
        var sizes = doc.GetPageInfos();
        var before = doc.Render(0, 0.5);
        var wm = new WatermarkSettings("ENTWURF", WatermarkSize.Medium, Diagonal: true, Red, 0.3);
        var cmd = new AddTextStampsCommand(StampPlanner.Plan([0, 1], sizes, wm, null, DateTime.Today, "a.pdf"), "x");
        cmd.Do(doc);

        var img = doc.Render(0, 0.5);
        var (r, g, b) = Pixel(img, img.Width / 2, img.Height / 2);
        Assert.True(r > 200 && g < 230 && g > 120, $"Mitte: {r},{g},{b}"); // halbtransparentes Rot, nicht deckend
        Assert.True(Differs(before, img) > 500);
        Assert.Contains("ENTWURF", doc.GetPageText(1).Text);

        cmd.Undo(doc);
        Assert.DoesNotContain("ENTWURF", doc.GetPageText(1).Text);
        Assert.Equal(0, Differs(before, doc.Render(0, 0.5)));
    }

    [Fact]
    public void Stamps_follow_rotated_pages_and_survive_saving()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 1, outline: false);
        using (var doc = _engine.Open(path).Document)
        {
            doc.RotatePages([0], 90);
            var sizes = doc.GetPageInfos();
            var footer = new HeaderFooterSettings("Fuß {seite}", HeaderPosition.BottomLeft, 12, 20, 5, Black);
            new AddTextStampsCommand(StampPlanner.Plan([0], sizes, null, footer, DateTime.Today, "a"), "x").Do(doc);
            var r = LineContaining(doc, 0, "Fuß 5");
            Assert.InRange(r.X0, 19, 22);
            Assert.True(r.Width > r.Height); // waagerecht lesbar trotz gedrehter Seite
            Assert.InRange(r.Y1, sizes[0].Height - 21, sizes[0].Height - 15);
            doc.Save(path);
        }
        using (var doc = _engine.Open(path).Document)
            Assert.Contains("Fuß 5", doc.GetPageText(0).Text);
    }

    [Fact]
    public void Unsupported_characters_fail_without_changing_earlier_pages()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 2, outline: false);
        using var doc = _engine.Open(path).Document;
        var ok = new TextStamp("Gut", new PdfPoint(100, 100), 12, Black);
        var plan = new Dictionary<int, IReadOnlyList<TextStamp>> { [0] = [ok], [1] = [ok with { Text = "日本" }] };
        Assert.ThrowsAny<PdfException>(() => new AddTextStampsCommand(plan, "x").Do(doc));
        Assert.DoesNotContain("Gut", doc.GetPageText(0).Text);
    }

    // ------------------------------------------------------------------ Planung
    [Fact]
    public void Placeholders_and_numbering()
    {
        var date = new DateTime(2026, 12, 10);
        Assert.Equal("Seite 3 von 9 – a.pdf, " + date.ToString("d", CultureInfo.CurrentCulture),
            StampPlanner.Expand("Seite {Seite} von {seiten} – {datei}, {datum}", 3, 9, date, "a.pdf"));
        Assert.Equal("Page 1 of 2", StampPlanner.Expand("Page {page} of {pages}", 1, 2, date, ""));
        Assert.Equal("{unbekannt}", StampPlanner.Expand("{unbekannt}", 1, 1, date, ""));

        var sizes = Enumerable.Range(0, 5).Select(i => new PageInfo(i, 595, 842, 0)).ToArray();
        var hf = new HeaderFooterSettings("{seite}/{seiten}", HeaderPosition.BottomRight, 10, 20, 10, Black);
        var plan = StampPlanner.Plan([3, 1], sizes, null, hf, date, "");
        Assert.Equal([1, 3], plan.Keys);
        Assert.Equal("10/11", plan[1][0].Text);
        Assert.Equal("11/11", plan[3][0].Text);
        Assert.Equal(StampAlign.Right, plan[1][0].Align);
        Assert.Equal(575, plan[1][0].Anchor.X);
    }

    [Fact]
    public void Watermark_geometry()
    {
        var s = StampPlanner.Watermark(new WatermarkSettings("X", WatermarkSize.Large, true, Red, 0.3), 300, 400);
        Assert.Equal(new PdfPoint(150, 200), s.Anchor);
        Assert.Equal(Math.Atan2(400, 300) * 180 / Math.PI, s.Angle, 6);
        Assert.Equal(500 * 0.85, s.FitWidth, 6);
        var flat = StampPlanner.Watermark(new WatermarkSettings("X", WatermarkSize.Small, false, Red, 0.3), 300, 400);
        Assert.Equal(0, flat.Angle);
        Assert.Equal(300 * 0.4, flat.FitWidth, 6);
    }

    [Theory]
    [InlineData("ENTWURF – Ä ö ß € „x“", null)]
    [InlineData("Seite 日", '日')]
    [InlineData("a\tb", '\t')]
    public void Supported_characters(string text, char? expected) => Assert.Equal(expected, StampPlanner.FirstUnsupported(text));

    // ------------------------------------------------------------------ Hilfen
    private static (int R, int G, int B) Pixel(RasterImage img, int x, int y)
    {
        // Um die Mitte das kräftigste Pixel nehmen (die Mitte kann zwischen zwei Buchstaben liegen)
        (int R, int G, int B) best = (255, 255, 255);
        for (int dy = -8; dy <= 8; dy++)
            for (int dx = -30; dx <= 30; dx++)
            {
                int i = (y + dy) * img.Stride + (x + dx) * 4;
                var c = (img.Pixels[i + 2], img.Pixels[i + 1], img.Pixels[i]);
                if (c.Item2 < best.G) best = c;
            }
        return best;
    }

    private static int Differs(RasterImage a, RasterImage b)
    {
        int n = 0;
        for (int i = 0; i < a.Pixels.Length; i += 4) if (a.Pixels[i] != b.Pixels[i] || a.Pixels[i + 1] != b.Pixels[i + 1]) n++;
        return n;
    }
}
