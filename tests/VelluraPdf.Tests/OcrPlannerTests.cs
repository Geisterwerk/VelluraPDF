using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Welche Seiten die Texterkennung braucht, und keine doppelten Wörter.</summary>
public sealed class OcrPlannerTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private static readonly PageInfo A4 = new(0, 595, 842, 0);
    private static readonly PdfRect FullPage = new(0, 0, 595, 842);

    public void Dispose() => _tmp.Dispose();

    private static TextWord Word(string text, double x, double y, double w = 60, double h = 12) => new(text, new PdfRect(x, y, x + w, y + h));

    /// <summary>Text wie auf einer normalen Seite: 40 Zeilen à 7 Wörter.</summary>
    private static List<TextWord> Dense() =>
        [.. Enumerable.Range(0, 40).SelectMany(row => Enumerable.Range(0, 7).Select(col => Word("Wort", 60 + col * 70, 60 + row * 18)))];

    [Fact]
    public void Page_without_text_needs_recognition() =>
        Assert.True(OcrPlanner.NeedsRecognition(A4, [], []));

    [Fact]
    public void Scan_with_a_digital_header_or_stamp_needs_recognition()
    {
        Assert.True(OcrPlanner.NeedsRecognition(A4, [FullPage], [Word("Kopfzeile", 40, 15), Word("Seite", 500, 820, 30), Word("1", 535, 820, 8)]));
        // Bild nur in der oberen Hälfte, Text darunter
        Assert.True(OcrPlanner.NeedsRecognition(A4, [new PdfRect(0, 0, 595, 421)], [.. Dense().Where(w => w.Bounds.Y0 > 430)]));
    }

    [Fact]
    public void Already_recognized_scans_and_digital_pages_are_skipped()
    {
        Assert.False(OcrPlanner.NeedsRecognition(A4, [FullPage], Dense()));                         // Scan mit OCR-Text
        Assert.False(OcrPlanner.NeedsRecognition(A4, [], Dense()));                                 // reiner Text
        Assert.False(OcrPlanner.NeedsRecognition(A4, [new PdfRect(40, 40, 140, 100)], [Word("Brief", 40, 120)])); // kleines Logo
    }

    [Fact]
    public void Recognized_words_that_exist_as_text_are_dropped()
    {
        RecognizedWord[] found =
        [
            new("Kopfzeile", new PdfRect(41, 14, 99, 28), false),
            new("Scan", new PdfRect(100, 300, 160, 314), true),
        ];
        var kept = OcrPlanner.WithoutExisting(found, [Word("Kopfzeile", 40, 15, 60, 12)]);
        Assert.Equal(["Scan"], kept.Select(w => w.Text));
    }

    [Fact]
    public void Image_areas_are_found_in_display_coordinates()
    {
        // Bild über die Engine einfügen: 200×100 pt bei (100, 50) von oben links
        var path = TestPdf.CreateWithContent(_tmp.File("a.pdf"), "");
        using var doc = new PdfiumEngine().Open(path).Document;
        var pixels = new byte[20 * 10 * 4];
        Array.Fill(pixels, (byte)200);
        doc.InsertImage(0, new RasterImage(20, 10, 80, pixels, 1), new PdfRect(100, 50, 300, 150));
        var area = Assert.Single(doc.GetImageAreas(0));
        Assert.InRange(area.X0, 99, 101);
        Assert.InRange(area.Y0, 49, 51);
        Assert.InRange(area.X1, 299, 301);
        Assert.InRange(area.Y1, 149, 151);
    }
}
