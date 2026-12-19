using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Suchoptionen der Engine: Groß-/Kleinschreibung und ganze Wörter.</summary>
public sealed class SearchOptionsTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>Seiten (ab 1) mit Treffern. Testdatei: „Seite n Inhalt Suchwort“, auf geraden Seiten „SuchwortX“.</summary>
    private static int[] Pages(IPdfDocument doc, string query, SearchOptions options) =>
        Enumerable.Range(0, doc.PageCount).Where(p => doc.Search(p, query, options).Count > 0).Select(p => p + 1).ToArray();

    [Fact]
    public void Match_case_and_whole_word_narrow_the_hits()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 4)).Document;

        Assert.Equal([1, 2, 3, 4], Pages(doc, "suchwort", SearchOptions.None));            // Standard: ohne Groß-/Kleinschreibung
        Assert.Empty(Pages(doc, "suchwort", SearchOptions.MatchCase));
        Assert.Equal([1, 2, 3, 4], Pages(doc, "Suchwort", SearchOptions.MatchCase));
        Assert.Equal([1, 3], Pages(doc, "Suchwort", SearchOptions.WholeWord));              // „SuchwortX“ zählt nicht
        Assert.Equal([1, 3], Pages(doc, "suchwort", SearchOptions.WholeWord));
        Assert.Empty(Pages(doc, "suchwort", SearchOptions.WholeWord | SearchOptions.MatchCase));
        Assert.Empty(Pages(doc, "Such", SearchOptions.WholeWord));                          // Wortanfang allein reicht nicht
        Assert.Equal([2], Pages(doc, "Seite 2 Inhalt", SearchOptions.WholeWord));           // mehrere Wörter
        Assert.Empty(Pages(doc, "Seite 2 Inh", SearchOptions.WholeWord));
    }
}
