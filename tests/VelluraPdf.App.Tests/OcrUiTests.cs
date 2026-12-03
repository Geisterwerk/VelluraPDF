using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Texterkennung: gescannte Seite (Bild mit Text) durchsuchbar machen – mit der echten Windows-OCR.</summary>
public sealed class OcrUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public OcrUiTests()
    {
        _tabs = new TabsViewModel(() => new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Dialogs = _dialogs });
        _tabs.Add(new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Dialogs = _dialogs });
        _window = new MainWindow { Width = 1280, Height = 860 };
        _window.Tabs = _tabs;
        _window.Show();
    }

    public void Dispose()
    {
        MainViewModel.TextRecognizerFactory = null;
        foreach (var t in _tabs.Items) t.Session.History.Clear();
        _window.Close();
        _tabs.DisposeAll();
        _tmp.Dispose();
    }

    private static void Run(Task task, int timeoutMs = 60_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        }
        task.GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>„Scan“: weißes Blatt mit schwarzem Text als PNG (kein Text im PDF, nur Bild).</summary>
    private string Scan(string name, params string[] lines)
    {
        using var bmp = new SKBitmap(1700, 2200);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using var font = new SKFont(SKTypeface.FromFamilyName("Arial"), 64);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            for (int i = 0; i < lines.Length; i++) canvas.DrawText(lines[i], 150, 300 + i * 130, font, paint);
        }
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 90);
        var path = _tmp.File(name);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private MainViewModel OpenScan()
    {
        Run(_tabs.OpenAsync([Scan("scan.png", "Rechnung Nummer 4711", "Betrag zahlbar bis Freitag")]));
        var vm = _tabs.Current!;
        Assert.True(vm.HasDocument);
        Assert.True(string.IsNullOrWhiteSpace(vm.Session.Document!.GetPageText(0).Text));
        return vm;
    }

    [AvaloniaFact]
    public void Windows_ocr_makes_a_scanned_page_searchable_and_undo_removes_it()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240) || WindowsOcr.TryCreate() is null)
            Assert.Skip("Keine Windows-Texterkennung auf diesem Rechner.");
        MainViewModel.TextRecognizerFactory = WindowsOcr.TryCreate;
        var vm = OpenScan();
        Assert.True(vm.CanRecognizeText);
        var before = vm.Session.Document!.Render(0, 0.5).Pixels;

        Run(vm.RecognizeTextCommand.ExecuteAsync(null));
        Assert.Empty(_dialogs.Errors);
        Assert.StartsWith("Die Seite wird gelesen", Assert.Single(_dialogs.Confirms));
        var doc = vm.Session.Document!;
        var text = doc.GetPageText(0).Text;
        Assert.Contains("Rechnung", text);
        Assert.Contains("4711", text);
        Assert.Contains("Freitag", text);
        // Fundstelle liegt dort, wo der Text im Bild steht (Zeile 1 bei y = 300 px von 2200 px)
        var hit = Assert.Single(doc.Search(0, "4711"));
        var page = vm.Session.Pages[0];
        Assert.InRange((hit.Y0 + hit.Y1) / 2 / page.Height, 0.10, 0.15);
        Assert.Equal(before, doc.Render(0, 0.5).Pixels);              // Aussehen unverändert
        Assert.Contains("Wörter auf 1 Seite ergänzt", vm.StatusText);

        Run(vm.Session.Undo());
        Assert.True(string.IsNullOrWhiteSpace(vm.Session.Document!.GetPageText(0).Text));
    }

    [AvaloniaFact]
    public void Scan_with_some_digital_text_is_recognized_without_duplicating_that_text()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240) || WindowsOcr.TryCreate() is null)
            Assert.Skip("Keine Windows-Texterkennung auf diesem Rechner.");
        MainViewModel.TextRecognizerFactory = WindowsOcr.TryCreate;
        var vm = OpenScan();
        // Digitale Kopfzeile auf den Scan (wie ein nachträglich ergänzter Vermerk), gut lesbar
        Run(vm.Session.Execute(new InsertTextCommand(0, "Vermerk Eingang", new PdfPoint(60, 30), 20, new PdfColor(0, 0, 0), StandardFont.Helvetica)));
        Assert.Contains("Vermerk", vm.Session.Document!.GetPageText(0).Text);

        Run(vm.RecognizeTextCommand.ExecuteAsync(null));
        Assert.Empty(_dialogs.Errors);
        Assert.StartsWith("Die Seite wird gelesen", Assert.Single(_dialogs.Confirms));
        var text = vm.Session.Document!.GetPageText(0).Text;
        Assert.Contains("4711", text);
        Assert.Contains("Freitag", text);
        Assert.Single(vm.Session.Document!.Search(0, "Vermerk"));      // nicht doppelt
    }

    [AvaloniaFact]
    public void Editing_is_locked_while_recognition_runs()
    {
        using var gate = new ManualResetEventSlim();
        int calls = 0;
        var ocr = new FakeOcr(scale =>
        {
            Interlocked.Increment(ref calls);
            gate.Wait(TimeSpan.FromSeconds(30)); // Erkennung „dauert“, bis der Test sie freigibt
            return [new RecognizedWord("Scan", new PdfRect(100 * scale, 300 * scale, 160 * scale, 314 * scale), true)];
        });
        Run(_tabs.OpenAsync([TestPdf.CreateWithContent(_tmp.File("zwei.pdf"), "", "")]));
        var vm = _tabs.Current!;

        var running = vm.RecognizeTextAsync([0, 1], ocr);
        var end = DateTime.UtcNow.AddSeconds(30);
        while (Volatile.Read(ref calls) == 0 && DateTime.UtcNow < end) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.True(vm.IsRecognizing);
        Assert.False(vm.CanEdit);
        // Seite löschen/drehen während der Erkennung: gesperrt (sonst landete Text auf der falschen Seite)
        Run(vm.Session.Execute(new DeletePagesCommand([0])));
        Run(vm.RotateRightCommand.ExecuteAsync(null));
        Assert.Equal(2, vm.Session.Pages.Count);
        Assert.False(vm.Session.History.CanUndo);

        gate.Set();
        Run(running);
        Assert.True(vm.CanEdit);
        Assert.False(vm.IsRecognizing);
        Assert.Single(vm.Session.Document!.Search(0, "Scan"));
        Assert.Single(vm.Session.Document!.Search(1, "Scan"));
        Assert.Contains("Wörter auf 2 Seiten ergänzt", vm.StatusText);
    }

    /// <summary>Erkennung ohne Windows: liefert Wörter in Pixeln; erhält den Maßstab Pixel je Punkt (A4-Breite).</summary>
    private sealed class FakeOcr(Func<double, RecognizedWord[]> words) : ITextRecognizer
    {
        public int Calls { get; private set; }
        public string LanguageName => "Testisch";
        public int MaxImageDimension => 10_000;
        public IReadOnlyList<RecognizedWord> Recognize(RasterImage image) { Calls++; return words(image.Width / 595.0); }
    }

    /// <summary>
    /// Schrift als Pfade (wie aus InDesign mit „In Pfade umwandeln“): sieht aus wie Text, ist aber keiner.
    /// Dazu eine Zeile echter Text. Liefert den Seiteninhalt für <see cref="TestPdf.CreateWithContent"/>.
    /// </summary>
    private static string OutlinedText(string realText, params string[] outlinedLines)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"BT /F1 16 Tf 72 790 Td ({realText}) Tj ET\n");
        using var font = new SKFont(SKTypeface.FromFamilyName("Arial"), 24);
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string P(SKPoint pt) => string.Format(inv, "{0:0.##} {1:0.##}", pt.X, 842 - pt.Y);
        for (int i = 0; i < outlinedLines.Length; i++)
        {
            using var path = font.GetTextPath(outlinedLines[i], new SKPoint(72, 200 + i * 40));
            using var it = path.CreateRawIterator();
            var pts = new SKPoint[4];
            SKPathVerb verb;
            while ((verb = it.Next(pts)) != SKPathVerb.Done)
            {
                switch (verb)
                {
                    case SKPathVerb.Move: sb.Append($"{P(pts[0])} m\n"); break;
                    case SKPathVerb.Line: sb.Append($"{P(pts[1])} l\n"); break;
                    case SKPathVerb.Quad:
                    {
                        // quadratisch → kubisch
                        var c1 = new SKPoint(pts[0].X + 2f / 3 * (pts[1].X - pts[0].X), pts[0].Y + 2f / 3 * (pts[1].Y - pts[0].Y));
                        var c2 = new SKPoint(pts[2].X + 2f / 3 * (pts[1].X - pts[2].X), pts[2].Y + 2f / 3 * (pts[1].Y - pts[2].Y));
                        sb.Append($"{P(c1)} {P(c2)} {P(pts[2])} c\n");
                        break;
                    }
                    case SKPathVerb.Cubic: sb.Append($"{P(pts[1])} {P(pts[2])} {P(pts[3])} c\n"); break;
                    case SKPathVerb.Close: sb.Append("h\n"); break;
                }
            }
            sb.Append("f\n");
        }
        return sb.ToString();
    }

    [AvaloniaFact]
    public void Text_converted_to_paths_is_recognized_next_to_real_text()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240) || WindowsOcr.TryCreate() is null)
            Assert.Skip("Keine Windows-Texterkennung auf diesem Rechner.");
        MainViewModel.TextRecognizerFactory = WindowsOcr.TryCreate;
        var path = TestPdf.CreateWithContent(_tmp.File("flyer.pdf"),
            OutlinedText("Echter Text oben", "Rechnung Nummer 4711", "Betrag zahlbar bis Freitag"), OutlinedText("Seite zwei", "Antrag auf Freistellung"));
        Run(_tabs.OpenAsync([path]));
        var vm = _tabs.Current!;
        var doc = vm.Session.Document!;
        Assert.DoesNotContain("4711", doc.GetPageText(0).Text);

        Run(vm.RecognizeTextCommand.ExecuteAsync(null));
        Assert.Empty(_dialogs.Errors);
        Assert.StartsWith("Alle 2 Seiten werden gelesen", Assert.Single(_dialogs.Confirms));
        Assert.Contains("4711", doc.GetPageText(0).Text);
        Assert.Contains("Freitag", doc.GetPageText(0).Text);
        Assert.Contains("Freistellung", doc.GetPageText(1).Text);
        Assert.Single(doc.Search(0, "Echter"));                        // vorhandener Text nicht doppelt
        Assert.Single(doc.Search(1, "zwei"));
        Assert.Contains("auf 2 Seiten ergänzt", vm.StatusText);
    }

    [AvaloniaFact]
    public void All_pages_are_read_and_existing_text_is_not_duplicated()
    {
        // Feste Wörter je Seite (in Pixeln, Maßstab aus der Bildbreite): eins neu, eins auf dem vorhandenen Text
        var ocr = new FakeOcr(scale =>
        [
            new RecognizedWord("Scan", new PdfRect(100 * scale, 300 * scale, 160 * scale, 314 * scale), true),
            new RecognizedWord("Digital", new PdfRect(72 * scale, 131 * scale, 112 * scale, 145 * scale), true),
        ]);
        MainViewModel.TextRecognizerFactory = () => ocr;
        var mixed = TestPdf.CreateWithContent(_tmp.File("gemischt.pdf"), "BT /F1 12 Tf 72 700 Td (Digital) Tj ET", "", "");
        Run(_tabs.OpenAsync([mixed]));
        var vm = _tabs.Current!;

        Run(vm.RecognizeTextCommand.ExecuteAsync(null));
        Assert.StartsWith("Alle 3 Seiten werden gelesen", Assert.Single(_dialogs.Confirms));
        Assert.Contains("Testisch", _dialogs.Confirms[0]);
        Assert.Equal(3, ocr.Calls);
        var doc = vm.Session.Document!;
        Assert.Single(doc.Search(0, "Digital"));                       // nicht doppelt
        Assert.Single(doc.Search(0, "Scan"));
        Assert.Single(doc.Search(1, "Digital"));                       // dort gab es ihn noch nicht
        Assert.Contains("Texterkennung", vm.UndoTip);

        // Zweiter Durchgang: alles schon da
        Run(vm.RecognizeTextCommand.ExecuteAsync(null));
        Assert.Contains(_dialogs.Errors, e => e.StartsWith("Kein neuer Text erkannt"));
        Assert.Equal(6, ocr.Calls);
    }

    [AvaloniaFact]
    public void Recognition_can_be_cancelled_and_changes_nothing()
    {
        MainViewModel? vm = null;
        var ocr = new FakeOcr(scale =>
        {
            Dispatcher.UIThread.Invoke(() => vm!.CancelRecognitionCommand.Execute(null));   // während Seite 1 läuft
            return [new RecognizedWord("Scan", new PdfRect(100 * scale, 300 * scale, 160 * scale, 314 * scale), true)];
        });
        MainViewModel.TextRecognizerFactory = () => ocr;
        Run(_tabs.OpenAsync([TestPdf.CreateWithContent(_tmp.File("leer.pdf"), "", "", "")]));
        vm = _tabs.Current!;
        Run(vm.RecognizeTextCommand.ExecuteAsync(null));
        Assert.Equal(1, ocr.Calls);
        Assert.Contains("abgebrochen", vm.StatusText);
        Assert.False(vm.IsRecognizing);
        Assert.False(vm.CanUndo);
        Assert.True(string.IsNullOrWhiteSpace(vm.Session.Document!.GetPageText(0).Text));
    }

    [AvaloniaFact]
    public void Missing_language_is_explained()
    {
        MainViewModel.TextRecognizerFactory = () => null;
        var vm = OpenScan();
        Run(vm.RecognizeTextCommand.ExecuteAsync(null));
        Assert.Contains(_dialogs.Errors, e => e.StartsWith("Texterkennung nicht verfügbar") && e.Contains("Optische Zeichenerkennung"));
        Assert.Empty(_dialogs.Confirms);
    }

    [AvaloniaFact]
    public void Menu_item_is_hidden_without_text_recognition()
    {
        var vm = OpenScan();
        Assert.False(vm.CanRecognizeText);
    }
}
