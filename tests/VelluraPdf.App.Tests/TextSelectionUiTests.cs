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
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Text auswählen und kopieren über echte Maus- und Tastatureingaben (Headless).</summary>
public sealed class TextSelectionUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public TextSelectionUiTests()
    {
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

    private void Open(string path)
    {
        _ = _vm.OpenFileAsync(path);
        WaitUntil(() => _vm.HasDocument);
        _vm.SetZoomPercentCommand.Execute("100");
        _vm.FirstPageCommand.Execute(null);
        Pump(300);
    }

    private PageCanvas Canvas => _window.GetVisualDescendants().OfType<PageCanvas>().Single();

    /// <summary>Punkt auf Seite 1 (Anzeige-Koordinaten in Punkten) → Fensterkoordinaten.</summary>
    private Point At(double x, double y)
    {
        var r = Canvas.PageRect(0);
        var p = new Point(r.X + x * Canvas.Scale, r.Y + y * Canvas.Scale);
        return Canvas.TranslatePoint(p, _window)!.Value;
    }

    private void Drag(Point from, Point to)
    {
        _window.MouseMove(from);
        _window.MouseDown(from, MouseButton.Left);
        for (int i = 1; i <= 5; i++)
        {
            _window.MouseMove(from + (to - from) * (i / 5.0));
            Pump(20);
        }
        _window.MouseUp(to, MouseButton.Left);
        Pump(200);
    }

    private void Key(Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        _window.KeyPress(key, mods, PhysicalKey.None, null);
        Pump(50);
    }

    private double? RectangleLeft()
    {
        var task = _session.GetAnnotationsAsync(0, 0);
        WaitUntil(() => task.IsCompleted);
        return task.Result?.Select(r => r.Annotation).SingleOrDefault()?.Bounds.X0;
    }

    [AvaloniaFact]
    public void Dragging_over_text_selects_it_and_ctrl_c_copies()
    {
        Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 2));
        Assert.Equal(AnnotationTool.Select, _vm.Tool);

        // "Seite 1 Inhalt Suchwort": von "S" bis "1"
        Drag(At(73, 95), At(112, 95));
        WaitUntil(() => _vm.HasTextSelection);
        Assert.Equal("Seite 1", _vm.SelectedText!.Span.Text);
        Assert.Equal(0, _vm.SelectedText.Page);
        Assert.NotNull(Canvas.TextSelection);
        Assert.False(_vm.CanUndo); // Auswählen ändert das Dokument nicht
        Assert.False(_vm.IsDirty);

        Key(Avalonia.Input.Key.C, RawInputModifiers.Control);
        WaitUntil(() => _dialogs.Clipboard.Count == 1);
        Assert.Equal("Seite 1", _dialogs.Clipboard[0]);
        Assert.Contains("kopiert", _vm.StatusText);

        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
            _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "14-textauswahl.png"), new PngBitmapEncoderOptions());

        // Esc hebt die Auswahl auf, Strg+C tut dann nichts
        Key(Avalonia.Input.Key.Escape);
        Assert.False(_vm.HasTextSelection);
        Assert.Null(Canvas.TextSelection);
        Key(Avalonia.Input.Key.C, RawInputModifiers.Control);
        Pump(100);
        Assert.Single(_dialogs.Clipboard);
    }

    [AvaloniaFact]
    public void Ctrl_a_selects_the_page_text_with_line_breaks_and_click_clears()
    {
        Open(TestPdf.CreateForm(_tmp.File("form.pdf")));
        _window.MouseMove(At(500, 400));
        _window.MouseDown(At(500, 400), MouseButton.Left); // Fokus in die Dokumentfläche
        _window.MouseUp(At(500, 400), MouseButton.Left);
        Pump(100);

        Key(Avalonia.Input.Key.A, RawInputModifiers.Control);
        WaitUntil(() => _vm.HasTextSelection);
        Assert.Equal("Name:\nZustimmung:\nLand:", _vm.SelectedText!.Span.Text);
        Assert.Equal(3, _vm.SelectedText.Span.Rects.Count);

        _vm.CopyTextCommand.Execute(null);
        WaitUntil(() => _dialogs.Clipboard.Count == 1);
        Assert.Equal(string.Join(Environment.NewLine, "Name:", "Zustimmung:", "Land:"), _dialogs.Clipboard[0]);

        // Klick ohne Ziehen auf eine leere Stelle hebt die Auswahl auf
        _window.MouseDown(At(500, 400), MouseButton.Left);
        _window.MouseUp(At(500, 400), MouseButton.Left);
        Pump(100);
        Assert.False(_vm.HasTextSelection);
    }

    [AvaloniaFact]
    public void Dragging_over_an_annotation_still_moves_it_instead_of_selecting_text()
    {
        Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 1));
        Key(Avalonia.Input.Key.R);
        Drag(At(100, 300), At(250, 400));
        WaitUntil(() => _vm.CanUndo);
        Key(Avalonia.Input.Key.V);

        Drag(At(100, 350), At(130, 380));
        WaitUntil(() => RectangleLeft() is > 125);
        Assert.False(_vm.HasTextSelection);
    }
}
