using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Lesezeichen aus Überschriften (Headless): Befehl, Übernehmen/Anhängen, Rückgängig, Dialog.</summary>
public sealed class HeadingUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();
    private readonly DocumentSession<Bitmap> _session;
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public HeadingUiTests()
    {
        _session = new(_engine, App.ToBitmap);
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

    private void Open(string path)
    {
        _ = _vm.OpenFileAsync(path);
        WaitUntil(() => _vm.HasDocument);
        Pump(100);
    }

    private static string[] Titles(IEnumerable<OutlineNode> nodes) => nodes.Select(n => n.Title).ToArray();

    [AvaloniaFact]
    public void Command_reads_all_pages_and_replaces_or_appends_undoably()
    {
        Open(VelluraPdf.Tests.TestPdf.CreateReport(_tmp.File("bericht.pdf")));
        _vm.CreateBookmarksFromHeadingsCommand.Execute(null);
        WaitUntil(() => _dialogs.LastHeadingOptions is not null);
        var o = _dialogs.LastHeadingOptions!;
        Assert.Equal(4, o.Pages.Count);
        Assert.False(o.HasOutline);
        Assert.Empty(Titles(_vm.Outline)); // abgebrochen: nichts geändert

        var outline = HeadingPlanner.BuildOutline(HeadingPlanner.Detect(o.Pages, new HeadingOptions()));
        Run(_vm.ApplyHeadingsAsync(new HeadingRequest(outline, Replace: true, new HeadingOptions())));
        WaitUntil(() => _vm.Outline.Count == 2);
        Assert.Equal(["1 Einleitung", "2 Ergebnisse"], Titles(_vm.Outline));
        Assert.Equal(1, _vm.SidebarTab);
        Assert.Contains("5", _vm.StatusText);

        Run(_vm.ApplyHeadingsAsync(new HeadingRequest([new OutlineItem("Anhang", 3, [], 20)], Replace: false, new HeadingOptions())));
        WaitUntil(() => _vm.Outline.Count == 3);
        Assert.Equal(["1 Einleitung", "2 Ergebnisse", "Anhang"], Titles(_vm.Outline));

        _vm.UndoCommand.Execute(null);
        WaitUntil(() => _vm.Outline.Count == 2);
        _vm.UndoCommand.Execute(null);
        WaitUntil(() => _vm.Outline.Count == 0);

        // nächstes Mal: Einstellungen vom letzten Mal und vorhandene Lesezeichen
        Run(_vm.ApplyHeadingsAsync(new HeadingRequest(outline, true, new HeadingOptions())));
        WaitUntil(() => _vm.Outline.Count == 2);
        _dialogs.HeadingResult = new HeadingRequest(outline, true, new HeadingOptions(2, false));
        _vm.CreateBookmarksFromHeadingsCommand.Execute(null);
        WaitUntil(() => _dialogs.LastHeadingOptions != o);
        Assert.True(_dialogs.LastHeadingOptions!.HasOutline);
        _vm.CreateBookmarksFromHeadingsCommand.Execute(null);
        var second = _dialogs.LastHeadingOptions;
        WaitUntil(() => _dialogs.LastHeadingOptions != second);
        Assert.Equal(new HeadingOptions(2, false), _dialogs.LastHeadingOptions!.Last);
    }

    private bool Run(Task task)
    {
        WaitUntil(() => task.IsCompleted, 30_000);
        return true;
    }

    [AvaloniaFact]
    public void Document_without_text_shows_a_hint_instead_of_the_dialog()
    {
        Open(VelluraPdf.Tests.TestPdf.CreateWithContent(_tmp.File("leer.pdf"), "0 0 1 rg 100 100 200 200 re f"));
        _vm.CreateBookmarksFromHeadingsCommand.Execute(null);
        WaitUntil(() => _dialogs.Errors.Count == 1);
        Assert.Null(_dialogs.LastHeadingOptions);
    }

    [AvaloniaFact]
    public void Dialog_previews_headings_and_follows_the_settings()
    {
        var path = VelluraPdf.Tests.TestPdf.CreateReport(_tmp.File("bericht.pdf"));
        IReadOnlyList<IReadOnlyList<TextLine>> pages;
        using (var doc = _engine.Open(path).Document)
            pages = Enumerable.Range(0, doc.PageCount).Select(doc.GetTextLines).ToList();

        var dialog = new HeadingDialog(new HeadingDialogOptions(pages, HasOutline: false, Last: null));
        dialog.Window.Show();
        Pump(50);
        T Find<T>(string name) where T : Control => dialog.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

        Assert.Equal(5, Find<StackPanel>("HeadingList").Children.Count);
        Assert.Contains("5 Überschriften in 3 Ebene", Find<TextBlock>("HeadingSummary").Text);
        Assert.False(Find<CheckBox>("HeadingReplace").IsVisible);
        Assert.True(Find<Button>("CreateBookmarksButton").IsEnabled);

        Find<ComboBox>("HeadingLevels").SelectedIndex = 0;
        Pump(20);
        Assert.Equal(2, Find<StackPanel>("HeadingList").Children.Count);
        var r = dialog.BuildRequest();
        Assert.Equal(["1 Einleitung", "2 Ergebnisse"], r.Outline.Select(i => i.Title));
        Assert.True(r.Replace);
        Assert.Equal(new HeadingOptions(1, true), r.Settings);

        Find<ComboBox>("HeadingLevels").SelectedIndex = 3;
        Find<CheckBox>("HeadingBold").IsChecked = false;
        Pump(20);
        Assert.Equal(4, Find<StackPanel>("HeadingList").Children.Count);
        dialog.Window.Close();

        // nur Fließtext: nichts gefunden, Knopf gesperrt
        var plain = new HeadingDialog(new HeadingDialogOptions([[new TextLine("Nur Text", new PdfRect(0, 0, 50, 10), 11, false)]], true, null));
        plain.Window.Show();
        Pump(20);
        Assert.False(plain.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CreateBookmarksButton").IsEnabled);
        Assert.True(plain.Window.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "HeadingReplace").IsVisible);
        plain.Window.Close();
    }
}
