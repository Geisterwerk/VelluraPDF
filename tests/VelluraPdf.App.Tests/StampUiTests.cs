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

/// <summary>Stempel auswählen, setzen, bearbeiten (Headless, echte Mausklicks).</summary>
public sealed class StampUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public StampUiTests()
    {
        MainViewModel.Today = () => new DateTime(2026, 12, 3);
        _vm = new MainViewModel(_session) { StampWithDate = true };
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = _dialogs;
    }

    public void Dispose()
    {
        MainViewModel.Today = () => DateTime.Today;
        _vm.StampWithDate = true;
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

    private void Open()
    {
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("rechnung.pdf"), pages: 2));
        WaitUntil(() => _vm.HasDocument);
        _vm.SetZoomPercentCommand.Execute("100");
        _vm.FirstPageCommand.Execute(null);
        Pump(300);
    }

    private IReadOnlyList<Annotation> Annotations(int page = 0)
    {
        var task = _session.GetAnnotationsAsync(page, page);
        WaitUntil(() => task.IsCompleted);
        return task.Result?.Select(r => r.Annotation).ToList() ?? [];
    }

    private PageCanvas Canvas => _window.GetVisualDescendants().OfType<PageCanvas>().Single();

    private Point At(double x, double y)
    {
        var r = Canvas.PageRect(0);
        return Canvas.TranslatePoint(new Point(r.X + x * Canvas.Scale, r.Y + y * Canvas.Scale), _window)!.Value;
    }

    private void ClickPage(double x, double y)
    {
        _window.MouseMove(At(x, y));
        _window.MouseDown(At(x, y), MouseButton.Left);
        _window.MouseUp(At(x, y), MouseButton.Left);
        Pump(100);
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

    private Button StampButton =>
        _window.GetVisualDescendants().OfType<DocumentView>().Single().GetVisualDescendants().OfType<Button>().Single(b => b.Name == "StampButton");

    private static Control FlyoutContent(Button button) => (Control)((Flyout)button.Flyout!).Content!;

    /// <summary>Mausklick auf die Mitte eines Steuerelements – auch im Menü (eigene Popup-Ebene).</summary>
    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var p = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseMove(p);
        top.MouseDown(p, MouseButton.Left);
        top.MouseUp(p, MouseButton.Left);
        Pump(100);
    }

    /// <summary>Menü öffnen und den Stempel mit diesem Text anklicken.</summary>
    private void ChooseStamp(string text)
    {
        var button = StampButton;
        button.Flyout!.ShowAt(button);
        Pump(300);
        var item = FlyoutContent(button).GetVisualDescendants().OfType<Button>()
            .Single(b => b.Classes.Contains("stamp") && b.DataContext is StampPreset p && p.Text == text);
        Click(item);
        WaitUntil(() => _vm.Tool == AnnotationTool.Stamp);
        Pump(100);
        Assert.False(button.Flyout.IsOpen);                   // Menü schließt, das Setzen beginnt
    }

    [AvaloniaFact]
    public void Chosen_stamp_follows_the_mouse_and_is_placed_with_todays_date()
    {
        Open();
        ChooseStamp("GEPRÜFT");
        _window.MouseMove(At(300, 400));
        Pump(100);
        Assert.Equal(AnnotationKind.Stamp, Canvas.Preview?.Shape.Kind);

        ClickPage(300, 400);
        WaitUntil(() => _vm.CanUndo);
        var stamp = Assert.Single(Annotations());
        Assert.Equal(AnnotationKind.Stamp, stamp.Kind);
        Assert.Equal("GEPRÜFT\n03.12.2026", stamp.Contents);
        Assert.Equal(PdfColor.FromHex(MainViewModel.StampGreen), stamp.Color);
        var (w, h) = StampLayout.DefaultSize(stamp.Contents);
        Assert.Equal(w, stamp.Bounds.Width, 0);
        Assert.Equal(300, (stamp.Bounds.X0 + stamp.Bounds.X1) / 2, 0);   // um den Klickpunkt zentriert
        Assert.Equal(400, (stamp.Bounds.Y0 + stamp.Bounds.Y1) / 2, 0);
        Assert.Equal(AnnotationTool.Select, _vm.Tool);
        Assert.Contains("Stempel gesetzt", _vm.StatusText);
        Assert.Equal("Stempel hinzufügen", _session.History.UndoLabel);

        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
        {
            Pump(300);
            _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "20-stempel.png"), new PngBitmapEncoderOptions());
            var button = StampButton;
            button.Flyout!.ShowAt(button);
            Pump(300);
            var popup = TopLevel.GetTopLevel(FlyoutContent(button));
            (popup is not null && popup != _window ? popup : _window).CaptureRenderedFrame()?.Save(Path.Combine(dir, "21-stempelmenue.png"), new PngBitmapEncoderOptions());
            button.Flyout.Hide();
        }
    }

    [AvaloniaFact]
    public void Drawn_frame_sets_the_size_date_can_be_switched_off_and_esc_cancels()
    {
        Open();
        // Datum abschalten (Schalter im Menü, Menü bleibt dabei offen)
        var button = StampButton;
        button.Flyout!.ShowAt(button);
        Pump(300);
        Click(FlyoutContent(button).GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "StampDateBox"));
        Assert.False(_vm.StampWithDate);
        Assert.True(button.Flyout.IsOpen);
        button.Flyout.Hide();
        Pump(100);

        ChooseStamp("GENEHMIGT");
        _window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        Pump(50);
        Assert.Equal(AnnotationTool.Select, _vm.Tool);
        Assert.Null(_vm.PendingStamp);

        ChooseStamp("GENEHMIGT");
        Drag(At(100, 500), At(400, 600));
        WaitUntil(() => _vm.CanUndo);
        var stamp = Assert.Single(Annotations());
        Assert.Equal("GENEHMIGT", stamp.Contents);                 // ohne Datum
        Assert.Equal(100, stamp.Bounds.X0, 0);
        Assert.Equal(400, stamp.Bounds.X1, 0);
        Assert.Equal(500, stamp.Bounds.Y0, 0);
        Assert.Equal(600, stamp.Bounds.Y1, 0);
    }

    [AvaloniaFact]
    public void Custom_stamp_and_double_click_edit_change_the_text()
    {
        Open();
        _vm.PenColor = "#1E88E5";
        _dialogs.Texts.Enqueue("Bezahlt");
        var button = StampButton;
        button.Flyout!.ShowAt(button);
        Pump(300);
        Click(FlyoutContent(button).GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CustomStampButton"));
        WaitUntil(() => _vm.Tool == AnnotationTool.Stamp);
        ClickPage(250, 300);
        WaitUntil(() => _vm.CanUndo);
        var stamp = Assert.Single(Annotations());
        Assert.Equal("Bezahlt\n03.12.2026", stamp.Contents);
        Assert.Equal(PdfColor.FromHex("#1E88E5"), stamp.Color);

        // Doppelklick: Text ändern (Datum in der zweiten Zeile bleibt, wenn man es stehen lässt)
        _dialogs.Texts.Enqueue("BEZAHLT\n04.12.2026");
        var c = At((stamp.Bounds.X0 + stamp.Bounds.X1) / 2, (stamp.Bounds.Y0 + stamp.Bounds.Y1) / 2);
        _window.MouseDown(c, MouseButton.Left);
        _window.MouseUp(c, MouseButton.Left);
        _window.MouseDown(c, MouseButton.Left, RawInputModifiers.None);
        _window.MouseUp(c, MouseButton.Left);
        Pump(50);
        // Headless liefert kein DoubleTapped – Bearbeiten wie der Doppelklick-Handler aufrufen
        if (Annotations().Single().Contents != "BEZAHLT\n04.12.2026") Run(_vm.EditAnnotationTextAsync(0, stamp));
        WaitUntil(() => Annotations().Single().Contents == "BEZAHLT\n04.12.2026");
        Assert.Equal(stamp.Bounds, Annotations().Single().Bounds);
        Assert.Equal("Stempel ändern", _session.History.UndoLabel);

        // Zeichen außerhalb der Standardschrift werden abgelehnt
        _dialogs.Texts.Enqueue("ПРОВЕРЕНО");
        Run(_vm.CustomStampCommand.ExecuteAsync(null));
        Assert.Contains(_dialogs.Errors, e => e.Contains("Zeichen nicht darstellbar"));
        Assert.NotEqual(AnnotationTool.Stamp, _vm.Tool);
    }

    private static void Run(Task task)
    {
        var end = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            Pump(10);
        }
        task.GetAwaiter().GetResult();
    }
}
