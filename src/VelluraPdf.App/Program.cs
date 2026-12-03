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
