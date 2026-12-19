using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Dialog „Einstellungen“ (Headless, echte Mausklicks im Dialogfenster).</summary>
public sealed class SettingsUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();
    private readonly string _settingsPath;
    private readonly Action<string> _openUrl = MainViewModel.Updates.OpenUrl;
    private readonly List<string> _opened = [];
    private int _fetches;

    public SettingsUiTests()
    {
        _settingsPath = _tmp.File("store/settings.json");
        MainViewModel.Settings = new SettingsStore(_settingsPath);
        _vm = new MainViewModel(_session)
        {
            Recent = new RecentFiles(_tmp.File("store/recent.json")),
            Signatures = new SignatureStore(_tmp.File("store/signatures.json")),
        };
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = _dialogs;
    }

    public void Dispose()
    {
        MainViewModel.Settings = new SettingsStore();
        MainViewModel.Updates.Fetch = null;
        MainViewModel.Updates.Available = null;
        MainViewModel.Updates.OpenUrl = _openUrl;
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;   // wie in den übrigen Tests
        _session.History.Clear();
        _window.Close();
        _session.Dispose();
        _tmp.Dispose();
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

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 10_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("Bedingung nicht erfüllt");
            Pump(10);
        }
    }

    private static void Run(Task task)
    {
        var end = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            Pump(10);
        }
        task.GetAwaiter().GetResult();
    }

    /// <summary>Einstellungen wie in der App über Strg+, öffnen; der Dialog erscheint als echtes Fenster.</summary>
    private SettingsDialog OpenDialog()
    {
        SettingsDialog? dialog = null;
        _dialogs.OnSettings = s =>
        {
            dialog = new SettingsDialog(s);
            var closed = new TaskCompletionSource();
            dialog.Window.Closed += (_, _) => closed.TrySetResult();
            dialog.Window.Show(_window);
            return closed.Task;                                     // wie ShowDialog: erst nach dem Schließen zurück
        };
        _window.KeyPress(Key.OemComma, RawInputModifiers.Control, PhysicalKey.Comma, ",");
        WaitUntil(() => dialog is not null);
        Pump(150);
        return dialog!;
    }

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var p = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseMove(p);
        top.MouseDown(p, MouseButton.Left);
        top.MouseUp(p, MouseButton.Left);
        Pump(80);
    }

    private static T Find<T>(SettingsDialog d, string name) where T : Control => d.Window.Named<T>(name)!;

    [AvaloniaFact]
    public void Theme_choice_applies_at_once_and_is_remembered()
    {
        var d = OpenDialog();
        Assert.Contains("active", Find<Button>(d, "ThemeSystem").Classes);
        Click(Find<Button>(d, "ThemeDark"));
        Assert.Equal(ThemeVariant.Dark, Application.Current!.ActualThemeVariant);
        Assert.Contains("active", Find<Button>(d, "ThemeDark").Classes);
        Assert.DoesNotContain("active", Find<Button>(d, "ThemeSystem").Classes);
        Assert.Equal(ThemeChoice.Dark, new SettingsStore(_settingsPath).Current.Theme);

        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
            d.Window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "30-einstellungen-dunkel.png"), new PngBitmapEncoderOptions());

        Click(Find<Button>(d, "ThemeLight"));
        Assert.Equal(ThemeVariant.Light, Application.Current.ActualThemeVariant);
        Click(Find<Button>(d, "ThemeSystem"));
        Assert.Equal(ThemeVariant.Default, Application.Current.RequestedThemeVariant);
        d.Window.Close();

        // Der Knopf Hell/Dunkel in der Titelleiste merkt sich seine Wahl ebenfalls
        Application.Current.RequestedThemeVariant = ThemeVariant.Light;
        _vm.ToggleThemeCommand.Execute(null);
        Assert.Equal(ThemeVariant.Dark, Application.Current.ActualThemeVariant);
        Assert.Equal(ThemeChoice.Dark, new SettingsStore(_settingsPath).Current.Theme);
    }

    [AvaloniaFact]
    public void Open_zoom_is_used_for_the_next_document()
    {
        var d = OpenDialog();
        Assert.Contains("active", Find<Button>(d, "ZoomWidth").Classes);
        Click(Find<Button>(d, "ZoomPage"));
        Assert.Equal(OpenZoom.WholePage, MainViewModel.Settings.Current.OpenZoom);
        d.Window.Close();
        Run(_vm.OpenFileAsync(TestPdf.Create(_tmp.File("a.pdf"), pages: 2)));
        Pump(200);
        Assert.Equal(FitMode.Page, _vm.FitMode);

        d = OpenDialog();
        Click(Find<Button>(d, "ZoomActual"));
        d.Window.Close();
        Run(_vm.OpenFileAsync(TestPdf.Create(_tmp.File("b.pdf"), pages: 2)));
        Pump(200);
        Assert.Equal(FitMode.None, _vm.FitMode);
        Assert.Equal("100 %", _vm.ZoomText);
        Assert.Equal(OpenZoom.ActualSize, new SettingsStore(_settingsPath).Current.OpenZoom);
    }

    [AvaloniaFact]
    public void Sidebar_tab_on_opening_follows_the_setting()
    {
        // Standard: „Inhalt“, wenn das Dokument Lesezeichen hat (die Testdatei hat welche)
        Run(_vm.OpenFileAsync(TestPdf.Create(_tmp.File("a.pdf"), pages: 2)));
        Pump(200);
        Assert.True(_vm.HasOutline);
        Assert.Equal(1, _vm.SidebarTab);

        var d = OpenDialog();
        Assert.Contains("active", Find<Button>(d, "SidebarContents").Classes);
        Click(Find<Button>(d, "SidebarPages"));
        Assert.Equal(OpenSidebar.Pages, MainViewModel.Settings.Current.OpenSidebar);
        d.Window.Close();
        Run(_vm.OpenFileAsync(TestPdf.Create(_tmp.File("b.pdf"), pages: 2)));
        Pump(200);
        Assert.True(_vm.HasOutline);
        Assert.Equal(0, _vm.SidebarTab);                                   // trotz Lesezeichen „Seiten“
        Assert.Equal(OpenSidebar.Pages, new SettingsStore(_settingsPath).Current.OpenSidebar);
    }

    [AvaloniaFact]
    public void Stamp_date_setting_matches_the_stamp_menu_and_is_remembered()
    {
        var d = OpenDialog();
        var box = Find<CheckBox>(d, "StampDateBox");
        Assert.True(box.IsChecked);
        Click(box);
        Assert.False(_vm.StampWithDate);
        Assert.False(new SettingsStore(_settingsPath).Current.StampWithDate);
        d.Window.Close();
        _vm.StampWithDate = true;                                   // Schalter im Stempel-Menü
        Assert.True(OpenDialog().Window.Named<CheckBox>("StampDateBox")!.IsChecked);
    }

    [AvaloniaFact]
    public void Saved_data_can_be_cleared_signatures_only_after_asking_again()
    {
        _vm.Recent!.Add(TestPdf.Create(_tmp.File("a.pdf"), pages: 1));
        _vm.Recent.Add(TestPdf.Create(_tmp.File("b.pdf"), pages: 1));
        _vm.RefreshRecent();
        _vm.Signatures!.Add(SavedSignature.FromStrokes([[new PdfPoint(0, 0), new PdfPoint(40, 20)]], "#1A1A1A", 2)!);
        _vm.Signatures.Add(SavedSignature.FromStrokes([[new PdfPoint(0, 10), new PdfPoint(30, 0)]], "#1E3A8A", 2)!);
        var d = OpenDialog();
        Assert.Contains(d.Window.GetLogicalDescendantsText(), t => t == "2 zuletzt geöffnete Dateien");
        Assert.Contains(d.Window.GetLogicalDescendantsText(), t => t == "2 gespeicherte Unterschriften");

        Click(Find<Button>(d, "ClearRecentButton"));
        Assert.Empty(_vm.Recent.Items);
        Assert.False(_vm.HasRecent);                                // Startseite zeigt keine Liste mehr
        Assert.False(Find<Button>(d, "ClearRecentButton").IsEnabled);
        Assert.Contains(d.Window.GetLogicalDescendantsText(), t => t == "Keine zuletzt geöffneten Dateien");

        var delete = Find<Button>(d, "DeleteSignaturesButton");
        Click(delete);
        Assert.Equal(2, _vm.Signatures.Items.Count);                // erst nachfragen
        Assert.Equal("Wirklich löschen?", delete.Content);
        Click(delete);
        Assert.Empty(_vm.Signatures.Items);
        Assert.False(_vm.HasSavedSignatures);
        Assert.False(delete.IsEnabled);
        Assert.Equal("Löschen", delete.Content);
    }

    [AvaloniaFact]
    public void Make_default_closes_the_dialog_and_starts_the_usual_flow()
    {
        var app = new FakeDefaultApp();
        _vm.DefaultApp = app;
        var d = OpenDialog();
        Assert.Null(d.Window.Named<CheckBox>("RestoreSessionBox"));   // ohne Sitzungsablage (Tests) nicht da

        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
            d.Window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "31-einstellungen.png"), new PngBitmapEncoderOptions());

        bool closed = false;
        d.Window.Closed += (_, _) => closed = true;
        Click(Find<Button>(d, "MakeDefaultButton"));
        Assert.True(closed);
        WaitUntil(() => app.Registered == 1);                     // nach der Rückfrage (Fake: bestätigt) wie auf der Startseite
        Assert.Single(_dialogs.Confirms);
        Assert.Equal(1, app.SettingsOpened);

        app.Default = true;
        _vm.RefreshDefaultApp();
        d = OpenDialog();
        Assert.Null(d.Window.Named<Button>("MakeDefaultButton"));
        Assert.Contains(d.Window.GetLogicalDescendantsText(), t => t.Contains("ist das Standard-PDF-Programm"));
    }

    private sealed class FakeDefaultApp : IDefaultAppService
    {
        public bool Default { get; set; }
        public int Registered { get; private set; }
        public int SettingsOpened { get; private set; }
        public string ExePath => @"C:\Programme\VelluraPDF\VelluraPDF.exe";
        public bool IsDefault() => Default;
        public void Register() => Registered++;
        public void OpenSettings() => SettingsOpened++;
    }

    // ------------------------------------------------------------------ Updates
    private static readonly UpdateInfo Newer = new(new Version(9, 1, 0), "https://github.com/Geisterwerk/VelluraPDF/releases/tag/v9.1.0");

    private void FakeGitHub(UpdateInfo? answer, bool offline = false)
    {
        MainViewModel.Updates.OpenUrl = _opened.Add;
        MainViewModel.Updates.Fetch = _ =>
        {
            _fetches++;
            return offline ? Task.FromException<UpdateInfo?>(new HttpRequestException("offline")) : Task.FromResult(answer);
        };
    }

    [AvaloniaFact]
    public void Newer_version_shows_a_hint_that_opens_the_release_page_and_can_be_dismissed_for_that_version()
    {
        FakeGitHub(Newer);
        var hint = _window.FindControl<Control>("UpdateHint")!;
        Pump();
        Assert.False(hint.IsVisible);

        Run(MainViewModel.Updates.CheckOnStartAsync());
        Pump();
        Assert.True(hint.IsVisible);
        Assert.Equal("VelluraPDF 9.1.0 ist verfügbar", _vm.UpdateState.HintText);

        Click(_window.FindControl<Button>("UpdateLink")!);
        Assert.Equal([Newer.Url], _opened);

        Click(_window.FindControl<Button>("UpdateDismiss")!);
        Assert.False(hint.IsVisible);
        Assert.Equal("9.1.0", new SettingsStore(_settingsPath).Current.SkippedUpdate);

        // Nächster Start: dieselbe Version wird nicht mehr gemeldet, eine neuere schon
        Run(MainViewModel.Updates.CheckOnStartAsync());
        Pump();
        Assert.False(hint.IsVisible);
        FakeGitHub(Newer with { Version = new Version(9, 2, 0) });
        Run(MainViewModel.Updates.CheckOnStartAsync());
        Pump();
        Assert.True(hint.IsVisible);
    }

    [AvaloniaFact]
    public void Startup_check_can_be_switched_off_and_stays_quiet_when_offline()
    {
        FakeGitHub(null, offline: true);
        Run(MainViewModel.Updates.CheckOnStartAsync());
        Assert.Equal(1, _fetches);
        Assert.False(MainViewModel.Updates.HasHint);
        Assert.Empty(_dialogs.Errors);

        var d = OpenDialog();
        var box = Find<CheckBox>(d, "UpdateCheckBox");
        Assert.True(box.IsChecked);
        Click(box);
        Assert.False(new SettingsStore(_settingsPath).Current.CheckForUpdates);
        d.Window.Close();
        Pump();

        FakeGitHub(Newer);
        Run(MainViewModel.Updates.CheckOnStartAsync());
        Assert.Equal(1, _fetches);                                    // ausgeschaltet: GitHub wird nicht gefragt
        Assert.False(MainViewModel.Updates.HasHint);
    }

    [AvaloniaFact]
    public void Check_now_in_settings_reports_the_result()
    {
        FakeGitHub(null);
        var d = OpenDialog();
        Assert.Contains("Installiert: VelluraPDF", Texts(d));
        Click(Find<Button>(d, "CheckUpdateButton"));
        WaitUntil(() => Texts(d).Contains("ist aktuell"));

        FakeGitHub(Newer);
        Click(Find<Button>(d, "CheckUpdateButton"));
        WaitUntil(() => Texts(d).Contains("9.1.0 ist verfügbar"));
        Assert.True(MainViewModel.Updates.HasHint);

        FakeGitHub(null, offline: true);
        Click(Find<Button>(d, "CheckUpdateButton"));
        WaitUntil(() => Texts(d).Contains("nicht erreichbar"));
    }

    [AvaloniaFact]
    public void Without_update_source_the_settings_show_no_update_section()
    {
        var d = OpenDialog();
        Assert.Null(d.Window.Named<CheckBox>("UpdateCheckBox"));
    }

    private static string Texts(SettingsDialog d) => string.Join("\n", d.Window.GetLogicalDescendantsText());
}

internal static class LogicalText
{
    public static IEnumerable<string> GetLogicalDescendantsText(this Window window) =>
        Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<TextBlock>().Select(t => t.Text ?? "");
}

internal static class NamedControls
{
    /// <summary>Steuerelement nach Namen – auch in Fenstern, die im Code gebaut sind (ohne Namensbereich).</summary>
    public static T? Named<T>(this Control root, string name) where T : Control =>
        Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(root).OfType<T>().FirstOrDefault(c => c.Name == name);
}
