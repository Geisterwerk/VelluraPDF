using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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

/// <summary>„Anmerkungen und Formulare reduzieren“ über Menü und Dialog.</summary>
public sealed class FlattenUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();
    private static readonly PdfColor Red = new(229, 57, 53);

    public FlattenUiTests()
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

    private int Count(int page)
    {
        var task = _session.GetAnnotationsAsync(page, page);
        WaitUntil(() => task.IsCompleted);
        return task.Result?.Count ?? 0;
    }

    private void Open(string path)
    {
        _ = _vm.OpenFileAsync(path);
        WaitUntil(() => _vm.HasDocument);
        Pump(200);
    }

    private void Annotate()
    {
        foreach (int p in new[] { 0, 1 })
        {
            var t = _vm.AddAnnotation(p, new Annotation(Annotation.NewId(), AnnotationKind.Rectangle, new PdfRect(100, 300, 200, 360), Red));
            WaitUntil(() => t.IsCompleted);
        }
    }

    [AvaloniaFact]
    public void Dialog_offers_scopes_and_flattens_the_current_page_with_undo()
    {
        Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 3));
        Annotate();
        _vm.GoToPage(1);
        Pump(200);
        _vm.Dialogs = new DialogService(_window);

        var task = _vm.FlattenAnnotationsCommand.ExecuteAsync(null);
        WaitUntil(() => _window.OwnedWindows.Count == 1);
        var dialog = _window.OwnedWindows[0];
        Pump(300);
        var radios = dialog.GetVisualDescendants().OfType<RadioButton>().ToList();
        Assert.Equal(["FlattenAll", "FlattenCurrent"], radios.Select(r => r.Name));      // ohne Auswahl keine „Ausgewählte Seiten“
        Assert.Equal(["Alle 3 Seiten", "Nur die aktuelle Seite (Seite 2)"], radios.Select(r => (string)r.Content!));
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("Im Dokument: 2 Anmerkungen.") == true);
        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
            dialog.CaptureRenderedFrame()?.Save(Path.Combine(dir, "reduzieren.png"), new PngBitmapEncoderOptions());

        radios[1].IsChecked = true;
        var confirm = dialog.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Reduzieren");
        confirm.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        WaitUntil(() => task.IsCompleted);
        WaitUntil(() => Count(1) == 0);
        Assert.Equal(1, Count(0));                                    // andere Seite unberührt
        Assert.Equal("Anmerkungen und Formulare auf 1 Seite reduziert", _vm.StatusText);
        Assert.Equal("Anmerkungen und Formulare reduzieren", _session.History.UndoLabel);

        _window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
        WaitUntil(() => Count(1) == 1);
    }

    [AvaloniaFact]
    public void Menu_entry_flattens_all_pages_and_reports_when_there_is_nothing()
    {
        Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 3));
        _vm.FlattenAnnotationsCommand.Execute(null);
        WaitUntil(() => _vm.StatusText == "Das Dokument enthält keine Anmerkungen oder Formularfelder zum Reduzieren");
        Assert.Null(_dialogs.LastFlattenOptions);

        Annotate();
        var item = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(_window).OfType<MenuItem>().FirstOrDefault(m => m.Name == "FlattenMenuItem");
        Assert.NotNull(item);
        Assert.True(item!.IsEnabled);
        item.Command!.Execute(null);
        WaitUntil(() => _dialogs.LastFlattenOptions is not null && Count(0) == 0 && Count(1) == 0);
        Assert.Equal((3, 2, 0), (_dialogs.LastFlattenOptions!.PageCount, _dialogs.LastFlattenOptions.Annotations, _dialogs.LastFlattenOptions.Fields));
        Assert.Equal("Anmerkungen und Formulare auf 2 Seiten reduziert", _vm.StatusText); // Seite 3 ohne Anmerkungen zählt nicht
    }
}
