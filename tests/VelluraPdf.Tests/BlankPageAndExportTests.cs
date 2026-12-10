using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Leere Seiten einfügen (Engine, Befehl) und Exportplanung (Core).</summary>
public sealed class BlankPageAndExportTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Blank_page_is_inserted_with_size_saved_and_bookmarks_follow()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 3); // Lesezeichen: Kapitel 1@0(Abschnitt@1), Kapitel 2@2
        using (var doc = _engine.Open(path).Document)
        {
            doc.SetOutline(doc.GetOutline()); // geänderte Lesezeichen: Engine muss Seitenindizes nachführen
            doc.InsertBlankPage(1, 300, 400);
            Assert.Equal(4, doc.PageCount);
            var info = doc.GetPageInfos()[1];
            Assert.Equal(300, info.Width, 1);
            Assert.Equal(400, info.Height, 1);
            Assert.True(doc.GetPageText(1).IsEmpty);
            Assert.Equal([0, 2, 3], Flatten(doc.GetOutline()).Select(o => o.PageIndex));
            doc.Save(path);
        }
        using (var doc = _engine.Open(path).Document)
        {
            Assert.Equal(4, doc.PageCount);
            Assert.Equal(400, doc.GetPageInfos()[1].Height, 1);
            Assert.Contains("Seite 2", doc.GetPageText(2).Text);
        }
    }

    [Fact]
    public void Blank_page_command_undoes_cleanly_at_the_end_too()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 2, outline: false);
        using var doc = _engine.Open(path).Document;
        var cmd = new AddBlankPageCommand(99, 595, 842); // hinter dem Ende → wird ans Ende gesetzt
        cmd.Do(doc);
        Assert.Equal(3, doc.PageCount);
        Assert.True(doc.GetPageText(2).IsEmpty);
        cmd.Undo(doc);
        Assert.Equal(2, doc.PageCount);
        Assert.Contains("Seite 2", doc.GetPageText(1).Text);
    }

    private static IEnumerable<OutlineItem> Flatten(IEnumerable<OutlineItem> items) =>
        items.SelectMany(i => new[] { i }.Concat(Flatten(i.Children)));

    [Fact]
    public void Images_get_one_file_per_page_and_text_one_file()
    {
        var folder = _tmp.Path;
        var png = ExportPlanner.Plan(ExportFormat.Png, 12, "2, 5-6", folder, "Bericht");
        Assert.Equal(
            [Path.Combine(folder, Fmt("Bericht", "002", "png")), Path.Combine(folder, Fmt("Bericht", "005", "png")), Path.Combine(folder, Fmt("Bericht", "006", "png"))],
            png.Select(p => p.Path));
        Assert.Equal([1, 4, 5], png.SelectMany(p => p.Pages));

        var jpg = ExportPlanner.Plan(ExportFormat.Jpeg, 1500, "1", folder, "a/b");
        Assert.Equal(Fmt("a_b", "0001", "jpg"), Path.GetFileName(Assert.Single(jpg).Path));

        var txt = Assert.Single(ExportPlanner.Plan(ExportFormat.Text, 5, "1-5", folder, "Bericht"));
        Assert.Equal(Path.Combine(folder, "Bericht.txt"), txt.Path);
        Assert.Equal([0, 1, 2, 3, 4], txt.Pages);

        Assert.Throws<FormatException>(() => ExportPlanner.Plan(ExportFormat.Png, 3, "4", folder, "x"));
    }

    private static string Fmt(string name, string number, string ext) => $"{name}_Seite{number}.{ext}";

    [Fact]
    public void Pixel_size_follows_resolution()
    {
        Assert.Equal((1240, 1754), ExportPlanner.PixelSize(595.28, 841.89, 150));
        Assert.Equal((2480, 3508), ExportPlanner.PixelSize(595.28, 841.89, 300));
    }

    [Fact]
    public void Text_gets_a_heading_per_page()
    {
        var text = ExportPlanner.JoinText([(0, "Zeile 1  \r\nZeile 2\n\n"), (2, "Ende")]);
        var nl = Environment.NewLine;
        Assert.Equal(
            "--- Seite 1 ---" + nl + nl + "Zeile 1" + nl + "Zeile 2" + nl + nl +
            "--- Seite 3 ---" + nl + nl + "Ende" + nl,
            text);
    }
}
