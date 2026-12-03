using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Seiten aus Bildern: Bild öffnen (neues Dokument) und Bilder in ein PDF einfügen.</summary>
public sealed class ImagePagesUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public ImagePagesUiTests()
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

    private static void Run(Task task, int timeoutMs = 20_000)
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

    /// <summary>Echtes Bild (links rot, rechts blau), als JPEG – optional mit EXIF-Ausrichtung – oder PNG.</summary>
    private string Image(string name, int width, int height, int? exifOrientation = null)
    {
        using var bmp = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Blue);
            using var red = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(0, 0, width / 2f, height, red);
        }
        bool jpeg = name.EndsWith(".jpg");
        using var data = bmp.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 90);
        var bytes = data.ToArray();
        if (exifOrientation is { } o) bytes = WithExif(bytes, o);
        var path = _tmp.File(name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>APP1-Segment mit EXIF-Ausrichtung direkt hinter SOI einfügen (wie bei Handyfotos).</summary>
    private static byte[] WithExif(byte[] jpeg, int orientation)
    {
        byte[] tiff = [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0];
        var app1 = "Exif\0\0"u8.ToArray().Concat(tiff).ToArray();
        byte[] head = [0xFF, 0xE1, (byte)((app1.Length + 2) >> 8), (byte)(app1.Length + 2)];
        return jpeg[..2].Concat(head).Concat(app1).Concat(jpeg[2..]).ToArray();
    }

    /// <summary>Farbe an relativer Stelle der Seite: 'r', 'b' oder '?'.</summary>
    private static char ColorAt(MainViewModel vm, int page, double fx, double fy)
    {
        var doc = vm.Session.Document!;
        var img = doc.Render(page, 0.5);
        int x = (int)(fx * (img.Width - 1)), y = (int)(fy * (img.Height - 1));
        int i = y * img.Stride + x * 4;
        byte b = img.Pixels[i], r = img.Pixels[i + 2];
        return r > 180 && b < 80 ? 'r' : b > 180 && r < 80 ? 'b' : '?';
    }

    [AvaloniaFact]
    public void Opening_a_phone_photo_creates_an_upright_new_document_that_keeps_the_jpeg()
    {
        // Querformat gespeichert, EXIF sagt „90° im Uhrzeigersinn drehen“ – so liefern Handys Hochformatfotos
        var photo = Image("foto.jpg", 400, 300, exifOrientation: 6);
        Run(_tabs.OpenAsync([photo]));
        var vm = _tabs.Current!;
        Assert.Empty(_dialogs.Errors);
        Assert.True(vm.HasDocument);
        Assert.True(vm.Session.IsUntitled);
        Assert.Equal("foto.pdf", vm.TabTitle);
        Assert.Equal(1, vm.PageCount);
        Assert.True(vm.IsDirty);                                     // neues Dokument: beim Schließen wird gefragt
        Assert.False(vm.CanUndo);
        var page = vm.Session.Pages[0];
        Assert.True(page.Height > page.Width);                       // aufrecht: Hochformat
        Assert.Equal(ImagePages.A4Short, page.Width, 1);              // 3:4 – so breit wie A4
        Assert.Equal('r', ColorAt(vm, 0, 0.5, 0.1));                 // linke Bildhälfte steht jetzt oben
        Assert.Equal('b', ColorAt(vm, 0, 0.5, 0.9));
        Assert.False(File.Exists(vm.Session.Document!.Path));        // Zwischendatei ist schon weg
        Assert.Null(vm.Session.FilePath);                            // kommt nicht in „Zuletzt geöffnet“ / Sitzung

        var target = _tmp.File("ergebnis.pdf");
        Run(vm.Session.SaveAsync(target));
        Assert.False(vm.Session.IsUntitled);
        var saved = File.ReadAllBytes(target);
        Assert.Contains("/DCTDecode", System.Text.Encoding.Latin1.GetString(saved)); // JPEG unverändert eingebettet
        Assert.True(saved.Length < File.ReadAllBytes(photo).Length + 4000, $"PDF zu groß: {saved.Length} Byte");
    }

    [AvaloniaFact]
    public void Images_are_inserted_after_the_current_page_as_one_undo_step()
    {
        Run(_tabs.OpenAsync([TestPdf.Create(_tmp.File("a.pdf"), pages: 3)]));
        var vm = _tabs.Current!;
        var png = Image("scan.png", 300, 400);
        var jpg = Image("quer.jpg", 400, 300);
        Run(vm.InsertFilesAsync([png, jpg], 1));
        Assert.Empty(_dialogs.Errors);
        Assert.Equal(5, vm.PageCount);
        Assert.Equal("2 Bilder einfügen", vm.Session.History.UndoLabel);
        Assert.True(vm.Session.Pages[1].Height > vm.Session.Pages[1].Width); // PNG hochkant
        Assert.True(vm.Session.Pages[2].Width > vm.Session.Pages[2].Height); // JPEG quer
        Assert.Equal('r', ColorAt(vm, 1, 0.1, 0.5));
        Assert.Equal('b', ColorAt(vm, 2, 0.9, 0.5));
        Assert.Contains("2 Dateien eingefügt", vm.StatusText);

        vm.UndoCommand.Execute(null);
        Run(Task.Run(() => SpinWait.SpinUntil(() => vm.Session.Pages.Count == 3, 10_000)));
        Assert.Equal(3, vm.PageCount);
    }

    [AvaloniaFact]
    public void Image_and_pdf_together_are_merged_and_broken_images_are_reported()
    {
        var jpg = Image("deckblatt.jpg", 300, 400);
        var pdf = TestPdf.Create(_tmp.File("rest.pdf"), pages: 2);
        Run(_tabs.OpenAsync([jpg, pdf]));
        var vm = _tabs.Current!;
        Assert.Empty(_dialogs.Errors);
        Assert.Equal(3, vm.PageCount);
        Assert.Equal(MainViewModel.MergedName, vm.TabTitle);
        Assert.False(vm.CanUndo);                                    // Ausgangsstand des neuen Dokuments
        Assert.Equal('r', ColorAt(vm, 0, 0.1, 0.5));

        var broken = _tmp.File("kaputt.png");
        File.WriteAllBytes(broken, [1, 2, 3, 4, 5]);
        Run(vm.InsertFilesAsync([broken], 0));
        Assert.Equal(3, vm.PageCount);
        Assert.Contains(_dialogs.Errors, e => e.Contains("kaputt.png"));
    }
}
