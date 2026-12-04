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

/// <summary>PDF komprimieren: Bilder verkleinern, als neue Datei speichern und öffnen.</summary>
public sealed class CompressUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public CompressUiTests()
    {
        _tabs = new TabsViewModel(() => new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Dialogs = _dialogs });
        _tabs.Add(new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Dialogs = _dialogs });
        _window = new MainWindow { Width = 1280, Height = 860 };
        _window.Tabs = _tabs;
        _window.Show();
    }

    public void Dispose()
    {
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

    /// <summary>„Foto“: Farbverlauf mit Rauschen (viele Farben), hochaufgelöst als JPEG.</summary>
    private string Photo(string name, int width, int height)
    {
        using var bmp = new SKBitmap(width, height);
        var rnd = new Random(7);
        var pixels = new uint[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int r = Math.Clamp(255 * x / width + rnd.Next(-20, 20), 0, 255);
                int g = Math.Clamp(255 * y / height + rnd.Next(-20, 20), 0, 255);
                int b = Math.Clamp(128 + rnd.Next(-20, 20), 0, 255);
                pixels[y * width + x] = 0xFF000000u | (uint)(r << 16) | (uint)(g << 8) | (uint)b;
            }
        System.Runtime.InteropServices.Marshal.Copy((int[])(object)pixels, 0, bmp.GetPixels(), pixels.Length);
        using var data = bmp.Encode(SKEncodedImageFormat.Jpeg, 95);
        var path = _tmp.File(name);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    /// <summary>„Grafik“: links rot, rechts blau (zwei Farben) als PNG.</summary>
    private string Graphic(string name, int width, int height)
    {
        using var bmp = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Blue);
            using var red = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(0, 0, width / 2f, height, red);
        }
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 90);
        var path = _tmp.File(name);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    /// <summary>Mittlere Farbe (B, G, R) eines Ausschnitts der Seite.</summary>
    private static (double B, double G, double R) Mean(IPdfDocument doc, int page, double fx, double fy)
    {
        var img = doc.Render(page, 0.5);
        int cx = (int)(fx * img.Width), cy = (int)(fy * img.Height);
        double b = 0, g = 0, r = 0;
        int n = 0;
        for (int y = cy - 10; y < cy + 10; y++)
            for (int x = cx - 10; x < cx + 10; x++)
            {
                int i = y * img.Stride + x * 4;
                b += img.Pixels[i]; g += img.Pixels[i + 1]; r += img.Pixels[i + 2];
                n++;
            }
        return (b / n, g / n, r / n);
    }

    [AvaloniaFact]
    public void Compresses_photos_and_graphics_into_a_new_file_that_looks_the_same()
    {
        var photo = Photo("foto.jpg", 2800, 2000);
        var graphic = Graphic("grafik.png", 3000, 3000);
        Run(_tabs.OpenAsync([photo, graphic]));
        var vm = _tabs.Current!;
        Assert.Equal(2, vm.PageCount);
        var original = _tmp.File("original.pdf");
        _dialogs.SavePaths.Enqueue(original);
        Run(vm.SaveAsCommand.ExecuteAsync(null));
        Assert.Empty(_dialogs.Errors);
        long before = new FileInfo(original).Length;

        var target = _tmp.File("klein.pdf");
        _dialogs.SavePaths.Enqueue(target);
        Run(vm.CompressCommand.ExecuteAsync(null));

        Assert.Empty(_dialogs.Errors);
        Assert.Equal(1, _dialogs.CompressionAsked);
        var confirm = Assert.Single(_dialogs.Confirms);
        Assert.Contains("→", confirm);
        Assert.Contains("2 Bilder", confirm);
        long after = new FileInfo(target).Length;
        Assert.True(after < before / 3, $"{before} → {after}");
        PdfAssert.ValidXref(target);
        Assert.Equal(before, new FileInfo(original).Length);   // Original unverändert

        // Ergebnis ist im neuen Tab geöffnet und sieht aus wie vorher
        var result = _tabs.Current!;
        Assert.NotSame(vm, result);
        Assert.Equal(target, result.Session.FilePath);
        Assert.Equal(2, result.PageCount);
        var a = vm.Session.Document!;
        var b = result.Session.Document!;
        foreach (var (page, fx, fy) in new[] { (0, 0.2, 0.3), (0, 0.8, 0.7), (0, 0.5, 0.5), (1, 0.25, 0.5), (1, 0.75, 0.5) })
        {
            var x = Mean(a, page, fx, fy);
            var y = Mean(b, page, fx, fy);
            Assert.InRange(Math.Abs(x.R - y.R) + Math.Abs(x.G - y.G) + Math.Abs(x.B - y.B), 0, 24);
        }
        // Grafik bleibt verlustfrei: reine Farben ohne JPEG-Artefakte
        var red = Mean(b, 1, 0.25, 0.5);
        Assert.True(red.R > 250 && red.G < 5 && red.B < 5, $"{red}");
        Assert.Contains("Komprimiert gespeichert", vm.StatusText);
    }

    [AvaloniaFact]
    public void Refuses_to_overwrite_the_open_file_and_keeps_it()
    {
        Run(_tabs.OpenAsync([Photo("foto.jpg", 2400, 1800)]));
        var vm = _tabs.Current!;
        var original = _tmp.File("foto.pdf");
        _dialogs.SavePaths.Enqueue(original);
        Run(vm.SaveAsCommand.ExecuteAsync(null));
        long before = new FileInfo(original).Length;

        _dialogs.SavePaths.Enqueue(original);
        Run(vm.CompressAsync(CompressionPreset.All[0].Options));
        Assert.Contains(_dialogs.Errors, e => e.StartsWith("Ziel nicht möglich"));
        Assert.Equal(before, new FileInfo(original).Length);
        Assert.Single(_tabs.Items);
    }

    [AvaloniaFact]
    public void A_failed_save_leaves_no_hidden_temp_file_behind()
    {
        Run(_tabs.OpenAsync([Photo("foto.jpg", 2400, 1800)]));
        var vm = _tabs.Current!;
        var blocked = _tmp.File("ziel.pdf");
        Directory.CreateDirectory(blocked);                                     // Ziel lässt sich nicht ersetzen
        _dialogs.SavePaths.Enqueue(blocked);
        Run(vm.CompressAsync(CompressionPreset.All[0].Options));
        Assert.Contains(_dialogs.Errors, e => e.StartsWith("Speichern fehlgeschlagen"));
        Assert.Empty(Directory.GetFiles(_tmp.Path, "*.tmp"));
    }

    [AvaloniaFact]
    public void Cancelling_writes_nothing()
    {
        Run(_tabs.OpenAsync([Photo("foto.jpg", 2400, 1800)]));
        var vm = _tabs.Current!;
        _dialogs.ConfirmResult = false;
        Run(vm.CompressAsync(CompressionPreset.All[1].Options));
        Assert.Single(_dialogs.Confirms);
        Assert.Empty(_dialogs.Errors);
        Assert.Empty(Directory.GetFiles(_tmp.Path, "*.pdf"));
        Assert.Single(_tabs.Items);
    }

    [AvaloniaFact]
    public void Already_small_documents_are_reported_and_not_saved()
    {
        Run(_tabs.OpenAsync([Graphic("klein.png", 200, 150)]));
        var vm = _tabs.Current!;
        var path = _tmp.File("klein.pdf");
        _dialogs.SavePaths.Enqueue(path);
        Run(vm.SaveAsCommand.ExecuteAsync(null));

        Run(vm.CompressAsync(CompressionPreset.All[1].Options));
        Assert.Contains(_dialogs.Errors, e => e.StartsWith("Keine Verkleinerung möglich"));
        Assert.Empty(_dialogs.Confirms);
    }

    [AvaloniaFact]
    public void Encrypted_documents_are_refused()
    {
        var path = TestPdf.Create(_tmp.File("geheim.pdf"), pages: 2, password: "pw");
        _dialogs.Passwords.Enqueue("pw");
        Run(_tabs.OpenAsync([path]));
        var vm = _tabs.Current!;
        Assert.True(vm.HasDocument);
        Run(vm.CompressCommand.ExecuteAsync(null));
        Assert.Contains(_dialogs.Errors, e => e.Contains("Verschlüsselte PDFs"));
        Assert.Equal(0, _dialogs.CompressionAsked);
    }
}
