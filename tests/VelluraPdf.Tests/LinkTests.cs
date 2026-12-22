using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Links lesen: Sprungziele im Dokument, Web-Adressen und als Text geschriebene Adressen.</summary>
public sealed class LinkTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    private static bool Contains(PdfRect r, (double X, double Y) p) => p.X >= r.X0 && p.X <= r.X1 && p.Y >= r.Y0 && p.Y <= r.Y1;

    [Fact]
    public void Links_to_pages_and_addresses_are_read_and_other_actions_are_skipped()
    {
        var path = TestPdf.CreateLinks(_tmp.File("links.pdf"));
        using var doc = _engine.Open(path).Document;
        var links = doc.GetLinks(0);

        var toPage3 = Assert.Single(links, l => Contains(l.Bounds, TestPdf.LinkLayout.ToPage3));
        Assert.Equal(2, toPage3.PageIndex);
        Assert.Null(toPage3.Uri);
        Assert.NotNull(toPage3.Top);
        Assert.Equal(200, toPage3.Top!.Value, 1);
        Assert.Equal(new PdfRect(72, 122, 200, 142), toPage3.Bounds);

        var toPage2 = Assert.Single(links, l => Contains(l.Bounds, TestPdf.LinkLayout.ToPage2));
        Assert.Equal(1, toPage2.PageIndex);
        Assert.Null(toPage2.Top);

        // Adresse als Link-Anmerkung; derselbe Text darunter erscheint nicht ein zweites Mal.
        var web = Assert.Single(links, l => Contains(l.Bounds, TestPdf.LinkLayout.Web));
        Assert.Equal("https://example.org/a", web.Uri);
        Assert.Equal(-1, web.PageIndex);

        Assert.DoesNotContain(links, l => Contains(l.Bounds, TestPdf.LinkLayout.Launch));

        // javascript: liefert die Engine (sie wertet Adressen nicht), die App öffnet sie nicht.
        Assert.Equal("javascript:alert(1)", Assert.Single(links, l => Contains(l.Bounds, TestPdf.LinkLayout.Script)).Uri);

        var text = Assert.Single(links, l => Contains(l.Bounds, TestPdf.LinkLayout.TextUrl));
        Assert.Equal("http://www.example.com", text.Uri);

        Assert.Equal(5, links.Count);
        Assert.Empty(doc.GetLinks(1));
    }

    [Fact]
    public void Link_targets_follow_moved_pages()
    {
        var path = TestPdf.CreateLinks(_tmp.File("links.pdf"));
        using var doc = _engine.Open(path).Document;
        doc.MovePage(2, 1); // Zielseite 3 wird Seite 2
        var link = Assert.Single(doc.GetLinks(0), l => Contains(l.Bounds, TestPdf.LinkLayout.ToPage3));
        Assert.Equal(1, link.PageIndex);
    }

    [Fact]
    public void New_links_to_addresses_and_pages_are_saved_as_real_links()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 4, outline: false);
        using (var doc = _engine.Open(path).Document)
        {
            doc.AddLink(0, new PdfLink(new PdfRect(72, 100, 200, 120), Uri: "https://example.org/x") { Id = "w1" });
            doc.AddLink(0, new PdfLink(new PdfRect(72, 200, 200, 220), 2, 300) { Id = "p1" });
            doc.AddLink(1, new PdfLink(new PdfRect(72, 200, 200, 220), 3) { Id = "p2" });
            var links = doc.GetLinks(0);
            Assert.Equal(2, links.Count);
            var web = Assert.Single(links, l => l.Id == "w1");
            Assert.Equal(("https://example.org/x", -1), (web.Uri, web.PageIndex));
            Assert.Equal(100, web.Bounds.Y0, 1);
            var toPage = Assert.Single(links, l => l.Id == "p1");
            Assert.Equal((2, 300.0), (toPage.PageIndex, Math.Round(toPage.Top!.Value)));
            doc.Save(path);
            // nach dem Speichern: echte Ziele, die PDFium selbst liest
            var saved = doc.GetLinks(0);
            Assert.Equal((2, 300.0), (saved.Single(l => l.Id == "p1").PageIndex, Math.Round(saved.Single(l => l.Id == "p1").Top!.Value)));
        }
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("VelluraDest", text);
        Assert.Contains("/Border [0 0 0]", text.Replace("[ ", "[").Replace(" ]", "]"));
        using var reopened = _engine.Open(path).Document;
        var page1 = Assert.Single(reopened.GetLinks(1));
        Assert.Equal((3, (double?)null), (page1.PageIndex, page1.Top));
        Assert.Equal("https://example.org/x", reopened.GetLinks(0).Single(l => l.Uri is not null).Uri);
    }

    [Fact]
    public void Link_targets_follow_page_changes_and_links_can_be_removed()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 4, outline: false);
        using var doc = _engine.Open(path).Document;
        doc.AddLink(0, new PdfLink(new PdfRect(72, 100, 200, 120), 3) { Id = "zu4" });
        doc.AddLink(0, new PdfLink(new PdfRect(72, 200, 200, 220), 1) { Id = "zu2" });
        doc.DeletePages([2]);      // Seite 4 wird zu Seite 3
        doc.MovePage(1, 0);        // Seite 2 nach vorn: Link liegt jetzt auf Seite 1 (Index 1)
        var links = doc.GetLinks(1);
        Assert.Equal(2, links.Single(l => l.Id == "zu4").PageIndex);
        Assert.Equal(0, links.Single(l => l.Id == "zu2").PageIndex);
        doc.DeletePages([0]);      // Ziel gelöscht: Link ohne Wirkung
        Assert.DoesNotContain(doc.GetLinks(0), l => l.Id == "zu2");

        var removed = doc.RemoveLink(0, "zu4");
        Assert.NotNull(removed);
        Assert.DoesNotContain(doc.GetLinks(0), l => l.Id is not null);
        Assert.Null(doc.RemoveLink(0, "zu4"));
        doc.AddLink(0, removed!); // Rückgängig
        Assert.Equal(1, doc.GetLinks(0).Single(l => l.Id == "zu4").PageIndex);
        doc.Save(path);
        using var reopened = _engine.Open(path).Document;
        Assert.Equal(1, reopened.GetLinks(0).Single(l => l.Id == "zu4").PageIndex);
    }

    [Fact]
    public void Existing_links_can_be_removed_and_restored()
    {
        var path = TestPdf.CreateLinks(_tmp.File("links.pdf"));
        using var doc = _engine.Open(path).Document;
        var before = doc.GetLinks(0);
        var toPage3 = before.Single(l => Contains(l.Bounds, TestPdf.LinkLayout.ToPage3));
        Assert.NotNull(toPage3.Id);
        var removed = doc.RemoveLink(0, toPage3.Id!);
        Assert.Equal(2, removed!.PageIndex);
        Assert.DoesNotContain(doc.GetLinks(0), l => Contains(l.Bounds, TestPdf.LinkLayout.ToPage3));
        doc.AddLink(0, removed);
        var restored = doc.GetLinks(0).Single(l => Contains(l.Bounds, TestPdf.LinkLayout.ToPage3));
        Assert.Equal((2, 200.0), (restored.PageIndex, Math.Round(restored.Top!.Value)));
    }

    [Fact]
    public void Page_links_are_refused_in_encrypted_documents()
    {
        var path = TestPdf.Create(_tmp.File("geheim.pdf"), pages: 2, password: "pw");
        using var doc = _engine.Open(path, "pw").Document;
        Assert.Throws<PdfEditException>(() => doc.AddLink(0, new PdfLink(new PdfRect(10, 10, 50, 30), 1) { Id = "x" }));
        doc.AddLink(0, new PdfLink(new PdfRect(10, 10, 50, 30), Uri: "https://example.org") { Id = "y" });
        Assert.Single(doc.GetLinks(0), l => l.Id == "y");
    }

    private static string Targets(IPdfDocument doc, int page) =>
        string.Join(";", doc.GetLinks(page).Where(l => l.PageIndex >= 0).Select(l => $"{l.PageIndex}@{l.Top:0}").Order());

    [Theory]
    [InlineData("0,1,2", "0", "1@;1@100;2@200")]
    [InlineData("2,0", "1", "0@200")]
    [InlineData("0", "0", "")]
    public void Page_links_work_in_extracted_files(string pages, string from, string expected)
    {
        var target = _tmp.File("teil.pdf");
        using (var doc = _engine.Open(TestPdf.CreateLinks(_tmp.File("l.pdf"))).Document)
        {
            doc.AddLink(0, new PdfLink(new PdfRect(300, 300, 400, 320), 1, 100) { Id = "neu" }); // noch nicht gespeichert
            doc.ExportPages(pages.Split(',').Select(int.Parse).ToArray(), target);
            Assert.Equal("1@;1@100;2@200", Targets(doc, 0)); // das Original bleibt
        }
        using (var part = _engine.Open(target).Document)
        {
            Assert.Equal(expected, Targets(part, int.Parse(from)));
            Assert.Contains(part.GetLinks(int.Parse(from)), l => l.Uri == "https://example.org/a");
        }
        Assert.DoesNotContain("VelluraDest", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(target)));
    }

    [Fact]
    public void Page_links_follow_when_documents_are_merged()
    {
        IPageSnapshot copy;
        using (var other = _engine.Open(TestPdf.CreateLinks(_tmp.File("l.pdf"))).Document)
        {
            other.AddLink(0, new PdfLink(new PdfRect(300, 300, 400, 320), 1, 100) { Id = "neu" });
            copy = other.SnapshotPages([0, 1, 2]);
        }
        var path = TestPdf.Create(_tmp.File("ziel.pdf"), pages: 3, outline: false);
        using (var doc = _engine.Open(path).Document)
        {
            doc.AddLink(0, new PdfLink(new PdfRect(300, 300, 400, 320), 2, 50) { Id = "eigener" });
            var cmd = new InsertPagesCommand(copy, 1, "l.pdf");
            for (int k = 0; k < 2; k++)
            {
                cmd.Do(doc);
                Assert.Equal("5@50", Targets(doc, 0));
                Assert.Equal("2@;2@100;3@200", Targets(doc, 1));
                cmd.Undo(doc);
                Assert.Equal("2@50", Targets(doc, 0));
            }
            cmd.Do(doc);
            doc.Save(path);
        }
        using (var saved = _engine.Open(path).Document)
        {
            Assert.Equal("5@50", Targets(saved, 0));
            Assert.Equal("2@;2@100;3@200", Targets(saved, 1));
        }
        var fresh = _tmp.File("neu.pdf");
        _engine.WriteSnapshot(copy, fresh);
        using (var opened = _engine.Open(fresh).Document) Assert.Equal("1@;1@100;2@200", Targets(opened, 0));

        // Verschlüsseltes Ziel: Links sind dort ohne Ziel, Speichern geht trotzdem
        using (var doc = _engine.Open(path).Document) doc.SaveWithProtection(path, new PdfProtection("pw", null));
        using (var secret = _engine.Open(path, "pw").Document)
        {
            new InsertPagesCommand(copy, 0, "l.pdf").Do(secret);
            secret.Save(path);
            Assert.Equal(9, secret.PageCount);
        }
    }
}
