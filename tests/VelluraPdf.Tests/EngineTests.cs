using Xunit.Abstractions;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

public sealed class EngineTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>Seiteninhalt über die Suche identifizieren: Seite i enthält "Seite n Inhalt".</summary>
    private static int[] PageOrder(IPdfDocument doc) =>
        Enumerable.Range(0, doc.PageCount)
            .Select(i => Enumerable.Range(1, 50).First(n => doc.Search(i, $"Seite {n} Inhalt").Count > 0))
            .ToArray();

    [Fact]
    public void Opens_pages_and_outline()
    {
        var res = _engine.Open(TestPdf.Create(_tmp.File("a.pdf")));
        using var doc = res.Document;
        Assert.Equal(5, res.Pages.Count);
        Assert.Equal(595, res.Pages[0].Width, 1);
        Assert.Equal(["Kapitel 1", "Kapitel 2"], res.Outline.Select(o => o.Title));
        Assert.Equal("Abschnitt", res.Outline[0].Children.Single().Title);
        Assert.Equal(1, res.Outline[0].Children[0].PageIndex);
        Assert.False(doc.IsEncrypted);
    }

    [Fact]
    public void Renders_and_caps_pixels()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"))).Document;
        var img = doc.Render(0, 1.0);
        Assert.Equal((595, 842), (img.Width, img.Height));
        Assert.Equal(img.Stride * img.Height, img.Pixels.Length);
        Assert.Contains(img.Pixels, b => b < 128); // es wurde Text gezeichnet
        var capped = doc.Render(0, 20.0, maxPixels: 1_000_000);
        Assert.True(capped.Width * capped.Height <= 1_010_000);
    }

    [Fact]
    public void Search_returns_display_coordinates_respecting_rotation()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"))).Document;
        var hit = Assert.Single(doc.Search(0, "suchwort")); // Groß-/Kleinschreibung egal
        Assert.True(hit.Width > hit.Height);
        Assert.InRange(hit.Y0, 80, 110); // y nach unten: Text bei y=742 (PDF) ≈ 100 von oben
        doc.RotatePages([0], 90);
        var rotated = Assert.Single(doc.Search(0, "Suchwort"));
        Assert.True(rotated.Height > rotated.Width);
        Assert.Equal(90, doc.GetPageInfos()[0].Rotation);
        Assert.Equal(842, doc.GetPageInfos()[0].Width, 1);
    }

    [Fact]
    public void Rejects_bad_files()
    {
        Assert.Throws<PdfOpenException>(() => _engine.Open(_tmp.File("fehlt.pdf")));
        File.WriteAllBytes(_tmp.File("leer.pdf"), []);
        Assert.Contains("leer", Assert.Throws<PdfOpenException>(() => _engine.Open(_tmp.File("leer.pdf"))).Message);
        File.WriteAllText(_tmp.File("junk.pdf"), string.Concat(Enumerable.Repeat("kein pdf ", 200)));
        Assert.Throws<PdfOpenException>(() => _engine.Open(_tmp.File("junk.pdf")));
    }

    [Fact]
    public void Repairs_truncated_file_or_reports_error()
    {
        var data = File.ReadAllBytes(TestPdf.Create(_tmp.File("a.pdf")));
        File.WriteAllBytes(_tmp.File("kaputt.pdf"), data[..(int)(data.Length * 0.85)]); // xref & Trailer fehlen
        try
        {
            using var doc = _engine.Open(_tmp.File("kaputt.pdf")).Document;
            Assert.True(doc.PageCount >= 1);
            doc.Render(0, 0.5);
        }
        catch (PdfOpenException) { /* ebenfalls akzeptabel */ }
    }

    [Fact]
    public void Handles_passwords()
    {
        var path = TestPdf.Create(_tmp.File("secret.pdf"), pages: 2, password: "geheim");
        Assert.IsType<PdfPasswordRequiredException>(Assert.ThrowsAny<PdfPasswordRequiredException>(() => _engine.Open(path)));
        Assert.Throws<PdfWrongPasswordException>(() => _engine.Open(path, "falsch"));
        using var doc = _engine.Open(path, "geheim").Document;
        Assert.True(doc.IsEncrypted);
        Assert.Single(doc.Search(1, "Seite 2"));
    }

    [Fact]
    public void Commands_and_undo_restore_original()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"))).Document;
        var history = new EditHistory();
        IEditCommand[] cmds = [new RotatePagesCommand([1, 2], 90), new DeletePagesCommand([0, 3]), new MovePageCommand(0, 2)];
        foreach (var c in cmds) { history.Push(c); c.Do(doc); }
        Assert.Equal([3, 5, 2], PageOrder(doc));
        Assert.True(history.IsDirty);
        while (history.PopUndo() is { } c) c.Undo(doc);
        Assert.Equal([1, 2, 3, 4, 5], PageOrder(doc));
        Assert.All(doc.GetPageInfos(), p => Assert.Equal(0, p.Rotation));
        Assert.False(history.IsDirty);
    }

    [Theory]
    [InlineData(0, 3, new[] { 2, 3, 4, 1 })]
    [InlineData(3, 0, new[] { 4, 1, 2, 3 })]
    [InlineData(1, 2, new[] { 1, 3, 2, 4 })]
    public void Moves_pages(int src, int dst, int[] expected)
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("m.pdf"), pages: 4, outline: false)).Document;
        doc.MovePage(src, dst);
        Assert.Equal(expected, PageOrder(doc));
    }

    [Fact]
    public void Refuses_to_delete_all_pages()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"))).Document;
        Assert.Throws<PdfEditException>(() => doc.DeletePages([0, 1, 2, 3, 4]));
    }

    [Fact]
    public void Saves_in_place_and_as_copy()
    {
        var src = TestPdf.Create(_tmp.File("a.pdf"));
        var copy = _tmp.File("kopie.pdf");
        using (var doc = _engine.Open(src).Document)
        {
            doc.DeletePages([0]);
            doc.Save(src); // geöffnete Quelle überschreiben
            Assert.Equal(4, doc.PageCount);
            Assert.Equal([2, 3, 4, 5], PageOrder(doc)); // Dokument nach dem Speichern weiter nutzbar
            doc.RotatePages([0], 180);
            doc.Save(copy);
            Assert.Equal(copy, doc.Path);
        }
        using (var a = _engine.Open(src).Document) Assert.Equal(4, a.PageCount);
        using (var b = _engine.Open(copy).Document) Assert.Equal(180, b.GetPageInfos()[0].Rotation);
        Assert.Empty(Directory.GetFiles(_tmp.Path, "*.tmp"));
    }

    [Fact]
    public void Saving_in_place_survives_a_locked_file_when_reopening()
    {
        var src = TestPdf.Create(_tmp.File("a.pdf"));
        using var doc = _engine.Open(src).Document;
        try
        {
            // Gespeicherte Datei dauerhaft gesperrt: weiter mit privater Kopie, Dokument bleibt nutzbar
            PdfiumDocument.BeforeReopenForTests = f => { if (f == src) throw new IOException("gesperrt"); };
            doc.DeletePages([0]);
            doc.Save(src);
            Assert.Equal([2, 3, 4, 5], PageOrder(doc));
            Assert.Equal(src, doc.Path);

            // Nicht einmal eine Kopie lässt sich öffnen: klare Meldung, dass trotzdem gespeichert wurde
            PdfiumDocument.BeforeReopenForTests = _ => throw new IOException("gesperrt");
            doc.DeletePages([0]);
            var e = Assert.Throws<PdfSaveException>(() => doc.Save(src));
            Assert.Contains("gespeichert", e.Message);
        }
        finally { PdfiumDocument.BeforeReopenForTests = null; }
        using (var a = _engine.Open(src).Document) Assert.Equal(3, a.PageCount);
        Assert.Empty(Directory.GetFiles(_tmp.Path, "*.tmp"));
    }

    [Fact]
    public void Files_too_large_for_pdfium_are_refused_instead_of_truncated()
    {
        // Unter Windows ist die Dateilänge für PDFium ein 32-Bit-Wert – größere Dateien würden abgeschnitten.
        if (OperatingSystem.IsWindows()) Assert.Equal(uint.MaxValue, StreamSource.MaxLength);
        Assert.True(StreamSource.MaxLength >= uint.MaxValue);
        Assert.Contains("zu groß", StreamSource.TooLarge(5L << 30));
    }

    [Fact]
    public void Save_keeps_encryption()
    {
        var path = TestPdf.Create(_tmp.File("secret.pdf"), pages: 2, password: "geheim");
        var outPath = _tmp.File("secret2.pdf");
        using (var doc = _engine.Open(path, "geheim").Document) doc.Save(outPath);
        Assert.ThrowsAny<PdfPasswordRequiredException>(() => _engine.Open(outPath));
        using var reopened = _engine.Open(outPath, "geheim").Document;
        Assert.Single(reopened.Search(0, "Seite 1"));
    }

    [Fact]
    public void Failed_save_keeps_changes()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"))).Document;
        doc.DeletePages([0]);
        Assert.Throws<PdfSaveException>(() => doc.Save(_tmp.File(Path.Combine("gibtsnicht", "x.pdf"))));
        Assert.Equal(4, doc.PageCount);
    }

    [Fact]
    public void Locked_target_fails_cleanly_and_keeps_original()
    {
        var target = _tmp.File("gesperrt.pdf");
        File.WriteAllText(target, "%PDF-1.4 alt");
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"))).Document;
        doc.DeletePages([0]);
        using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read)) // ohne FileShare.Delete
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Throws<PdfSaveException>(() => doc.Save(target));
                Assert.Equal(4, doc.PageCount);
                Assert.Equal("%PDF-1.4 alt", File.ReadAllText(target));
            }
        }
        doc.Save(target);
        Assert.Empty(Directory.GetFiles(_tmp.Path, "*.tmp"));
    }
}

public sealed class PerformanceTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Large_document_stays_responsive()
    {
        var path = TestPdf.Create(_tmp.File("gross.pdf"), pages: 5000, outline: false);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var res = new PdfiumEngine().Open(path);
        var open = sw.Elapsed;
        using var doc = res.Document;
        sw.Restart();
        doc.Render(2500, 2.0);
        var render = sw.Elapsed;
        sw.Restart();
        doc.RotatePages([10], 90);
        doc.GetPageInfos();
        var edit = sw.Elapsed;
        output.WriteLine($"5000 Seiten: Öffnen {open.TotalMilliseconds:0} ms, Rendern 200 % {render.TotalMilliseconds:0} ms, Bearbeiten {edit.TotalMilliseconds:0} ms");
        Assert.Equal(5000, res.Pages.Count);
        Assert.True(open < TimeSpan.FromSeconds(5), $"Öffnen zu langsam: {open}");
    }
}
