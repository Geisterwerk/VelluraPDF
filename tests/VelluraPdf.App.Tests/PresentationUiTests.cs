using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Präsentationsmodus im Vollbild.</summary>
public sealed class PresentationUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public PresentationUiTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = _dialogs;
    }

    public void Dispose()
    {
        foreach (var w in _window.OwnedWindows.ToList()) w.Close();
        _session.History.Clear();
        _window.Close();
        _session.Dispose();
        _tmp.Dispose();
    }

    private static void Pump(int ms = 150)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        } while (DateTime.UtcNow < end);
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 10_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("Bedingung nicht erfüllt");
            Pump(10);
        }
    }

    private void Open(int pages)
    {
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("vortrag.pdf"), pages));
        WaitUntil(() => _vm.HasDocument);
        Pump(300);
    }

    [AvaloniaFact]
    public void F5_starts_at_the_current_page_and_returns_to_the_last_shown_page()
    {
        Open(6);
        _vm.GoToPage(2);
        Pump(200);
        _dialogs.PresentationEndPage = 4;
        _window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.None, null);
        WaitUntil(() => _dialogs.Presentations.Count == 1);
        Assert.Equal(2, _dialogs.Presentations[0]);
        WaitUntil(() => _vm.CurrentPage == 4);
    }

    [AvaloniaFact]
    public void Presentation_window_turns_pages_with_keys_and_click_and_closes_with_esc()
    {
        Open(5);
        var dialogs = new DialogService(_window);
        var task = dialogs.PresentAsync(_session, 1);
        Pump(300);
        var show = Assert.IsType<PresentationWindow>(Assert.Single(_window.OwnedWindows));
        Assert.Equal(WindowState.FullScreen, show.WindowState);
        Assert.Equal(1, show.Page);
        Assert.Contains("Esc beendet", show.BadgeText);
        Assert.Contains("2 / 5", show.BadgeText);

        void Press(Key key) { show.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null); Pump(30); }
        Press(Key.Right);
        Press(Key.Space);
        Assert.Equal(3, show.Page);
        Assert.Equal("4 / 5", show.BadgeText);
        Press(Key.Left);
        Assert.Equal(2, show.Page);
        Press(Key.End);
        Assert.Equal(4, show.Page);
        Press(Key.Right); // am Ende bleibt es stehen
        Assert.Equal(4, show.Page);
        Press(Key.Home);
        Assert.Equal(0, show.Page);

        var center = new Point(show.Bounds.Width / 2, show.Bounds.Height / 2);
        show.MouseDown(center, MouseButton.Left);
        show.MouseUp(center, MouseButton.Left);
        Pump(30);
        Assert.Equal(1, show.Page);

        // Seite wird in Bildschirmauflösung gerendert
        WaitUntil(() => _session.Render.GetBestAvailable(1) is not null);
        Pump(200);
        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
            show.CaptureRenderedFrame()?.Save(Path.Combine(dir, "18-praesentation.png"), new PngBitmapEncoderOptions());

        Press(Key.Escape);
        WaitUntil(() => task.IsCompleted);
        Assert.Equal(1, task.Result);
        Assert.Empty(_window.OwnedWindows);
    }

    [AvaloniaFact]
    public void Presentation_ends_when_its_document_is_closed()
    {
        Open(3);
        var task = new DialogService(_window).PresentAsync(_session, 0);
        Pump(200);
        Assert.Single(_window.OwnedWindows);
        _session.Close();                                                   // z. B. Tab geschlossen
        WaitUntil(() => task.IsCompleted);
        Assert.Empty(_window.OwnedWindows);
    }
}
