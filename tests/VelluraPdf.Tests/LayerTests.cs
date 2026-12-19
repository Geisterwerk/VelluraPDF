using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Ebenen (Optional Content): lesen und nur für die Ansicht umschalten.</summary>
public sealed class LayerTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>Ist im Bereich etwas gezeichnet?</summary>
    private static bool Drawn(IPdfDocument doc, PdfRect area)
    {
        var img = doc.Render(0, 1);
        int n = 0;
        for (int y = (int)area.Y0; y < (int)area.Y1; y++)
            for (int x = (int)area.X0; x < (int)area.X1; x++)
            {
                int i = y * img.Stride + x * 4;
                if (img.Pixels[i] < 200 || img.Pixels[i + 1] < 200 || img.Pixels[i + 2] < 200) n++;
            }
        return n > 1000;
    }

    private static string Describe(IReadOnlyList<PdfLayer> layers) =>
        string.Join(" | ", layers.Select(l => $"{new string('-', l.Depth)}{(l.IsHeading ? "#" : "")}{l.Name}{(l.IsHeading ? "" : l.Visible ? " an" : " aus")}"));

    [Fact]
    public void Layers_are_listed_in_document_order_with_their_visibility()
    {
        using var doc = _engine.Open(TestPdf.CreateLayers(_tmp.File("l.pdf"))).Document;
        Assert.Equal("#Plan | -Grundriss an | -Maße aus | Notizen an", Describe(doc.GetLayers()));
        Assert.True(Drawn(doc, TestPdf.LayerLayout.Floor));
        Assert.False(Drawn(doc, TestPdf.LayerLayout.Dimensions));

        using var plain = _engine.Open(TestPdf.Create(_tmp.File("p.pdf"), pages: 1)).Document;
        Assert.Empty(plain.GetLayers());
    }

    [Fact]
    public void Switching_changes_only_the_view_and_saving_keeps_the_original_visibility()
    {
        var path = TestPdf.CreateLayers(_tmp.File("l.pdf"));
        var original = File.ReadAllBytes(path);
        using (var doc = _engine.Open(path).Document)
        {
            var layers = doc.GetLayers();
            int floor = layers.Single(l => l.Name == "Grundriss").Id, dims = layers.Single(l => l.Name == "Maße").Id;
            doc.SetLayerVisible(floor, false);
            doc.SetLayerVisible(dims, true);
            Assert.Equal("#Plan | -Grundriss aus | -Maße an | Notizen an", Describe(doc.GetLayers()));
            Assert.False(Drawn(doc, TestPdf.LayerLayout.Floor));
            Assert.True(Drawn(doc, TestPdf.LayerLayout.Dimensions));
            Assert.True(Drawn(doc, TestPdf.LayerLayout.Notes));

            // Druckfassung zeigt, was gerade sichtbar ist
            using (var print = doc.CreatePrintCopy([0]))
            {
                var img = print.Render(0, 1);
                int i = 150 * img.Stride + 200 * 4;
                Assert.True(img.Pixels[i] > 200 && img.Pixels[i + 1] > 200 && img.Pixels[i + 2] > 200); // Grundriss aus
            }

            // Speichern: Datei behält die ursprüngliche Sichtbarkeit, die Ansicht bleibt umgeschaltet
            doc.Save(path);
            Assert.False(Drawn(doc, TestPdf.LayerLayout.Floor));
            Assert.Equal("#Plan | -Grundriss aus | -Maße an | Notizen an", Describe(doc.GetLayers()));
            doc.SetLayerVisible(floor, true);
            Assert.True(Drawn(doc, TestPdf.LayerLayout.Floor));
        }
        Assert.NotEqual(original, File.ReadAllBytes(path)); // neu geschrieben …
        using var reopened = _engine.Open(path).Document;
        Assert.Equal("#Plan | -Grundriss an | -Maße aus | Notizen an", Describe(reopened.GetLayers())); // … mit ursprünglicher Sichtbarkeit
        Assert.False(Drawn(reopened, TestPdf.LayerLayout.Dimensions));
    }

    [Fact]
    public void Switched_layers_stay_switched_through_edits_and_undo()
    {
        using var doc = _engine.Open(TestPdf.CreateLayers(_tmp.File("l.pdf"))).Document;
        int dims = doc.GetLayers().Single(l => l.Name == "Maße").Id;
        doc.SetLayerVisible(dims, true);
        doc.AddAnnotation(0, new Annotation("r", AnnotationKind.Rectangle, new PdfRect(400, 400, 500, 500), new PdfColor(0, 0, 0)));
        var flatten = new FlattenCommand([0]);
        flatten.Do(doc);   // schreibt das Dokument neu und öffnet es wieder
        Assert.True(Drawn(doc, TestPdf.LayerLayout.Dimensions));
        flatten.Undo(doc);
        Assert.True(Drawn(doc, TestPdf.LayerLayout.Dimensions));
        Assert.Single(doc.GetAnnotations(0));
    }
}
