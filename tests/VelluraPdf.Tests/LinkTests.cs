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
}
