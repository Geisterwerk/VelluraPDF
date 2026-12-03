using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using static VelluraPdf.Tests.TestPdf;

namespace VelluraPdf.Tests;

public sealed class ComparisonTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();
    private readonly List<IPdfDocument> _open = [];

    public void Dispose()
    {
        foreach (var d in _open) d.Dispose();
        _tmp.Dispose();
    }

    private IPdfDocument Pdf(string name, params string[] pages)
    {
        var doc = _engine.Open(CreateWithContent(_tmp.File(name), pages)).Document;
        _open.Add(doc);
        return doc;
    }

    private static string Page(int n, string body = "Der Vertrag beginnt am ersten Mai") =>
        Line($"Kapitel {n}", 100) + Line(body, 140) + Line($"Ende von Kapitel {n}", 180);

    [Fact]
    public void Words_come_with_their_positions()
    {
        var doc = Pdf("w.pdf", Line("Hallo Welt", 100));
        var words = doc.GetWords(0);
        Assert.Equal(["Hallo", "Welt"], words.Select(w => w.Text));
        Assert.InRange(words[0].Bounds.X0, 71, 74);
        Assert.InRange(words[0].Bounds.Y1, 98, 103);
        Assert.True(words[1].Bounds.X0 > words[0].Bounds.X1);
    }

    [Fact]
    public void Identical_documents_have_no_differences()
    {
        var a = Pdf("a.pdf", Page(1), Page(2));
        var b = Pdf("b.pdf", Page(1), Page(2));
        var r = PdfComparer.Compare(a, b);
        Assert.True(r.Identical);
        Assert.Equal("Keine Unterschiede gefunden", r.Summary);
        Assert.All(r.Pages, p => Assert.Equal(PageChange.Same, p.Change));
    }

    [Fact]
    public void Changed_words_are_marked_on_both_sides()
    {
        var a = Pdf("a.pdf", Page(1), Page(2), Page(3));
        var b = Pdf("b.pdf", Page(1), Page(2, "Der Vertrag beginnt am ersten Juni"), Page(3));
        var r = PdfComparer.Compare(a, b);
        Assert.Equal(1, r.DifferentCount);
        var p = Assert.Single(r.Pages, x => x.IsDifferent);
        Assert.Equal((1, 1), (p.PageA, p.PageB));
        Assert.Equal(PageChange.Changed, p.Change);
        Assert.Equal(1, p.RemovedWords);
        Assert.Equal(1, p.AddedWords);
        var removed = Assert.Single(p.RemovedInA);
        Assert.InRange(removed.Y1, 136, 143);          // Zeile „Der Vertrag …“
        Assert.True(removed.X0 > 200);                 // nur das letzte Wort, nicht die ganze Zeile
        Assert.Single(p.AddedInB);
        Assert.Equal("1 Seite unterschiedlich · 1 Wort entfernt · 1 Wort hinzugefügt", r.Summary);
    }

    [Fact]
    public void Inserted_and_removed_pages_do_not_shift_the_rest()
    {
        var a = Pdf("a.pdf", Page(1), Page(2), Page(3), Page(4));
        var b = Pdf("b.pdf", Page(1), Page(9, "Ganz neuer Abschnitt"), Page(2), Page(4));
        var r = PdfComparer.Compare(a, b);
        // 1=1, neu: B2, 2=3 (B), A3 entfernt, 4=4
        Assert.Contains(r.Pages, p => p is { Change: PageChange.Same, PageA: 1, PageB: 2 });
        Assert.Contains(r.Pages, p => p is { Change: PageChange.Same, PageA: 3, PageB: 3 });
        Assert.Contains(r.Pages, p => p is { PageA: 2, Change: PageChange.Removed or PageChange.Changed });
        Assert.Contains(r.Pages, p => p is { PageB: 1, Change: PageChange.Added or PageChange.Changed });
        Assert.Equal(2, r.DifferentCount);
    }

    [Fact]
    public void Pages_without_text_are_compared_as_images()
    {
        const string boxA = "0 0 0 rg 100 600 120 80 re f\n", boxB = "0 0 0 rg 300 300 60 60 re f\n";
        var a = Pdf("scan-a.pdf", boxA, boxA);
        var b = Pdf("scan-b.pdf", boxA, boxB);
        var r = PdfComparer.Compare(a, b);
        var p = Assert.Single(r.Pages, x => x.IsDifferent);
        Assert.True(p.Visual);
        Assert.Equal((1, 1), (p.PageA, p.PageB));
        // Unterschiede: alte Box (oben, y ≈ 162–242) und neue Box (y ≈ 482–542) – nichts dazwischen
        Assert.Contains(p.RemovedInA, q => q.Y0 < 250 && q.Y1 > 160 && q.X0 < 225 && q.X1 > 95);
        Assert.Contains(p.RemovedInA, q => q.Y0 < 545 && q.Y1 > 480 && q.X0 < 365 && q.X1 > 295);
        Assert.DoesNotContain(p.RemovedInA, q => q.Y0 > 260 && q.Y1 < 470);
    }

    [Fact]
    public void Sequence_diff_finds_the_shortest_edit()
    {
        var ops = SequenceDiff.Compute("ABCABBA".Select(c => c.ToString()).ToArray(), "CBABAC".Select(c => c.ToString()).ToArray(), StringComparer.Ordinal);
        Assert.Equal(5, ops.Count(o => o.Kind != DiffKind.Equal)); // klassisches Beispiel: D = 5
        Assert.Equal(7, ops.Count(o => o.Kind != DiffKind.Insert));
        Assert.Equal(6, ops.Count(o => o.Kind != DiffKind.Delete));
    }
}
