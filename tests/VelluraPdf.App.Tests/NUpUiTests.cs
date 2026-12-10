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
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Mehrere Seiten pro Blatt und Broschüre (Headless): neues PDF speichern und öffnen, Dialog.</summary>
public sealed class NUpUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public NUpUiTests()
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
    public void Four_per_sheet_is_saved_as_new_pdf_and_opened()
    {
        var vm = Open(TestPdf.Create(_tmp.File("skript.pdf"), pages: 5, outline: false));
        Run(vm.CreateNUpCommand.ExecuteAsync(null)); // Dialog abgebrochen
        var o = _dialogs.LastNUpOptions!;
        Assert.Equal(("1-5", 5), (o.Ranges, o.Sizes.Count));
        Assert.Null(o.Last);

        var target = _tmp.File("skript_4.pdf");
        _dialogs.SavePaths.Enqueue(target);
        Assert.True(Run(vm.CreateNUpAsync(new NUpRequest(new NUpSettings(PerSheet: 4), "1-5"))));
        Assert.Contains("2 Blättern", vm.StatusText);
        Assert.Equal(target, _tabs.Current!.Session.FilePath);
        Assert.Equal(2, _tabs.Current.PageCount);
        Assert.Empty(Directory.GetFiles(_tmp.Path, "*.tmp"));

        using var doc = new PdfiumEngine().Open(target).Document;
        Assert.Single(doc.Search(0, "Seite 4"));
        Assert.Single(doc.Search(1, "Seite 5"));
    }

    [AvaloniaFact]
    public void Booklet_and_refusals()
    {
        var path = TestPdf.Create(_tmp.File("heft.pdf"), pages: 6, outline: false);
        var vm = Open(path);
        var target = _tmp.File("heft_b.pdf");
        _dialogs.SavePaths.Enqueue(target);
        Assert.True(Run(vm.CreateNUpAsync(new NUpRequest(new NUpSettings(Booklet: true), "1-6"))));
        Assert.Contains("2 Bögen", vm.StatusText);
        using (var doc = new PdfiumEngine().Open(target).Document)
        {
            Assert.Equal(4, doc.PageCount);
            var size = doc.GetPageInfos()[0];
            Assert.True(size.Width > size.Height);
            Assert.Single(doc.Search(0, "Seite 1")); // Vorderseite Bogen 1: (leer 8) | 1
            Assert.Empty(doc.Search(0, "Seite 6"));
            Assert.Single(doc.Search(1, "Seite 2"));
        }

        // nicht die offene Datei überschreiben
        _dialogs.SavePaths.Enqueue(path);
        Assert.False(Run(vm.CreateNUpAsync(new NUpRequest(new NUpSettings(), "1-6"))));
        Assert.Single(_dialogs.Errors);
        Assert.Equal(6, vm.PageCount);
    }

    [AvaloniaFact]
    public void Encrypted_documents_are_refused()
    {
        var path = TestPdf.Create(_tmp.File("geheim.pdf"), pages: 2, password: "pw");
        _dialogs.Passwords.Enqueue("pw");
        var vm = Open(path);
        Run(vm.CreateNUpCommand.ExecuteAsync(null));
        Assert.Single(_dialogs.Errors);
        Assert.Null(_dialogs.LastNUpOptions);
    }

    [AvaloniaFact]
    public void Dialog_previews_sheets_and_summarizes()
    {
        var sizes = Enumerable.Repeat((595.0, 842.0), 5).ToList();
        var dialog = new NUpDialog(new NUpDialogOptions(5, "1-5", sizes, new NUpSettings(PerSheet: 4)));
        dialog.Window.Show();
        Pump();
        T Find<T>(string name) where T : Control => dialog.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

        Assert.Equal(2, Find<StackPanel>("NUpPreview").Children.Count);
        Assert.Contains("5 Seiten auf 2 Blättern (A4 hoch)", Find<TextBlock>("NUpSummary").Text);

        Find<ComboBox>("NUpLayout").SelectedIndex = 0; // 2 pro Blatt
        Pump(20);
        Assert.Contains("3 Blättern (A4 quer)", Find<TextBlock>("NUpSummary").Text);

        Find<ComboBox>("NUpLayout").SelectedIndex = SheetPlanner.Choices.Length; // Broschüre
        Pump(20);
        Assert.False(Find<ComboBox>("NUpOrder").IsEnabled);
        Assert.Contains("2 Bögen", Find<TextBlock>("NUpSummary").Text);
        Assert.Contains("3 leere", Find<TextBlock>("NUpSummary").Text);
        Assert.Equal(2, dialog.Window.GetVisualDescendants().OfType<Border>().Count(b => b.Name == "BlankPage")); // 8 | 1 und 2 | 7
        var r = dialog.BuildRequest();
        Assert.True(r.Settings.Booklet);
        Assert.Equal("1-5", r.Ranges);

        Find<TextBox>("RangesBox").Text = "9";
        Pump(20);
        Assert.False(Find<Button>("CreateNUpButton").IsEnabled);
        dialog.Window.Close();
    }
}
