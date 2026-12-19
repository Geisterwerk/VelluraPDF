using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Controls;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Werkzeugleiste: eine Spalte, bei wenig Höhe zwei, erst danach Scrollen.</summary>
public sealed class ToolbarLayoutUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;

    public ToolbarLayoutUiTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
    }

    public void Dispose()
    {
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

    private (ToolbarPanel Panel, ScrollViewer Scroll) Toolbar()
    {
        var panel = _window.GetVisualDescendants().OfType<ToolbarPanel>().Single();
        return (panel, panel.FindAncestorOfType<ScrollViewer>()!);
    }

    private void Resize(double height)
    {
        _window.Height = height;
        Pump(200);
        var dir = Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR");
        if (!string.IsNullOrEmpty(dir))
            _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, $"werkzeugleiste-{height}.png"), new PngBitmapEncoderOptions());
    }

    [AvaloniaFact]
    public void Toolbar_uses_two_columns_before_it_scrolls()
    {
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("a.pdf"), 2));
        var end = DateTime.UtcNow.AddSeconds(10);
        while (!_vm.HasDocument && DateTime.UtcNow < end) Pump(10);
        Assert.True(_vm.HasDocument);

        Resize(1000);
        var (panel, scroll) = Toolbar();
        Assert.Equal(1, panel.Columns);
        Assert.True(scroll.Extent.Height <= scroll.Viewport.Height + 0.5);
        double oneColumn = panel.Bounds.Width;

        Resize(620);
        Assert.Equal(2, panel.Columns);
        Assert.True(scroll.Extent.Height <= scroll.Viewport.Height + 0.5); // passt in zwei Spalten, kein Scrollen
        Assert.True(panel.Bounds.Width > oneColumn * 1.8);

        // Alle Werkzeugknöpfe liegen innerhalb der Leiste, keiner überlappt einen anderen
        var buttons = panel.Children.OfType<Button>().Select(b => b.Bounds).ToList();
        Assert.All(buttons, b => Assert.True(b.Right <= panel.Bounds.Width + 0.5 && b.Bottom <= panel.Bounds.Height + 0.5));
        for (int i = 0; i < buttons.Count; i++)
            for (int j = i + 1; j < buttons.Count; j++)
                Assert.False(buttons[i].Intersects(buttons[j]), $"Knöpfe {i} und {j} überlappen");

        Resize(480); // Mindesthöhe: auch zwei Spalten reichen nicht
        Assert.Equal(2, panel.Columns);
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);

        Resize(1000);
        Assert.Equal(1, panel.Columns);
    }

    /// <summary>Linker Rand der ersten Seite und rechter Rand der Werkzeugleiste (Fensterkoordinaten).</summary>
    private (double PageLeft, double ToolbarRight) Edges()
    {
        var canvas = _window.GetVisualDescendants().OfType<PageCanvas>().Single();
        var card = Toolbar().Panel.FindAncestorOfType<Border>()!;
        double pageLeft = canvas.TranslatePoint(canvas.PageRect(0).TopLeft, _window)!.Value.X;
        double toolbarRight = card.TranslatePoint(new Avalonia.Point(card.Bounds.Width, 0), _window)!.Value.X;
        return (pageLeft, toolbarRight);
    }

    [AvaloniaFact]
    public void Pages_start_right_of_the_toolbar_in_every_size_and_zoom()
    {
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("a.pdf"), 2));
        var end = DateTime.UtcNow.AddSeconds(10);
        while (!_vm.HasDocument && DateTime.UtcNow < end) Pump(10);
        Assert.True(_vm.HasDocument);

        foreach (var height in new[] { 1000.0, 620, 480 })
        {
            Resize(height);
            _vm.FitWidthCommand.Execute(null);
            Pump(200);
            var (pageLeft, toolbarRight) = Edges();
            Assert.InRange(pageLeft - toolbarRight, PageCanvas.Gap - 1, PageCanvas.Gap + 1); // Seitenbreite: knapp neben der Leiste
            var scroller = _window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "Scroller");
            Assert.True(scroller.Extent.Width <= scroller.Viewport.Width, $"waagerecht scrollbar: {scroller.Extent.Width} > {scroller.Viewport.Width}");

            _vm.SetZoomPercentCommand.Execute("100");
            Pump(200);
            (pageLeft, toolbarRight) = Edges();
            Assert.True(pageLeft >= toolbarRight + PageCanvas.Gap - 1, $"Seite bei {pageLeft}, Leiste bis {toolbarRight} (Höhe {height})");
        }
    }
}
