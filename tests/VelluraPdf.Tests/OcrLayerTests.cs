using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Unsichtbare Textebene der Texterkennung: suchbar, markierbar, unsichtbar, rückgängig, gespeichert.</summary>
public sealed class OcrLayerTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    private static readonly RecognizedWord[] Words =
    [
        new("Hallo", new PdfRect(100, 100, 180, 124), false),
        new("Welt", new PdfRect(190, 100, 250, 124), true),
        new("Größe", new PdfRect(100, 140, 190, 164), false),
        new("4711", new PdfRect(200, 140, 260, 164), true),
    ];

    private static byte[] Pixels(IPdfDocument doc) => doc.Render(0, 1).Pixels;

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void Invisible_text_is_searchable_at_its_place_and_does_not_change_the_page(int rotation)
    {
        var path = TestPdf.CreateWithContent(_tmp.File("scan.pdf"), "");
        using var doc = _engine.Open(path).Document;
        if (rotation != 0) doc.RotatePages([0], rotation);
        var before = Pixels(doc);

        var range = doc.InsertInvisibleText(0, Words);
        Assert.Equal(4, range.Count);
        Assert.Equal(before, Pixels(doc));                               // unsichtbar

        var text = doc.GetPageText(0).Text;
        Assert.Contains("Hallo Welt", text);
        Assert.Contains("Größe 4711", text);
        var hit = Assert.Single(doc.Search(0, "Welt"));
        Assert.InRange(hit.X0, 185, 195);
        Assert.InRange(hit.X1, 245, 256);
        Assert.InRange((hit.Y0 + hit.Y1) / 2, 104, 120);

        doc.RemovePageObjects(0, range);
        Assert.True(string.IsNullOrWhiteSpace(doc.GetPageText(0).Text));
    }

    [Fact]
    public void Text_layer_is_saved()
    {
        var path = TestPdf.CreateWithContent(_tmp.File("scan.pdf"), "");
        using (var doc = _engine.Open(path).Document)
        {
            doc.InsertInvisibleText(0, Words);
            doc.Save(path);
        }
        using var reopened = _engine.Open(path).Document;
        Assert.Single(reopened.Search(0, "4711"));
        PdfAssert.ValidXref(path);
    }

    [Fact]
    public void Unsupported_characters_are_replaced_and_empty_words_skipped()
    {
        var path = TestPdf.CreateWithContent(_tmp.File("scan.pdf"), "");
        using var doc = _engine.Open(path).Document;
        var range = doc.InsertInvisibleText(0,
        [
            new("Привет", new PdfRect(100, 100, 180, 124), false),
            new("Café", new PdfRect(190, 100, 250, 124), true),
            new("  ", new PdfRect(100, 140, 190, 164), false),
            new("leer", new PdfRect(100, 140, 100, 164), true),
        ]);
        Assert.Equal(2, range.Count);
        Assert.Contains("Café", doc.GetPageText(0).Text);
    }
}
