using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.Tests;

/// <summary>Erkannte Wörter, die schon als Text vorhanden sind, werden nicht doppelt angelegt.</summary>
public sealed class OcrPlannerTests
{
    private static TextWord Word(string text, double x, double y, double w = 60, double h = 12) => new(text, new PdfRect(x, y, x + w, y + h));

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
    public void Differently_split_words_count_as_existing()
    {
        // OCR trennt „Girls’Day-Berufe“ anders als der vorhandene Text: beide Teile liegen auf dem Wort
        RecognizedWord[] found =
        [
            new("Girls’Day-", new PdfRect(100, 100, 150, 112), false),
            new("Berufe", new PdfRect(150, 100, 185, 112), true),
        ];
        Assert.Empty(OcrPlanner.WithoutExisting(found, [Word("Girls’Day-Berufe", 100, 100, 85, 12)]));
    }

    [Fact]
    public void Neighbouring_text_does_not_hide_new_words()
    {
        RecognizedWord[] found = [new("Neu", new PdfRect(100, 120, 140, 132), true)];
        Assert.Single(OcrPlanner.WithoutExisting(found, [Word("Darüber", 100, 100, 60, 12), Word("Daneben", 150, 120, 60, 12)]));
    }
}
