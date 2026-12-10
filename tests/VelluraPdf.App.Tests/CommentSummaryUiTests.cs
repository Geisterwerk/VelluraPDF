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

/// <summary>Kommentar-Zusammenfassung (Headless): als Text und PDF speichern, ohne Kommentare, Abbruch.</summary>
public sealed class CommentSummaryUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public CommentSummaryUiTests()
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
    public void Saves_summary_as_text_and_pdf()
    {
        var vm = Open(TestPdf.CreateComments(_tmp.File("vertrag.pdf")));
        var txt = _tmp.File("k.txt");
        _dialogs.CommentSummaryPath = txt;
        Run(vm.ExportCommentsCommand.ExecuteAsync(null));
        Assert.Equal("vertrag – Kommentare.pdf", _dialogs.LastCommentSummaryName);
        var text = File.ReadAllText(txt);
        Assert.Contains("„wichtig“", text);
        Assert.Contains("Bert", text);
        Assert.Contains("2 Kommentare in „k.txt“", vm.StatusText);

        var pdf = _tmp.File("k.pdf");
        Assert.True(Run(vm.ExportCommentsToAsync(pdf)));
        using (var doc = new PdfiumEngine().Open(pdf).Document)
            Assert.Contains("Bitte pruefen", doc.GetPageText(0).Text);
        Assert.Equal(2, vm.PageCount); // das Dokument selbst bleibt unverändert
        Assert.Empty(_dialogs.Errors);
    }

    [AvaloniaFact]
    public void Without_comments_or_when_cancelled_nothing_is_written()
    {
        var vm = Open(TestPdf.Create(_tmp.File("leer.pdf"), pages: 2));
        Run(vm.ExportCommentsCommand.ExecuteAsync(null));
        Assert.Single(_dialogs.Errors);
        Assert.Null(_dialogs.LastCommentSummaryName);

        var commented = Open(TestPdf.CreateComments(_tmp.File("k.pdf")));
        _dialogs.CommentSummaryPath = null;
        Run(commented.ExportCommentsCommand.ExecuteAsync(null));
        Assert.NotNull(_dialogs.LastCommentSummaryName);
        Assert.Single(_dialogs.Errors);
        Assert.Equal(["k.pdf", "leer.pdf"], Directory.GetFiles(Path.GetDirectoryName(_tmp.File("x"))!).Select(Path.GetFileName).Order());
    }

    [AvaloniaFact]
    public void Reports_when_target_cannot_be_written()
    {
        var vm = Open(TestPdf.CreateComments(_tmp.File("k.pdf")));
        Assert.False(Run(vm.ExportCommentsToAsync(Path.Combine(_tmp.File("fehlt"), "x", "k.txt"))));
        Assert.Contains(_dialogs.Errors, e => e.Contains("nicht gespeichert"));
    }
}
