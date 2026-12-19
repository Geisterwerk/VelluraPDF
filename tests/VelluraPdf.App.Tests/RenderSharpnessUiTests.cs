using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Controls;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>
/// Seitenbilder werden bei jedem Zoom pixelgenau gezeichnet: Jedes Bildpixel landet unverändert auf genau einem
/// Bildschirmpixel – sonst interpoliert die Grafik und Text wirkt verwaschen.
/// </summary>
public sealed class RenderSharpnessUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;

    public RenderSharpnessUiTests()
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

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 10_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("Bedingung nicht erfüllt");
            Pump(10);
        }
    }

    private PageCanvas Canvas => _window.GetVisualDescendants().OfType<PageCanvas>().Single();

    private static (int W, int H, byte[] Px) Pixels(Bitmap b)
    {
        var (w, h) = (b.PixelSize.Width, b.PixelSize.Height);
        var buffer = new byte[w * h * 4];
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try { b.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), buffer.Length, w * 4); }
        finally { handle.Free(); }
        return (w, h, buffer);
    }

    [AvaloniaTheory]
    [InlineData("100", 0)]
    [InlineData("137", 0)]
    [InlineData("137", 1)]
    [InlineData("83", 1)]
    [InlineData("width", 1)]
    public void Page_images_are_drawn_pixel_for_pixel(string zoom, int page)
    {
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("a.pdf"), 3));
        WaitUntil(() => _vm.HasDocument);
        if (zoom == "width") _vm.FitWidthCommand.Execute(null);
        else _vm.SetZoomPercentCommand.Execute(zoom);
        Pump(200);
        if (page > 0) _vm.GoToPage(page);
        Pump(200);

        var canvas = Canvas;
        double renderScale = canvas.Scale * canvas.RenderScaling;
        WaitUntil(() => { canvas.InvalidateVisual(); return _session.Render.GetCached(page, renderScale) is not null; });
        Pump(200);
        var image = _session.Render.GetCached(page, renderScale)!;

        var frame = _window.CaptureRenderedFrame()!;
        var (fw, fh, fpx) = Pixels(frame);
        var (iw, ih, ipx) = Pixels(image);
        double rs = canvas.RenderScaling;
        var origin = canvas.TranslatePoint(canvas.PageRect(page).TopLeft, _window)!.Value;
        int ox = (int)Math.Round(origin.X * rs), oy = (int)Math.Round(origin.Y * rs);

        // Inneres der Seite, soweit im Fenster frei sichtbar: ohne Seitenränder, Werkzeug- und Tableiste oben,
        // schwebende Werkzeugleiste links, Navigationsleiste unten und Bildlaufleiste rechts
        // (die Leiste ist je nach Fensterhöhe ein- oder zweispaltig: rechter Rand aus ihrem Rahmen)
        var toolbar = _window.GetVisualDescendants().OfType<ToolbarPanel>().Single().FindAncestorOfType<Border>()!;
        int toolbarRight = (int)Math.Ceiling(toolbar.TranslatePoint(new Point(toolbar.Bounds.Width, 0), _window)!.Value.X * rs) + 10;
        int x0 = Math.Max(4, toolbarRight - ox), y0 = Math.Max(4, 95 - oy);
        int x1 = Math.Min(iw - 4, fw - 20 - ox), y1 = Math.Min(ih - 4, fh - 110 - oy);
        Assert.True(x1 - x0 > 200 && y1 - y0 > 100, $"zu wenig sichtbar: {x0}..{x1} × {y0}..{y1}");
        int differing = 0, inked = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = (y * iw + x) * 4, f = ((y + oy) * fw + x + ox) * 4;
                if (ipx[i] < 250) inked++;
                if (Math.Abs(ipx[i] - fpx[f]) > 3 || Math.Abs(ipx[i + 1] - fpx[f + 1]) > 3 || Math.Abs(ipx[i + 2] - fpx[f + 2]) > 3) differing++;
            }
        Assert.True(inked > 50, "kein Text im geprüften Bereich");
        Assert.True(differing == 0, $"{differing} Pixel weichen ab (Zoom {zoom}, Seite {page + 1}, Ursprung {origin.X:0.###}/{origin.Y:0.###}, Bild {iw}×{ih}, Fläche {canvas.PageRect(page).Width:0.###})");
    }
}
