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

/// <summary>Inhaltsverzeichnis-Seite (Headless): einfügen, Rückgängig, Ablehnung, Dialog.</summary>
public sealed class TocUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public TocUiTests()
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
    public void Inserts_toc_page_and_undoes()
    {
        var vm = Open(TestPdf.Create(_tmp.File("buch.pdf"), pages: 5));
        Run(vm.InsertTocCommand.ExecuteAsync(null)); // Dialog abgebrochen
        var o = _dialogs.LastTocOptions!;
        Assert.Equal((5, 2), (o.PageCount, o.Outline.Count));
        Assert.Equal(595, o.Width, 0);

        Assert.True(Run(vm.InsertTocAsync(new TocSettings("Inhalt", 2))));
        Pump();
        Assert.Equal(6, vm.PageCount);
        Assert.Contains("3 Einträgen", vm.StatusText);
        Assert.Equal(0, vm.CurrentPage);
        Assert.Equal(3, vm.Session.Document!.GetLinks(0).Count);
        Assert.Equal(1, vm.Session.Outline[0].PageIndex); // Lesezeichen rücken mit

        Run(vm.UndoCommand.ExecuteAsync(null));
        Assert.Equal(5, vm.PageCount);
        Assert.Equal(0, vm.Session.Outline[0].PageIndex);
    }

    [AvaloniaFact]
    public void Without_bookmarks_or_when_encrypted_nothing_is_inserted()
    {
        var vm = Open(TestPdf.Create(_tmp.File("ohne.pdf"), pages: 2, outline: false));
        Run(vm.InsertTocCommand.ExecuteAsync(null));
        Assert.Single(_dialogs.Errors);
        Assert.Null(_dialogs.LastTocOptions);

        _dialogs.Passwords.Enqueue("pw");
        var secret = Open(TestPdf.Create(_tmp.File("geheim.pdf"), pages: 2, password: "pw"));
        Assert.False(secret.CanEditBookmarks);
        Assert.False(Run(secret.InsertTocAsync(new TocSettings("Inhalt"))));
        Assert.Equal(2, secret.PageCount);
    }

    [AvaloniaFact]
    public void Dialog_counts_entries_and_pages()
    {
        var outline = new List<OutlineItem>
        {
            new("Kapitel 1", 0, [new("Abschnitt 1.1", 1, [new("Tief", 1, [])])]),
            new("Kapitel 2", 3, []),
        };
        var dialog = new TocDialog(new TocDialogOptions(outline, 5, 595, 842, null));
        dialog.Window.Show();
        Pump();
        T Find<T>(string name) where T : Control => dialog.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        Assert.Equal("Inhaltsverzeichnis", Find<TextBox>("TocHeading").Text);
        Assert.Equal("3 Einträge auf einer Seite", dialog.Summary);
        Find<ComboBox>("TocLevels").SelectedIndex = 0;
        Pump();
        Assert.Equal("2 Einträge auf einer Seite", dialog.Summary);
        Find<CheckBox>("TocAfterCover").IsChecked = true;
        Find<TextBox>("TocHeading").Text = "  Inhalt ";
        Assert.Equal(new TocSettings("Inhalt", 1, true), dialog.Settings);
        dialog.Window.Close();
    }
}
