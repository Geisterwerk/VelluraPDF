using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Zusammenfassung der Kommentare: einsammeln, als Text und als PDF setzen.</summary>
public sealed class CommentSummaryTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();
    private static readonly DateTimeOffset Created = new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Collects_kind_author_date_marked_text_and_comment()
    {
        using var doc = _engine.Open(TestPdf.CreateComments(_tmp.File("k.pdf"))).Document;
        var entries = CommentSummary.Collect(doc);
        Assert.Equal(2, entries.Count);
        var h = entries[0];
        Assert.Equal((0, AnnotationKind.Highlight, "Anna", "wichtig", "Bitte pruefen"), (h.Page, h.Kind, h.Author, h.MarkedText, h.Comment));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.Zero), h.Modified);
        var n = entries[1];
        Assert.Equal((1, AnnotationKind.Note, "Bert", ""), (n.Page, n.Kind, n.Author, n.MarkedText));
        Assert.Null(n.Modified);
        Assert.Contains("Zeile zwei", n.Comment);
        // Kennungen der Zusatzangaben passen zu GetAnnotations
        Assert.Equal(doc.GetAnnotations(0).Select(a => a.Id), doc.GetAnnotationInfo(0).Keys);
    }

    [Fact]
    public void Text_lists_pages_with_quotes_and_indented_lines()
    {
        using var doc = _engine.Open(TestPdf.CreateComments(_tmp.File("k.pdf"))).Document;
        var text = CommentSummary.ToText("k.pdf", CommentSummary.Collect(doc), Created);
        Assert.StartsWith("Kommentare – k.pdf", text);
        Assert.Contains("2 Kommentare", text);
        Assert.Contains("Seite 1", text);
        Assert.Contains("• Markierung – Anna, ", text);
        Assert.Contains("  „wichtig“", text);
        Assert.Contains("  Zeile eins" + Environment.NewLine + "  Zeile zwei", text);
        Assert.True(text.IndexOf("Seite 2", StringComparison.Ordinal) > text.IndexOf("wichtig", StringComparison.Ordinal));
    }

    [Fact]
    public void Writes_pdf_that_wraps_breaks_pages_and_replaces_unsupported_characters()
    {
        using var doc = _engine.Open(TestPdf.CreateComments(_tmp.File("k.pdf"))).Document;
        var entries = CommentSummary.Collect(doc).ToList();
        var longText = string.Join(' ', Enumerable.Repeat("Ein ziemlich langer Kommentar 😀 mit Umlauten äöüß", 8));
        for (int i = 0; i < 60; i++)
            entries.Add(new CommentEntry(1 + i / 10, AnnotationKind.Note, new PdfColor(0, 0, 255), "Ç€", null, "", longText));

        var pages = CommentSummary.ToPages("k.pdf", entries, Created, 595, 842, doc.MeasureText);
        Assert.True(pages.Count > 3);
        double right = 595 - Math.Round(595 * 0.095);
        Assert.All(pages.SelectMany(p => p), s =>
        {
            Assert.True(s.Anchor.Y <= 842 - 56 + 0.5, $"zu tief: {s.Text}");
            Assert.True(s.Anchor.X + doc.MeasureText(s.Text, s.Bold) * s.FontSize <= right + 0.5, $"zu breit: {s.Text}");
        });

        var path = _tmp.File("summary.pdf");
        _engine.WriteTextDocument(path, 595, 842, pages);
        using var summary = _engine.Open(path).Document;
        Assert.Equal(pages.Count, summary.PageCount);
        var first = summary.GetPageText(0).Text;
        Assert.Contains("Kommentare – k.pdf", first);
        Assert.Contains("„wichtig“", first);
        Assert.Contains("Anna", first);
        Assert.Contains("Kommentar ? mit Umlauten äöüß", summary.GetPageText(1).Text);
    }

    [Fact]
    public void Wraps_at_spaces_and_splits_overlong_words()
    {
        static double Measure(string s, bool bold) => s.Length * 0.5; // jedes Zeichen 5 pt bei Größe 10
        Assert.Equal(["eins zwei", "drei"], CommentSummary.Wrap("eins zwei drei", 50, 10, Measure));
        Assert.Equal(["abcdefghij", "klm"], CommentSummary.Wrap("abcdefghijklm", 50, 10, Measure));
        Assert.Equal(["a", "b"], CommentSummary.Wrap("a\r\n\r\nb", 50, 10, Measure));
    }

    [Fact]
    public void Marked_text_takes_words_whose_center_lies_in_a_quad()
    {
        var words = new List<TextWord> { new("links", new PdfRect(0, 0, 40, 10)), new("mitte", new PdfRect(50, 0, 90, 10)), new("rechts", new PdfRect(100, 0, 140, 10)) };
        Assert.Equal("mitte rechts", CommentSummary.MarkedText(words, [new PdfRect(48, 0, 125, 10)]));
        Assert.Equal("", CommentSummary.MarkedText(words, [new PdfRect(0, 20, 140, 30)]));
    }
}
