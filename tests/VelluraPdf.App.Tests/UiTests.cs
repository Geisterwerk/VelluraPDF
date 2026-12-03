using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

[assembly: AvaloniaTestApplication(typeof(VelluraPdf.App.Tests.TestAppBuilder))]

namespace VelluraPdf.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .WithInterFont()
        .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Bedienung der echten Oberfläche ohne Bildschirm (Avalonia Headless + Skia).</summary>
public sealed class UiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;

    public UiTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
    }

    public void Dispose()
    {
        _session.History.Clear();
        _window.Close();
        _session.Dispose();
        _tmp.Dispose();
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 10_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < end)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (condition()) return;
            Thread.Sleep(10);
        }
        throw new TimeoutException("Bedingung nicht erfüllt");
    }

    private static void Settle(int ms = 400)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(10);
        }
    }

    private void Open(string path)
    {
        _ = _vm.OpenFileAsync(path);
        WaitUntil(() => _vm.HasDocument);
        Settle();
    }

    private void Snapshot(string name)
    {
        var dir = Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Settle(300);
        _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private void Key(Key key, RawInputModifiers mods = RawInputModifiers.None) =>
        _window.KeyPress(key, mods, PhysicalKey.None, null);

    [AvaloniaFact]
    public void Shows_welcome_screen_without_document()
    {
        Settle();
        Assert.False(_vm.HasDocument);
        // Alle Texte der Karte liegen innerhalb des gestrichelten Rahmens (12 px Rand) – nichts läuft hinaus
        var zone = _window.FindControl<Border>("DropZone")!;
        var inner = new Rect(12, 12, zone.Bounds.Width - 24, zone.Bounds.Height - 24);
        var texts = zone.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).ToList();
        Assert.True(texts.Count >= 5);
        foreach (var t in texts)
        {
            var r = new Rect(t.TranslatePoint(default, zone)!.Value, t.Bounds.Size);
            Assert.True(inner.Contains(r), $"„{t.Text}“ ragt aus der Karte: {r} statt innerhalb {inner}");
            t.Measure(Size.Infinity);                       // ungekürzte Breite (ohne Umbruch) passt oder bricht um
            Assert.True(t.TextWrapping != TextWrapping.NoWrap || t.DesiredSize.Width <= inner.Width, $"„{t.Text}“ ist zu breit");
        }
        Snapshot("01-start");
    }

    [AvaloniaFact]
    public void Opens_renders_and_navigates_with_keyboard()
    {
        Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 8));
        Assert.Equal(8, _vm.PageCount);
        Assert.Equal(8, _vm.Thumbnails.Count);
        Assert.Equal("1", _vm.PageInput);
        Assert.Equal(1, _vm.SidebarTab); // Dokument mit Gliederung -> Gliederung zuerst
        _vm.SidebarTab = 0;
        WaitUntil(() => _vm.Thumbnails[0].Image != null); // Miniatur im Hintergrund gerendert

        Key(Avalonia.Input.Key.PageDown, RawInputModifiers.Control);
        Settle();
        Assert.Equal(1, _vm.CurrentPage);
        Key(Avalonia.Input.Key.End, RawInputModifiers.Control);
        Settle();
        Assert.Equal(7, _vm.CurrentPage);
        Snapshot("02-dokument");
    }

    [AvaloniaFact]
    public void Rotate_delete_undo_redo_via_shortcuts()
    {
        Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 4));
        Key(Avalonia.Input.Key.R, RawInputModifiers.Control);
        WaitUntil(() => _session.Pages[0].Rotation == 90);
        Assert.True(_vm.IsDirty);
        Assert.Contains("•", _vm.WindowTitle);

        _vm.DeletePagesCommand.Execute(null);
        WaitUntil(() => _vm.PageCount == 3);
        Key(Avalonia.Input.Key.Z, RawInputModifiers.Control);
        WaitUntil(() => _vm.PageCount == 4);
        Key(Avalonia.Input.Key.Z, RawInputModifiers.Control);
        WaitUntil(() => _session.Pages[0].Rotation == 0);
        Assert.False(_vm.IsDirty);
        Key(Avalonia.Input.Key.Y, RawInputModifiers.Control);
        WaitUntil(() => _session.Pages[0].Rotation == 90);
        Snapshot("03-gedreht");
    }

    [AvaloniaFact]
    public void Search_finds_hits_and_shows_results()
    {
        Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 6));
        Key(Avalonia.Input.Key.F, RawInputModifiers.Control);
        Settle();
        Assert.Equal(2, _vm.SidebarTab);
        _vm.SearchText = "SuchwortX";
        _vm.RunSearchCommand.Execute(null);
        WaitUntil(() => !_session.Search.IsRunning && _vm.SearchResults.Count == 3);
        Assert.Equal([1, 3, 5], _vm.SearchResults.Select(r => r.Page));
        Assert.StartsWith("Treffer 1 von 3", _vm.SearchStatus);
        Snapshot("04-suche");
    }

    [AvaloniaFact]
    public void Save_writes_changes()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 3);
        Open(path);
        _vm.RotateRightCommand.Execute(null);
        WaitUntil(() => _vm.IsDirty);
        Key(Avalonia.Input.Key.S, RawInputModifiers.Control);
        WaitUntil(() => !_vm.IsDirty && !_session.IsSaving);
        using var reopened = new PdfiumEngine().Open(path).Document;
        Assert.Equal(90, reopened.GetPageInfos()[0].Rotation);
    }

    [AvaloniaFact]
    public void Dark_mode_with_thumbnails()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        try
        {
            Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 6));
            _vm.SidebarTab = 0;
            WaitUntil(() => _vm.Thumbnails.Take(3).All(t => t.Image != null));
            Snapshot("05-dunkel");
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        }
    }
}
