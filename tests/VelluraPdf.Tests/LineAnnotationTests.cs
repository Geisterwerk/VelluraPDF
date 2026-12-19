using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Linie und Pfeil: Geometrie (<see cref="LineShape"/>) und Speichern als /Ink mit /VelluraShape.</summary>
public sealed class LineAnnotationTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();
    private static readonly PdfColor Red = new(229, 57, 53);

    public void Dispose() => _tmp.Dispose();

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

    private static void AssertNear(PdfPoint expected, PdfPoint actual, double tol = 1)
    {
        Assert.InRange(actual.X, expected.X - tol, expected.X + tol);
        Assert.InRange(actual.Y, expected.Y - tol, expected.Y + tol);
    }

    [Fact]
    public void Arrow_head_points_back_from_the_end()
    {
        var (left, right) = LineShape.Head(new PdfPoint(100, 100), new PdfPoint(200, 100), lineWidth: 2);
        // waagerecht nach rechts: Schenkel links vom Ende, symmetrisch oberhalb/unterhalb
        Assert.True(left.X < 200 && right.X < 200);
        Assert.Equal(left.X, right.X, 6);
        Assert.Equal(100 - left.Y, right.Y - 100, 6);
        Assert.InRange(LineShape.Length(left, new PdfPoint(200, 100)), 7.99, 8.01);

        // sehr kurze Linie: Spitze höchstens halb so lang wie die Linie
        var (l2, _) = LineShape.Head(new PdfPoint(0, 0), new PdfPoint(6, 0), lineWidth: 4);
        Assert.InRange(LineShape.Length(l2, new PdfPoint(6, 0)), 2.99, 3.01);
    }

    [Fact]
    public void Snap_rounds_to_15_degree_steps_and_keeps_length()
    {
        var s = new PdfPoint(100, 100);
        var h = LineShape.Snap(s, new PdfPoint(150, 103));                                  // fast waagerecht
        Assert.Equal((100.0, Math.Sqrt(50 * 50 + 3 * 3)), (h.Y, h.X - 100));
        var v = LineShape.Snap(s, new PdfPoint(102, 40));                                   // fast senkrecht
        Assert.Equal(100.0, v.X);
        var d = LineShape.Snap(s, new PdfPoint(171, 168));                                  // fast 45°
        Assert.Equal(d.X - 100, d.Y - 100, 6);
        Assert.Equal(LineShape.Length(s, new PdfPoint(171, 168)), LineShape.Length(s, d), 6);
    }

    [Fact]
    public void Distance_measures_to_the_segment()
    {
        var a = LineShape.Create("l", AnnotationKind.Line, new PdfPoint(100, 100), new PdfPoint(200, 200), Red, 2);
        Assert.Equal(0, LineShape.Distance(a, new PdfPoint(150, 150)), 6);
        Assert.Equal(Math.Sqrt(50), LineShape.Distance(a, new PdfPoint(155, 145)), 6);
        Assert.Equal(10, LineShape.Distance(a, new PdfPoint(90, 100)), 6);           // vor dem Anfang
        Assert.True(LineShape.Distance(a, new PdfPoint(190, 110)) > 50);             // Rechteckecke, weit weg vom Strich
    }

    [Fact]
    public void Line_and_arrow_round_trip_render_and_save()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        var line = LineShape.Create("line", AnnotationKind.Line, new PdfPoint(100, 400), new PdfPoint(300, 400), Red, 3);
        var arrow = LineShape.Create("arrow", AnnotationKind.Arrow, new PdfPoint(100, 500), new PdfPoint(300, 600), Red, 2) with { Opacity = 0.5 };
        using (var doc = _engine.Open(path).Document)
        {
            Assert.Equal(0, Ink(doc, 0, new PdfRect(90, 390, 310, 610)));
            doc.AddAnnotation(0, line);
            doc.AddAnnotation(0, arrow);

            var list = doc.GetAnnotations(0).ToDictionary(a => a.Id);
            Assert.Equal((AnnotationKind.Line, 3.0), (list["line"].Kind, list["line"].LineWidth));
            Assert.Equal((AnnotationKind.Arrow, 0.5), (list["arrow"].Kind, list["arrow"].Opacity));
            var ends = LineShape.Ends(list["arrow"])!.Value;
            AssertNear(new PdfPoint(100, 500), ends.Start);
            AssertNear(new PdfPoint(300, 600), ends.End);
            Assert.Single(list["arrow"].Strokes!); // die Spitze steckt nicht in den Daten, nur im Bild

            Assert.True(Ink(doc, 0, new PdfRect(150, 396, 250, 404)) > 150);  // Linie
            Assert.True(Ink(doc, 0, new PdfRect(285, 585, 300, 600)) > 10);   // Pfeilspitze
            doc.Save(path);
        }

        using var reopened = _engine.Open(path).Document;
        var kinds = reopened.GetAnnotations(0).ToDictionary(a => a.Id, a => a.Kind);
        Assert.Equal(AnnotationKind.Line, kinds["line"]);
        Assert.Equal(AnnotationKind.Arrow, kinds["arrow"]);
        var text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path));
        Assert.Contains("/Subtype /Ink", text.Replace("/Subtype/Ink", "/Subtype /Ink")); // andere Programme zeigen eine Freihand-Anmerkung
    }

    [Fact]
    public void Moving_an_arrow_keeps_its_kind_and_ends()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), 1)).Document;
        var arrow = LineShape.Create("a", AnnotationKind.Arrow, new PdfPoint(100, 300), new PdfPoint(200, 300), Red, 2);
        doc.AddAnnotation(0, arrow);
        var before = Assert.Single(doc.GetAnnotations(0));
        var cmd = new ReplaceAnnotationCommand(0, before, before.Offset(50, 20));
        cmd.Do(doc);
        var moved = Assert.Single(doc.GetAnnotations(0));
        Assert.Equal(AnnotationKind.Arrow, moved.Kind);
        AssertNear(new PdfPoint(150, 320), LineShape.Ends(moved)!.Value.Start);
        AssertNear(new PdfPoint(250, 320), LineShape.Ends(moved)!.Value.End);
        cmd.Undo(doc);
        AssertNear(new PdfPoint(100, 300), LineShape.Ends(Assert.Single(doc.GetAnnotations(0)))!.Value.Start);
    }

    [Fact]
    public void Arrow_on_rotated_page_keeps_display_coordinates()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), 1)).Document;
        doc.RotatePages([0], 90);
        var arrow = LineShape.Create("a", AnnotationKind.Arrow, new PdfPoint(100, 200), new PdfPoint(400, 200), Red, 2);
        doc.AddAnnotation(0, arrow);
        var read = Assert.Single(doc.GetAnnotations(0));
        AssertNear(new PdfPoint(100, 200), LineShape.Ends(read)!.Value.Start);
        AssertNear(new PdfPoint(400, 200), LineShape.Ends(read)!.Value.End);
        Assert.True(Ink(doc, 0, new PdfRect(385, 190, 400, 210)) > 10); // Spitze am Ende, auch auf der gedrehten Seite
    }
}
