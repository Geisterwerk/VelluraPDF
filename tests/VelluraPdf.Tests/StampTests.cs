using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Stempel: echte /Stamp-Anmerkung mit eigenem Erscheinungsbild.</summary>
public sealed class StampTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();
    private static readonly PdfColor Red = new(229, 57, 53);

    public void Dispose() => _tmp.Dispose();

    /// <summary>Begrenzungsrahmen der roten Pixel bei Maßstab 1 (Anzeige-Koordinaten).</summary>
    private static PdfRect? RedArea(IPdfDocument doc, int page)
    {
        var img = doc.Render(page, 1);
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1, count = 0;
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
            {
                int i = y * img.Stride + x * 4;
                if (img.Pixels[i + 2] > 180 && img.Pixels[i + 1] < 120 && img.Pixels[i] < 120)
                {
                    count++;
                    x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
                }
            }
        return count < 20 ? null : new PdfRect(x0, y0, x1 + 1, y1 + 1);
    }

    /// <summary>Anteil roter Pixel im mittleren Streifen (Text) – Rahmen allein ergäbe dort nichts.</summary>
    private static int RedInMiddle(IPdfDocument doc, int page, PdfRect box)
    {
        var img = doc.Render(page, 1);
        int n = 0;
        for (int y = (int)(box.Y0 + box.Height * 0.3); y < box.Y1 - box.Height * 0.3; y++)
            for (int x = (int)(box.X0 + box.Width * 0.2); x < box.X1 - box.Width * 0.2; x++)
            {
                int i = y * img.Stride + x * 4;
                if (img.Pixels[i + 2] > 180 && img.Pixels[i + 1] < 120 && img.Pixels[i] < 120) n++;
            }
        return n;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void Stamp_draws_frame_and_text_inside_its_bounds_and_survives_saving(int rotation)
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        var bounds = new PdfRect(100, 120, 300, 190);
        var stamp = new Annotation(Annotation.NewId(), AnnotationKind.Stamp, bounds, Red, "GEPRÜFT\n03.12.2026");
        using (var doc = _engine.Open(path).Document)
        {
            if (rotation != 0) doc.RotatePages([0], rotation);
            doc.AddAnnotation(0, stamp);
            var area = RedArea(doc, 0);
            Assert.NotNull(area);
            Assert.InRange(area!.Value.X0, bounds.X0 - 1, bounds.X0 + 4);   // Rahmen liegt am Rand des Stempels
            Assert.InRange(area.Value.X1, bounds.X1 - 4, bounds.X1 + 1);
            Assert.InRange(area.Value.Y0, bounds.Y0 - 1, bounds.Y0 + 4);
            Assert.InRange(area.Value.Y1, bounds.Y1 - 4, bounds.Y1 + 1);
            Assert.True(RedInMiddle(doc, 0, bounds) > 100, "Kein Text im Stempel");
            var read = Assert.Single(doc.GetAnnotations(0));
            Assert.Equal(AnnotationKind.Stamp, read.Kind);
            Assert.Equal("GEPRÜFT\n03.12.2026", read.Contents);
            Assert.Equal(Red, read.Color);
            doc.Save(path);
        }
        var raw = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path));
        Assert.Contains("/Stamp", raw);
        Assert.Contains("/AP", raw);
        using (var doc = _engine.Open(path).Document)
        {
            var read = Assert.Single(doc.GetAnnotations(0));
            Assert.Equal(AnnotationKind.Stamp, read.Kind);
            Assert.Equal(stamp.Id, read.Id);
            Assert.NotNull(RedArea(doc, 0));                                // Erscheinungsbild ist in der Datei
        }
    }

    [Fact]
    public void Moving_and_recoloring_rebuilds_the_stamp_and_undo_restores_it()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 1)).Document;
        var stamp = new Annotation(Annotation.NewId(), AnnotationKind.Stamp, new PdfRect(100, 100, 260, 150), Red, "ENTWURF");
        var add = new AddAnnotationCommand(0, stamp);
        add.Do(doc);
        var moved = stamp.Offset(0, 300) with { Color = new PdfColor(30, 136, 229) };
        var change = new ReplaceAnnotationCommand(0, stamp, moved);
        change.Do(doc);
        Assert.Null(RedArea(doc, 0));                                       // jetzt blau
        Assert.Equal(400, Assert.Single(doc.GetAnnotations(0)).Bounds.Y0, 1);
        change.Undo(doc);
        Assert.InRange(RedArea(doc, 0)!.Value.Y0, 99, 104);
        add.Undo(doc);
        Assert.Empty(doc.GetAnnotations(0));
    }

    [Fact]
    public void Layout_fits_text_and_keeps_the_second_line_smaller()
    {
        var (w, h) = StampLayout.DefaultSize("GENEHMIGT\n03.12.2026");
        Assert.InRange(w / h, 2, 5);                                        // typisches Stempelformat
        var l = StampLayout.Layout("GENEHMIGT\n03.12.2026", w, h);
        Assert.Equal(2, l.Lines.Count);
        Assert.Equal(20, l.Lines[0].Size, 1);                               // Standardgröße passt genau
        Assert.True(l.Lines[1].Size < l.Lines[0].Size);
        foreach (var line in l.Lines)
        {
            Assert.InRange(line.X, l.Border, w);
            Assert.InRange(line.X + StampLayout.TextWidth(line.Text) * line.Size, 0, w - l.Border);
            Assert.InRange(line.Baseline, 0, h - l.Border);
        }
        // Größerer Rahmen: Text wächst mit, bleibt zentriert
        var big = StampLayout.Layout("ENTWURF", w * 2, h * 2);
        Assert.Equal(StampLayout.Layout("ENTWURF", w, h).Lines[0].Size * 2, big.Lines[0].Size, 0);
        Assert.Equal(w * 2 / 2, big.Lines[0].X + StampLayout.TextWidth("ENTWURF") * big.Lines[0].Size / 2, 1);
        Assert.Empty(StampLayout.Layout("  \n ", 100, 40).Lines);
    }
}
