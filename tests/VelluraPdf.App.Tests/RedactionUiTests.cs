using Avalonia;
using Avalonia.Controls;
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

/// <summary>Schwärzen: vormerken (aufziehen, Suchbegriff, Textauswahl), anwenden, rückgängig.</summary>
public sealed class RedactionUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public RedactionUiTests()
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

    private void Open(int pages)
    {
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("akte.pdf"), pages));
        WaitUntil(() => _vm.HasDocument);
        Pump(300);
    }

    private PageCanvas Canvas => _window.GetVisualDescendants().OfType<PageCanvas>().Single();
    private T Find<T>(string name) where T : Control => _window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var p = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseMove(p);
        top.MouseDown(p, MouseButton.Left);
        top.MouseUp(p, MouseButton.Left);
        Pump(100);
    }

    private Point At(int page, double x, double y)
    {
        var c = Canvas;
        var r = c.PageRect(page);
        return c.TranslatePoint(new Point(r.X + x * c.Scale, r.Y + y * c.Scale), _window)!.Value;
    }

    private void Drag(Point from, Point to)
    {
        _window.MouseMove(from);
        _window.MouseDown(from, MouseButton.Left);
        for (int i = 1; i <= 5; i++) { _window.MouseMove(from + (to - from) * (i / 5.0)); Pump(20); }
        _window.MouseUp(to, MouseButton.Left);
        Pump(100);
    }

    private string PageText(int page)
    {
        var t = _session.GetPageTextAsync(page);
        WaitUntil(() => t.IsCompleted);
        return t.Result.Text;
    }

    [AvaloniaFact]
    public void Marked_areas_are_only_removed_after_applying_and_undo_brings_them_back()
    {
        Open(3);
        _vm.SetZoomPercentCommand.Execute("100");
        _vm.FirstPageCommand.Execute(null);
        Pump(300);
        Assert.False(Find<Border>("RedactionBar").IsVisible);

        Click(Find<Button>("RedactButton"));
        Assert.Equal(AnnotationTool.Redact, _vm.Tool);
        Assert.True(Find<Border>("RedactionBar").IsVisible);

        // Zeile auf Seite 1 aufziehen (Text bei y ≈ 90–105)
        Drag(At(0, 60, 80), At(0, 330, 110));
        Assert.Equal(1, _vm.RedactionCount);
        var mark = Assert.Single(_vm.RedactionMarks[0]);
        Assert.InRange(mark.X0, 58, 62);
        Assert.InRange(mark.Y1, 108, 112);
        Assert.False(_vm.CanUndo);                         // nur vorgemerkt, noch nichts geändert
        Assert.Contains("Seite 1 Inhalt", PageText(0));

        // Klick auf die Vormerkung entfernt sie wieder, erneut aufziehen
        Click(Canvas); // irgendwo daneben: nichts passiert
        _window.MouseMove(At(0, 200, 95));
        _window.MouseDown(At(0, 200, 95), MouseButton.Left);
        _window.MouseUp(At(0, 200, 95), MouseButton.Left);
        Pump(100);
        Assert.Equal(0, _vm.RedactionCount);
        Drag(At(0, 60, 80), At(0, 330, 110));

        // Suchbegriff: „SuchwortX“ steht auf Seite 2
        var box = Find<TextBox>("RedactionTermBox");
        box.Text = "SuchwortX";
        _vm.MarkRedactionTermCommand.Execute(null);
        WaitUntil(() => _vm.RedactionCount == 2);
        Assert.True(_vm.RedactionMarks.ContainsKey(1));

        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
            _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "19-schwaerzen.png"), new PngBitmapEncoderOptions());

        // Anwenden fragt nach und schwärzt
        Click(Find<Button>("ApplyRedactionsButton"));
        WaitUntil(() => _vm.CanUndo);
        Assert.Single(_dialogs.Confirms);
        Assert.Contains("vollständig entfernt", _dialogs.Confirms[0]);
        Assert.Equal(0, _vm.RedactionCount);
        Assert.Equal(AnnotationTool.Select, _vm.Tool);
        WaitUntil(() => PageText(0).Length == 0);
        Assert.Equal("", PageText(1));
        Assert.Contains("Seite 3 Inhalt", PageText(2));

        _vm.UndoCommand.Execute(null);
        WaitUntil(() => PageText(0).Contains("Seite 1 Inhalt"));
        Assert.Contains("SuchwortX", PageText(1));
    }

    [AvaloniaFact]
    public void Selected_text_can_be_marked_from_the_context_menu_and_cancelled()
    {
        Open(2);
        _vm.SetZoomPercentCommand.Execute("100");
        _vm.FirstPageCommand.Execute(null);
        Pump(300);
        Drag(At(0, 70, 95), At(0, 200, 95)); // Text auswählen
        Assert.True(_vm.HasTextSelection);
        Assert.True(_vm.MarkSelectionForRedactionCommand.CanExecute(null));
        _vm.MarkSelectionForRedactionCommand.Execute(null);
        Assert.False(_vm.HasTextSelection);
        Assert.True(_vm.HasRedactions);
        Assert.True(_vm.ShowRedactionBar);

        _dialogs.ConfirmResult = false;                  // Nachfrage abgelehnt: nichts passiert
        _vm.ApplyRedactionsCommand.Execute(null);
        Pump(200);
        Assert.False(_vm.CanUndo);
        Assert.True(_vm.HasRedactions);

        _vm.DiscardRedactionsCommand.Execute(null);
        Assert.False(_vm.HasRedactions);
        Assert.False(_vm.ShowRedactionBar);
        Assert.Contains("Seite 1 Inhalt", PageText(0));
    }
}
