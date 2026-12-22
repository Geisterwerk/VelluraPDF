using System.Text;
using System.Text.RegularExpressions;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>
/// Seiten mit Formularfeldern löschen, wiederherstellen und einfügen. Felder mit einem Eltern-Feld brachten PDFium dabei
/// zum Absturz – scheitert hier etwas, endet deshalb womöglich der ganze Testlauf.
/// </summary>
public sealed class FormPageTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>
    /// Seite 1: Feld „Name“ (Wert „Erika“, auch auf Seite 2), „Person.Ort“ und Optionsfeld „Wahl“ (b gewählt);
    /// Seite 2: „Name“, „Notiz“ und ein Link auf Seite 1; Seite 3 leer.
    /// </summary>
    private string Form(string name)
    {
        string Widget(string rest, int page, int y) => $"<< /Type /Annot /Subtype /Widget {rest} /Rect [140 {y} 440 {y + 24}] /F 4 /P {page} 0 R >>";
        const string Da = "/DA (/Helv 12 Tf 0 g)";
        string Box(string on) => $"/AP << /N << /{on} 15 0 R /Off 15 0 R >> >>";
        return TestPdf.FromObjects(_tmp.File(name),
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R 9 0 R 11 0 R 14 0 R] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 5 0 R >> >> >> >>", // 1
            "<< /Type /Pages /Kids [3 0 R 4 0 R 17 0 R] /Count 3 /MediaBox [0 0 595 842] >>",                  // 2
            "<< /Type /Page /Parent 2 0 R /Annots [7 0 R 10 0 R 12 0 R 13 0 R] >>",                            // 3
            "<< /Type /Page /Parent 2 0 R /Annots [8 0 R 14 0 R 16 0 R] >>",                                   // 4
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",               // 5
            $"<< /FT /Tx /T (Name) /V (Erika) /MaxLen 30 {Da} /Kids [7 0 R 8 0 R] >>",                         // 6
            Widget("/Parent 6 0 R", 3, 700),                                                                   // 7
            Widget("/Parent 6 0 R", 4, 700),                                                                   // 8
            "<< /T (Person) /Kids [10 0 R] >>",                                                                // 9
            Widget($"/Parent 9 0 R /FT /Tx /T (Ort) /V (Aachen) {Da}", 3, 600),                                // 10
            "<< /FT /Btn /Ff 49152 /T (Wahl) /V /b /Kids [12 0 R 13 0 R] >>",                                  // 11
            Widget("/Parent 11 0 R /AS /Off " + Box("a"), 3, 500), // 12
            Widget("/Parent 11 0 R /AS /b " + Box("b"), 3, 460),   // 13
            Widget($"/FT /Tx /T (Notiz) {Da}", 4, 600),                                                        // 14
            "<< /Type /XObject /Subtype /Form /BBox [0 0 20 20] /Length 0 >>\nstream\n\nendstream",            // 15
            "<< /Type /Annot /Subtype /Link /Rect [140 400 440 424] /Dest [3 0 R /Fit] >>",                    // 16
            "<< /Type /Page /Parent 2 0 R >>");                                                                // 17
    }

    /// <summary>Seiten so oft laden und zeichnen, dass ein Zugriff auf freigegebenen Speicher auffällt.</summary>
    private static void Exercise(IPdfDocument doc)
    {
        for (int round = 0; round < 60; round++)
            for (int p = 0; p < doc.PageCount; p++)
            {
                doc.GetFormFields(p);
                if (round % 10 == 0) doc.Render(p, 0.2);
            }
    }

    private static string Fields(IPdfDocument doc, int page) =>
        string.Join(";", doc.GetFormFields(page).OrderBy(f => f.Bounds.Y0).Select(f => $"{f.Name}={(f.Kind == FormFieldKind.RadioButton ? f.IsChecked : f.Value)}"));

    private const string Page1 = "Name=Erika;Person.Ort=Aachen;Wahl=False;Wahl=True";
    private const string Copy1 = "Name=Erika;Person_Ort=Aachen;Wahl=False;Wahl=True";

    /// <summary>Jeder /Parent-Verweis eines Widgets zeigt auf ein Feld, das das Widget unter /Kids führt.</summary>
    private static void AssertFieldTree(string file)
    {
        var objects = Regex.Matches(Encoding.Latin1.GetString(File.ReadAllBytes(file)), @"(?<n>\d+) 0 obj(?<b>.*?)endobj", RegexOptions.Singleline)
            .ToDictionary(m => m.Groups["n"].Value, m => m.Groups["b"].Value);
        foreach (var (num, body) in objects.Where(o => Regex.IsMatch(o.Value, @"/Subtype\s*/Widget")))
            if (Regex.Match(body, @"/Parent\s+(\d+) 0 R") is { Success: true } parent)
                Assert.Matches($@"/Kids\s*\[[^\]]*\b{num} 0 R", objects[parent.Groups[1].Value]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deleting_a_form_page_can_be_undone_and_redone(bool encrypted)
    {
        var path = Form("loeschen.pdf");
        if (encrypted)
            using (var d = _engine.Open(path).Document) d.SaveWithProtection(path, new PdfProtection("pw", null));
        var password = encrypted ? "pw" : null;
        using (var doc = _engine.Open(path, password).Document)
        {
            var cmd = new DeletePagesCommand([0]);
            for (int k = 0; k < 3; k++)
            {
                cmd.Do(doc);
                Exercise(doc);
                Assert.Equal(2, doc.PageCount);
                cmd.Undo(doc);
                Exercise(doc);
                Assert.Equal(Page1, Fields(doc, 0));
                Assert.Equal(0, doc.GetLinks(1).Single().PageIndex);
            }
            doc.Save(path);
        }
        using var saved = _engine.Open(path, password).Document;
        Assert.Equal(Page1, Fields(saved, 0));
        Assert.Equal(encrypted, saved.IsEncrypted);
        if (!encrypted) AssertFieldTree(path);
    }

    [Fact]
    public void Undo_keeps_form_input_made_after_deleting_the_page()
    {
        using var doc = _engine.Open(Form("eingabe.pdf")).Document;
        var cmd = new DeletePagesCommand([0]);
        cmd.Do(doc);
        var b = doc.GetFormFields(0).Single(f => f.Name == "Notiz").Bounds; // frühere Seite 2
        var at = new PdfPoint((b.X0 + b.X1) / 2, (b.Y0 + b.Y1) / 2);
        doc.FormMouse(0, FormMouseAction.Down, at, FormModifiers.None);
        doc.FormMouse(0, FormMouseAction.Up, at, FormModifiers.None);
        doc.FormText("später");
        doc.FormKillFocus();
        cmd.Undo(doc);
        Assert.Equal(Page1, Fields(doc, 0));
        Assert.Equal("Name=Erika;Notiz=später", Fields(doc, 1));
    }

    [Fact]
    public void Undo_after_setting_a_password_restores_the_page_and_keeps_the_password()
    {
        var path = Form("schutz.pdf");
        using (var doc = _engine.Open(path).Document)
        {
            var cmd = new DeletePagesCommand([0]);
            cmd.Do(doc);
            doc.SaveWithProtection(path, new PdfProtection("pw", null));
            cmd.Undo(doc);
            Exercise(doc);
            Assert.Equal(3, doc.PageCount);
            Assert.Equal(Copy1, Fields(doc, 0));
            doc.Save(path);
        }
        Assert.Throws<PdfPasswordRequiredException>(() => _engine.Open(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Form_pages_can_be_inserted_into_a_form(bool sameDocument)
    {
        var path = Form("ziel.pdf");
        using (var doc = _engine.Open(path).Document)
        {
            IPageSnapshot copy;
            using (var other = _engine.Open(Form("quelle.pdf")).Document) copy = (sameDocument ? doc : other).SnapshotPages([0, 1]);
            var cmd = new InsertPagesCommand(copy, 3, "quelle.pdf");
            for (int k = 0; k < 3; k++)
            {
                cmd.Do(doc);
                Exercise(doc);
                Assert.Equal(Copy1, Fields(doc, 3));
                Assert.Equal(Page1, Fields(doc, 0));
                cmd.Undo(doc);
                Exercise(doc);
            }
            cmd.Do(doc);
            doc.Save(path);
        }
        AssertFieldTree(path);
        using var saved = _engine.Open(path).Document;
        Exercise(saved);
        Assert.Equal(5, saved.PageCount);
        Assert.Equal(Page1, Fields(saved, 0));
    }
}
