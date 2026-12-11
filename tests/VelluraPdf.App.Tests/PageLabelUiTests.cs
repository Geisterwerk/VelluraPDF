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

/// <summary>Eigene Seitennummern (Headless): Anzeige, Sprung, Rückgängig, Inhaltsverzeichnis, Dialog.</summary>
public sealed class PageLabelUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public PageLabelUiTests()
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
        Pump(200);
        return vm;
    }

    private static readonly PageLabelRange[] Preface = [new(0, PageNumberStyle.LowerRoman), new(2, PageNumberStyle.Decimal)];

    [AvaloniaFact]
    public void Shows_labels_jumps_and_undoes()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 5);
        var vm = Open(path);
        Assert.False(vm.HasPageLabels);
        Assert.Equal("/ 5", vm.PageCountText);

        _dialogs.PageLabelResults.Enqueue(Preface);
        Run(vm.EditPageLabelsCommand.ExecuteAsync(null));
        Pump(200);
        Assert.Empty(_dialogs.LastPageLabelOptions!.Ranges);
        Assert.True(vm.HasPageLabels);
        Assert.Equal(["i", "ii", "1", "2", "3"], vm.Thumbnails.Select(t => t.Label));
        Assert.Equal("i", vm.PageInput);
        Assert.Equal("(1 / 5)", vm.PageCountText);
        Assert.True(vm.IsDirty);

        // Sprung per Beschriftung: „1“ ist die dritte Seite, „ii“ die zweite
        vm.PageInput = "1";
        vm.CommitPageInputCommand.Execute(null);
        Pump(100);
        Assert.Equal(2, vm.CurrentPage);
        Assert.Equal("1", vm.PageInput);
        Assert.Equal("(3 / 5)", vm.PageCountText);
        vm.PageInput = "II";
        vm.CommitPageInputCommand.Execute(null);
        Pump(100);
        Assert.Equal(1, vm.CurrentPage);

        Run(vm.UndoCommand.ExecuteAsync(null));
        Pump(200);
        Assert.False(vm.HasPageLabels);
        Assert.Equal("2", vm.PageInput);
        Run(vm.RedoCommand.ExecuteAsync(null));
        Pump(200);

        // Seite löschen: Nummern rücken nach
        Run(vm.Session.Execute(new DeletePagesCommand([0])));
        Pump(200);
        Assert.Equal(["i", "1", "2", "3"], vm.Thumbnails.Select(t => t.Label));

        Run(vm.SaveCommand.ExecuteAsync(null));
        using var saved = new PdfiumEngine().Open(path).Document;
        Assert.Equal(["i", "1", "2", "3"], saved.GetPageLabels());

        // Dialog bekommt die vorhandenen Bereiche, „Alle entfernen“ = leer
        _dialogs.PageLabelResults.Enqueue([]);
        Run(vm.EditPageLabelsCommand.ExecuteAsync(null));
        Pump(200);
        Assert.Equal(2, _dialogs.LastPageLabelOptions!.Ranges.Count);
        Assert.False(vm.HasPageLabels);
    }

    [AvaloniaFact]
    public void Labels_from_file_are_shown_on_open()
    {
        var path = TestPdf.Create(_tmp.File("buch.pdf"), pages: 4);
        using (var doc = new PdfiumEngine().Open(path).Document) { doc.SetPageLabelRanges(Preface); doc.Save(path); }
        var vm = Open(path);
        Assert.True(vm.HasPageLabels);
        Assert.Equal("i", vm.PageInput);
        Assert.Equal(["i", "ii", "1", "2"], vm.Thumbnails.Select(t => t.Label));
        Assert.Equal(["i", "1"], vm.Outline.Select(n => n.PageLabel)); // Lesezeichen: Kapitel 1 und 2
        Assert.False(vm.IsDirty);
    }

    [AvaloniaFact]
    public void Toc_uses_labels()
    {
        var vm = Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 5));
        Run(vm.SetPageLabelsAsync([new(0, PageNumberStyle.Decimal, "S. ", 10)]));
        Assert.True(Run(vm.InsertTocAsync(new TocSettings(Strings.Toc_DefaultTitle, 2, AfterFirstPage: false))));
        Pump(200);
        var doc = vm.Session.Document!;
        var text = doc.GetPageText(0).Text;
        Assert.Contains("S. 11", text); // Kapitel 1 auf der alten ersten Seite, nach einer Verzeichnisseite
        Assert.Equal("S. 10", vm.Thumbnails[0].Label);
    }

    [AvaloniaFact]
    public void Dialog_validates_and_previews()
    {
        var dialog = new PageLabelsDialog(new PageLabelsDialogOptions(6, 2, []));
        dialog.Window.Show();
        Pump();
        T Find<T>(string name) where T : Control => dialog.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        Assert.False(Find<Button>("LabelsRemoveAll").IsVisible);
        Assert.Equal([new(0, PageNumberStyle.LowerRoman), new(2, PageNumberStyle.Decimal)], dialog.Build()); // Vorschlag: Vorwort bis zur aktuellen Seite
        Assert.Contains("i, ii, 1, 2, 3, 4", dialog.Preview);

        Find<TextBox>("LabelsPage1").Text = "9";
        Assert.Null(dialog.Build());
        Assert.Contains("zwischen 1 und 6", dialog.Problem);
        Find<TextBox>("LabelsPage1").Text = "1";
        Assert.Null(dialog.Build());
        Assert.Equal(Strings.Labels_ErrDuplicate, dialog.Problem);
        Find<TextBox>("LabelsPage1").Text = "4";
        Find<TextBox>("LabelsStart1").Text = "0";
        Assert.Null(dialog.Build());
        Assert.Equal(Strings.Labels_ErrStart, dialog.Problem);
        Find<TextBox>("LabelsStart1").Text = "5";
        Find<TextBox>("LabelsPrefix1").Text = "A-";
        Find<ComboBox>("LabelsStyle0").SelectedIndex = 5;
        Find<TextBox>("LabelsPrefix0").Text = "Titel";
        Assert.Equal([new(0, PageNumberStyle.None, "Titel"), new(3, PageNumberStyle.Decimal, "A-", 5)], dialog.Build());
        dialog.Window.Close();

        var edit = new PageLabelsDialog(new PageLabelsDialogOptions(6, 0, Preface));
        edit.Window.Show();
        Pump();
        Assert.True(edit.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "LabelsRemoveAll").IsVisible);
        Assert.Equal(Preface, edit.Build());
        edit.Window.Close();
    }
}
