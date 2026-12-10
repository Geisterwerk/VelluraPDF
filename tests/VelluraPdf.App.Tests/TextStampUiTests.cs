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

/// <summary>Wasserzeichen und Kopf-/Fußzeilen über ViewModel und Dialog (Headless).</summary>
public sealed class TextStampUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();
    private static readonly PdfColor Gray = new(128, 128, 128);
    private static readonly PdfColor Black = new(0, 0, 0);

    public TextStampUiTests()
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

    private string PageText(int page)
    {
        var task = _session.GetPageTextAsync(page);
        WaitUntil(() => task.IsCompleted);
        return task.Result.Text;
    }

    [AvaloniaFact]
    public void Watermark_and_page_numbers_are_added_in_one_undoable_step()
    {
        Open(3);
        var request = new StampRequest(
            new WatermarkSettings("ENTWURF", WatermarkSize.Medium, true, Gray, 0.3),
            new HeaderFooterSettings("Seite {seite} von {seiten}", HeaderPosition.BottomCenter, 10, 28, 1, Black),
            "1-3");
        Assert.True(Run(_vm.AddStampsAsync(request)));
        WaitUntil(() => _vm.IsDirty);
        Assert.Contains("ENTWURF", PageText(0));
        Assert.Contains("Seite 3 von 3", PageText(2));
        Assert.Equal("Wasserzeichen und Kopf-/Fußzeile hinzufügen", _session.History.UndoLabel);

        _vm.UndoCommand.Execute(null);
        WaitUntil(() => !_vm.IsDirty);
        Assert.DoesNotContain("ENTWURF", PageText(0));
        Assert.DoesNotContain("von 3", PageText(2));
    }

    [AvaloniaFact]
    public void Unsupported_characters_are_reported_without_losing_the_history()
    {
        Open(2);
        _vm.RotateRightCommand.Execute(null);
        WaitUntil(() => _vm.IsDirty);
        var request = new StampRequest(new WatermarkSettings("機密", WatermarkSize.Medium, true, Gray, 0.3), null, "1-2");
        Assert.False(Run(_vm.AddStampsAsync(request)));
        Assert.Single(_dialogs.Errors);
        Assert.True(_session.History.CanUndo);
        Assert.DoesNotContain("hinzufügen", _session.History.UndoLabel);
    }

    [AvaloniaFact]
    public void Menu_commands_open_their_own_dialog_and_remember_the_last_settings()
    {
        Open(3);
        _vm.AddHeaderFooterCommand.Execute(null);
        WaitUntil(() => _dialogs.LastStampDialog is not null);
        Assert.Equal(("header", (object?)null), _dialogs.LastStampDialog);
        var o = _dialogs.LastStampOptions!;
        Assert.Equal("1-3", o.Ranges);
        Assert.Equal("doc.pdf", o.FileName);

        var header = new HeaderFooterSettings("{datei}", HeaderPosition.TopLeft, 9, 20, 1, Black);
        Assert.True(Run(_vm.AddStampsAsync(new StampRequest(null, header, "2"))));
        Assert.Contains("doc.pdf", PageText(1));
        var watermark = new WatermarkSettings("KOPIE", WatermarkSize.Small, false, Gray, 0.5);
        Assert.True(Run(_vm.AddStampsAsync(new StampRequest(watermark, null, "1"))));

        _vm.AddWatermarkCommand.Execute(null);
        WaitUntil(() => _dialogs.LastStampDialog?.Kind == "watermark");
        Assert.Equal(watermark, _dialogs.LastStampDialog!.Value.Last);
        _vm.AddHeaderFooterCommand.Execute(null);
        WaitUntil(() => _dialogs.LastStampDialog?.Kind == "header");
        Assert.Equal(header, _dialogs.LastStampDialog!.Value.Last);
    }

    private StampDialogOptions OptionsForDialog()
    {
        _vm.AddWatermarkCommand.Execute(null);
        WaitUntil(() => _dialogs.LastStampOptions is not null);
        return _dialogs.LastStampOptions!;
    }

    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [AvaloniaFact]
    public void Watermark_dialog_builds_request_and_validates()
    {
        Open(2);
        var dialog = new WatermarkDialog(OptionsForDialog(), null);
        dialog.Window.Show();
        Pump(50);
        var add = Find<Button>(dialog.Window, "AddStampButton");
        Assert.True(add.IsEnabled);
        Assert.DoesNotContain(dialog.Window.GetVisualDescendants().OfType<TextBox>(), t => t.Name == "HeaderText");

        var r = dialog.BuildRequest();
        Assert.Null(r.Header);
        Assert.Equal("ENTWURF", r.Watermark!.Text);
        Assert.True(r.Watermark.Diagonal);
        Assert.Equal(0.3, r.Watermark.Opacity, 3);
        Assert.Equal("1-2", r.Ranges);

        Find<ComboBox>(dialog.Window, "WatermarkLayout").SelectedIndex = 1;
        Find<ComboBox>(dialog.Window, "WatermarkColor").SelectedIndex = 1;
        Pump(20);
        Assert.False(dialog.BuildRequest().Watermark!.Diagonal);
        Assert.Equal(new PdfColor(210, 35, 35), dialog.BuildRequest().Watermark!.Color);

        Find<TextBox>(dialog.Window, "WatermarkText").Text = "Geheim 機";
        Pump(20);
        Assert.False(add.IsEnabled);
        Assert.Contains("機", Find<TextBlock>(dialog.Window, "StampSummary").Text);
        Find<TextBox>(dialog.Window, "WatermarkText").Text = " ";
        Pump(20);
        Assert.False(add.IsEnabled);
        dialog.Window.Close();
    }

    [AvaloniaFact]
    public void Header_dialog_builds_request_and_validates()
    {
        Open(2);
        var last = new HeaderFooterSettings("{seite}", HeaderPosition.TopRight, 12, CropPlanner.ToPoints(15), 3, Black);
        var dialog = new HeaderFooterDialog(OptionsForDialog(), last);
        dialog.Window.Show();
        Pump(50);
        var add = Find<Button>(dialog.Window, "AddStampButton");
        Assert.True(add.IsEnabled);
        Assert.DoesNotContain(dialog.Window.GetVisualDescendants().OfType<TextBox>(), t => t.Name == "WatermarkText");

        var r = dialog.BuildRequest();
        Assert.Null(r.Watermark);
        Assert.Equal(HeaderPosition.TopRight, r.Header!.Position);
        Assert.Equal(3, r.Header.StartNumber);
        Assert.Equal(CropPlanner.ToPoints(15), r.Header.Margin, 3);

        Find<ComboBox>(dialog.Window, "HeaderPosition").SelectedIndex = 4;
        Find<TextBox>(dialog.Window, "RangesBox").Text = "2";
        Pump(20);
        r = dialog.BuildRequest();
        Assert.Equal(HeaderPosition.BottomCenter, r.Header!.Position);
        Assert.Equal("2", r.Ranges);
        Assert.Contains(VelluraPdf.App.Strings.Stamp_PreviewPageNotChosen, Find<TextBlock>(dialog.Window, "StampSummary").Text);

        Find<TextBox>(dialog.Window, "HeaderText").Text = "";
        Pump(20);
        Assert.False(add.IsEnabled);
        dialog.Window.Close();
    }
}
