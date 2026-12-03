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
        Assert.StartsWith("Die Seite ist gescannt", Assert.Single(_dialogs.Confirms));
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
        Assert.Contains("Wörter auf 1 Seite", vm.StatusText);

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
        Assert.StartsWith("Die Seite ist gescannt", Assert.Single(_dialogs.Confirms));
        var text = vm.Session.Document!.GetPageText(0).Text;
        Assert.Contains("4711", text);
        Assert.Contains("Freitag", text);
        Assert.Single(vm.Session.Document!.Search(0, "Vermerk"));      // nicht doppelt
    }

    /// <summary>Erkennung ohne Windows: liefert feste Wörter (Pixel).</summary>
    private sealed class FakeOcr(params RecognizedWord[] words) : ITextRecognizer
    {
        public int Calls { get; private set; }
        public string LanguageName => "Testisch";
        public int MaxImageDimension => 10_000;
        public IReadOnlyList<RecognizedWord> Recognize(RasterImage image) { Calls++; return words; }
    }

    [AvaloniaFact]
    public void Only_pages_without_text_are_recognized()
    {
        var ocr = new FakeOcr(new RecognizedWord("Scan", new PdfRect(100, 100, 400, 160), true));
        MainViewModel.TextRecognizerFactory = () => ocr;
        var mixed = TestPdf.CreateWithContent(_tmp.File("gemischt.pdf"), "BT /F1 12 Tf 72 700 Td (Digital) Tj ET", "", "");
        Run(_tabs.OpenAsync([mixed]));
        var vm = _tabs.Current!;

        Run(vm.RecognizeTextCommand.ExecuteAsync(null));
        Assert.Contains("2 von 3 Seiten", Assert.Single(_dialogs.Confirms));
        Assert.Contains("Testisch", _dialogs.Confirms[0]);
        Assert.Equal(2, ocr.Calls);
        var doc = vm.Session.Document!;
        Assert.DoesNotContain("Scan", doc.GetPageText(0).Text);
        Assert.Contains("Scan", doc.GetPageText(1).Text);
        Assert.Contains("Scan", doc.GetPageText(2).Text);
        Assert.Contains("Texterkennung", vm.UndoTip);

        // Danach hat jede Seite Text: nichts mehr zu tun
        Run(vm.RecognizeTextCommand.ExecuteAsync(null));
        Assert.Contains(_dialogs.Errors, e => e.StartsWith("Kein Scan gefunden"));
        Assert.Equal(2, ocr.Calls);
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
