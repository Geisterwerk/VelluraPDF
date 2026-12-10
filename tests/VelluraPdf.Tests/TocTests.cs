using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Inhaltsverzeichnis-Seite aus Lesezeichen: Satz, Seitenzahlen, Links, Rückgängig.</summary>
public sealed class TocTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    private static TocPlan Plan(IPdfDocument doc, TocSettings s) =>
        TocPlanner.Plan(doc.GetOutline(), s, doc.PageCount, 595, 842, doc.MeasureText);

    [Fact]
    public void Measures_like_helvetica()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        using var doc = _engine.Open(path).Document;
        Assert.Equal(0.278, doc.MeasureText(".", false), 2);          // Helvetica-AFM: 278
        Assert.Equal(0.556, doc.MeasureText(". ", false), 2);
        Assert.Equal(0.611, doc.MeasureText("b", true), 2);           // Helvetica-Bold: 611
        Assert.True(doc.MeasureText("WWW", false) > doc.MeasureText("iii", false) * 3);
    }

    [Fact]
    public void Inserts_page_with_entries_numbers_and_links_and_undoes()
    {
        // Gliederung: Kapitel 1 → S. 1 (Abschnitt → S. 2), Kapitel 2 → S. 3
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 5);
        using var doc = _engine.Open(path).Document;
        var outline = doc.GetOutline();
        var plan = Plan(doc, new TocSettings("Inhaltsverzeichnis", MaxLevels: 2));
        Assert.Equal((0, 1, 3), (plan.At, plan.Pages.Count, plan.Entries));

        var cmd = new InsertTocCommand(plan);
        cmd.Do(doc);
        Assert.Equal(6, doc.PageCount);
        var text = doc.GetPageText(0).Text;
        Assert.Contains("Inhaltsverzeichnis", text);
        Assert.Contains("Kapitel 1", text);
        Assert.Contains("Abschnitt", text);
        Assert.Contains(". . .", text);
        // Lesezeichen und Seitenzahlen zählen die neue Seite mit
        var shifted = doc.GetOutline();
        Assert.Equal(outline[0].PageIndex + 1, shifted[0].PageIndex);
        var links = doc.GetLinks(0).OrderBy(l => l.Bounds.Y0).ToList();
        Assert.Equal(3, links.Count);
        Assert.Equal([outline[0].PageIndex + 1, outline[0].Children[0].PageIndex + 1, outline[1].PageIndex + 1], links.Select(l => l.PageIndex));
        Assert.Contains((outline[1].PageIndex + 2).ToString(), text);
        Assert.Single(doc.Search(shifted[1].PageIndex, $"Seite {outline[1].PageIndex + 1} Inhalt"));

        doc.Save(path);
        using (var saved = _engine.Open(path).Document)
            Assert.Equal(links.Select(l => l.PageIndex), saved.GetLinks(0).OrderBy(l => l.Bounds.Y0).Select(l => l.PageIndex));

        cmd.Undo(doc);
        Assert.Equal(5, doc.PageCount);
        Assert.Equal(outline.Select(o => o.PageIndex), doc.GetOutline().Select(o => o.PageIndex));
    }

    [Fact]
    public void Long_outlines_span_several_pages_and_can_follow_a_cover()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 60, outline: false);
        using var doc = _engine.Open(path).Document;
        var items = Enumerable.Range(0, 60)
            .Select(i => new OutlineItem($"Kapitel {i + 1} mit einem recht langen Titel, der ganz sicher nicht in eine einzige Zeile des Verzeichnisses passt und gekürzt werden muss", i, [])).ToList();
        doc.SetOutline(items);
        var plan = Plan(doc, new TocSettings("Inhalt", MaxLevels: 1, AfterFirstPage: true));
        Assert.Equal(1, plan.At);
        int n = plan.Pages.Count;
        Assert.InRange(n, 2, 3);
        Assert.Equal(TocPlanner.Paginate(TocPlanner.Entries(items, 1), 595, 842).Count, n);
        Assert.Equal(60, plan.Pages.Sum(p => p.Links.Count));
        // Deckblatt (Index 0) behält seine Nummer, alles dahinter rückt um die eingefügten Seiten
        Assert.Equal(0, plan.Pages[0].Links[0].PageIndex);
        Assert.Equal(1 + n, plan.Pages[0].Links[1].PageIndex);
        Assert.Contains(plan.Pages[0].Stamps, s => s.Text.EndsWith('…'));
        Assert.All(plan.Pages.SelectMany(p => p.Stamps), s => Assert.True(s.Anchor.X <= 595 - 65 + 0.5));

        new InsertTocCommand(plan).Do(doc);
        Assert.Equal(60 + n, doc.PageCount);
        Assert.StartsWith("Inhalt", doc.GetPageText(1).Text);
        Assert.StartsWith("Kapitel", doc.GetPageText(2).Text); // Folgeseiten ohne Überschrift
        Assert.Single(doc.Search(2 + n, "Seite 3 Inhalt"));
    }

    [Fact]
    public void Entries_follow_levels_and_skip_bookmarks_without_target()
    {
        var outline = new List<OutlineItem>
        {
            new("Teil A", -1, [new("Kap 1\n neu", 2, [new("Tief", 3, [])]), new("😀 Emoji", 4, [])]),
            new("  ", 5, []),
        };
        var e1 = TocPlanner.Entries(outline, 1);
        Assert.Empty(e1);
        var e2 = TocPlanner.Entries(outline, 2);
        Assert.Equal(["Kap 1 neu", "?? Emoji"], e2.Select(e => e.Title));
        Assert.Equal(3, TocPlanner.Entries(outline, 3).Count);
    }
}
