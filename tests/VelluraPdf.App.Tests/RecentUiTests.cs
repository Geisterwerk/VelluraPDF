using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

public sealed class RecentUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public RecentUiTests()
    {
        _vm = new MainViewModel(_session) { Recent = new RecentFiles(_tmp.File("store/recent.json")) };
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

    private static void Run(Task task, int timeoutMs = 15_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        }
        task.GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
    }

    private void Pump(int ms = 300)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        }
    }

    [AvaloniaFact]
    public void Start_screen_lists_recent_files_and_resumes_last_page()
    {
        var a = TestPdf.Create(_tmp.File("bericht.pdf"), pages: 6);
        var b = TestPdf.Create(_tmp.File("notizen.pdf"), pages: 2);
        Assert.False(_vm.HasRecent);

        Assert.True(Run2(_vm.OpenFileAsync(a)));
        Pump();
        _vm.GoToPage(4);
        Pump();
        Run(_vm.CloseDocumentCommand.ExecuteAsync(null));
        Assert.True(Run2(_vm.OpenFileAsync(b)));
        Run(_vm.CloseDocumentCommand.ExecuteAsync(null));
        Pump();

        // Startbildschirm: neueste Datei zuerst
        var panel = _window.FindControl<Border>("RecentPanel")!;
        Assert.True(panel.IsEffectivelyVisible);
        Assert.Equal(["notizen.pdf", "bericht.pdf"], _vm.RecentItems.Select(i => i.Name));
        var buttons = panel.GetVisualDescendants().OfType<Button>().Where(x => x.Classes.Contains("recent")).ToList();
        Assert.Equal(2, buttons.Count);
        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
            _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "09-zuletzt.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());

        // Klick auf „bericht.pdf“ öffnet sie wieder auf Seite 5
        buttons[1].Command!.Execute(buttons[1].CommandParameter);
        Pump(1500);
        Assert.True(_vm.HasDocument);
        Assert.Equal("bericht.pdf", _vm.FileName);
        Assert.Equal(4, _vm.CurrentPage);
        Assert.Contains("Seite 5", _vm.StatusText);
        Assert.Equal("bericht.pdf", _vm.RecentItems[0].Name);
    }

    [AvaloniaFact]
    public void Recent_list_stays_enabled_while_a_file_opens()
    {
        var b = TestPdf.Create(_tmp.File("notizen.pdf"), pages: 2);
        Assert.True(Run2(_vm.OpenFileAsync(b)));
        var a = TestPdf.Create(_tmp.File("bericht.pdf"), pages: 6);
        Assert.True(Run2(_vm.OpenFileAsync(a)));
        Pump();
        _vm.GoToPage(3);
        Pump();
        Run(_vm.CloseDocumentCommand.ExecuteAsync(null));
        Pump();

        // Alle Einträge teilen sich einen Befehl. Läuft er, dürfen die übrigen Knöpfe nicht deaktiviert werden –
        // Fluent hinterlegt deaktivierte Knöpfe grau, die ganze Liste sah dann markiert aus.
        List<Button> Buttons() => _window.FindControl<Border>("RecentPanel")!.GetVisualDescendants().OfType<Button>().Where(x => x.Classes.Contains("recent")).ToList();
        Assert.Equal(2, Buttons().Count);
        var running = _vm.OpenRecentCommand.ExecuteAsync(a);
        Assert.True(_vm.OpenRecentCommand.IsRunning);
        Assert.All(Buttons(), x => Assert.True(x.IsEffectivelyEnabled));
        Run(running);
        Pump(1000);
        Assert.True(_vm.HasDocument);
        Assert.Equal(3, _vm.CurrentPage);

        _vm.SidebarTab = 0;
        Pump(500);
        var thumbs = _window.FindControl<ListBox>("ThumbList")!;
        Assert.Equal([3], thumbs.Selection.SelectedIndexes.ToList());
        Assert.Single(_window.Tabs.Items);
    }

    [AvaloniaFact]
    public void Missing_file_is_removed_with_message()
    {
        var a = TestPdf.Create(_tmp.File("weg.pdf"), pages: 1);
        Assert.True(Run2(_vm.OpenFileAsync(a)));
        Run(_vm.CloseDocumentCommand.ExecuteAsync(null));
        File.Delete(a);

        Run(_vm.OpenRecentCommand.ExecuteAsync(a));
        Assert.False(_vm.HasDocument);
        Assert.Single(_dialogs.Errors);
        Assert.False(_vm.HasRecent);
        Assert.Empty(new RecentFiles(_tmp.File("store/recent.json")).Items);
    }

    [AvaloniaFact]
    public void Save_as_records_new_name()
    {
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        Assert.True(Run2(_vm.OpenFileAsync(a)));
        _dialogs.SavePaths.Enqueue(_tmp.File("kopie.pdf"));
        Run(_vm.SaveAsCommand.ExecuteAsync(null));
        Assert.Equal(["kopie.pdf", "a.pdf"], _vm.RecentItems.Select(i => i.Name));
    }

    private static bool Run2(Task<bool> t) { Run(t); return t.Result; }
}
