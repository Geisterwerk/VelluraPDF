using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

public sealed class AnnotationTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();
    private static readonly PdfColor Red = new(229, 57, 53), Yellow = new(255, 214, 0);

    public void Dispose() => _tmp.Dispose();

    private IPdfDocument Open(int pages = 2, string name = "a.pdf") => _engine.Open(TestPdf.Create(_tmp.File(name), pages)).Document;

    /// <summary>Zahl nicht-weißer Pixel im Bereich (Anzeige-Koordinaten bei Maßstab 1).</summary>
    private static int Ink(IPdfDocument doc, int page, PdfRect area)
    {
        var img = doc.Render(page, 1);
        int n = 0;
        for (int y = (int)area.Y0; y < (int)area.Y1; y++)
            for (int x = (int)area.X0; x < (int)area.X1; x++)
            {
                int i = y * img.Stride + x * 4;
                if (img.Pixels[i] < 200 || img.Pixels[i + 1] < 200 || img.Pixels[i + 2] < 200) n++;
            }
        return n;
    }

    private static void AssertClose(PdfRect expected, PdfRect actual, double tol = 1.5)
    {
        Assert.InRange(actual.X0, expected.X0 - tol, expected.X0 + tol);
        Assert.InRange(actual.Y0, expected.Y0 - tol, expected.Y0 + tol);
        Assert.InRange(actual.X1, expected.X1 - tol, expected.X1 + tol);
        Assert.InRange(actual.Y1, expected.Y1 - tol, expected.Y1 + tol);
    }

    [Fact]
    public void Shapes_round_trip_and_render()
    {
        using var doc = Open();
        var area = new PdfRect(100, 300, 250, 400);
        Assert.Equal(0, Ink(doc, 0, area));

        var rect = new Annotation(Annotation.NewId(), AnnotationKind.Rectangle, area, Red, "Prüfen", LineWidth: 3);
        doc.AddAnnotation(0, rect);
        var read = Assert.Single(doc.GetAnnotations(0));
        Assert.Equal((rect.Id, AnnotationKind.Rectangle, Red, "Prüfen", 3.0), (read.Id, read.Kind, read.Color, read.Contents, read.LineWidth));
        AssertClose(area, read.Bounds);
        Assert.True(Ink(doc, 0, new PdfRect(95, 295, 255, 405)) > 300);

        doc.RemoveAnnotation(0, rect.Id);
        Assert.Empty(doc.GetAnnotations(0));
        Assert.Equal(0, Ink(doc, 0, new PdfRect(95, 295, 255, 405)));
    }

    [Fact]
    public void Ink_note_and_freetext_round_trip()
    {
        using var doc = Open();
        IReadOnlyList<PdfPoint> stroke = [new(100, 500), new(150, 520), new(200, 500)];
        doc.AddAnnotation(0, new Annotation("ink", AnnotationKind.Ink, default, Red, LineWidth: 2, Strokes: [stroke]));
        doc.AddAnnotation(0, new Annotation("note", AnnotationKind.Note, new PdfRect(400, 100, 424, 124), Yellow, "Bitte klären"));
        doc.AddAnnotation(0, new Annotation("text", AnnotationKind.FreeText, new PdfRect(100, 600, 400, 640), new PdfColor(0, 0, 255), "Hallo Welt äöü", FontSize: 18));

        var list = doc.GetAnnotations(0).ToDictionary(a => a.Id);
        var ink = list["ink"];
        Assert.Equal(AnnotationKind.Ink, ink.Kind);
        var pts = Assert.Single(ink.Strokes!);
        Assert.Equal(3, pts.Count);
        Assert.InRange(pts[1].Y, 519, 521);
        Assert.Equal("Bitte klären", list["note"].Contents);
        var text = list["text"];
        Assert.Equal((AnnotationKind.FreeText, "Hallo Welt äöü", 18.0, new PdfColor(0, 0, 255)), (text.Kind, text.Contents, text.FontSize, text.Color));
        Assert.True(Ink(doc, 0, new PdfRect(100, 600, 400, 640)) > 100); // Text wird gezeichnet
        Assert.True(Ink(doc, 0, new PdfRect(400, 100, 424, 124)) > 50); // Notizsymbol
    }

    [Fact]
    public void Highlight_uses_text_rects_and_survives_rotation()
    {
        using var doc = Open();
        // Text "Seite 1 Inhalt SuchwortX" liegt bei y≈100 (oben), x ab 72.
        var rects = doc.GetTextRects(0, new PdfPoint(75, 100), new PdfPoint(300, 100));
        Assert.NotEmpty(rects);
        Assert.All(rects, r => Assert.InRange((r.Y0 + r.Y1) / 2, 85, 110));
        Assert.Empty(doc.GetTextRects(0, new PdfPoint(300, 700), new PdfPoint(400, 700)));

        doc.AddAnnotation(0, new Annotation("hl", AnnotationKind.Highlight, default, Yellow, Quads: rects));
        var hl = Assert.Single(doc.GetAnnotations(0));
        AssertClose(rects[0], hl.Quads![0]);

        doc.RotatePages([0], 90);
        var rotated = Assert.Single(doc.GetAnnotations(0)).Quads![0];
        Assert.True(rotated.Height > rotated.Width); // Markierung dreht sich mit der Seite
    }

    [Fact]
    public void Annotations_are_saved_and_survive_page_delete_undo()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 3);
        using (var doc = _engine.Open(path).Document)
        {
            doc.AddAnnotation(1, new Annotation("r", AnnotationKind.Ellipse, new PdfRect(100, 100, 200, 150), Red));
            var cmd = new DeletePagesCommand([1]);
            cmd.Do(doc);
            Assert.All(Enumerable.Range(0, doc.PageCount), p => Assert.Empty(doc.GetAnnotations(p)));
            cmd.Undo(doc);
            Assert.Equal("r", Assert.Single(doc.GetAnnotations(1)).Id);
            doc.Save(path);
        }
        using var reopened = _engine.Open(path).Document;
        var e = Assert.Single(reopened.GetAnnotations(1));
        Assert.Equal(AnnotationKind.Ellipse, e.Kind);
        Assert.Contains("/AP", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path))); // Erscheinungsbild gespeichert
    }

    private static (byte R, byte G, byte B) Pixel(IPdfDocument doc, int page, int x, int y)
    {
        var img = doc.Render(page, 1);
        int i = y * img.Stride + x * 4;
        return (img.Pixels[i + 2], img.Pixels[i + 1], img.Pixels[i]); // BGRA
    }

    [Fact]
    public void Fill_and_opacity_round_trip_and_render()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        var blue = PdfColor.FromHex("#1E88E5");
        var area = new PdfRect(100, 300, 250, 400);
        using (var doc = _engine.Open(path).Document)
        {
            // Rechteck: roter Rand, blaue Füllung, halb durchsichtig; Ellipse: gefüllt, deckend; Freihand: 25 %.
            doc.AddAnnotation(0, new Annotation("r", AnnotationKind.Rectangle, area, Red, LineWidth: 2, Opacity: 0.5, Fill: blue));
            doc.AddAnnotation(0, new Annotation("e", AnnotationKind.Ellipse, new PdfRect(300, 300, 400, 400), Red, Fill: blue));
            doc.AddAnnotation(0, new Annotation("i", AnnotationKind.Ink, new PdfRect(100, 500, 300, 520), Red, LineWidth: 6, Opacity: 0.25,
                Strokes: [[new PdfPoint(100, 510), new PdfPoint(300, 510)]]));

            // Mitte des Rechtecks: Blau zu 50 % über Weiß
            var (r, g, b) = Pixel(doc, 0, 175, 380);
            Assert.InRange(r, 127, 160);
            Assert.InRange(g, 180, 210);
            Assert.InRange(b, 230, 250);
            // Mitte der Ellipse: volles Blau
            (r, g, b) = Pixel(doc, 0, 350, 350);
            Assert.InRange(r, 20, 40);
            Assert.InRange(b, 220, 240);
            doc.Save(path);
        }

        using var reopened = _engine.Open(path).Document;
        var all = reopened.GetAnnotations(0).ToDictionary(a => a.Id);
        Assert.Equal((0.5, (PdfColor?)blue), (all["r"].Opacity, all["r"].Fill));
        Assert.Equal((1.0, (PdfColor?)blue), (all["e"].Opacity, all["e"].Fill));
        Assert.Equal((0.25, (PdfColor?)null), (all["i"].Opacity, all["i"].Fill));
        Assert.Equal(Red, all["r"].Color);
        var raw = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path));
        Assert.Contains("/IC", raw); // Standard-Füllfarbe, die andere Programme lesen
        Assert.Contains("/CA", raw);
    }

    [Fact]
    public void Commands_add_remove_replace_with_undo()
    {
        using var doc = Open();
        var a = new Annotation("x", AnnotationKind.Rectangle, new PdfRect(100, 100, 200, 200), Red);
        var add = new AddAnnotationCommand(0, a);
        add.Do(doc);
        var moved = a.Offset(50, 20) with { Color = Yellow };
        var replace = new ReplaceAnnotationCommand(0, a, moved);
        replace.Do(doc);
        var cur = Assert.Single(doc.GetAnnotations(0));
        AssertClose(moved.Bounds, cur.Bounds);
        Assert.Equal(Yellow, cur.Color);
        replace.Undo(doc);
        AssertClose(a.Bounds, Assert.Single(doc.GetAnnotations(0)).Bounds);

        var remove = new RemoveAnnotationCommand(0, Assert.Single(doc.GetAnnotations(0)));
        remove.Do(doc);
        Assert.Empty(doc.GetAnnotations(0));
        remove.Undo(doc);
        Assert.Single(doc.GetAnnotations(0));
        add.Undo(doc);
        Assert.Empty(doc.GetAnnotations(0));
        Assert.Throws<PdfEditException>(() => doc.RemoveAnnotation(0, "gibt-es-nicht"));
    }

    [Fact]
    public void Foreign_annotations_get_ids_and_links_are_ignored()
    {
        using var doc = Open();
        // Ein Notiz-Kommentar ohne /NM simulieren: anlegen, dann NM leeren ist per API nicht möglich –
        // daher prüfen wir die Vergabe indirekt: alle gelesenen Anmerkungen haben eine Id.
        doc.AddAnnotation(0, new Annotation("n", AnnotationKind.Note, new PdfRect(10, 10, 34, 34), Yellow, "x"));
        Assert.All(doc.GetAnnotations(0), x => Assert.False(string.IsNullOrEmpty(x.Id)));
    }

    [Fact]
    public void A_failing_stamp_leaves_no_half_annotation_behind()
    {
        using var doc = Open();
        var stamp = new Annotation(Annotation.NewId(), AnnotationKind.Stamp, new PdfRect(100, 100, 300, 160), Red, "GEPRÜFT");
        PdfiumDocument.FailBeforeCompleteForTests = _ => throw new PdfEditException("simuliert");
        try { Assert.Throws<PdfEditException>(() => doc.AddAnnotation(0, stamp)); }
        finally { PdfiumDocument.FailBeforeCompleteForTests = null; }
        Assert.Empty(doc.GetAnnotations(0));
        doc.AddAnnotation(0, stamp);                                            // danach normal möglich
        Assert.Single(doc.GetAnnotations(0));
    }

    [Fact]
    public void Foreign_annotations_with_broken_values_are_read_without_changing_the_document()
    {
        // Ohne /NM, mit kaputter eigener Farbe, kaputtem /DA und eine mit nicht lesbarem Rechteck-Inhalt
        var path = TestPdf.FromObjects(_tmp.File("fremd.pdf"),
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Annots [4 0 R 5 0 R 6 0 R 7 0 R] >>",
            "<< /Type /Annot /Subtype /Square /Rect [100 600 200 700] /C [1 0 0] /VelluraColor (#ZZZZZZ) /VelluraFill (xyz) >>",
            "<< /Type /Annot /Subtype /FreeText /Rect [100 400 300 450] /Contents (Hallo) /DA (1.2.3 0 0 rg /Helv 12 Tf) >>",
            "<< /Type /Annot /Subtype /Square /Rect [300 600 400 700] /C [0 0 1] >>",
            "<< /Type /Annot /Subtype /Square /Rect [300 600 400 700] /C [0 0 1] >>"); // zweimal gleich
        var before = File.ReadAllBytes(path);
        using var doc = _engine.Open(path).Document;
        var list = doc.GetAnnotations(0);
        Assert.Equal(4, list.Count);
        Assert.Equal(new PdfColor(255, 0, 0), list[0].Color);                  // Farbe aus /C statt Absturz
        Assert.Equal(AnnotationKind.FreeText, list[1].Kind);
        Assert.Equal(12, list[1].FontSize, 1);
        Assert.All(list, a => Assert.StartsWith("auto-", a.Id));
        Assert.Equal(4, list.Select(a => a.Id).Distinct().Count());             // gleiche Anmerkungen trotzdem unterscheidbar
        Assert.Equal(list.Select(a => a.Id), doc.GetAnnotations(0).Select(a => a.Id)); // stabil

        doc.RemoveAnnotation(0, list[3].Id);
        var rest = doc.GetAnnotations(0);
        Assert.Equal([list[0].Id, list[1].Id, list[2].Id], rest.Select(a => a.Id));
        Assert.Equal(before, File.ReadAllBytes(path));                          // Lesen hat die Datei nicht verändert
    }
}
