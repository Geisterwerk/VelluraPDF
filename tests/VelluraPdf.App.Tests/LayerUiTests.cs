using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Tab „Ebenen“: Ebenen nur für die Ansicht ein- und ausblenden.</summary>
public sealed class LayerUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public LayerUiTests()
    {
        _vm = new MainViewModel(_session) { Dialogs = _dialogs };
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
    }

    public void Dispose()
    {
        _session.History.Clear();
        _window.Close();
        _session.Dispose();
        _tmp.Dispose();
    }

    private static void Pump(int ms = 100)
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

    /// <summary>Ist das Rechteck im aktuellen Seitenbild gezeichnet?</summary>
    private bool Drawn(PdfRect area)
    {
        var task = _session.Worker.Run(WorkPriority.View, () => _session.Document!.Render(0, 1));
        WaitUntil(() => task.IsCompleted);
        var img = task.Result;
        int x = (int)((area.X0 + area.X1) / 2), y = (int)((area.Y0 + area.Y1) / 2), i = y * img.Stride + x * 4;
        return img.Pixels[i] < 200 || img.Pixels[i + 1] < 200 || img.Pixels[i + 2] < 200;
    }

    private void Click(Control c)
    {
        var p = c.TranslatePoint(new Point(10, c.Bounds.Height / 2), _window)!.Value;
        _window.MouseDown(p, MouseButton.Left);
        _window.MouseUp(p, MouseButton.Left);
        Pump(50);
    }

    [AvaloniaFact]
    public void Layers_tab_switches_layers_without_marking_the_document_changed()
    {
        var path = TestPdf.CreateLayers(_tmp.File("plan.pdf"));
        _ = _vm.OpenFileAsync(path);
        WaitUntil(() => _vm.HasDocument && _vm.HasLayers);
        var tab = _window.FindControl<TabItem>("LayersTabItem")!;
        Assert.True(tab.IsVisible);
        _vm.SidebarTab = MainViewModel.LayersTab;
        Pump(300);
        Assert.Equal(["Plan", "Grundriss", "Maße", "Notizen"], _vm.Layers.Select(l => l.Name));
        Assert.True(_vm.Layers[0].IsHeading);
        var boxes = _window.FindControl<ItemsControl>("LayerList")!.GetVisualDescendants().OfType<CheckBox>().Where(c => c.IsVisible).ToList();
        Assert.Equal(3, boxes.Count);
        Assert.False(boxes[1].IsChecked);                         // „Maße“ anfangs aus
        Assert.False(Drawn(TestPdf.LayerLayout.Dimensions));

        Click(boxes[1]);                                          // „Maße“ einblenden
        WaitUntil(() => Drawn(TestPdf.LayerLayout.Dimensions) && _vm.StatusText.StartsWith("Ebene")); // die Meldung folgt nach dem Zeichnen
        Assert.Equal("Ebene „Maße“ eingeblendet", _vm.StatusText);
        Assert.False(_vm.IsDirty);
        Assert.False(_session.History.CanUndo);
        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
        {
            Pump(800);
            _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "ebenen.png"), new PngBitmapEncoderOptions());
        }

        // Bearbeiten, Rückgängig und Speichern lassen die Ansicht umgeschaltet
        var add = _vm.AddAnnotation(0, new Annotation(Annotation.NewId(), AnnotationKind.Rectangle, new PdfRect(400, 400, 500, 500), new PdfColor(0, 0, 0)));
        WaitUntil(() => add.IsCompleted && _vm.IsDirty);
        _dialogs.SavePaths.Enqueue(path);
        _vm.SaveCommand.Execute(null);
        WaitUntil(() => !_vm.IsDirty && !_session.IsSaving);
        Assert.True(Drawn(TestPdf.LayerLayout.Dimensions));
        Assert.True(_vm.Layers[2].IsVisible);
        _vm.UndoCommand.Execute(null);
        WaitUntil(() => _vm.IsDirty);
        Assert.True(Drawn(TestPdf.LayerLayout.Dimensions));

        using var saved = new PdfiumEngine().Open(path).Document;
        Assert.False(saved.GetLayers().Single(l => l.Name == "Maße").Visible); // Datei: ursprüngliche Sichtbarkeit
    }

    [AvaloniaFact]
    public void Tab_is_hidden_for_documents_without_layers()
    {
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("a.pdf"), pages: 1));
        WaitUntil(() => _vm.HasDocument);
        Pump(300);
        Assert.False(_vm.HasLayers);
        Assert.False(_window.FindControl<TabItem>("LayersTabItem")!.IsVisible);
    }
}
