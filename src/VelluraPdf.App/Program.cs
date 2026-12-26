using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using VelluraPdf.Core;

namespace VelluraPdf.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Mit Dateien gestartet (Doppelklick auf ein PDF) und VelluraPDF läuft schon: dort als Tabs öffnen.
        var files = args.Where(a => !a.StartsWith("--")).Select(Path.GetFullPath).ToList();
        if (files.Count > 0 && !args.Contains("--new-window"))
        {
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(-1); // laufende Instanz darf sich nach vorn holen
            if (SingleInstance.TryForward(SingleInstance.DefaultName, files)) return;
        }
        // Sprache vor dem ersten Text festlegen; --lang=de/--lang=en übersteuert die Einstellung (z. B. für Screenshots)
        var language = new SettingsStore(SettingsStore.DefaultPath).Current.Language;
        if (args.Contains("--lang=de")) language = UiLanguage.German;
        if (args.Contains("--lang=en")) language = UiLanguage.English;
        ViewModels.SettingsViewModel.StartupCulture = System.Globalization.CultureInfo.CurrentUICulture;
        Language.Apply(Language.Resolve(language, System.Globalization.CultureInfo.CurrentUICulture));
        Shortcuts.UseMacTexts();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
            .LogToTrace();
}
