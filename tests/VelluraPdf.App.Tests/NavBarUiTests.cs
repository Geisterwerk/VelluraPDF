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

/// <summary>Schwebende Navigations- und Zoomleiste: blendet sich aus und lässt Platz unter der letzten Seite.</summary>
public sealed class NavBarUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;

    public NavBarUiTests()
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

    private DocumentView View => _window.GetVisualDescendants().OfType<DocumentView>().First(v => v.IsEffectivelyVisible);
    private Border Bar => View.FindControl<Border>("NavBar")!;
    private ScrollViewer Scroller => View.FindControl<ScrollViewer>("Scroller")!;
    private PageCanvas Canvas => View.FindControl<PageCanvas>("Canvas")!;

    private void Open(int pages)
    {
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("nav.pdf"), pages));
        WaitUntil(() => _vm.HasDocument);
        Pump(300);
    }

    /// <summary>Punkt in der Dokumentfläche (Fensterkoordinaten), <paramref name="fromBottom"/> über ihrem unteren Rand.</summary>
    private Point InView(double fromBottom)
    {
        var v = View;
        return v.TranslatePoint(new Point(v.Bounds.Width / 2, v.Bounds.Height - fromBottom), _window)!.Value;
    }

    [AvaloniaFact]
    public void Bar_fades_after_idle_and_returns_when_mouse_nears_bottom()
    {
        Open(3);
        View.ShowNavBar();
        Assert.True(View.IsNavBarShown);

        // Ruhezeit abgelaufen (den Zeitgeber treibt der Headless-Betrieb nicht zuverlässig an)
        View.HideNavBarIfIdle();
        Assert.False(View.IsNavBarShown);
        Pump(300);
        Assert.Equal(0, Bar.Opacity);
        Assert.False(Bar.IsHitTestVisible);

        // Maus mitten im Dokument: bleibt aus
        _window.MouseMove(InView(View.Bounds.Height / 2));
        Pump(50);
        Assert.False(View.IsNavBarShown);

        // Maus im unteren Bereich: kommt wieder
        _window.MouseMove(InView(40));
        Pump(50);
        Assert.True(View.IsNavBarShown);
        Assert.True(Bar.IsHitTestVisible);
    }

    [AvaloniaFact]
    public void Bar_stays_while_page_number_is_being_typed()
    {
        Open(3);
        View.ShowNavBar();
        View.FindControl<TextBox>("PageBox")!.Focus();
        Pump(50);
        View.HideNavBarIfIdle();
        Assert.True(View.IsNavBarShown);

        Scroller.Focus();
        Pump(50);
        View.HideNavBarIfIdle();
        Assert.False(View.IsNavBarShown);
    }

    [AvaloniaFact]
    public void Scrolling_hides_bar_and_zooming_shows_it()
    {
        Open(5);
        _window.MouseMove(InView(View.Bounds.Height / 2));
        View.ShowNavBar();
        _window.MouseWheel(InView(View.Bounds.Height / 2), new Vector(0, -1));
        Pump(50);
        Assert.True(Scroller.Offset.Y > 0);
        Assert.False(View.IsNavBarShown);

        _vm.ZoomInCommand.Execute(null);
        Pump(50);
        Assert.True(View.IsNavBarShown);
    }

    [AvaloniaFact]
    public void Bottom_of_last_page_can_be_scrolled_above_the_bar()
    {
        Open(2);
        View.ShowNavBar();
        Pump(100);
        Assert.True(Bar.Bounds.Height > 0);
        Assert.InRange(Canvas.BottomSpace, Bar.Bounds.Height, Bar.Bounds.Height + Bar.Margin.Bottom + 1);

        Scroller.Offset = new Vector(0, Scroller.Extent.Height);
        Pump(100);
        // Unterkante der letzten Seite in Viewport-Koordinaten liegt oberhalb der Leiste
        double pageBottom = Canvas.PageRect(1).Bottom - Scroller.Offset.Y;
        double barTop = Bar.TranslatePoint(default, Scroller)!.Value.Y;
        Assert.True(pageBottom <= barTop, $"Seitenende {pageBottom} liegt unter Leistenoberkante {barTop}");
    }
}
