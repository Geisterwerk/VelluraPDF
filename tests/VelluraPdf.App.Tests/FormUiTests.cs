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

/// <summary>Formulare über echte Maus- und Tastatureingaben ausfüllen (Headless).</summary>
public sealed class FormUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public FormUiTests()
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

    private void OpenForm()
    {
        _ = _vm.OpenFileAsync(TestPdf.CreateForm(_tmp.File("formular.pdf")));
        WaitUntil(() => _vm.HasDocument);
        _vm.SetZoomPercentCommand.Execute("100");
        _vm.FirstPageCommand.Execute(null);
        WaitUntil(() => _vm.FormFieldsOf(0).Count == 3);
        Pump(200);
    }

    private PageCanvas Canvas => _window.GetVisualDescendants().OfType<PageCanvas>().Single();

    private Point At((double X, double Y) p)
    {
        var r = Canvas.PageRect(0);
        return Canvas.TranslatePoint(new Point(r.X + p.X * Canvas.Scale, r.Y + p.Y * Canvas.Scale), _window)!.Value;
    }

    private void Click((double X, double Y) p)
    {
        var pt = At(p);
        _window.MouseMove(pt);
        _window.MouseDown(pt, MouseButton.Left);
        _window.MouseUp(pt, MouseButton.Left);
        Pump(150);
    }

    private void Key(Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        _window.KeyPress(key, mods, PhysicalKey.None, null);
        Pump(60);
    }

    private FormField Field(string name)
    {
        var task = _session.GetFormFieldsAsync(0);
        WaitUntil(() => task.IsCompleted);
        return task.Result!.Single(f => f.Name == name);
    }

    [AvaloniaFact]
    public void Text_field_is_filled_with_keyboard_and_marks_document_dirty()
    {
        OpenForm();
        Assert.False(_vm.IsDirty);
        Click(TestPdf.FormLayout.Name);
        WaitUntil(() => _vm.FormFocused);

        _window.KeyTextInput("Hans");
        Key(Avalonia.Input.Key.H); // Werkzeug-Kürzel darf im Feld nicht greifen
        _window.KeyTextInput("h");
        Key(Avalonia.Input.Key.Back);
        Pump(100);
        Assert.Equal(AnnotationTool.Select, _vm.Tool);
        Assert.True(_vm.IsDirty);
        Assert.Contains("•", _vm.WindowTitle);

        Key(Avalonia.Input.Key.Escape);
        WaitUntil(() => !_vm.FormFocused);
        Assert.Equal("Hans", Field("Name").Value);

        // Ohne Fokus gelten die Kürzel wieder.
        Key(Avalonia.Input.Key.H);
        Assert.Equal(AnnotationTool.Highlight, _vm.Tool);
    }

    [AvaloniaFact]
    public void Checkbox_toggles_by_click_and_filled_form_is_saved()
    {
        OpenForm();
        Click(TestPdf.FormLayout.Zustimmung);
        WaitUntil(() => Field("Zustimmung").IsChecked);
        Assert.True(_vm.IsDirty);

        Click(TestPdf.FormLayout.Name);
        WaitUntil(() => _vm.FormFocused);
        _window.KeyTextInput("Ana Lima");
        Key(Avalonia.Input.Key.A, RawInputModifiers.Control); // alles markieren …
        _window.KeyTextInput("Bea");                           // … und ersetzen
        Pump(100);
        Click(TestPdf.FormLayout.Outside); // Klick daneben beendet die Eingabe
        WaitUntil(() => !_vm.FormFocused);
        Assert.Equal("Bea", Field("Name").Value);

        var target = _tmp.File("ausgefuellt.pdf");
        _dialogs.SavePaths.Enqueue(target);
        _vm.SaveAsCommand.Execute(null);
        WaitUntil(() => !_vm.IsDirty && !_session.IsSaving);
        using (var doc = new PdfiumEngine().Open(target).Document)
        {
            var fields = doc.GetFormFields(0);
            Assert.Equal("Bea", fields.Single(f => f.Name == "Name").Value);
            Assert.True(fields.Single(f => f.Name == "Zustimmung").IsChecked);
        }

        var dir = Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR");
        if (!string.IsNullOrEmpty(dir))
        {
            Click(TestPdf.FormLayout.Name);
            WaitUntil(() => _vm.FormFocused);
            Key(Avalonia.Input.Key.End);
            _window.KeyTextInput(" Beispiel");
            Pump(800);
            _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "10-formular.png"), new PngBitmapEncoderOptions());
        }
    }

    [AvaloniaFact]
    public void Undo_while_typing_affects_only_the_field()
    {
        OpenForm();
        Click(TestPdf.FormLayout.Name);
        WaitUntil(() => _vm.FormFocused);
        _window.KeyTextInput("abc");
        Pump(100);
        Key(Avalonia.Input.Key.Z, RawInputModifiers.Control);
        Key(Avalonia.Input.Key.Escape);
        WaitUntil(() => !_vm.FormFocused);
        Assert.NotEqual("abc", Field("Name").Value);
        Assert.False(_vm.CanUndo); // globaler Verlauf unberührt
    }
}
