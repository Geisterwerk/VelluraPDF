using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Controls;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Unterschrift zeichnen, merken und setzen (Headless).</summary>
public sealed class SignatureUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();
    private readonly string _storePath;

    public SignatureUiTests()
    {
        _storePath = _tmp.File("store/signatures.json");
        _vm = new MainViewModel(_session) { Signatures = new SignatureStore(_storePath) };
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

    private void Open()
    {
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("vertrag.pdf"), pages: 2));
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

    /// <summary>Ausdehnung der Striche (die Grenzen der Anmerkung enthalten zusätzlich die halbe Strichstärke).</summary>
    private static PdfRect InkExtent(Annotation a)
    {
        var pts = a.Strokes!.SelectMany(s => s).ToList();
        return new PdfRect(pts.Min(p => p.X), pts.Min(p => p.Y), pts.Max(p => p.X), pts.Max(p => p.Y));
    }

    private PageCanvas Canvas => _window.GetVisualDescendants().OfType<PageCanvas>().Single();

    private Point At(double x, double y)
    {
        var r = Canvas.PageRect(0);
        return Canvas.TranslatePoint(new Point(r.X + x * Canvas.Scale, r.Y + y * Canvas.Scale), _window)!.Value;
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

    /// <summary>Unterschrift im Seitenverhältnis 2:1 (100 × 50).</summary>
    private static SavedSignature Sample(string color = "#1E3A8A") => SavedSignature.FromStrokes(
        [[new PdfPoint(0, 50), new PdfPoint(30, 0), new PdfPoint(60, 50), new PdfPoint(100, 10)]], color, 2.5)!;

    private Button SignatureButton =>
        _window.GetVisualDescendants().OfType<DocumentView>().Single().GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SignatureButton");

    /// <summary>Mausklick auf die Mitte eines Steuerelements – auch in einem Menü (eigene Popup-Ebene).</summary>
    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var p = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseMove(p);
        top.MouseDown(p, MouseButton.Left);
        top.MouseUp(p, MouseButton.Left);
        Pump(100);
    }

    private static Control FlyoutContent(Button button) => (Control)((Flyout)button.Flyout!).Content!;

    [AvaloniaFact]
    public void New_signature_is_remembered_and_placed_by_click()
    {
        Open();
        var button = SignatureButton;
        button.Flyout!.ShowAt(button);
        Pump(300);
        var content = FlyoutContent(button);
        Assert.DoesNotContain(content.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("signature"));

        _dialogs.DrawnSignatures.Enqueue(Sample());
        // Echter Mausklick im Menü (Reihenfolge wie in der App: erst Klick-Ereignis, dann Befehl)
        Click(content.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NewSignatureButton"));
        WaitUntil(() => _vm.Tool == AnnotationTool.Signature);
        Pump(200);
        Assert.False(button.Flyout.IsOpen); // Menü schließt, das Setzen beginnt
        Assert.Single(_vm.SavedSignatures);
        Assert.Single(new SignatureStore(_storePath).Items); // gemerkt

        // Vorschau folgt dem Mauszeiger
        _window.MouseMove(At(300, 400));
        Pump(100);
        Assert.Equal(AnnotationKind.Ink, Canvas.Preview?.Shape.Kind);

        _window.MouseDown(At(300, 400), MouseButton.Left);
        _window.MouseUp(At(300, 400), MouseButton.Left);
        WaitUntil(() => _vm.CanUndo);
        var sig = Assert.Single(Annotations());
        Assert.Equal(AnnotationKind.Ink, sig.Kind);
        Assert.Equal("Unterschrift", sig.Contents);
        Assert.Equal(new PdfColor(0x1E, 0x3A, 0x8A), sig.Color);
        // Standardgröße: 140 breit (2:1 auf max. 70 hoch begrenzt), um den Klickpunkt zentriert
        var ink = InkExtent(sig);
        Assert.InRange(ink.Width, 138, 142);
        Assert.InRange((ink.X0 + ink.X1) / 2, 298, 302);
        Assert.InRange((ink.Y0 + ink.Y1) / 2, 398, 402);
        Assert.Equal(AnnotationTool.Select, _vm.Tool);
        Assert.Contains("Unterschrift eingefügt", _vm.StatusText);

        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
        {
            button.Flyout.ShowAt(button);
            Pump(300);
            var popup = TopLevel.GetTopLevel(FlyoutContent(button));
            (popup is not null && popup != _window ? popup : _window).CaptureRenderedFrame()?.Save(Path.Combine(dir, "16-unterschrift.png"), new PngBitmapEncoderOptions());
            button.Flyout.Hide();
        }

        Run(_vm.UndoCommand.ExecuteAsync(null));
        Assert.Empty(Annotations());
    }

    [AvaloniaFact]
    public void Saved_signature_fits_a_drawn_frame_and_esc_cancels()
    {
        new SignatureStore(_storePath).Add(Sample("#1A1A1A"));
        _vm.Signatures = new SignatureStore(_storePath);
        Open();
        var choice = Assert.Single(_vm.SavedSignatures);

        // Esc bricht das Setzen ab
        _vm.UseSignatureCommand.Execute(choice);
        Assert.Equal(AnnotationTool.Signature, _vm.Tool);
        _window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        Pump(50);
        Assert.Equal(AnnotationTool.Select, _vm.Tool);
        Assert.Null(_vm.PendingSignature);

        // Gespeicherte Unterschrift im Menü anklicken (echter Klick), dann Rahmen 300 × 50 → 100 × 50, mittig
        var button = SignatureButton;
        button.Flyout!.ShowAt(button);
        Pump(300);
        Click(FlyoutContent(button).GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("signature")));
        WaitUntil(() => _vm.Tool == AnnotationTool.Signature);
        Pump(100);
        Assert.False(button.Flyout.IsOpen);
        Drag(At(100, 250), At(400, 300));
        WaitUntil(() => _vm.CanUndo);
        var sig = Assert.Single(Annotations());
        var ink = InkExtent(sig);
        Assert.InRange(ink.Height, 48, 52);
        Assert.InRange(ink.Width, 96, 104);
        Assert.InRange((ink.X0 + ink.X1) / 2, 247, 253);
        Assert.InRange((ink.Y0 + ink.Y1) / 2, 272, 278);
        Assert.Equal(new PdfColor(0x1A, 0x1A, 0x1A), sig.Color);

        // Löschen entfernt sie aus der Liste und der Ablage, die gesetzte Unterschrift bleibt
        _vm.DeleteSignatureCommand.Execute(choice);
        Assert.Empty(_vm.SavedSignatures);
        Assert.Empty(new SignatureStore(_storePath).Items);
        Assert.Single(Annotations());
    }

    [AvaloniaFact]
    public void Signature_dialog_draws_strokes_clears_and_returns_them()
    {
        var dialogs = new DialogService(_window);
        var task = dialogs.DrawSignatureAsync();
        Pump(300);
        var dialog = Assert.Single(_window.OwnedWindows);
        var pad = dialog.GetVisualDescendants().OfType<SignaturePad>().Single();
        var clear = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ClearSignature");
        Assert.True(pad.IsEmpty);
        Assert.False(clear.IsEnabled);

        void Stroke(params (double X, double Y)[] points)
        {
            var p = points.Select(q => pad.TranslatePoint(new Point(q.X, q.Y), dialog)!.Value).ToArray();
            dialog.MouseMove(p[0]);
            dialog.MouseDown(p[0], MouseButton.Left);
            foreach (var q in p.Skip(1)) { dialog.MouseMove(q); Pump(10); }
            dialog.MouseUp(p[^1], MouseButton.Left);
            Pump(50);
        }

        Stroke((40, 120), (90, 40), (140, 120));
        Assert.False(pad.IsEmpty);
        Assert.True(clear.IsEnabled);
        clear.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump(50);
        Assert.True(pad.IsEmpty);

        // Blau wählen, zwei Striche
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "InkBlau")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Stroke((40, 120), (90, 40), (140, 120), (200, 60));
        Stroke((60, 90), (180, 90));
        Assert.Equal(2, pad.Strokes.Count);
        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
            dialog.CaptureRenderedFrame()?.Save(Path.Combine(dir, "15-unterschrift-zeichnen.png"), new PngBitmapEncoderOptions());

        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Übernehmen")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        WaitUntil(() => task.IsCompleted);
        var sig = task.Result!;
        Assert.Equal("#1E3A8A", sig.Color);
        Assert.Equal(2, sig.Strokes.Count);
        Assert.InRange(sig.Width, 155, 165);
        Assert.InRange(sig.Height, 75, 85);

        // Leeres Feld übernehmen = nichts
        task = dialogs.DrawSignatureAsync();
        Pump(300);
        Assert.Single(_window.OwnedWindows).GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Übernehmen")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        WaitUntil(() => task.IsCompleted);
        Assert.Null(task.Result);
    }

    private static void Run(Task task)
    {
        WaitUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }
}
