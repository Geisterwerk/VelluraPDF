using System.Text;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Eigene Seitennummern: Formatierung, Suche, Lesen und Schreiben von /PageLabels, Seitenoperationen.</summary>
public sealed class PageLabelTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    private static readonly PageLabelRange[] FrontMatter =
    [
        new(0, PageNumberStyle.LowerRoman),
        new(3, PageNumberStyle.Decimal),
        new(5, PageNumberStyle.UpperLetters, "Anhang "),
    ];

    [Theory]
    [InlineData(1, "I")]
    [InlineData(4, "IV")]
    [InlineData(9, "IX")]
    [InlineData(14, "XIV")]
    [InlineData(1994, "MCMXCIV")]
    [InlineData(3999, "MMMCMXCIX")]
    [InlineData(4000, "4000")]
    public void Roman_numbers(int n, string expected) => Assert.Equal(expected, PageLabels.Roman(n));

    [Theory]
    [InlineData(1, "A")]
    [InlineData(26, "Z")]
    [InlineData(27, "AA")]
    [InlineData(28, "BB")]
    [InlineData(53, "AAA")]
    public void Letters_repeat_like_the_pdf_standard(int n, string expected) => Assert.Equal(expected, PageLabels.Letters(n));

    [Fact]
    public void Formats_and_finds_labels()
    {
        var labels = PageLabels.All(FrontMatter, 7)!;
        Assert.Equal(["i", "ii", "iii", "1", "2", "Anhang A", "Anhang B"], labels);
        Assert.Null(PageLabels.All([], 7));
        Assert.Equal(3, PageLabels.Find(labels, 7, "1"));
        Assert.Equal(1, PageLabels.Find(labels, 7, " II "));
        Assert.Equal(6, PageLabels.Find(labels, 7, "anhang b"));
        Assert.Equal(6, PageLabels.Find(labels, 7, "7"));   // keine Beschriftung „7“: physische Seite
        Assert.Null(PageLabels.Find(labels, 7, "9"));
        Assert.Equal(4, PageLabels.Find(null, 7, "5"));
        Assert.Equal("5", PageLabels.Format([new(0, PageNumberStyle.Decimal, "", 5)], 0));
        Assert.Equal("Titel", PageLabels.Format([new(0, PageNumberStyle.None, "Titel")], 3));
    }

    [Fact]
    public void Normalize_adds_page_zero_and_sorts()
    {
        var ranges = PageLabels.Normalize([new(4, PageNumberStyle.UpperRoman, "", 0), new(2, PageNumberStyle.Decimal), new(9, PageNumberStyle.Decimal)], 6);
        Assert.Equal([new(0, PageNumberStyle.Decimal), new(2, PageNumberStyle.Decimal), new(4, PageNumberStyle.UpperRoman, "", 1)], ranges);
        Assert.Empty(PageLabels.Normalize([], 6));
    }

    [Fact]
    public void Writes_reads_and_survives_saving()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 7);
        using (var doc = _engine.Open(path).Document)
        {
            Assert.Empty(doc.GetPageLabelRanges());
            Assert.Null(doc.GetPageLabels());
            doc.SetPageLabelRanges(FrontMatter);
            Assert.Equal("iii", doc.GetPageLabels()![2]);
            doc.Save(path);
            Assert.Equal(FrontMatter, doc.GetPageLabelRanges()); // nach dem Neuöffnen aus der Datei gelesen
        }
        var bytes = Encoding.Latin1.GetString(File.ReadAllBytes(path));
        Assert.Contains("/PageLabels", bytes);
        using (var doc = _engine.Open(path).Document)
        {
            Assert.Equal(["i", "ii", "iii", "1", "2", "Anhang A", "Anhang B"], doc.GetPageLabels());
            Assert.Equal(FrontMatter, doc.GetPageLabelRanges());
            doc.SetPageLabelRanges([]);
            Assert.Null(doc.GetPageLabels());
            doc.Save(path);
        }
        Assert.DoesNotContain("/PageLabels", Encoding.Latin1.GetString(File.ReadAllBytes(path)));
    }

    [Fact]
    public void Reads_number_trees_with_kids()
    {
        // Baum mit /Kids, wie andere Programme ihn bei vielen Bereichen schreiben
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 4, catalogExtra:
            "/PageLabels << /Kids [ << /Limits [0 0] /Nums [0 << /S /R >>] >> << /Limits [2 2] /Nums [2 << /S /D /P (S-) /St 10 >>] >> ] >>");
        using var doc = _engine.Open(path).Document;
        Assert.Equal(["I", "II", "S-10", "S-11"], doc.GetPageLabels());
        Assert.Equal([new(0, PageNumberStyle.UpperRoman), new(2, PageNumberStyle.Decimal, "S-", 10)], doc.GetPageLabelRanges());
    }

    [Fact]
    public void Follows_page_operations()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 7);
        using var doc = _engine.Open(path).Document;
        doc.SetPageLabelRanges(FrontMatter);
        doc.DeletePages([0]);
        Assert.Equal(["i", "ii", "1", "2", "Anhang A", "Anhang B"], doc.GetPageLabels());
        doc.DeletePages([2, 3]); // ganzer Dezimalbereich weg
        Assert.Equal(["i", "ii", "Anhang A", "Anhang B"], doc.GetPageLabels());
        doc.InsertBlankPage(0, 595, 842);
        Assert.Equal(["i", "ii", "iii", "Anhang A", "Anhang B"], doc.GetPageLabels());
    }

    [Fact]
    public void Commands_and_encrypted_documents()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 3)).Document;
        var cmd = new SetPageLabelsCommand([], [new(0, PageNumberStyle.LowerRoman)]);
        cmd.Do(doc);
        Assert.Equal(["i", "ii", "iii"], doc.GetPageLabels());
        cmd.Undo(doc);
        Assert.Null(doc.GetPageLabels());

        var secret = TestPdf.Create(_tmp.File("s.pdf"), pages: 2);
        using (var d = _engine.Open(secret).Document)
        {
            d.SetPageLabelRanges([new(0, PageNumberStyle.UpperLetters)]);
            d.SaveWithProtection(secret, new PdfProtection("pw", null));
        }
        using var enc = _engine.Open(secret, "pw").Document;
        Assert.Equal(["A", "B"], enc.GetPageLabels()); // von PDFium gelesen
        Assert.Empty(enc.GetPageLabelRanges());
        Assert.Throws<PdfEditException>(() => enc.SetPageLabelRanges([]));
    }
}
