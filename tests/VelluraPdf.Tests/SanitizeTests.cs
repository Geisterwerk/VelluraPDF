using System.Text;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Versteckte Daten finden und entfernen.</summary>
public sealed class SanitizeTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    private static string Text(string path) => Encoding.Latin1.GetString(File.ReadAllBytes(path));

    [Fact]
    public void Finds_hidden_data()
    {
        using var doc = _engine.Open(TestPdf.CreateHidden(_tmp.File("h.pdf"))).Document;
        var r = doc.InspectHiddenData();
        Assert.True(r.Metadata >= 4, $"Metadaten: {r.Metadata}"); // Titel, Autor, XMP, Programmdaten
        Assert.Equal(1, r.Comments);
        Assert.Equal(2, r.Attachments); // eingebettete Datei + Dateianhang-Kommentar
        Assert.True(r.Scripts >= 4, $"Skripte: {r.Scripts}"); // Dokument-JS, beim Öffnen, Zusatzaktionen, Link

        using var clean = _engine.Open(TestPdf.Create(_tmp.File("c.pdf"), pages: 1, outline: false)).Document;
        Assert.Equal(new HiddenDataReport(0, 0, 0, 0), clean.InspectHiddenData());
    }

    [Fact]
    public void Removes_everything_and_keeps_visible_content_and_web_links()
    {
        var path = TestPdf.CreateHidden(_tmp.File("h.pdf"));
        var target = _tmp.File("bereinigt.pdf");
        using var doc = _engine.Open(path).Document;
        doc.SaveSanitized(target, HiddenData.All);
        Assert.Equal(target, doc.Path);
        Assert.Equal(new HiddenDataReport(0, 0, 0, 0), doc.InspectHiddenData());
        Assert.Contains("Sichtbarer Text", doc.GetPageText(0).Text);
        Assert.DoesNotContain(doc.GetAnnotations(0), a => a.Kind != AnnotationKind.Other);
        Assert.Contains(doc.GetLinks(0), l => l.Uri == "https://example.org/");

        var raw = Text(target);
        foreach (var secret in new[] { "Geheimer Titel", "Max Mustermann", "Geheimer Autor", "Programmdaten", "Vertraulicher Anhang", "geheim.txt", "app.alert", "Interner Kommentar", "/JavaScript", "/OpenAction" })
            Assert.DoesNotContain(secret, raw);
        Assert.Contains("https://example.org/", raw);
        Assert.True(File.Exists(path)); // Original bleibt unverändert
        Assert.Contains("Max Mustermann", Text(path));
    }

    [Theory]
    [InlineData(HiddenData.Metadata)]
    [InlineData(HiddenData.Comments)]
    [InlineData(HiddenData.Attachments)]
    [InlineData(HiddenData.Scripts)]
    public void Removes_only_the_chosen_kind(HiddenData kind)
    {
        using var doc = _engine.Open(TestPdf.CreateHidden(_tmp.File("h.pdf"))).Document;
        var before = doc.InspectHiddenData();
        doc.SaveSanitized(_tmp.File("t.pdf"), kind);
        var after = doc.InspectHiddenData();
        foreach (var k in new[] { HiddenData.Metadata, HiddenData.Comments, HiddenData.Attachments, HiddenData.Scripts })
            if (k == kind) Assert.Equal(0, after.Count(k));
            else Assert.Equal(before.Count(k), after.Count(k));
    }

    [Fact]
    public void Includes_unsaved_changes_and_refuses_encrypted_documents()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 2, outline: false)).Document;
        doc.AddAnnotation(0, new Annotation(Annotation.NewId(), AnnotationKind.Note, new PdfRect(50, 50, 70, 70), new PdfColor(255, 200, 0), "Neu"));
        Assert.Equal(1, doc.InspectHiddenData().Comments);
        doc.SaveSanitized(_tmp.File("b.pdf"), HiddenData.Comments);
        Assert.Empty(doc.GetAnnotations(0));

        using var secret = _engine.Open(TestPdf.Create(_tmp.File("s.pdf"), pages: 1, password: "pw"), "pw").Document;
        Assert.Throws<PdfEditException>(() => secret.InspectHiddenData());
        Assert.Throws<PdfSaveException>(() => secret.SaveSanitized(_tmp.File("x.pdf"), HiddenData.All));
        Assert.False(File.Exists(_tmp.File("x.pdf")));
    }
}
