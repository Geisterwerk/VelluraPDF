using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Win32;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;
using static VelluraPdf.Tests.TestPdf;

namespace VelluraPdf.App.Tests;

/// <summary>Zwei PDFs vergleichen und VelluraPDF als Standard-PDF-Programm anbieten.</summary>
public sealed class CompareUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public CompareUiTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = _dialogs;
    }

    public void Dispose()
    {
        foreach (var w in _window.OwnedWindows.ToList()) w.Close();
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

    private static string Page(int n, string body = "Der Vertrag beginnt am ersten Mai") =>
        Line($"Kapitel {n}", 100) + Line(body, 140) + Line($"Ende von Kapitel {n}", 180);

    private (string A, string B) TwoVersions()
    {
        var a = CreateWithContent(_tmp.File("vertrag-v1.pdf"), Page(1), Page(2), Page(3));
        var b = CreateWithContent(_tmp.File("vertrag-v2.pdf"), Page(1), Page(2, "Der Vertrag beginnt am ersten Juni"), Page(3), Page(4));
        return (a, b);
    }

    private void Open(string path)
    {
        _ = _vm.OpenFileAsync(path);
        WaitUntil(() => _vm.HasDocument);
        Pump(200);
    }

    [AvaloniaFact]
    public void Compare_command_picks_a_file_and_reports_the_differences()
    {
        var (a, b) = TwoVersions();
        Open(a);
        _dialogs.OpenFiles.Enqueue([b]);
        _vm.CompareCommand.Execute(null);
        WaitUntil(() => _dialogs.Comparisons.Count == 1);
        var r = _dialogs.Comparisons[0];
        Assert.Equal(2, r.DifferentCount);
        Assert.Contains(r.Pages, p => p is { Change: PageChange.Changed, PageA: 1, PageB: 1 });
        Assert.Contains(r.Pages, p => p is { Change: PageChange.Added, PageB: 3 });
        Assert.Contains("2 Seiten unterschiedlich", _vm.StatusText);
    }

    [AvaloniaFact]
    public void Compare_window_shows_pairs_and_jumps_between_changes()
    {
        var (a, b) = TwoVersions();
        Open(a);
        _vm.Dialogs = new DialogService(_window);
        var task = _vm.CompareWithAsync(b);
        WaitUntil(() => _window.OwnedWindows.Count == 1);
        var win = Assert.IsType<CompareWindow>(_window.OwnedWindows[0]);
        Pump(300);
        Assert.Contains("2 Seiten unterschiedlich", win.SummaryText);
        Assert.Equal((1, 1), (win.Selected!.PageA, win.Selected.PageB)); // erste Änderung vorausgewählt

        var next = win.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "NextChange");
        var prev = win.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "PrevChange");
        Assert.False(prev.IsEnabled);
        win.KeyPress(Key.F3, RawInputModifiers.None, PhysicalKey.None, null);
        Pump(100);
        Assert.Equal(PageChange.Added, win.Selected!.Change);
        Assert.False(next.IsEnabled);
        win.Previous();
        Pump(100);
        Assert.Equal(1, win.Selected!.PageA);

        // Seiten werden gerendert
        Pump(800);
        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
            win.CaptureRenderedFrame()?.Save(Path.Combine(dir, "20-vergleich.png"), new PngBitmapEncoderOptions());

        win.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        WaitUntil(() => task.IsCompleted);
        Assert.Empty(_window.OwnedWindows);
        Assert.True(_vm.HasDocument);
    }

    [AvaloniaFact]
    public void Compare_window_keeps_only_a_few_page_images_in_memory()
    {
        var count = CompareWindow.MaxCachedPagesPerSide + 4;
        var a = CreateWithContent(_tmp.File("lang-v1.pdf"), Enumerable.Range(1, count).Select(n => Page(n)).ToArray());
        var b = CreateWithContent(_tmp.File("lang-v2.pdf"), Enumerable.Range(1, count).Select(n => Page(n, "Der Vertrag beginnt am ersten Juni")).ToArray());
        Open(a);
        _vm.Dialogs = new DialogService(_window);
        var task = _vm.CompareWithAsync(b);
        WaitUntil(() => _window.OwnedWindows.Count == 1);
        var win = Assert.IsType<CompareWindow>(_window.OwnedWindows[0]);
        for (int i = 0; i < count; i++)
        {
            Pump(250);
            win.Next();
        }
        Pump(500);
        var (left, right) = win.CachedPageImages;
        Assert.InRange(left, 1, CompareWindow.MaxCachedPagesPerSide);
        Assert.InRange(right, 1, CompareWindow.MaxCachedPagesPerSide);
        win.Close();
        WaitUntil(() => task.IsCompleted);
        Assert.Equal((0, 0), win.CachedPageImages);                               // beim Schließen alles freigegeben
    }

    [AvaloniaFact]
    public void Default_app_offer_registers_and_opens_settings_after_confirmation()
    {
        var fake = new FakeDefaultApp();
        _vm.DefaultApp = fake;
        Pump(100);
        var link = _window.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "DefaultAppLink");
        Assert.True(link.IsVisible);                    // Startbildschirm bietet es an

        _dialogs.ConfirmResult = false;
        _vm.MakeDefaultPdfAppCommand.Execute(null);
        Pump(100);
        Assert.Equal(0, fake.Registered);               // abgelehnt: nichts eingetragen

        _dialogs.ConfirmResult = true;
        _vm.MakeDefaultPdfAppCommand.Execute(null);
        WaitUntil(() => fake.SettingsOpened == 1);
        Assert.Equal(1, fake.Registered);
        Assert.Contains(fake.ExePath, _dialogs.Confirms[^1]);

        fake.Default = true;                            // in den Einstellungen gewählt, Fenster wieder aktiv
        _vm.RefreshDefaultApp();
        Pump(100);
        Assert.True(_vm.IsDefaultPdfApp);
        Assert.False(link.IsVisible);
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
}

/// <summary>Registry-Einträge und Weiterreichen an die laufende Instanz (ohne Fenster).</summary>
public sealed class DefaultAppAndInstanceTests
{
    [Fact]
    public void Registration_writes_progid_capabilities_and_registered_application()
    {
        if (!OperatingSystem.IsWindows()) return;
        var testPath = $@"Software\VelluraPdfTests\{Guid.NewGuid():N}";
        var root = Registry.CurrentUser.CreateSubKey(testPath);
        try
        {
            var exe = @"C:\Programme\VelluraPDF\VelluraPDF.exe";
            var app = new WindowsDefaultApp(exe, root);
            Assert.False(app.IsDefault());
            app.Register();

            string? Get(string path, string name = "") => root.OpenSubKey(path)?.GetValue(name) as string;
            Assert.Equal($"\"{exe}\" \"%1\"", Get(@"Software\Classes\VelluraPDF.Document\shell\open\command"));
            Assert.Equal("", Get(@"Software\Classes\.pdf\OpenWithProgids", "VelluraPDF.Document"));
            Assert.Equal("VelluraPDF.Document", Get(WindowsDefaultApp.CapabilitiesPath + @"\FileAssociations", ".pdf"));
            Assert.Equal(WindowsDefaultApp.CapabilitiesPath, Get(@"Software\RegisteredApplications", "VelluraPDF"));
            Assert.Equal("VelluraPDF", Get(WindowsDefaultApp.CapabilitiesPath, "ApplicationName"));

            // Wahl des Benutzers in den Windows-Einstellungen
            using (var choice = root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.pdf\UserChoice"))
                choice.SetValue("ProgId", "VelluraPDF.Document");
            Assert.True(app.IsDefault());
        }
        finally
        {
            root.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(testPath, throwOnMissingSubKey: false);
            using (var parent = Registry.CurrentUser.OpenSubKey(@"Software\VelluraPdfTests"))
                if (parent is { SubKeyCount: 0, ValueCount: 0 }) Registry.CurrentUser.DeleteSubKey(@"Software\VelluraPdfTests", throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Files_reach_the_running_instance()
    {
        var name = $"VelluraPDF-Test-{Guid.NewGuid():N}";
        Assert.False(SingleInstance.TryForward(name, ["a.pdf"], 100)); // noch keine Instanz
        var received = new List<string>();
        using var gate = new ManualResetEventSlim();
        using (SingleInstance.Listen(name, files => { lock (received) received.AddRange(files); gate.Set(); }))
        {
            var deadline = DateTime.UtcNow.AddSeconds(20); // großzügig: parallel laufende UI-Tests bremsen den Thread-Pool
            bool sent;
            while (!(sent = SingleInstance.TryForward(name, [@"C:\Akten\eins.pdf", @"D:\zwei – Kopie.pdf"])) && DateTime.UtcNow < deadline)
                Thread.Sleep(50); // Server startet im Hintergrund
            Assert.True(sent);
            Assert.True(gate.Wait(20000));
            lock (received) Assert.Equal([@"C:\Akten\eins.pdf", @"D:\zwei – Kopie.pdf"], received);
        }
    }
}
