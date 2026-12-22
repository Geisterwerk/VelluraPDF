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
    public void Comments_do_not_survive_in_the_tag_structure()
    {
        var path = TestPdf.FromObjects(_tmp.File("tags.pdf"),
            "<< /Type /Catalog /Pages 2 0 R /MarkInfo << /Marked true >> /StructTreeRoot 6 0 R >>",                       // 1
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",                                                                 // 2
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /StructParents 0 /Annots [4 0 R 5 0 R 13 0 R 14 0 R] >>", // 3
            "<< /Type /Annot /Subtype /Text /Rect [10 10 30 30] /T (Anna Geheim) /Contents (Kommentar eins) /StructParent 1 /Popup 13 0 R >>", // 4
            "<< /Type /Annot /Subtype /Link /Rect [40 10 90 30] /A << /S /URI /URI (https://example.org/) >> /StructParent 2 >>", // 5
            "<< /Type /StructTreeRoot /K [7 0 R 8 0 R 10 0 R 11 0 R] /ParentTree << /Nums [1 7 0 R 2 8 0 R 3 10 0 R] >> >>",  // 6
            "<< /Type /StructElem /S /Annot /P 6 0 R /Alt (Beschreibung Kommentar) /K << /Type /OBJR /Obj 4 0 R /Pg 3 0 R >> >>", // 7
            "<< /Type /StructElem /S /Link /P 6 0 R /Alt (Beschreibung Link) /K [<< /Type /OBJR /Obj 5 0 R /Pg 3 0 R >>] >>", // 8
            "<< /Type /OBJR /Obj 14 0 R /Pg 3 0 R >>",                                                                   // 9
            "<< /Type /StructElem /S /Annot /P 6 0 R /ActualText (Wortlaut zwei) /K 12 0 R >>",                         // 10
            "<< /Type /StructElem /S /P /P 6 0 R /Alt (Beschreibung Absatz) >>",                                         // 11
            "[9 0 R]",                                                                                                   // 12
            "<< /Type /Annot /Subtype /Popup /Rect [50 50 90 90] /Parent 4 0 R /Contents (Popup eins) >>",              // 13
            "<< /Type /Annot /Subtype /Highlight /Rect [10 50 30 70] /QuadPoints [10 70 30 70 10 50 30 50] /Contents (Kommentar zwei) >>"); // 14
        var target = _tmp.File("t.pdf");
        using var doc = _engine.Open(path).Document;
        Assert.Equal(2, doc.InspectHiddenData().Comments);
        doc.SaveSanitized(target, HiddenData.Comments);
        Assert.Equal(0, doc.InspectHiddenData().Comments);
        var raw = Text(target);
        foreach (var secret in new[] { "Anna Geheim", "Kommentar eins", "Kommentar zwei", "Popup eins", "Beschreibung Kommentar", "Wortlaut zwei" })
            Assert.DoesNotContain(secret, raw);
        Assert.Contains("Beschreibung Link", raw);
        Assert.Contains("Beschreibung Absatz", raw);
        Assert.Contains("/OBJR", raw); // der Link bleibt in der Tag-Struktur
        Assert.Single(doc.GetLinks(0));
    }

    /// <summary>Kommentare, Skripte, Metadaten und Anhänge stehen direkt in anderen Objekten statt als eigene Objekte.</summary>
    private string Embedded()
    {
        const string content = "BT /AA 14 Tf 72 742 Td (Sichtbarer Text) Tj ET";
        return TestPdf.FromObjects(_tmp.File("direkt.pdf"),
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [] /XFA [(datasets) 6 0 R] >> /Names << /JavaScript << /Names [(a) << /S /JavaScript /JS (skript1) >>] >> >> >>", // 1
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",                                                                  // 2
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 5 0 R /Resources << /Font << /AA 4 0 R >> /Properties << /Metadata << /Metadata (geheim1) /Art (bleibt) >> >> >> "
                + "/Annots [<< /Type /Annot /Subtype /Text /Rect [10 10 30 30] /Contents (Kommentar direkt) >> 7 0 R "
                + "<< /Type /Annot /Subtype /Link /Rect [40 10 90 30] /A << /S /URI /URI (https://example.org/) /Next [<< /S /JavaScript /JS (skript2) >>] >> >>] >>", // 3
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",                         // 4
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",                                            // 5
            "<< /Length 10 >>\nstream\nxfageheim1\nendstream",                                                          // 6
            "<< /Type /Annot /Subtype /Text /Rect [10 50 30 70] /Contents (Kommentar zwoelf) >>");                        // 7
    }

    [Fact]
    public void Finds_and_removes_data_in_directly_embedded_dictionaries()
    {
        var target = _tmp.File("t.pdf");
        using var doc = _engine.Open(Embedded()).Document;
        var before = doc.InspectHiddenData();
        Assert.Equal(2, before.Comments);
        Assert.True(before.Scripts >= 3, $"Skripte: {before.Scripts}"); // XFA, Dokument-JavaScript, Link
        Assert.Equal(1, before.Metadata);
        doc.SaveSanitized(target, HiddenData.All);
        Assert.Equal(new HiddenDataReport(0, 0, 0, 0), doc.InspectHiddenData());
        var raw = Text(target);
        foreach (var secret in new[] { "Kommentar direkt", "Kommentar zwoelf", "skript1", "skript2", "xfageheim1", "geheim1" })
            Assert.DoesNotContain(secret, raw);
    }

    [Fact]
    public void Fonts_named_like_a_removed_entry_stay()
    {
        var target = _tmp.File("t.pdf");
        using var doc = _engine.Open(Embedded()).Document;
        var before = doc.Render(0, 1).Pixels;
        doc.SaveSanitized(target, HiddenData.All ^ HiddenData.Comments);
        Assert.Contains("Sichtbarer Text", doc.GetPageText(0).Text);
        Assert.Equal(before, doc.Render(0, 1).Pixels);
        Assert.Matches(@"/Font\s*<<\s*/AA \d+ 0 R", Text(target));
        Assert.Matches(@"/Properties\s*<<\s*/Metadata\s*<<\s*/Art", Text(target));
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
