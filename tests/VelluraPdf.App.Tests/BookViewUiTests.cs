using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Controls;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Buchansicht: zwei Seiten nebeneinander.</summary>
public sealed class BookViewUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;

    public BookViewUiTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = new FakeDialogs();
    }

    public void Dispose()
    {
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
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("buch.pdf"), pages));
        WaitUntil(() => _vm.HasDocument);
        Pump(300);
    }

    private PageCanvas Canvas => _window.GetVisualDescendants().OfType<PageCanvas>().Single();

    [AvaloniaFact]
    public void Two_pages_stand_side_by_side_and_page_keys_turn_spreads()
    {
        Open(5);
        _vm.SetPageLayoutCommand.Execute(PageLayout.TwoPage);
        Pump(300);
        var c = Canvas;
        Assert.Equal(PageLayout.TwoPage, c.Layout);
        Rect p0 = c.PageRect(0), p1 = c.PageRect(1), p2 = c.PageRect(2), p4 = c.PageRect(4);
        Assert.Equal(p0.Y, p1.Y);                       // gleiche Zeile
        Assert.True(p0.Right < p1.X);                   // links | rechts mit Fuge
        Assert.InRange(p1.X - p0.Right, PageCanvas.Gap - 1, PageCanvas.Gap + 1);
        Assert.True(p2.Y > p0.Bottom);                  // nächste Doppelseite darunter
        Assert.Equal(p2.X, p0.X);
        Assert.Equal(p4.X, p0.X);                       // letzte, ungerade Seite links
        // Seitenbreite: die Doppelseite füllt die Breite
        var scroller = _window.GetVisualDescendants().OfType<Avalonia.Controls.ScrollViewer>().First(s => s.Name == "Scroller");
        Assert.True(p1.Right - p0.X > scroller.Viewport.Width * 0.85);
        Assert.Equal(0, c.PageAt(p1.Center) - 1);       // Treffer rechts = Seite 2

        _vm.NextPageCommand.Execute(null);
        Pump(200);
        Assert.Equal(2, _vm.CurrentPage);
        _vm.NextPageCommand.Execute(null);
        Pump(200);
        Assert.Equal(4, _vm.CurrentPage);
        _vm.PreviousPageCommand.Execute(null);
        Pump(200);
        Assert.Equal(2, _vm.CurrentPage);

        // Ganze Seite: die ganze Doppelseite passt hinein
        _vm.FitPageCommand.Execute(null);
        Pump(300);
        Assert.True(c.PageRect(2).Height <= scroller.Viewport.Height);
        Assert.True(c.PageRect(3).Right - c.PageRect(2).X <= scroller.Viewport.Width);

        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
            _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "17-buchansicht.png"), new PngBitmapEncoderOptions());

        // Zurück zu Einzelseiten: Seite bleibt
        _vm.SetPageLayoutCommand.Execute(PageLayout.Single);
        Pump(300);
        Assert.Equal(2, _vm.CurrentPage);
        Assert.True(c.PageRect(1).Y > c.PageRect(0).Bottom);
    }

    [AvaloniaFact]
    public void Cover_layout_puts_the_title_right_and_drawing_on_the_right_page_works()
    {
        Open(4);
        _vm.SetPageLayoutCommand.Execute(PageLayout.TwoPageCover);
        _vm.SetZoomPercentCommand.Execute("50");
        _vm.FirstPageCommand.Execute(null);
        Pump(300);
        var c = Canvas;
        double center = c.LeftSpace + (c.ContentWidth - c.LeftSpace) / 2; // Fuge in der Mitte der Fläche rechts der Werkzeugleiste
        Assert.True(c.LeftSpace > 0);
        Assert.True(c.PageRect(0).X > center);          // Titelseite rechts
        Assert.Equal(c.PageRect(1).Y, c.PageRect(2).Y);  // Seiten 2 und 3 nebeneinander
        Assert.True(c.PageRect(1).Right < center);

        // Rechteck auf der rechten Seite (Seite 3) zeichnen: landet dort, nicht auf Seite 2
        _vm.SetToolCommand.Execute(AnnotationTool.Rectangle);
        var r = c.PageRect(2);
        Point At(double x, double y) => c.TranslatePoint(new Point(r.X + x * c.Scale, r.Y + y * c.Scale), _window)!.Value;
        var from = At(100, 100); var to = At(200, 160);
        _window.MouseMove(from);
        _window.MouseDown(from, MouseButton.Left);
        for (int i = 1; i <= 5; i++) { _window.MouseMove(from + (to - from) * (i / 5.0)); Pump(20); }
        _window.MouseUp(to, MouseButton.Left);
        WaitUntil(() => _vm.CanUndo);

        IReadOnlyList<Annotation> On(int page)
        {
            var t = _session.GetAnnotationsAsync(page, page);
            WaitUntil(() => t.IsCompleted);
            return t.Result?.Select(a => a.Annotation).ToList() ?? [];
        }
        Assert.Empty(On(1));
        var rect = Assert.Single(On(2));
        Assert.InRange(rect.Bounds.X0, 95, 105);
        Assert.InRange(rect.Bounds.Y0, 95, 105);
    }
}

/// <summary>Zeilenlogik der Buchansicht (ohne Fenster).</summary>
public sealed class SpreadsTests
{
    [Theory]
    [InlineData(PageLayout.Single, new[] { 0, 1, 2, 3, 4 })]
    [InlineData(PageLayout.TwoPage, new[] { 0, 0, 2, 2, 4 })]
    [InlineData(PageLayout.TwoPageCover, new[] { 0, 1, 1, 3, 3 })]
    public void Row_starts_follow_the_layout(PageLayout layout, int[] starts)
    {
        Assert.Equal(starts, Enumerable.Range(0, 5).Select(p => Spreads.RowStart(p, layout)));
    }

    [Fact]
    public void Stepping_moves_by_whole_spreads_and_stops_at_the_ends()
    {
        Assert.Equal(2, Spreads.Step(0, 1, 5, PageLayout.TwoPage));
        Assert.Equal(2, Spreads.Step(3, 1, 5, PageLayout.TwoPage) - 2); // von Seite 4 (rechts) zur Zeile 5
        Assert.Equal(4, Spreads.Step(4, 1, 5, PageLayout.TwoPage));     // Ende
        Assert.Equal(1, Spreads.Step(0, 1, 5, PageLayout.TwoPageCover)); // Titelseite → 2/3
        Assert.Equal(0, Spreads.Step(2, -1, 5, PageLayout.TwoPageCover));
        Assert.Equal(1, Spreads.RowCount(4, 5, PageLayout.TwoPage));     // letzte Seite allein
        Assert.Equal(1, Spreads.RowCount(0, 5, PageLayout.TwoPageCover));
        Assert.Equal(2, Spreads.RowCount(1, 5, PageLayout.TwoPageCover));
    }
}
