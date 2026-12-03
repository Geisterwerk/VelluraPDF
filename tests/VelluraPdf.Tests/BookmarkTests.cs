using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Lesezeichen ändern und als normale /Outlines speichern (für andere PDF-Programme lesbar).</summary>
public sealed class BookmarkTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    private static OutlineItem B(string title, int page, double? top = null, params OutlineItem[] children) => new(title, page, children, top);

    /// <summary>Kurzform zum Vergleichen: „Titel@Seite“, Unterpunkte in Klammern.</summary>
    private static string Shape(IReadOnlyList<OutlineItem> items) =>
        string.Join(", ", items.Select(i => $"{i.Title}@{i.PageIndex}" + (i.Children.Count > 0 ? $"({Shape(i.Children)})" : "")));

    /// <summary>
    /// Prüft die Querverweistabelle streng: Jeder Eintrag zeigt genau auf „n g obj“. PDFium repariert defekte Tabellen
    /// stillschweigend – andere Programme nicht unbedingt.
    /// </summary>
    private static void AssertValidXref(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var text = Encoding.Latin1.GetString(bytes);
        int sx = text.LastIndexOf("startxref", StringComparison.Ordinal);
        int xref = int.Parse(Regex.Match(text[(sx + 9)..], @"\d+").Value, CultureInfo.InvariantCulture);
        Assert.StartsWith("xref", text[xref..]);
        var lines = text[(xref + 4)..text.IndexOf("trailer", xref, StringComparison.Ordinal)].Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        int num = 0, checkedObjects = 0;
        foreach (var line in lines)
        {
            var parts = line.Trim().Split(' ');
            if (parts.Length == 2) { num = int.Parse(parts[0], CultureInfo.InvariantCulture); continue; }
            if (parts[2] == "n")
            {
                int offset = int.Parse(parts[0], CultureInfo.InvariantCulture), gen = int.Parse(parts[1], CultureInfo.InvariantCulture);
                Assert.Matches($"^{num} {gen} obj", text.Substring(offset, 20));
                checkedObjects++;
            }
            num++;
        }
        Assert.True(checkedObjects > 5);
        Assert.Contains("/Root", text[text.LastIndexOf("trailer", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void Changed_bookmarks_are_saved_as_a_standard_outline_and_old_titles_are_gone()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 5);
        using (var doc = _engine.Open(path).Document)
        {
            Assert.Equal("Kapitel 1@0(Abschnitt@1), Kapitel 2@2", Shape(doc.GetOutline()));
            doc.SetOutline([
                B("Einleitung", 0, 100),
                B("Größe & Maße – 📐", 3, 250.5, B("Unterpunkt", 4, 10), B("Ohne Ziel", -1)),
                B("Kapitel 1", 1),
            ]);
            Assert.Equal("Einleitung@0, Größe & Maße – 📐@3(Unterpunkt@4, Ohne Ziel@-1), Kapitel 1@1", Shape(doc.GetOutline()));
            doc.Save(path);
        }
        AssertValidXref(path);
        var raw = Encoding.Latin1.GetString(File.ReadAllBytes(path));
        Assert.Contains("/Outlines", raw);
        Assert.DoesNotContain("Kapitel 2", raw);                                  // gelöschtes Lesezeichen ist nicht mehr in der Datei
        Assert.DoesNotContain("Abschnitt", raw);
        using (var doc = _engine.Open(path).Document)
        {
            var outline = doc.GetOutline();
            Assert.Equal("Einleitung@0, Größe & Maße – 📐@3(Unterpunkt@4, Ohne Ziel@-1), Kapitel 1@1", Shape(outline));
            Assert.Equal(100, outline[0].Top!.Value, 0);
            Assert.Equal(250.5, outline[1].Top!.Value, 0);
            Assert.Null(outline[2].Top);                                       // ohne Position: ganze Seite (/Fit)
            Assert.Equal(5, doc.PageCount);
        }
    }

    [Fact]
    public void Removing_all_bookmarks_removes_the_outline()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 3);
        using (var doc = _engine.Open(path).Document)
        {
            doc.SetOutline([]);
            doc.Save(path);
        }
        AssertValidXref(path);
        Assert.DoesNotContain("/Outlines", Encoding.Latin1.GetString(File.ReadAllBytes(path)));
        using var reopened = _engine.Open(path).Document;
        Assert.Empty(reopened.GetOutline());
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    public void Position_survives_saving_on_rotated_pages(int rotation)
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 2, outline: false);
        using (var doc = _engine.Open(path).Document)
        {
            doc.RotatePages([1], rotation);
            doc.SetOutline([B("Mitte", 1, 300)]);
            Assert.Equal(300, doc.GetOutline()[0].Top!.Value, 0);
            doc.Save(path);
        }
        using var reopened = _engine.Open(path).Document;
        Assert.Equal(300, reopened.GetOutline()[0].Top!.Value, 0);
    }

    [Fact]
    public void Page_operations_keep_changed_bookmarks_on_their_pages()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 5, outline: false);
        using var doc = _engine.Open(path).Document;
        doc.SetOutline([B("A", 0), B("B", 2), B("C", 4)]);
        new MovePageCommand(4, 0).Do(doc);                                     // C nach vorn
        Assert.Equal("A@1, B@3, C@0", Shape(doc.GetOutline()));
        var delete = new DeletePagesCommand([3]);
        delete.Do(doc);                                                        // Seite von B gelöscht: B ohne Ziel
        Assert.Equal("A@1, B@-1, C@0", Shape(doc.GetOutline()));
        delete.Undo(doc);
        Assert.Equal("A@1, B@-1, C@0", Shape(doc.GetOutline()));               // eingefügte Seite schiebt nichts weg
        doc.Save(path);
        AssertValidXref(path);
        using var reopened = _engine.Open(path).Document;
        Assert.Equal("A@1, B@-1, C@0", Shape(reopened.GetOutline()));
    }

    [Fact]
    public void Undo_restores_the_previous_bookmarks_also_after_saving()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 5);
        using var doc = _engine.Open(path).Document;
        var original = Shape(doc.GetOutline());
        var cmd = new SetOutlineCommand([B("Neu", 3, 50)], "Lesezeichen hinzufügen");
        cmd.Do(doc);
        doc.Save(path);                                                       // Datei enthält jetzt „Neu“
        Assert.Equal("Neu@3", Shape(doc.GetOutline()));
        cmd.Undo(doc);
        Assert.Equal(original, Shape(doc.GetOutline()));
        doc.Save(path);
        AssertValidXref(path);
        using (var reopened = _engine.Open(path).Document) Assert.Equal(original, Shape(reopened.GetOutline()));
        cmd.Do(doc);                                                          // Wiederholen
        Assert.Equal("Neu@3", Shape(doc.GetOutline()));
    }

    [Fact]
    public void Untouched_outline_is_not_rewritten_and_undo_returns_to_the_file()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 5);
        var target = _tmp.File("kopie.pdf");
        using var doc = _engine.Open(path).Document;
        var cmd = new SetOutlineCommand([B("X", 0)], "Lesezeichen löschen");
        cmd.Do(doc);
        cmd.Undo(doc);
        doc.Save(target);
        var raw = Encoding.Latin1.GetString(File.ReadAllBytes(target));
        Assert.Contains("(Kapitel 2)", raw);                                  // Original-Gliederung unverändert übernommen
        Assert.DoesNotContain("FEFF", raw);
    }

    [Fact]
    public void Encrypted_documents_refuse_bookmark_changes()
    {
        var path = TestPdf.Create(_tmp.File("geheim.pdf"), pages: 2, password: "geheim");
        using var doc = _engine.Open(path, "geheim").Document;
        Assert.Throws<PdfEditException>(() => doc.SetOutline([B("X", 0)]));
    }

    [Fact]
    public void Redacted_document_with_changed_bookmarks_is_written_cleanly()
    {
        var path = TestPdf.CreateWithContent(_tmp.File("a.pdf"), "Vertraulich 123", "Seite zwei");
        using (var doc = _engine.Open(path).Document)
        {
            doc.Redact(0, [new PdfRect(0, 0, 600, 800)]);
            doc.SetOutline([B("Zwei", 1, 20)]);
            doc.Save(path);
        }
        AssertValidXref(path);
        using var reopened = _engine.Open(path).Document;
        Assert.Equal("Zwei@1", Shape(reopened.GetOutline()));
        Assert.Empty(reopened.Search(0, "Vertraulich"));
    }
}
