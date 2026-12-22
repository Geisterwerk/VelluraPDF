using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Speichern (Headless): Rückfragen und Sperren, bevor eine Datei ersetzt wird.</summary>
public sealed class DataLossUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public DataLossUiTests()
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
    public void A_file_open_in_another_tab_is_never_replaced()
    {
        var other = TestPdf.Create(_tmp.File("anderer.pdf"), pages: 3);
        var before = File.ReadAllBytes(other);
        Open(other);
        var vm = Open(TestPdf.CreateHidden(_tmp.File("a.pdf")));

        _dialogs.SavePaths.Enqueue(other);
        Run(vm.SaveAsCommand.ExecuteAsync(null));
        Assert.False(Run(vm.SanitizeAsync(other, HiddenData.All)));
        _dialogs.SavePaths.Enqueue(other);
        Assert.False(Run(vm.ExportAsync(new SplitRequest(SplitMode.Extract, "1", 1, _tmp.Path, "x"))));

        Assert.Equal(3, _dialogs.Errors.Count(e => e.Contains("anderer.pdf")));
        Assert.Equal(before, File.ReadAllBytes(other));
        Assert.EndsWith("a.pdf", vm.Session.FilePath);

        // Die eigene Datei ist kein anderer Tab
        _dialogs.SavePaths.Enqueue(vm.Session.FilePath);
        _dialogs.Errors.Clear();
        Run(vm.SaveAsCommand.ExecuteAsync(null));
        Assert.Empty(_dialogs.Errors);
    }

    [AvaloniaFact]
    public void Asks_before_replacing_changes_of_another_program()
    {
        var path = TestPdf.Create(_tmp.File("b.pdf"), pages: 2);
        var vm = Open(path);
        File.WriteAllBytes(path, File.ReadAllBytes(TestPdf.Create(_tmp.File("neu.pdf"), pages: 7)));
        var changed = File.ReadAllBytes(path);

        _dialogs.ConfirmResult = false;
        Run(vm.SaveCommand.ExecuteAsync(null));
        Assert.Contains("b.pdf", Assert.Single(_dialogs.Confirms));
        Assert.Equal(changed, File.ReadAllBytes(path));

        _dialogs.ConfirmResult = true;
        Run(vm.SaveCommand.ExecuteAsync(null));
        Assert.NotEqual(changed, File.ReadAllBytes(path));
        Assert.Equal(2, _dialogs.Confirms.Count);
        Run(vm.SaveCommand.ExecuteAsync(null)); // eigenes Speichern ist keine fremde Änderung
        Assert.Equal(2, _dialogs.Confirms.Count);
    }

    [AvaloniaFact]
    public void Warns_once_before_a_digital_signature_becomes_invalid()
    {
        var path = TestPdf.CreateSigned(_tmp.File("vertrag.pdf"), signed: true);
        var before = File.ReadAllBytes(path);
        var vm = Open(path);
        _dialogs.ConfirmResult = false;
        Run(vm.SaveCommand.ExecuteAsync(null));
        Assert.Contains("signiert", Assert.Single(_dialogs.Confirms));
        Assert.Equal(before, File.ReadAllBytes(path));

        _dialogs.ConfirmResult = true;
        Run(vm.SaveCommand.ExecuteAsync(null));
        Run(vm.SaveCommand.ExecuteAsync(null));
        Assert.Equal(2, _dialogs.Confirms.Count);

        // In eine andere Datei: das signierte Original bleibt, keine Frage
        File.WriteAllBytes(_tmp.File("kopie.pdf"), before);
        var copy = Open(_tmp.File("kopie.pdf"));
        _dialogs.SavePaths.Enqueue(_tmp.File("neu.pdf"));
        Run(copy.SaveAsCommand.ExecuteAsync(null));
        Assert.Equal(2, _dialogs.Confirms.Count);
        Assert.Equal(before, File.ReadAllBytes(_tmp.File("kopie.pdf")));
    }
}
