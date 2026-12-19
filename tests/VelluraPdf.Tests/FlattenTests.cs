using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Anmerkungen und Formulare reduzieren (Flatten).</summary>
public sealed class FlattenTests : IDisposable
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

    [Fact]
    public void Annotations_become_page_content_and_undo_restores_them()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 2);
        var area = new PdfRect(100, 300, 250, 400);
        using (var doc = _engine.Open(path).Document)
        {
            doc.AddAnnotation(0, new Annotation("r", AnnotationKind.Rectangle, area, Red, LineWidth: 3));
            doc.AddAnnotation(1, new Annotation("e", AnnotationKind.Ellipse, area, Red));
            int before = Ink(doc, 0, new PdfRect(95, 295, 255, 405));

            var cmd = new FlattenCommand([0]);
            cmd.Do(doc);
            Assert.Empty(doc.GetAnnotations(0));                                   // keine Anmerkung mehr …
            Assert.InRange(Ink(doc, 0, new PdfRect(95, 295, 255, 405)), before - 20, before + 20); // … aber gleich sichtbar
            Assert.Single(doc.GetAnnotations(1));                                  // andere Seite unberührt

            cmd.Undo(doc);
            Assert.Equal("r", Assert.Single(doc.GetAnnotations(0)).Id);
            cmd.Do(doc);                                                           // Wiederholen
            Assert.Empty(doc.GetAnnotations(0));
            doc.Save(path);
        }
        using var reopened = _engine.Open(path).Document;
        Assert.Empty(reopened.GetAnnotations(0));
        Assert.True(Ink(reopened, 0, new PdfRect(95, 295, 255, 405)) > 300);
    }

    [Fact]
    public void Links_survive_and_comments_with_popups_are_flattened()
    {
        var path = TestPdf.CreateLinks(_tmp.File("l.pdf"));
        List<(PdfRect, int, string?)> before;
        using (var doc = _engine.Open(path).Document)
        {
            before = doc.GetLinks(0).Select(l => (l.Bounds, l.PageIndex, l.Uri)).ToList();
            Assert.NotEmpty(before);
            doc.FlattenPages([0]);
            Assert.Equal(before, doc.GetLinks(0).Select(l => (l.Bounds, l.PageIndex, l.Uri)).ToList());
            doc.Save(path);
        }
        using (var reopened = _engine.Open(path).Document)
            Assert.Equal(before, reopened.GetLinks(0).Select(l => (l.Bounds, l.PageIndex, l.Uri)).ToList());
        Assert.DoesNotContain("VelluraKeptLinks", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path)));

        using var comments = _engine.Open(TestPdf.CreateComments(_tmp.File("k.pdf"))).Document;
        Assert.NotEmpty(comments.GetAnnotations(0));
        comments.FlattenPages([0]);
        Assert.Empty(comments.GetAnnotations(0));
    }

    [Fact]
    public void Filled_form_fields_are_burned_in_and_leave_the_form()
    {
        var path = TestPdf.CreateForm(_tmp.File("f.pdf"));
        using (var doc = _engine.Open(path).Document)
        {
            var at = new PdfPoint(TestPdf.FormLayout.Name.X, TestPdf.FormLayout.Name.Y);
            doc.FormMouse(0, FormMouseAction.Down, at, FormModifiers.None);
            doc.FormMouse(0, FormMouseAction.Up, at, FormModifiers.None);
            doc.FormText("Erika Muster"); // noch im Feld – wird beim Reduzieren übernommen
            var name = doc.GetFormFields(0).Single(f => f.Name == "Name").Bounds;
            Assert.NotEmpty(doc.GetFormFieldNames());

            var state = doc.FlattenPages([0]);
            Assert.Empty(doc.GetFormFields(0));
            Assert.Empty(doc.GetFormFieldNames());                                  // aus /AcroForm gestrichen
            Assert.Single(doc.Search(0, "Erika Muster"));                           // Wert ist jetzt Seitentext
            Assert.True(Ink(doc, 0, name) > 50);

            doc.RestoreFlatten(state);
            Assert.Contains("Name", doc.GetFormFieldNames());
            doc.FlattenPages([0]);
            doc.Save(path);
        }
        var text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path));
        Assert.DoesNotContain("/Widget", text);
    }

    [Fact]
    public void Encrypted_documents_are_refused()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("p.pdf"), pages: 1, password: "geheim"), "geheim").Document;
        Assert.Throws<PdfEditException>(() => doc.FlattenPages([0]));
    }
}
