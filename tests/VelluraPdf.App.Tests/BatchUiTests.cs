using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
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

/// <summary>Stapelverarbeitung (Headless): Menü, Ablauf mit Zusammenfassung, Dialog-Prüfung.</summary>
public sealed class BatchUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public BatchUiTests()
    {
        _tabs = new TabsViewModel(() => new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Dialogs = _dialogs });
        _tabs.Add(new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Dialogs = _dialogs });
        _window = new MainWindow { Width = 1280, Height = 860 };
        _window.Tabs = _tabs;
        _window.Show();
    }

    public void Dispose()
    {
        foreach (var t in _tabs.Items) t.Session.History.Clear();
        _window.Close();
        _tabs.DisposeAll();
        _tmp.Dispose();
    }

    private static void Pump(int ms = 50)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        } while (DateTime.UtcNow < end);
    }

    private static T Run<T>(Task<T> task, int timeoutMs = 60_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            Pump(5);
        }
        Dispatcher.UIThread.RunJobs();
        return task.GetAwaiter().GetResult();
    }

    private static void Run(Task task) => Run(task.ContinueWith(t => { t.GetAwaiter().GetResult(); return true; }));
    private MainViewModel Open(string path)
    {
        Run(_tabs.OpenAsync([path]));
        var vm = _tabs.Current!;
        Assert.True(vm.HasDocument);
        return vm;
    }

    [AvaloniaFact]
    public void Menu_works_without_document_and_runs_batch()
    {
        var item = _window.FindControl<MenuItem>("BatchMenuItem")!;
        Assert.True(item.IsEnabled);
        var vm = _tabs.Current!;
        Assert.False(vm.HasDocument);
        Assert.True(vm.BatchProcessCommand.CanExecute(null));

        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        var b = TestPdf.Create(_tmp.File("b.pdf"), pages: 1, password: "pw");
        var folder = Path.Combine(_tmp.Path, "aus");
        _dialogs.BatchResults.Enqueue(o => new BatchRequest([a, b],
            new BatchOptions(folder, "-wz", Watermark: new WatermarkSettings("INTERN", WatermarkSize.Small, true, new PdfColor(128, 128, 128), 0.3))));
        var opened = new List<string>();
        var previous = MainViewModel.OpenFileExternally;
        MainViewModel.OpenFileExternally = opened.Add;
        try
        {
            Run(vm.BatchProcessCommand.ExecuteAsync(null));
        }
        finally { MainViewModel.OpenFileExternally = previous; }
        Assert.Empty(_dialogs.LastBatchOptions!.Files);
        Assert.True(File.Exists(Path.Combine(folder, "a-wz.pdf")));
        Assert.Contains("1 von 2", _dialogs.Confirms.Last());
        Assert.Contains("b.pdf", _dialogs.Confirms.Last());
        Assert.Equal([folder], opened);
        Assert.False(vm.IsBatchRunning);

        // mit offenem Dokument: Datei und Ordner vorgeschlagen, Wasserzeichen gemerkt
        var doc = Open(a);
        Run(doc.BatchProcessCommand.ExecuteAsync(null));
        Assert.Equal([a], _dialogs.LastBatchOptions!.Files);
        Assert.Equal(_tmp.Path, _dialogs.LastBatchOptions.Folder);
        Assert.Equal("INTERN", _dialogs.LastBatchOptions.LastWatermark?.Text);
    }

    [AvaloniaFact]
    public void All_failed_shows_error()
    {
        var vm = _tabs.Current!;
        var broken = _tmp.File("kaputt.pdf");
        File.WriteAllText(broken, "nein");
        Run(vm.RunBatchAsync(new BatchRequest([broken], new BatchOptions(_tmp.Path, "-x", Compression: new(150, 75)))));
        Assert.Contains("Keine der Dateien", _dialogs.Errors.Last());
        Assert.Contains("kaputt.pdf", _dialogs.Errors.Last());
    }

    [AvaloniaFact]
    public void Dialog_validates_steps()
    {
        var dialog = new BatchDialog(new BatchDialogOptions([], _tmp.Path, null, null));
        dialog.Window.Show();
        Pump();
        T Find<T>(string name) where T : Control => dialog.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        Assert.False(Find<CheckBox>("BatchOcr").IsEnabled);
        Assert.Null(dialog.Build());
        Assert.Equal(Strings.Batch_ErrNoFiles, dialog.Problem);
        Assert.False(Find<Button>("BatchStartButton").IsEnabled);

        dialog.Files.Add(_tmp.File("a.pdf"));
        Assert.Null(dialog.Build());
        Assert.Equal(Strings.Batch_ErrNoSteps, dialog.Problem);

        Find<CheckBox>("BatchProtect").IsChecked = true;
        Assert.Null(dialog.Build());
        Assert.Equal(Strings.Batch_ErrPassword, dialog.Problem);
        Find<TextBox>("BatchPassword").Text = "geheim";
        Find<TextBox>("BatchRepeat").Text = "geheimx";
        Assert.Null(dialog.Build());
        Assert.Equal(Strings.Batch_ErrRepeat, dialog.Problem);
        Find<TextBox>("BatchRepeat").Text = "geheim";

        Find<CheckBox>("BatchWatermark").IsChecked = true;
        Find<TextBox>("BatchWatermarkText").Text = "  ";
        Assert.Null(dialog.Build());
        Assert.Equal(Strings.Batch_ErrWatermark, dialog.Problem);
        Find<TextBox>("BatchWatermarkText").Text = "Kopie";
        Find<CheckBox>("BatchCompress").IsChecked = true;
        Find<TextBox>("BatchSuffix").Text = "a/b";
        Assert.Null(dialog.Build());
        Assert.Equal(Strings.Batch_ErrSuffix, dialog.Problem);
        Find<TextBox>("BatchSuffix").Text = "_neu";
        Pump();
        Assert.True(Find<Button>("BatchStartButton").IsEnabled);

        var r = dialog.Build()!;
        Assert.Equal([_tmp.File("a.pdf")], r.Files);
        Assert.Equal(("_neu", "Kopie", "geheim"), (r.Options.Suffix, r.Options.Watermark!.Text, r.Options.Protection!.OpenPassword));
        Assert.Equal(CompressionPreset.All[1].Options, r.Options.Compression);
        Assert.False(r.Options.RecognizeText);
        dialog.Window.Close();
    }
}
