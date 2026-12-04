using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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

/// <summary>Mehrere Dokumente in Tabs: öffnen, wechseln, schließen, Tastenkürzel.</summary>
public sealed class TabUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly RecentFiles _recent;
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public TabUiTests()
    {
        _recent = new RecentFiles(_tmp.File("store/recent.json"));
        _tabs = new TabsViewModel(NewTab);
        _tabs.Add(NewTab());
        _window = new MainWindow { Width = 1280, Height = 860 };
        _window.Tabs = _tabs;
        _window.Show();
    }

    private MainViewModel NewTab() =>
        new(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Dialogs = _dialogs, Recent = _recent };

    public void Dispose()
    {
        foreach (var t in _tabs.Items) t.Session.History.Clear();
        _window.Close();
        _tabs.DisposeAll();
        _tmp.Dispose();
    }

    private static void Pump(int ms = 200)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        }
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
        Pump(50);
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 10_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        }
    }

    private void Key(Key key, RawInputModifiers mods)
    {
        _window.KeyPress(key, mods, PhysicalKey.None, null);
        Pump(50);
    }

    private MainViewModel Current => _tabs.Current!;
    private List<DocumentView> Views => _window.GetVisualDescendants().OfType<DocumentView>().ToList();
    private List<string> TabTitles => _tabs.Items.Select(t => t.TabTitle).ToList();

    private void Open(params string[] files)
    {
        _dialogs.OpenFiles.Enqueue(files);
        Run(Current.OpenCommand.ExecuteAsync(null));
    }

    [AvaloniaFact]
    public void Opening_with_a_document_open_adds_a_tab_and_each_tab_keeps_its_own_document()
    {
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 6);
        var b = TestPdf.Create(_tmp.File("b.pdf"), pages: 2);
        Assert.Equal([MainViewModel.NewTabTitle], TabTitles);

        Open(a); // leerer Tab wird benutzt
        Assert.Equal(["a.pdf"], TabTitles);
        Current.GoToPage(4);
        Pump();
        var tabA = Current;

        Open(b); // neuer Tab daneben
        Assert.Equal(["a.pdf", "b.pdf"], TabTitles);
        var tabB = Current;
        Assert.NotSame(tabA, tabB);
        Assert.Same(tabB, _window.DataContext);
        Assert.Equal(2, tabB.PageCount);
        Assert.Equal(6, tabA.PageCount);
        Assert.Equal("b.pdf – VelluraPDF", _window.Title);

        // Je Tab eine eigene Ansicht, sichtbar ist nur die des aktuellen.
        Assert.Equal(2, Views.Count);
        Assert.Single(Views, v => v.IsVisible);
        Assert.Same(tabB, Views.Single(v => v.IsVisible).DataContext);

        // Zurück: Tab A steht noch auf Seite 5.
        _tabs.Current = tabA;
        Pump();
        Assert.Same(tabA, _window.DataContext);
        Assert.Equal(4, tabA.CurrentPage);
        Assert.Same(tabA, Views.Single(v => v.IsVisible).DataContext);

        // Bereits offene Datei: kein neuer Tab, nur dorthin wechseln.
        Open(b);
        Assert.Equal(2, _tabs.Items.Count);
        Assert.Same(tabB, Current);

        // Öffnen abgebrochen: kein leerer Tab bleibt zurück.
        Run(Current.OpenCommand.ExecuteAsync(null));
        Assert.Equal(2, _tabs.Items.Count);
        Assert.Same(tabB, Current);

        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
        {
            Run(Current.RotateRightCommand.ExecuteAsync(null)); // ungespeichert-Punkt im Tab
            _tabs.NewTab();
            _tabs.Current = tabB;
            Pump(800);
            _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "10-tabs.png"), new PngBitmapEncoderOptions());
        }
    }

    [AvaloniaFact]
    public void Opening_a_recent_file_uses_a_new_tab()
    {
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 2);
        var b = TestPdf.Create(_tmp.File("b.pdf"), pages: 2);
        _recent.Add(b);
        Open(a);
        Run(Current.OpenRecentCommand.ExecuteAsync(b));
        Assert.Equal(["a.pdf", "b.pdf"], TabTitles);
        // Die Liste „Zuletzt geöffnet“ ist in allen Tabs gleich.
        Assert.Equal(_tabs.Items[0].RecentItems.Select(r => r.Path), _tabs.Items[1].RecentItems.Select(r => r.Path));
    }

    [AvaloniaFact]
    public void Closing_tabs_asks_for_unsaved_changes_and_selects_the_neighbour()
    {
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 2);
        var b = TestPdf.Create(_tmp.File("b.pdf"), pages: 2);
        var c = TestPdf.Create(_tmp.File("c.pdf"), pages: 2);
        Open(a);
        Open(b);
        Open(c);
        var (tabA, tabB, tabC) = (_tabs.Items[0], _tabs.Items[1], _tabs.Items[2]);

        // B ändern, dann von C aus schließen: B wird gezeigt und es wird gefragt.
        _tabs.Current = tabB;
        Run(tabB.RotateRightCommand.ExecuteAsync(null));
        WaitUntil(() => tabB.IsDirty);
        _tabs.Current = tabC;
        _dialogs.SaveAnswer = SaveChoice.Cancel;
        Run(_tabs.CloseAsync(tabB));
        Assert.Equal(["b.pdf"], _dialogs.SaveQuestions);
        Assert.Equal(3, _tabs.Items.Count); // abgebrochen
        Assert.Same(tabB, Current);

        _dialogs.SaveAnswer = SaveChoice.Discard;
        Run(_tabs.CloseAsync(tabB));
        Assert.Equal(["a.pdf", "c.pdf"], TabTitles);
        Assert.Same(tabC, Current); // rechter Nachbar
        Assert.Equal(2, Views.Count);
        Assert.False(tabB.Session.HasDocument);

        // Schließen-Knopf im Tab
        var closeButtons = _window.GetVisualDescendants().OfType<Button>().Where(x => x.Classes.Contains("tabClose")).ToList();
        Assert.Equal(2, closeButtons.Count);
        closeButtons[1].Command!.Execute(closeButtons[1].CommandParameter);
        Pump();
        Assert.Equal(["a.pdf"], TabTitles);
        Assert.Same(tabA, Current);

        // Der letzte Tab bleibt als Startseite stehen.
        Run(_tabs.CloseAsync(tabA));
        Assert.Equal([MainViewModel.NewTabTitle], TabTitles);
        Assert.False(Current.HasDocument);
    }

    [AvaloniaFact]
    public void Keyboard_shortcuts_open_switch_and_close_tabs()
    {
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 2);
        Open(a);

        Key(Avalonia.Input.Key.T, RawInputModifiers.Control);
        Assert.Equal(["a.pdf", MainViewModel.NewTabTitle], TabTitles);
        Assert.False(Current.HasDocument);
        Assert.False(_window.FindControl<Panel>("DocHost")!.IsVisible); // Startseite

        Key(Avalonia.Input.Key.Tab, RawInputModifiers.Control);
        Assert.Equal("a.pdf", Current.TabTitle);
        Assert.True(_window.FindControl<Panel>("DocHost")!.IsVisible);
        Key(Avalonia.Input.Key.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(MainViewModel.NewTabTitle, Current.TabTitle);

        Key(Avalonia.Input.Key.W, RawInputModifiers.Control);
        Assert.Equal(["a.pdf"], TabTitles);
        Key(Avalonia.Input.Key.W, RawInputModifiers.Control);
        Assert.Equal([MainViewModel.NewTabTitle], TabTitles);
    }

    [AvaloniaFact]
    public void Closing_the_window_asks_for_every_changed_tab()
    {
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 2);
        var b = TestPdf.Create(_tmp.File("b.pdf"), pages: 2);
        Open(a);
        Run(Current.RotateRightCommand.ExecuteAsync(null));
        Open(b);
        Run(Current.RotateRightCommand.ExecuteAsync(null));
        WaitUntil(() => _tabs.Items.All(t => t.IsDirty));

        _dialogs.SaveAnswer = SaveChoice.Cancel;
        _window.Close();
        Pump();
        Assert.True(_window.IsVisible);
        Assert.Equal(["a.pdf"], _dialogs.SaveQuestions); // beim ersten Abbruch Schluss

        _dialogs.SaveAnswer = SaveChoice.Discard;
        _window.Close();
        Pump();
        Assert.Equal(["a.pdf", "a.pdf", "b.pdf"], _dialogs.SaveQuestions);
        Assert.False(_window.IsVisible);
    }

    [AvaloniaFact]
    public void Cancelling_a_later_tab_keeps_the_changes_of_an_earlier_discarded_one()
    {
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 2);
        var b = TestPdf.Create(_tmp.File("b.pdf"), pages: 2);
        Open(a);
        Run(Current.RotateRightCommand.ExecuteAsync(null));
        var first = Current;
        Open(b);
        Run(Current.RotateRightCommand.ExecuteAsync(null));
        WaitUntil(() => _tabs.Items.All(t => t.IsDirty));

        _dialogs.SaveAnswers.Enqueue(SaveChoice.Discard); // a.pdf: nicht speichern
        _dialogs.SaveAnswers.Enqueue(SaveChoice.Cancel);  // b.pdf: abbrechen
        _window.Close();
        Pump();
        Assert.True(_window.IsVisible);
        Assert.Equal(["a.pdf", "b.pdf"], _dialogs.SaveQuestions);
        Assert.True(first.IsDirty, "a.pdf behält seine Änderungen");
        Assert.True(first.Session.History.CanUndo);
    }

    [AvaloniaFact]
    public void Two_quick_opens_do_not_land_in_the_same_empty_tab()
    {
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 3);
        var b = TestPdf.Create(_tmp.File("b.pdf"), pages: 2);
        // Doppelklick: dieselbe Datei zweimal gleichzeitig -> ein Tab
        var first = _tabs.OpenAsync([a]);
        var again = _tabs.OpenAsync([a]);
        // Andere Datei, solange der leere Tab noch belegt wird -> eigener Tab
        var other = _tabs.OpenAsync([b]);
        Run(Task.WhenAll(first, again, other));
        Assert.Equal(2, _tabs.Items.Count);
        Assert.Equal(["a.pdf", "b.pdf"], _tabs.Items.Select(t => Path.GetFileName(t.Session.FilePath!)).Order());
    }
}
