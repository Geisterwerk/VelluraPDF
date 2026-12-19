using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Volltextsuche über alle offenen Tabs.</summary>
public sealed class SearchAllTabsTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public SearchAllTabsTests()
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

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 15_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("Bedingung nicht erfüllt");
            Pump(10);
        }
        Pump(50);
    }

    private void Snapshot(string name)
    {
        var dir = Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Pump(300);
        _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private static string[] Rows(MainViewModel vm) =>
        vm.SearchResults.Select(r => r.IsHeader ? $"# {r.Label} ({r.Count})" : $"{r.Label}").ToArray();

    [AvaloniaFact]
    public void Search_in_all_tabs_lists_hits_per_document_and_jumps_into_the_other_tab()
    {
        // „SuchwortX“ steht in den Testdateien auf jeder zweiten Seite (Seite 2, 4, …)
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 4);   // Seiten 2 und 4
        var b = TestPdf.Create(_tmp.File("b.pdf"), pages: 2);   // Seite 2
        var c = TestPdf.Create(_tmp.File("c.pdf"), pages: 1);   // kein Treffer
        var open = _tabs.OpenEachAsync([a, b, c]);
        WaitUntil(() => open.IsCompleted);
        var tabA = _tabs.FindOpen(a)!;
        var tabB = _tabs.FindOpen(b)!;
        _tabs.Current = tabA;
        Pump();

        // Suche öffnen, Schalter per Maus anklicken
        _window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        Pump(100);
        var box = _window.FindControl<CheckBox>("SearchAllTabsBox")!;
        Assert.True(box.IsVisible);
        Assert.False(box.IsChecked);
        var p = box.TranslatePoint(new Point(10, box.Bounds.Height / 2), _window)!.Value;
        _window.MouseDown(p, MouseButton.Left);
        _window.MouseUp(p, MouseButton.Left);
        Pump();
        Assert.True(_tabs.SearchAllTabs);

        tabA.SearchText = "SuchwortX";
        tabA.RunSearchCommand.Execute(null);
        WaitUntil(() => !tabA.Session.Search.IsRunning && tabA.OtherTabsStatus.StartsWith("Außerdem"));
        Assert.Equal(["# a.pdf (2)", "Seite 2", "Seite 4", "# b.pdf (1)", "Seite 2"], Rows(tabA));
        Assert.Equal("Außerdem 1 Treffer in 1 weiteren Tab", tabA.OtherTabsStatus);
        Assert.StartsWith("Treffer 1 von 2", tabA.SearchStatus);
        Snapshot("suche-alle-tabs");

        // Treffer aus b anklicken: wechselt zu b, sucht dort und springt auf Seite 2
        var list = _window.FindControl<ListBox>("SearchList")!;
        list.SelectedItem = tabA.SearchResults[4];
        WaitUntil(() => _tabs.Current == tabB && !tabB.Session.Search.IsRunning && tabB.OtherTabsStatus.StartsWith("Außerdem"));
        Assert.Equal("SuchwortX", tabB.SearchText);
        Assert.Equal(2, tabB.SidebarTab);
        Assert.Equal(["# b.pdf (1)", "Seite 2", "# a.pdf (2)", "Seite 2", "Seite 4"], Rows(tabB));
        WaitUntil(() => tabB.CurrentPage == 1);
        Assert.StartsWith("Treffer 1 von 1", tabB.SearchStatus);

        // Treffer auf Seite 4 von a: zurück nach a, direkt zu Seite 4
        list.SelectedItem = tabB.SearchResults[4];
        WaitUntil(() => _tabs.Current == tabA && !tabA.Session.Search.IsRunning && tabA.CurrentPage == 3);
        Assert.StartsWith("Treffer 2 von 2", tabA.SearchStatus);

        // Ausschalten: nur noch das eigene Dokument, ohne Überschriften
        tabA.SearchAllTabs = false;
        WaitUntil(() => !tabA.Session.Search.IsRunning && tabA.SearchResults.Count == 2);
        Assert.Equal(["Seite 2", "Seite 4"], Rows(tabA));
        Assert.Equal("", tabA.OtherTabsStatus);
        Assert.False(tabB.SearchAllTabs);                    // Schalter gilt für alle Tabs
    }

    [AvaloniaFact]
    public void Match_case_and_whole_word_apply_to_all_tabs_and_rerun_the_search()
    {
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 4);   // „SuchwortX“ auf Seite 2 und 4, sonst „Suchwort“
        var b = TestPdf.Create(_tmp.File("b.pdf"), pages: 2);
        var open = _tabs.OpenEachAsync([a, b]);
        WaitUntil(() => open.IsCompleted);
        var tabA = _tabs.FindOpen(a)!;
        var tabB = _tabs.FindOpen(b)!;
        _tabs.Current = tabA;
        _window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        Pump(100);

        tabA.SearchText = "suchwort";
        tabA.RunSearchCommand.Execute(null);
        WaitUntil(() => !tabA.Session.Search.IsRunning && tabA.SearchResults.Count == 4);

        // „Nur ganze Wörter“ per Maus: Suche läuft sofort neu, „SuchwortX“ fällt weg
        var whole = _window.FindControl<CheckBox>("SearchWholeWordBox")!;
        var p = whole.TranslatePoint(new Point(10, whole.Bounds.Height / 2), _window)!.Value;
        _window.MouseDown(p, MouseButton.Left);
        _window.MouseUp(p, MouseButton.Left);
        WaitUntil(() => !tabA.Session.Search.IsRunning && tabA.SearchResults.Count == 2);
        Assert.Equal(["Seite 1", "Seite 3"], Rows(tabA));
        Snapshot("suche-optionen");

        // Groß-/Kleinschreibung: „suchwort“ gibt es nicht
        tabA.SearchMatchCase = true;
        WaitUntil(() => !tabA.Session.Search.IsRunning && tabA.SearchStatus.Length > 0);
        Assert.Empty(tabA.SearchResults);
        Assert.Equal(SearchOptions.MatchCase | SearchOptions.WholeWord, _tabs.SearchOptions);
        Assert.True(tabB.SearchMatchCase && tabB.SearchWholeWord);  // gilt für alle Tabs

        // Auch die anderen Tabs werden mit denselben Optionen durchsucht
        tabA.SearchAllTabs = true;
        tabA.SearchText = "Suchwort";
        tabA.RunSearchCommand.Execute(null);
        WaitUntil(() => !tabA.Session.Search.IsRunning && tabA.OtherTabsStatus.StartsWith("Außerdem"));
        Assert.Equal(["# a.pdf (2)", "Seite 1", "Seite 3", "# b.pdf (1)", "Seite 1"], Rows(tabA));
    }

    [AvaloniaFact]
    public void With_a_single_tab_the_switch_is_hidden()
    {
        var open = _tabs.OpenEachAsync([TestPdf.Create(_tmp.File("a.pdf"), pages: 2)]);
        WaitUntil(() => open.IsCompleted);
        var vm = _tabs.Current!;
        Assert.False(vm.CanSearchAllTabs);
        _tabs.NewTab();
        Pump();
        Assert.True(vm.CanSearchAllTabs);
    }
}
