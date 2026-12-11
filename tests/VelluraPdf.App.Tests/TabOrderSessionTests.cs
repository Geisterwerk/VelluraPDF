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
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Tabs per Drag &amp; Drop bzw. Tastatur umsortieren, Sitzung merken und wiederherstellen.</summary>
public sealed class TabOrderSessionTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly List<(TabsViewModel Tabs, MainWindow Window)> _windows = [];

    public void Dispose()
    {
        foreach (var (tabs, window) in _windows)
        {
            foreach (var t in tabs.Items) t.Session.History.Clear();
            window.Close();
            tabs.DisposeAll();
        }
        _tmp.Dispose();
    }

    private (TabsViewModel Tabs, MainWindow Window) NewWindow(SessionStore? store)
    {
        TabsViewModel tabs = null!;
        tabs = new TabsViewModel(() => new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Dialogs = _dialogs });
        tabs.SessionStore = store;
        tabs.Add(new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Dialogs = _dialogs });
        var window = new MainWindow { Width = 1280, Height = 860 };
        window.Tabs = tabs;
        window.Show();
        _windows.Add((tabs, window));
        return (tabs, window);
    }

    private static void Pump(int ms = 150)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        } while (DateTime.UtcNow < end);
    }

    private static void Run(Task task, int timeoutMs = 15_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            Pump(10);
        }
        task.GetAwaiter().GetResult();
        Pump(50);
    }

    private string[] Files(params string[] names) => names.Select(n => TestPdf.Create(_tmp.File(n), 2)).ToArray();

    private static string[] Names(TabsViewModel tabs) => tabs.Items.Select(t => t.TabTitle).ToArray();

    [AvaloniaFact]
    public void Dragging_a_tab_moves_it_and_keeps_it_selected()
    {
        var (tabs, window) = NewWindow(null);
        Run(tabs.OpenEachAsync(Files("a.pdf", "b.pdf", "c.pdf")));
        Assert.Equal(["a.pdf", "b.pdf", "c.pdf"], Names(tabs));
        var list = window.FindControl<ListBox>("TabList")!;
        Point Center(int i)
        {
            var item = list.ContainerFromIndex(i)!;
            return item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
        }
        Point Right(int i)
        {
            var item = list.ContainerFromIndex(i)!;
            return item.TranslatePoint(new Point(item.Bounds.Width - 4, item.Bounds.Height / 2), window)!.Value;
        }

        // „a“ ganz nach rechts ziehen
        var from = Center(0);
        var to = Right(2);
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        for (int i = 1; i <= 12; i++) { window.MouseMove(from + (to - from) * (i / 12.0), RawInputModifiers.LeftMouseButton); Pump(15); }
        window.MouseUp(to, MouseButton.Left);
        Pump(100);
        Assert.Equal(["b.pdf", "c.pdf", "a.pdf"], Names(tabs));
        Assert.Equal("a.pdf", tabs.Current!.TabTitle);
        AssertContentShown(tabs, window);

        // Ein einfacher Klick verschiebt nichts, sondern wählt nur
        var click = Center(0);
        window.MouseDown(click, MouseButton.Left);
        window.MouseUp(click, MouseButton.Left);
        Pump(100);
        Assert.Equal(["b.pdf", "c.pdf", "a.pdf"], Names(tabs));
        Assert.Equal("b.pdf", tabs.Current!.TabTitle);

        // Strg+Umschalt+Bild↓ / Bild↑ verschiebt den aktuellen Tab
        window.KeyPress(Key.PageDown, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.PageDown, null);
        Pump(50);
        Assert.Equal(["c.pdf", "b.pdf", "a.pdf"], Names(tabs));
        window.KeyPress(Key.PageUp, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.PageUp, null);
        window.KeyPress(Key.PageUp, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.PageUp, null); // am Rand: bleibt
        Pump(50);
        Assert.Equal(["b.pdf", "c.pdf", "a.pdf"], Names(tabs));
        Assert.Equal("b.pdf", tabs.Current!.TabTitle);
        AssertContentShown(tabs, window);
        foreach (var t in tabs.Items) { tabs.Current = t; Pump(30); AssertContentShown(tabs, window); }
    }

    /// <summary>Jeder Tab hat noch seine Dokumentansicht, und die des aktuellen ist sichtbar.</summary>
    private static void AssertContentShown(TabsViewModel tabs, MainWindow window)
    {
        var host = window.FindControl<Panel>("DocHost")!;
        var views = host.Children.OfType<DocumentView>().ToList();
        Assert.Equal(tabs.Items.Count, views.Count);
        var visible = Assert.Single(views, v => v.IsVisible);
        Assert.Same(tabs.Current, visible.DataContext);
        Assert.Same(visible, window.CurrentView);
    }

    [AvaloniaFact]
    public void Closing_saves_the_tabs_and_the_next_start_restores_them()
    {
        var storePath = _tmp.File("store/session.json");
        var files = Files("eins.pdf", "zwei.pdf", "drei.pdf");
        var (tabs, window) = NewWindow(new SessionStore(storePath));
        Run(tabs.OpenEachAsync(files));
        tabs.Move(tabs.Items[2], 0);                      // drei, eins, zwei
        tabs.Current = tabs.Items[1];                     // eins aktiv
        window.Close();                                   // nichts geändert -> schließt sofort und merkt sich die Tabs
        Pump(100);

        File.Delete(files[1]);                            // zwei.pdf gibt es inzwischen nicht mehr
        var store = new SessionStore(storePath);
        Assert.Equal(3, store.Last.Tabs.Count);
        var (restored, _) = NewWindow(store);
        int opened = 0;
        Run(Task.Run(async () => opened = await Dispatcher.UIThread.InvokeAsync(restored.RestoreSessionAsync)));
        Assert.Equal(2, opened);
        Assert.Equal(["drei.pdf", "eins.pdf"], Names(restored));
        Assert.Equal("eins.pdf", restored.Current!.TabTitle);
        Assert.Contains("1 nicht geöffnet", restored.Current.StatusText);
    }

    [AvaloniaFact]
    public void Restoring_can_be_switched_off_and_skips_encrypted_files()
    {
        var storePath = _tmp.File("store/session.json");
        var plain = TestPdf.Create(_tmp.File("offen.pdf"), 1);
        var secret = TestPdf.Create(_tmp.File("geheim.pdf"), 1, password: "pw");
        var store = new SessionStore(storePath);
        store.Save([new SessionTab(plain), new SessionTab(secret, Encrypted: true)], 0);
        Assert.Equal([plain], store.ToRestore().Select(t => t.Path));

        var (tabs, _) = NewWindow(store);
        var vm = tabs.Current!;
        Assert.True(vm.CanRestoreSession);
        Assert.True(vm.RestoreSessionOnStart);
        vm.RestoreSessionOnStart = false;                 // Schalter im Menü
        Assert.False(new SessionStore(storePath).Enabled); // bleibt gespeichert
        Assert.Empty(new SessionStore(storePath).ToRestore());
        int opened = -1;
        Run(Task.Run(async () => opened = await Dispatcher.UIThread.InvokeAsync(tabs.RestoreSessionAsync)));
        Assert.Equal(0, opened);
        Assert.False(tabs.Current!.HasDocument);
    }

    [AvaloniaFact]
    public void Settings_dialog_switches_restoring_off_and_on_for_all_tabs()
    {
        var storePath = _tmp.File("store/session.json");
        var (tabs, window) = NewWindow(new SessionStore(storePath));
        var more = window.FindControl<Button>("MoreButton")!;
        var item = window.FindControl<MenuItem>("SettingsMenuItem")!;
        more.Flyout!.ShowAt(more);                           // Menüeinträge bekommen ihren DataContext erst beim Öffnen
        Pump(50);
        // Standard-PDF-Programm und der Tab-Schalter stehen nicht (mehr) im Menü ⋮, sondern in den Einstellungen
        var menu = (MenuFlyout)more.Flyout;
        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), m => m.Header?.ToString()?.Contains("Standard") == true);
        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), m => m.Name != "MergeTabsMenuItem" && m.Header?.ToString()?.Contains("Tabs") == true);
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Pump(50);
        var settings = Assert.Single(_dialogs.SettingsShown);

        // Im echten Dialog: Kästchen abwählen
        var dialog = new VelluraPdf.App.Services.SettingsDialog(settings);
        dialog.Window.Show(window);
        Pump(100);
        var box = dialog.Window.Named<CheckBox>("RestoreSessionBox")!;
        Assert.True(box.IsChecked);
        box.IsChecked = false;
        Pump(50);
        Assert.False(new SessionStore(storePath).Enabled);   // auch nach einem Neustart aus
        dialog.Window.Close();

        // Der Schalter gilt für alle Tabs
        tabs.NewTab();
        Pump(50);
        Assert.False(tabs.Current!.RestoreSessionOnStart);
        Assert.True(new VelluraPdf.App.Services.SettingsDialog(new SettingsViewModel(tabs.Current)).Window
            .Named<CheckBox>("RestoreSessionBox")!.IsChecked is false);
        tabs.Current.RestoreSessionOnStart = true;
        Assert.True(new SessionStore(storePath).Enabled);
    }
}

/// <summary>Sitzungsablage ohne Fenster.</summary>
public sealed class SessionStoreTests
{
    [Fact]
    public void Broken_or_missing_file_starts_empty()
    {
        using var tmp = new TempDir();
        var path = tmp.File("s/session.json");
        Assert.Empty(new SessionStore(path).Last.Tabs);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ kaputt");
        var store = new SessionStore(path);
        Assert.Empty(store.Last.Tabs);
        Assert.True(store.Enabled);
    }
}
