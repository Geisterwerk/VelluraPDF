using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Textauswahl zum Kopieren.</summary>
public sealed class TextTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Text_between_two_points_comes_with_line_rects()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 2)).Document;
        // "Seite 1 Inhalt SuchwortX" beginnt bei x=72, Grundlinie y=742 (von oben ≈ 100), Helvetica 14 pt.
        var span = doc.GetText(0, new PdfPoint(73, 95), new PdfPoint(112, 95));
        Assert.Equal("Seite 1", span.Text);
        var line = Assert.Single(span.Rects);
        Assert.InRange(line.X0, 70, 75);
        Assert.InRange((line.Y0 + line.Y1) / 2, 85, 105);

        // Rückwärts gezogen: gleiches Ergebnis
        Assert.Equal("Seite 1", doc.GetText(0, new PdfPoint(112, 95), new PdfPoint(73, 95)).Text);
        // Weit weg vom Text: nichts
        Assert.True(doc.GetText(0, new PdfPoint(300, 700), new PdfPoint(400, 700)).IsEmpty);
        Assert.Equal("", doc.GetText(0, new PdfPoint(300, 700), new PdfPoint(400, 700)).Text);
    }

    [Fact]
    public void Page_text_has_one_line_per_text_line()
    {
        using var doc = _engine.Open(TestPdf.CreateForm(_tmp.File("form.pdf"))).Document;
        var span = doc.GetPageText(0);
        Assert.Equal(["Name:", "Zustimmung:", "Land:"], span.Text.Split('\n'));
        Assert.Equal(3, span.Rects.Count);
        Assert.True(span.Rects[0].Y0 < span.Rects[1].Y0 && span.Rects[1].Y0 < span.Rects[2].Y0);
    }
}
