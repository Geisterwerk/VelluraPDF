using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        if (!OperatingSystem.IsMacOS()) return;
        // Programmmenü in der Menüleiste: ohne eigenes Menü stünde dort „About Avalonia“. Beenden usw. ergänzt Avalonia.
        var about = new Avalonia.Controls.NativeMenuItem(Strings.Main_About);
        about.Click += (_, _) =>
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow.DataContext: MainViewModel vm }) vm.ShowAboutCommand.Execute(null);
        };
        Avalonia.Controls.NativeMenu.SetMenu(this, new Avalonia.Controls.NativeMenu { about });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Texterkennung und Sprachausgabe vor dem Fenster anmelden: Menüleiste und Vorlesen-Knopf prüfen beim Aufbau,
            // ob es sie gibt (CanRecognizeText/CanReadAloud melden keine Änderung) – danach gesetzt blieben sie unsichtbar.
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240)) MainViewModel.TextRecognizerFactory = Services.WindowsOcr.TryCreate;
            MainViewModel.SpeechFactory = Services.SystemSpeech.TryCreate;
            var session = new DocumentSession<Bitmap>(new PdfiumEngine(), ToBitmap);
            var vm = new MainViewModel(session) { Recent = new RecentFiles(RecentFiles.DefaultPath), Colors = new RecentColors(RecentColors.DefaultPath), Signatures = new SignatureStore(SignatureStore.DefaultPath) };
            if (OperatingSystem.IsWindows() && Environment.ProcessPath is { } exe) vm.DefaultApp = new Services.WindowsDefaultApp(exe);
            var window = new MainWindow { DataContext = vm };
            desktop.MainWindow = window;
            // Unerwartete Fehler melden statt die App samt ungespeicherter Tabs zu beenden
            var errors = new Services.DialogService(window);
            Services.ErrorReporter.Show = errors.ShowErrorAsync;
            Services.ErrorReporter.Install();
            // Weitere Starts mit Dateien (Doppelklick im Explorer) landen als Tabs in diesem Fenster.
            var instance = SingleInstance.Listen(SingleInstance.DefaultName, paths => Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
            {
                if (window.WindowState == Avalonia.Controls.WindowState.Minimized) window.WindowState = Avalonia.Controls.WindowState.Normal;
                window.Activate();
                await window.Tabs.OpenEachAsync(paths);
            }));
            // macOS übergibt Dateien („Öffnen mit“, Doppelklick im Finder) nicht als Argument, sondern als Apple Event.
            if (TryGetFeature(typeof(Avalonia.Controls.ApplicationLifetimes.IActivatableLifetime)) is Avalonia.Controls.ApplicationLifetimes.IActivatableLifetime activatable)
                activatable.Activated += (_, e) =>
                {
                    if (e is not Avalonia.Controls.ApplicationLifetimes.FileActivatedEventArgs opened) return;
                    var paths = opened.Files.Select(f => Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(f)).OfType<string>().ToList();
                    if (paths.Count > 0) Avalonia.Threading.Dispatcher.UIThread.Post(async () => await window.Tabs.OpenEachAsync(paths));
                };
            desktop.Exit += (_, _) => { instance.Dispose(); window.Tabs.DisposeAll(); Services.OpenedAttachments.Shared.Dispose(); };
            _ = Task.Run(() => Services.OpenedAttachments.CleanUp()); // Reste früherer Sitzungen
            var args = desktop.Args ?? [];
            MainViewModel.Settings = new SettingsStore(SettingsStore.DefaultPath);
            MainViewModel.Trusted = new TrustedSigners(TrustedSigners.DefaultPath);
            MainViewModel.ApplyTheme(MainViewModel.Settings.Current.Theme);
            if (args.Contains("--dark")) RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            if (args.Contains("--light")) RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
            var files = args.Where(a => !a.StartsWith("--")).ToList();
            window.Tabs.SessionStore = new SessionStore(SessionStore.DefaultPath);
            foreach (var tab in window.Tabs.Items) tab.Host = window.Tabs; // Schalter im Menü neu lesen
            if (files.Count > 0) window.Opened += async (_, _) => await window.Tabs.OpenEachAsync(files); // je Datei ein Tab
            else window.Opened += async (_, _) => await window.Tabs.RestoreSessionAsync(); // sonst die letzten Tabs
            // Nach neuer Version suchen (abschaltbar), etwas verzögert, damit der Start nicht wartet
            MainViewModel.Updates.Fetch = UpdateNotifier.GitHub;
            window.Opened += async (_, _) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3));
                await MainViewModel.Updates.CheckOnStartAsync();
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Läuft im Worker-Thread: Rasterbild der Engine -> Avalonia-Bitmap (kopiert die Pixel).</summary>
    public static Bitmap ToBitmap(RasterImage r)
    {
        var handle = GCHandle.Alloc(r.Pixels, GCHandleType.Pinned);
        try
        {
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, handle.AddrOfPinnedObject(),
                new PixelSize(r.Width, r.Height), new Vector(96, 96), r.Stride);
        }
        finally
        {
            handle.Free();
        }
    }
}
