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

/// <summary>Offene Tabs zusammenführen (Headless): neues Dokument, Anhängen, ungespeicherte Änderungen, Dialog.</summary>
public sealed class MergeTabsUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public MergeTabsUiTests()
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
        Pump(100);
        return vm;
    }

    private static string FirstLine(MainViewModel vm, int page) => vm.Session.Document!.GetPageText(page).Text.Split('\n')[0].Trim();

    [AvaloniaFact]
    public void Merges_tabs_into_new_document_with_unsaved_changes()
    {
        var a = Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 2));
        var b = Open(TestPdf.Create(_tmp.File("b.pdf"), pages: 3));
        Run(b.Session.Execute(new DeletePagesCommand([0]))); // ungespeichert: b hat jetzt 2 Seiten
        Pump(100);
        Assert.True(a.CanMergeTabs);

        _dialogs.MergeTabsResults.Enqueue(o => new MergeTabsRequest([1, 0], Append: false)); // erst b, dann a
        Run(b.MergeTabsCommand.ExecuteAsync(null));
        var opts = _dialogs.LastMergeTabsOptions!;
        Assert.Equal(["a.pdf", "b.pdf"], opts.Tabs.Select(t => t.Name));
        Assert.Equal([false, true], opts.Tabs.Select(t => t.IsCurrent));
        Assert.Equal(2, opts.Tabs[1].Pages);
        Assert.False(opts.Append);
        Pump(300);

        var merged = _tabs.Current!;
        Assert.NotSame(a, merged);
        Assert.NotSame(b, merged);
        Assert.Equal(3, _tabs.Items.Count);
        Assert.Equal(4, merged.PageCount);
        Assert.StartsWith("Seite 2", FirstLine(merged, 0)); // aus b (Seite 1 gelöscht)
        Assert.StartsWith("Seite 1", FirstLine(merged, 2)); // dann a
        Assert.True(merged.Session.IsUntitled);
        Assert.False(merged.Session.History.CanUndo);
        Assert.Equal(2, b.PageCount); // Quellen bleiben, wie sie sind
        Assert.True(b.IsDirty);
        Assert.Equal(2, a.PageCount);
    }

    [AvaloniaFact]
    public void Appends_other_tabs_to_current_with_undo()
    {
        var a = Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 2));
        var b = Open(TestPdf.Create(_tmp.File("b.pdf"), pages: 3));
        _tabs.Current = a;
        _dialogs.MergeTabsResults.Enqueue(o => new MergeTabsRequest([1], Append: true));
        Run(a.InsertFromTabsCommand.ExecuteAsync(null));
        Assert.True(_dialogs.LastMergeTabsOptions!.Append);
        Pump(200);
        Assert.Same(a, _tabs.Current);
        Assert.Equal(2, _tabs.Items.Count);
        Assert.Equal(5, a.PageCount);
        Assert.True(a.IsDirty);
        Run(a.UndoCommand.ExecuteAsync(null));
        Pump(100);
        Assert.Equal(2, a.PageCount);
    }

    [AvaloniaFact]
    public void Single_tab_shows_hint()
    {
        var a = Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 2));
        Assert.False(a.CanMergeTabs);
        Run(a.MergeTabsCommand.ExecuteAsync(null));
        Assert.Contains("keine weiteren", _dialogs.Errors.Last());
        Assert.Null(_dialogs.LastMergeTabsOptions);
    }

    [AvaloniaFact]
    public void Dialog_orders_and_validates()
    {
        MergeTabEntry[] tabs = [new("a.pdf", 2, false), new("b.pdf", 1, true), new("c.pdf", 5, false)];
        var dialog = new MergeTabsDialog(new MergeTabsDialogOptions(tabs, Append: false));
        dialog.Window.Show();
        Pump();
        T Find<T>(string name) where T : Control => dialog.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        Assert.Equal([0, 1, 2], dialog.Build()!.Order);
        Assert.False(dialog.Build()!.Append);

        dialog.Select(2);
        dialog.MoveSelected(-1);
        dialog.MoveSelected(-1);
        Assert.Equal([2, 0, 1], dialog.Build()!.Order);

        Find<CheckBox>("MergeTab0").IsChecked = false;
        Find<CheckBox>("MergeTab2").IsChecked = false;
        Assert.Null(dialog.Build());
        Assert.Equal(Strings.MergeTabs_ErrTwo, dialog.Problem);

        Find<RadioButton>("MergeTabsAppend").IsChecked = true;
        Pump();
        Assert.False(Find<CheckBox>("MergeTab1").IsEnabled); // eigener Tab ist das Ziel
        Assert.Null(dialog.Build());
        Assert.Equal(Strings.MergeTabs_ErrAppend, dialog.Problem);
        Find<CheckBox>("MergeTab2").IsChecked = true;
        Assert.Equal([2], dialog.Build()!.Order);
        Assert.True(dialog.Build()!.Append);
        dialog.Window.Close();
    }
}
