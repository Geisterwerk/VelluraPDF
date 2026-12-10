using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Eingebettete Bilder exportieren (Headless): JPEG unverändert, sonst PNG, Doppelte nur einmal.</summary>
public sealed class ImageExportUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();
    private readonly DocumentSession<Bitmap> _session;
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public ImageExportUiTests()
    {
        _session = new(_engine, App.ToBitmap);
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = _dialogs;
    }

    public void Dispose()
    {
        _session.History.Clear();
        _window.Close();
        _session.Dispose();
        _tmp.Dispose();
    }

    private static void Pump(int ms = 100)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        } while (DateTime.UtcNow < end);
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 15_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("Bedingung nicht erfüllt");
            Pump(10);
        }
    }

    private bool Run(Task<bool> task)
    {
        WaitUntil(() => task.IsCompleted, 30_000);
        return task.Result;
    }

    private static RasterImage Gradient(int w, int h)
    {
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                px[i] = (byte)(x * 255 / w); px[i + 1] = (byte)(y * 255 / h); px[i + 2] = 128; px[i + 3] = 255;
            }
        return new RasterImage(w, h, w * 4, px, 1);
    }

    /// <summary>PDF: Seite 1 = JPEG-Foto, Seite 2 = PNG-artiges Bild (Flate), Seite 3 = dasselbe JPEG noch einmal.</summary>
    private (string Path, byte[] Jpeg) CreatePdf()
    {
        var jpeg = SkiaImageCodec.Instance.EncodeJpeg(Gradient(120, 80), 85, grayscale: false);
        var (pw, ph) = ImagePages.PageSize(120, 80);
        var snap = _engine.CreateImagePages([
            new ImagePage("foto.jpg", jpeg, null, 120, 80, 1, pw, ph),
            new ImagePage("grafik.png", null, Gradient(50, 40), 50, 40, 1, pw, ph),
            new ImagePage("foto.jpg", jpeg, null, 120, 80, 1, pw, ph),
        ]);
        var path = _tmp.File("bilder.pdf");
        _engine.WriteSnapshot(snap, path);
        return (path, jpeg);
    }

    private void Open(string path)
    {
        _ = _vm.OpenFileAsync(path);
        WaitUntil(() => _vm.HasDocument);
        Pump(100);
    }

    [AvaloniaFact]
    public void Jpegs_are_saved_unchanged_others_as_png_and_duplicates_once()
    {
        var (path, jpeg) = CreatePdf();
        Open(path);
        var folder = Directory.CreateDirectory(_tmp.File("out")).FullName;
        Assert.True(Run(_vm.ExportPagesAsync(new ExportRequest(ExportFormat.Images, 150, "1-3", folder, "bilder"))));

        var files = Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order().ToArray();
        Assert.Equal(["bilder_Seite001_Bild1.jpg", "bilder_Seite002_Bild1.png"], files);
        Assert.Equal(jpeg, File.ReadAllBytes(Path.Combine(folder, "bilder_Seite001_Bild1.jpg")));
        using var png = SKBitmap.Decode(Path.Combine(folder, "bilder_Seite002_Bild1.png"));
        Assert.Equal((50, 40), (png.Width, png.Height));
        Assert.Contains("2", _vm.StatusText);
    }

    [AvaloniaFact]
    public void Pages_without_images_report_and_existing_files_need_confirmation()
    {
        var (path, _) = CreatePdf();
        Open(path);
        _vm.InsertBlankPageAfterCommand.Execute(null);
        WaitUntil(() => _vm.PageCount == 4);
        Assert.Equal(1, _vm.CurrentPage); // die neue leere Seite ist Seite 2
        Assert.False(Run(_vm.ExportPagesAsync(new ExportRequest(ExportFormat.Images, 150, "2", _tmp.Path, "leer"))));
        Assert.Single(_dialogs.Errors);

        File.WriteAllText(_tmp.File("bilder_Seite001_Bild1.jpg"), "alt");
        _dialogs.ConfirmResult = false;
        Assert.False(Run(_vm.ExportPagesAsync(new ExportRequest(ExportFormat.Images, 150, "1", _tmp.Path, "bilder"))));
        Assert.Equal("alt", File.ReadAllText(_tmp.File("bilder_Seite001_Bild1.jpg")));
        Assert.Single(_dialogs.Confirms);
    }

    [AvaloniaFact]
    public void Dialog_offers_images_without_resolution()
    {
        var dialog = new ExportDialog(new ExportDialogOptions(3, "1-3", _tmp.Path, "bilder", 595, 842));
        dialog.Window.Show();
        Pump(50);
        dialog.Window.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "FormatImages").IsChecked = true;
        Pump(20);
        var preview = dialog.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ExportPreview");
        Assert.Contains("bilder_Seite001_Bild1.jpg", preview.Text);
        Assert.False(dialog.Window.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "Dpi150").IsEffectivelyVisible);
        Assert.Equal(ExportFormat.Images, dialog.BuildRequest().Format);
        dialog.Window.Close();
    }
}
