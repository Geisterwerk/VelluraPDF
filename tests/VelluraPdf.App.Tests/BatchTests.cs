using VelluraPdf.App.Services;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Stapelverarbeitung ohne Oberfläche: Schritte, Zielnamen, Fehler je Datei, Abbrechen.</summary>
public sealed class BatchTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    private sealed class FakeOcr : ITextRecognizer
    {
        public int Calls;
        public string LanguageName => "Testisch";
        public int MaxImageDimension => 2000;
        public IReadOnlyList<RecognizedWord> Recognize(RasterImage image)
        {
            Interlocked.Increment(ref Calls);
            double s = image.Width / 595.0;
            return [new RecognizedWord("Gescannt", new PdfRect(300 * s, 500 * s, 380 * s, 514 * s), true)];
        }
    }

    private string Out => Path.Combine(_tmp.Path, "aus");

    [Fact]
    public void Applies_all_steps_and_never_overwrites()
    {
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 2);
        var b = TestPdf.Create(_tmp.File("b.pdf"), pages: 1);
        Directory.CreateDirectory(Out);
        File.WriteAllText(Path.Combine(Out, "a (bearbeitet).pdf"), "schon da");
        var ocr = new FakeOcr();
        var options = new BatchOptions(Out, " (bearbeitet)", RecognizeText: true,
            Watermark: new WatermarkSettings("ENTWURF", WatermarkSize.Medium, true, new PdfColor(128, 128, 128), 0.3),
            Compression: new CompressionOptions(150, 75), Protection: new PdfProtection("geheim", null));
        var progress = new List<BatchProgress>();
        var results = new BatchProcessor(_engine, SkiaImageCodec.Instance, ocr)
            .RunAsync([a, b], options, new SyncProgress<BatchProgress>(progress.Add)).GetAwaiter().GetResult();

        Assert.All(results, r => Assert.True(r.Succeeded, r.Error));
        Assert.Equal(3, ocr.Calls);
        Assert.Equal([0, 1], progress.Select(p => p.Index));
        Assert.Equal(Path.Combine(Out, "a (bearbeitet) (2).pdf"), results[0].Target);
        Assert.Equal("schon da", File.ReadAllText(Path.Combine(Out, "a (bearbeitet).pdf")));
        Assert.Equal(1, results[1].Words);
        Assert.Empty(Directory.GetFiles(Out, "*.tmp"));

        Assert.Throws<PdfPasswordRequiredException>(() => _engine.Open(results[0].Target!));
        using var doc = _engine.Open(results[0].Target!, "geheim").Document;
        Assert.Equal(2, doc.PageCount);
        var text = doc.GetPageText(1).Text;
        Assert.Contains("ENTWURF", text);
        Assert.Contains("Gescannt", text);
    }

    [Fact]
    public void Single_steps_and_errors_per_file()
    {
        var plain = TestPdf.Create(_tmp.File("plain.pdf"), pages: 1);
        var secret = TestPdf.Create(_tmp.File("secret.pdf"), pages: 1, password: "pw");
        var broken = _tmp.File("kaputt.pdf");
        File.WriteAllText(broken, "kein PDF");
        var options = new BatchOptions(_tmp.Path, "", Watermark: new WatermarkSettings("VERTRAULICH", WatermarkSize.Small, false, new PdfColor(210, 35, 35), 0.5));
        var results = new BatchProcessor(_engine, SkiaImageCodec.Instance)
            .RunAsync([plain, secret, broken], options).GetAwaiter().GetResult();

        Assert.True(results[0].Succeeded);
        Assert.Equal(_tmp.File("plain (2).pdf"), results[0].Target); // gleicher Ordner, kein Zusatz: nie die Quelle
        Assert.Contains("passwortgeschützt", results[1].Error);
        Assert.False(results[2].Succeeded);
        Assert.False(File.Exists(_tmp.File("kaputt (2).pdf")));
        using var doc = _engine.Open(results[0].Target!).Document;
        Assert.Contains("VERTRAULICH", doc.GetPageText(0).Text);
        Assert.False(doc.IsEncrypted);
    }

    [Fact]
    public void Ocr_without_recognizer_and_bad_watermark_fail_per_file()
    {
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        var processor = new BatchProcessor(_engine, SkiaImageCodec.Instance);
        var noOcr = processor.RunAsync([a], new BatchOptions(Out, "-x", RecognizeText: true)).GetAwaiter().GetResult();
        Assert.Contains("Texterkennung", noOcr[0].Error);
        var bad = processor.RunAsync([a], new BatchOptions(Out, "-x", Watermark: new WatermarkSettings("日本", WatermarkSize.Small, true, new PdfColor(0, 0, 0), 1)))
            .GetAwaiter().GetResult();
        Assert.Contains("日", bad[0].Error);
        Assert.Empty(Directory.GetFiles(Out));
    }

    [Fact]
    public void Can_be_canceled()
    {
        var files = Enumerable.Range(0, 3).Select(i => TestPdf.Create(_tmp.File($"{i}.pdf"), pages: 1)).ToList();
        using var cancel = new CancellationTokenSource();
        var progress = new SyncProgress<BatchProgress>(p => { if (p.Index == 1) cancel.Cancel(); });
        var task = new BatchProcessor(_engine, SkiaImageCodec.Instance).RunAsync(files, new BatchOptions(Out, "-k", Compression: new(150, 75)), progress, cancel.Token);
        Assert.ThrowsAny<OperationCanceledException>(() => task.GetAwaiter().GetResult());
        Assert.Single(Directory.GetFiles(Out, "*.pdf"));
        Assert.Empty(Directory.GetFiles(Out, "*.tmp"));
    }

    /// <summary>Progress, der sofort im aufrufenden Thread meldet (Progress&lt;T&gt; würde über den Sync-Kontext gehen).</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
