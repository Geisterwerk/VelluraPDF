using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

public sealed class MergeSplitTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    private static int[] PageOrder(IPdfDocument doc) =>
        Enumerable.Range(0, doc.PageCount)
            .Select(i => Enumerable.Range(1, 50).First(n => doc.Search(i, $"Seite {n} Inhalt").Count > 0))
            .ToArray();

    private IPageSnapshot SnapshotOf(string path, string? password = null)
    {
        using var src = _engine.Open(path, password).Document;
        return src.SnapshotPages(Enumerable.Range(0, src.PageCount).ToArray());
    }

    // ------------------------------------------------------------------ Engine
    [Fact]
    public void Insert_command_merges_and_undo_restores()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 3)).Document;
        var cmd = new InsertPagesCommand(SnapshotOf(TestPdf.Create(_tmp.File("b.pdf"), pages: 2)), at: 1, "b.pdf");

        cmd.Do(doc);
        Assert.Equal([1, 1, 2, 2, 3], PageOrder(doc));
        cmd.Undo(doc);
        Assert.Equal([1, 2, 3], PageOrder(doc));
        cmd.Do(doc); // Wiederholen
        Assert.Equal(5, doc.PageCount);
    }

    [Fact]
    public void Insert_position_is_clamped_to_end()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 2)).Document;
        var cmd = new InsertPagesCommand(SnapshotOf(TestPdf.Create(_tmp.File("b.pdf"), pages: 1)), at: 99, "b.pdf");
        cmd.Do(doc);
        Assert.Equal([1, 2, 1], PageOrder(doc));
        cmd.Undo(doc);
        Assert.Equal([1, 2], PageOrder(doc));
    }

    [Fact]
    public void Encrypted_source_can_be_inserted()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 1)).Document;
        var secret = TestPdf.Create(_tmp.File("geheim.pdf"), pages: 2, password: "pw");
        Assert.Throws<PdfPasswordRequiredException>(() => SnapshotOf(secret));
        doc.InsertSnapshotForUndo(SnapshotOf(secret, "pw"), 1);
        Assert.Equal([1, 1, 2], PageOrder(doc));
    }

    [Fact]
    public void Export_writes_selected_pages_in_order_unencrypted()
    {
        var path = TestPdf.Create(_tmp.File("geheim.pdf"), pages: 5, password: "pw");
        using var doc = _engine.Open(path, "pw").Document;
        var target = _tmp.File("auszug.pdf");
        doc.ExportPages([4, 0, 2], target);

        using var exported = _engine.Open(target).Document; // ohne Passwort lesbar
        Assert.False(exported.IsEncrypted);
        Assert.Equal([5, 1, 3], PageOrder(exported));
        Assert.Equal(5, doc.PageCount); // Quelle unverändert
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(target)!, "*.tmp"));
    }

    [Fact]
    public void Export_refuses_open_file_and_bad_pages()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 3);
        using var doc = _engine.Open(path).Document;
        Assert.Throws<PdfSaveException>(() => doc.ExportPages([0], path));
        Assert.Throws<PdfEditException>(() => doc.ExportPages([3], _tmp.File("x.pdf")));
        Assert.Throws<PdfEditException>(() => doc.ExportPages([], _tmp.File("x.pdf")));
        Assert.False(File.Exists(_tmp.File("x.pdf")));
    }

    [Fact]
    public void Export_includes_unsaved_edits()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 3)).Document;
        doc.RotatePages([1], 90);
        doc.ExportPages([1], _tmp.File("b.pdf"));
        using var exported = _engine.Open(_tmp.File("b.pdf")).Document;
        Assert.Equal(90, exported.GetPageInfos()[0].Rotation);
    }

    // ------------------------------------------------------------------ Seitenangaben
    [Theory]
    [InlineData("1-3, 5, 8-", new[] { 0, 1, 2, 4, 7, 8, 9 })]
    [InlineData("-2;10", new[] { 0, 1, 9 })]
    [InlineData(" 4 – 2 ", new[] { 3, 2, 1 })]
    [InlineData("7", new[] { 6 })]
    [InlineData("2,2", new[] { 1, 1 })]
    public void Parses_page_ranges(string text, int[] expected) =>
        Assert.Equal(expected, PageRanges.ParseFlat(text, 10));

    [Theory]
    [InlineData("", "Bitte Seiten")]
    [InlineData("0", "Seite 0 gibt es nicht")]
    [InlineData("11", "Seite 11 gibt es nicht")]
    [InlineData("1-2-3", "kein gültiger Bereich")]
    [InlineData("a", "keine gültige")]
    [InlineData("-", "kein gültiger Bereich")]
    public void Rejects_bad_ranges_with_message(string text, string message)
    {
        var e = Assert.Throws<FormatException>(() => PageRanges.Parse(text, 10));
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void Formats_page_ranges() =>
        Assert.Equal("1-3, 5, 8-9", PageRanges.Format([0, 1, 2, 4, 7, 8]));

    // ------------------------------------------------------------------ Planung
    [Fact]
    public void Plans_every_n_pages()
    {
        var parts = SplitPlanner.Plan(SplitMode.EveryN, 7, null, 3, "out", "Bericht");
        Assert.Equal(["Bericht_Teil01.pdf", "Bericht_Teil02.pdf", "Bericht_Teil03.pdf"], parts.Select(p => Path.GetFileName(p.Path)));
        Assert.Equal([[0, 1, 2], [3, 4, 5], [6]], parts.Select(p => p.Pages.ToArray()));
    }

    [Fact]
    public void Plans_ranges_single_pages_and_extract()
    {
        var ranges = SplitPlanner.Plan(SplitMode.Ranges, 10, "1-2, 9-", 0, "out", "a");
        Assert.Equal([[0, 1], [8, 9]], ranges.Select(p => p.Pages.ToArray()));

        var singles = SplitPlanner.Plan(SplitMode.SinglePages, 12, null, 0, "out", "a");
        Assert.Equal(12, singles.Count);
        Assert.Equal("a_Seite012.pdf", Path.GetFileName(singles[^1].Path));

        var extract = Assert.Single(SplitPlanner.Plan(SplitMode.Extract, 10, "3,1", 0, "out", "a", extractPath: "x/y.pdf"));
        Assert.Equal("x/y.pdf", extract.Path);
        Assert.Equal([2, 0], extract.Pages);
    }

    [Fact]
    public void Plan_sanitizes_names_and_validates_n()
    {
        var part = SplitPlanner.Plan(SplitMode.SinglePages, 1, null, 0, "out", "a:b?.")[0];
        Assert.Equal("a_b__Seite001.pdf", Path.GetFileName(part.Path));
        Assert.Throws<FormatException>(() => SplitPlanner.Plan(SplitMode.EveryN, 5, null, 0, "out", "a"));
    }
}
