using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Seiten zuschneiden über ViewModel und Dialog (Headless).</summary>
public sealed class CropUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public CropUiTests()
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

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 15_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("Bedingung nicht erfüllt");
            Pump(10);
        }
    }

    private void Open(int pages = 3)
    {
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("doc.pdf"), pages: pages, outline: false));
        WaitUntil(() => _vm.HasDocument);
        Pump(100);
    }

    private bool Run(Task<bool> task)
    {
        WaitUntil(() => task.IsCompleted, 30_000);
        return task.Result;
    }

    [AvaloniaFact]
    public void Cropping_changes_page_size_and_undo_restores_it()
    {
        Open(3);
        var (w, h) = (_session.Pages[0].Width, _session.Pages[0].Height);
        Assert.True(Run(_vm.CropPagesAsync(new CropRequest(new PageMargins(50, 30, 50, 30), "1-2"))));
        WaitUntil(() => _session.Pages[0].Width < w);
        Assert.Equal(w - 60, _session.Pages[1].Width, 1);
        Assert.Equal(h - 100, _session.Pages[1].Height, 1);
        Assert.Equal(w, _session.Pages[2].Width, 1);
        Assert.True(_vm.IsDirty);
        Assert.Contains("2", _vm.StatusText);

        _vm.UndoCommand.Execute(null);
        WaitUntil(() => _session.Pages[0].Width == w);
        Assert.False(_vm.IsDirty);
    }

    [AvaloniaFact]
    public void Removing_the_crop_only_touches_cropped_pages()
    {
        Open(3);
        var w = _session.Pages[0].Width;
        Assert.True(Run(_vm.CropPagesAsync(new CropRequest(new PageMargins(10, 10, 10, 10), "2"))));
        WaitUntil(() => _session.Pages[1].Width < w);

        Assert.False(Run(_vm.CropPagesAsync(new CropRequest(null, "1, 3"))));
        Assert.Equal(VelluraPdf.App.Strings.Crop_NothingToUncrop, _vm.StatusText);

        Assert.True(Run(_vm.CropPagesAsync(new CropRequest(null, "1-3"))));
        WaitUntil(() => _session.Pages[1].Width == w);
        Assert.Equal("Zuschnitt aufheben", _session.History.UndoLabel);
    }

    [AvaloniaFact]
    public void Too_large_margins_are_reported_without_losing_the_history()
    {
        Open(2);
        _vm.RotateRightCommand.Execute(null);
        WaitUntil(() => _vm.IsDirty);
        var h = _session.Pages[1].Height;
        Assert.False(Run(_vm.CropPagesAsync(new CropRequest(new PageMargins(h / 2, 0, h / 2, 0), "1-2"))));
        Assert.Single(_dialogs.Errors);
        Assert.True(_session.History.CanUndo); // Drehen bleibt rückgängig machbar
        Assert.DoesNotContain("zuschneiden", _session.History.UndoLabel);
    }

    [AvaloniaFact]
    public void Command_opens_dialog_with_current_page_preview()
    {
        Open(3);
        _vm.GoToPage(1);
        Pump(100);
        _vm.CropPagesCommand.Execute(null);
        WaitUntil(() => _dialogs.LastCropOptions is not null);
        var o = _dialogs.LastCropOptions!;
        Assert.Equal("2", o.Ranges);
        Assert.Equal(1, o.CurrentPage);
        Assert.False(o.AnyCropped);
        Assert.Equal(_session.Pages[1].Width, o.PageWidth, 1);
        Assert.True(o.Preview.Width > 300); // doppelte Auflösung
    }

    [AvaloniaFact]
    public void Dialog_area_selection_detection_and_validation()
    {
        Open(1);
        _vm.CropPagesCommand.Execute(null);
        WaitUntil(() => _dialogs.LastCropOptions is not null);
        var dialog = new CropDialog(_dialogs.LastCropOptions!);
        dialog.Window.Show();
        Pump(50);
        var crop = dialog.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CropButton");
        var summary = dialog.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "CropSummary");
        Assert.False(crop.IsEnabled); // noch keine Ränder
        Assert.False(dialog.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "UncropButton").IsVisible);

        // Weiße Ränder: Die Testseite hat nur eine Textzeile oben links
        dialog.DetectMargins();
        var m = dialog.Margins;
        Assert.True(m.Bottom > 300 && m.Right > 100, m.ToString());
        Assert.True(crop.IsEnabled, summary.Text);
        Assert.Contains("mm", summary.Text);

        // Bereich in der Vorschau aufziehen
        var overlay = dialog.Window.GetVisualDescendants().OfType<Canvas>().Single(c => c.Name == "CropOverlay");
        dialog.SelectArea(new Rect(0, 0, overlay.Width / 2, overlay.Height / 2));
        var half = _dialogs.LastCropOptions!.PageWidth / 2;
        Assert.InRange(dialog.Margins.Right, half - 1, half); // auf 0,1 mm abgerundet
        Assert.Equal(0, dialog.Margins.Top, 3);
        var request = dialog.BuildRequest();
        Assert.Equal("1", request.Ranges);

        // Zu große Ränder sperren „Zuschneiden“
        dialog.SelectArea(new Rect(0, 0, 3, 3));
        Assert.False(crop.IsEnabled);
        dialog.Window.Close();
    }
}
