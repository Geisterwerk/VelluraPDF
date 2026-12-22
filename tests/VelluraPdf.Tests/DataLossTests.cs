using System.Text;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Speichern und Rückgängig dürfen nichts verlieren, was vorher in der Datei stand.</summary>
public sealed class DataLossTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();
    private static readonly PdfRect Box = new(72, 100, 272, 124);

    public void Dispose() => _tmp.Dispose();

    private static string Raw(string path) => Encoding.Latin1.GetString(File.ReadAllBytes(path));

    /// <summary>Zweiseitiges Formular: „Person.Ort“ (Höchstlänge 30), „Person.Name“ und „Notiz“ (mit /TU).</summary>
    private string Grouped(string name)
    {
        string Widget(string rest, int y) => $"<< /Type /Annot /Subtype /Widget /FT /Tx /DA (/Helv 12 Tf 0 g) {rest} /Rect [140 {y} 440 {y + 24}] /F 4 /P 3 0 R >>";
        return TestPdf.FromObjects(_tmp.File(name),
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R 9 0 R] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 5 0 R >> >> >> >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Annots [7 0 R 8 0 R 9 0 R] >>",
            "<< /Type /Page /Parent 2 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /T (Person) /Kids [7 0 R 8 0 R] >>",
            Widget("/Parent 6 0 R /T (Ort) /V (Aachen) /MaxLen 30", 700),
            Widget("/Parent 6 0 R /T (Name) /V (Erika)", 600),
            Widget("/T (Notiz) /V (alt) /TU (Hinweistext)", 500));
    }

    private static string Values(IPdfDocument doc) =>
        string.Join(";", doc.GetFormFields(0).OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => $"{f.Name}={f.Value}"));

    private static FormFieldDefinition Definition(IPdfDocument doc, string name)
    {
        var b = doc.GetFormFields(0).Single(f => f.Name == name).Bounds;
        return doc.GetFormFieldAt(0, new PdfPoint((b.X0 + b.X1) / 2, (b.Y0 + b.Y1) / 2))!;
    }

    // ------------------------------------------------------------------ Formularfelder
    [Fact]
    public void A_field_that_cannot_be_changed_stays_as_it_was()
    {
        using var doc = _engine.Open(Grouped("f.pdf")).Document;
        var before = Values(doc);
        var note = Definition(doc, "Notiz");
        Assert.Throws<PdfEditException>(() => new ReplaceFormFieldCommand(note, note with { Name = "Person" }).Do(doc));
        Assert.Equal(before, Values(doc));
        Assert.Throws<PdfEditException>(() => new ReplaceFormFieldCommand(note, note with { Name = " " }).Do(doc));
        Assert.Equal(before, Values(doc));
        Assert.Throws<PdfEditException>(() => doc.AddFormField(note with { Name = "Person" })); // Name einer Gruppe
        Assert.Contains("Person", doc.GetFormFieldNames());
    }

    [Fact]
    public void Grouped_fields_keep_their_name_when_changed_removed_and_restored()
    {
        var path = Grouped("g.pdf");
        using (var doc = _engine.Open(path).Document)
        {
            var before = Values(doc);
            var city = Definition(doc, "Person.Ort");
            var remove = new RemoveFormFieldCommand(city);
            remove.Do(doc);
            Assert.Equal("Notiz=alt;Person.Name=Erika", Values(doc));
            remove.Undo(doc);
            Assert.Equal(before, Values(doc));

            var replace = new ReplaceFormFieldCommand(city, city with { Value = "Bonn" });
            replace.Do(doc);
            Assert.Equal("Notiz=alt;Person.Name=Erika;Person.Ort=Bonn", Values(doc));
            replace.Undo(doc);
            Assert.Equal(before, Values(doc));
            replace.Do(doc);
            doc.Save(path);
        }
        using var saved = _engine.Open(path).Document;
        Assert.Equal("Notiz=alt;Person.Name=Erika;Person.Ort=Bonn", Values(saved));
    }

    [Fact]
    public void Undo_of_a_field_change_restores_all_its_properties()
    {
        var path = Grouped("h.pdf");
        using (var doc = _engine.Open(path).Document)
        {
            var note = Definition(doc, "Notiz");
            var remove = new RemoveFormFieldCommand(note);
            remove.Do(doc);
            remove.Undo(doc);
            doc.Save(path);
        }
        Assert.Contains("Hinweistext", Raw(path));
    }

    // ------------------------------------------------------------------ Reduzieren
    [Fact]
    public void Undo_of_flattening_keeps_later_form_input()
    {
        var two = _tmp.File("zwei.pdf");
        using (var doc = _engine.Open(Grouped("z.pdf")).Document)
        {
            doc.AddFormField(new FormFieldDefinition("Spaeter", FormFieldKind.Text, 1, Box));
            doc.Save(two);
        }
        using (var doc = _engine.Open(two).Document)
        {
            var before = Values(doc);
            var state = doc.FlattenPages([0]);
            var at = new PdfPoint(100, 112);
            doc.FormMouse(1, FormMouseAction.Down, at, FormModifiers.None);
            doc.FormMouse(1, FormMouseAction.Up, at, FormModifiers.None);
            Assert.True(doc.FormText("danach").Handled);
            doc.FormKillFocus();
            doc.RestoreFlatten(state);
            Assert.Equal(before, Values(doc));
            Assert.Equal("danach", doc.GetFormFields(1).Single().Value);
        }
    }

    // ------------------------------------------------------------------ Seiten löschen
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(0, true)]
    [InlineData(2, true)]
    public void Undo_of_deleting_pages_keeps_links_and_page_numbers(int page, bool encrypted)
    {
        var path = TestPdf.CreateLinks(_tmp.File("l.pdf"));
        IReadOnlyList<PageLabelRange> labels = [new(0, PageNumberStyle.LowerRoman), new(1, PageNumberStyle.Decimal)];
        using (var d = _engine.Open(path).Document)
        {
            d.SetPageLabelRanges(labels);
            d.Save(path);
            if (encrypted) d.SaveWithProtection(path, new PdfProtection("pw", null));
        }
        var password = encrypted ? "pw" : null;
        string Links(IPdfDocument d) => string.Join(";", d.GetLinks(0).Where(l => l.PageIndex >= 0).Select(l => $"{l.PageIndex}@{l.Top:0}").Order());
        using (var doc = _engine.Open(path, password).Document)
        {
            var before = Links(doc);
            Assert.Contains("2@", before);
            var cmd = new DeletePagesCommand([page]);
            for (int k = 0; k < 2; k++)
            {
                cmd.Do(doc);
                Assert.Equal(2, doc.PageCount);
                cmd.Undo(doc);
                Assert.Equal(before, Links(doc));
                if (!encrypted) Assert.Equal(labels, doc.GetPageLabelRanges());
            }
            doc.Save(path);
            Assert.Equal(before, Links(doc));
        }
        using var saved = _engine.Open(path, password).Document;
        Assert.Contains("2@", Links(saved));
        Assert.Contains("1@", Links(saved));
        if (!encrypted) Assert.Equal(labels, saved.GetPageLabelRanges());
    }

    // ------------------------------------------------------------------ Kommentare und Anhänge
    [Fact]
    public void Changing_a_comment_keeps_author_and_date()
    {
        var path = TestPdf.CreateComments(_tmp.File("k.pdf"));
        using (var doc = _engine.Open(path).Document)
        {
            var a = doc.GetAnnotations(0).Single();
            var change = new ReplaceAnnotationCommand(0, a, a with { Contents = "geklaert" });
            change.Do(doc);
            change.Undo(doc);
            change.Do(doc);
            var note = doc.GetAnnotations(1).Single();
            var remove = new RemoveAnnotationCommand(1, note);
            remove.Do(doc);
            remove.Undo(doc);
            doc.Save(path);
        }
        var comments = Raw(path);
        using var saved = _engine.Open(path).Document;
        Assert.Equal("geklaert", saved.GetAnnotations(0).Single().Contents);
        Assert.Matches(@"/T\s*\(Anna\)", comments);
        Assert.Matches(@"/T\s*\(Bert\)", comments);
        Assert.Contains("D:20261201103000+01'00'", comments);
    }

    [Fact]
    public void Attachments_of_the_same_name_can_be_told_apart()
    {
        string File1(string text) => $"<< /Type /EmbeddedFile /Length {text.Length} >>\nstream\n{text}\nendstream";
        var path = TestPdf.FromObjects(_tmp.File("a.pdf"),
            "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(a1) 4 0 R (a2) 5 0 R] >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>",
            "<< /Type /Filespec /F (rechnung.pdf) /UF (rechnung.pdf) /EF << /F 6 0 R >> >>",
            "<< /Type /Filespec /F (rechnung.pdf) /UF (rechnung.pdf) /EF << /F 7 0 R >> >>",
            File1("erste"), File1("zweite"));
        using var doc = _engine.Open(path).Document;
        string Data(string name) => Encoding.Latin1.GetString(doc.GetAttachmentData(name));
        Assert.Equal(["rechnung.pdf", "rechnung (2).pdf"], doc.GetAttachments().Select(a => a.Name));
        Assert.Equal(("erste", "zweite"), (Data("rechnung.pdf"), Data("rechnung (2).pdf")));

        var remove = new RemoveAttachmentCommand("rechnung (2).pdf");
        for (int k = 0; k < 2; k++)
        {
            remove.Do(doc);
            Assert.Equal("erste", Data(Assert.Single(doc.GetAttachments()).Name));
            remove.Undo(doc);
            Assert.Equal(["erste", "zweite"], doc.GetAttachments().Select(a => Data(a.Name)).Order());
        }
        var first = new RemoveAttachmentCommand("rechnung.pdf");
        for (int k = 0; k < 2; k++)
        {
            first.Do(doc);
            Assert.Equal("zweite", Data(Assert.Single(doc.GetAttachments()).Name));
            first.Undo(doc);
            Assert.Equal(["erste", "zweite"], doc.GetAttachments().Select(a => Data(a.Name)).Order());
        }
    }

    // ------------------------------------------------------------------ Speichern
    [Fact]
    public void Failed_cleaning_or_protecting_leaves_the_open_document_alone()
    {
        var path = TestPdf.CreateHidden(_tmp.File("h.pdf"));
        var original = File.ReadAllBytes(path);
        using var doc = _engine.Open(path).Document;
        doc.AddAnnotation(0, new Annotation(Annotation.NewId(), AnnotationKind.Note, new PdfRect(400, 400, 420, 420), new PdfColor(255, 200, 0), "ungespeichert"));
        void AssertUntouched()
        {
            Assert.Equal(path, doc.Path);
            Assert.False(doc.IsEncrypted);
            Assert.Single(doc.GetAttachments());
            Assert.Contains(doc.GetAnnotations(0), a => a.Contents == "ungespeichert");
            Assert.Contains(doc.GetAnnotations(0), a => a.Contents == "Interner Kommentar");
            Assert.Equal(original, File.ReadAllBytes(path));
        }

        var folder = _tmp.File("ordner.pdf"); // Ziel ist ein Ordner: lässt sich nicht ersetzen
        Directory.CreateDirectory(folder);
        Assert.Throws<PdfSaveException>(() => doc.SaveSanitized(folder, HiddenData.All));
        AssertUntouched();
        Assert.Throws<PdfSaveException>(() => doc.SaveWithProtection(folder, new PdfProtection("pw", null)));
        AssertUntouched();

        if (OperatingSystem.IsWindows()) // nur dort sperrt ein anderes Programm die Datei
        {
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Write))
            {
                Assert.Throws<PdfSaveException>(() => doc.SaveSanitized(path, HiddenData.All));
                AssertUntouched();
                Assert.Throws<PdfSaveException>(() => doc.SaveWithProtection(path, new PdfProtection("pw", null)));
                AssertUntouched();
            }
        }
        doc.SaveSanitized(path, HiddenData.All); // danach geht es wieder
        Assert.Empty(doc.GetAnnotations(0));
        Assert.Empty(Directory.GetFiles(_tmp.Path, "*.tmp"));
    }

    [Fact]
    public void Saving_through_a_symbolic_link_keeps_link_and_permissions()
    {
        var target = TestPdf.Create(_tmp.File("ziel.pdf"), pages: 1);
        var link = _tmp.File("link.pdf");
        try { File.CreateSymbolicLink(link, target); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; } // Windows ohne Entwicklermodus
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        using (var doc = _engine.Open(link).Document)
        {
            doc.InsertBlankPage(1, 595, 842);
            doc.Save(link);
            doc.SaveSanitized(link, HiddenData.All);
        }
        Assert.NotNull(new FileInfo(link).LinkTarget);
        Assert.Null(new FileInfo(target).LinkTarget);
        using (var saved = _engine.Open(target).Document) Assert.Equal(2, saved.PageCount);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(target));
    }

    [Fact]
    public async Task Session_knows_signatures_and_changes_by_other_programs()
    {
        using (var empty = _engine.Open(TestPdf.CreateSigned(_tmp.File("leer.pdf"), signed: false)).Document) Assert.False(empty.IsSigned);

        var path = TestPdf.CreateSigned(_tmp.File("s.pdf"), signed: true);
        using var session = new DocumentSession<RasterImage>(new PdfiumEngine(), r => r);
        await session.OpenAsync(path);
        Assert.True(session.IsSigned);
        Assert.False(await session.IsChangedOnDiskAsync());
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
        Assert.True(await session.IsChangedOnDiskAsync());
        Assert.Null(await session.SaveAsync());
        Assert.False(session.IsSigned);
        Assert.False(await session.IsChangedOnDiskAsync());
        File.Delete(path);
        Assert.False(await session.IsChangedOnDiskAsync());
    }

    [Fact]
    public async Task Switching_a_layer_keeps_form_input_marked_as_unsaved()
    {
        var source = _tmp.File("e.pdf");
        using (var doc = _engine.Open(TestPdf.CreateLayers(_tmp.File("ebenen.pdf"))).Document)
        {
            doc.AddFormField(new FormFieldDefinition("Feld", FormFieldKind.Text, 0, new PdfRect(72, 700, 272, 724)));
            doc.Save(source);
        }
        using var session = new DocumentSession<RasterImage>(new PdfiumEngine(), r => r);
        await session.OpenAsync(source);
        var at = new PdfPoint(100, 712);
        await session.FormAsync(d => d.FormMouse(0, FormMouseAction.Down, at, FormModifiers.None));
        await session.FormAsync(d => d.FormMouse(0, FormMouseAction.Up, at, FormModifiers.None));
        await session.FormAsync(d => d.FormText("Eingabe"), edits: true);
        Assert.True(session.IsDirty);
        var layer = (await session.GetLayersAsync()).First(l => l.Name == "Notizen");
        Assert.Null(await session.SetLayerVisibleAsync(layer.Id, false));
        Assert.True(session.IsDirty);
        Assert.Null(await session.SaveAsync());
        Assert.False(session.IsDirty);
        using var saved = _engine.Open(source).Document;
        Assert.Equal("Eingabe", saved.GetFormFields(0).Single().Value);
    }
}
