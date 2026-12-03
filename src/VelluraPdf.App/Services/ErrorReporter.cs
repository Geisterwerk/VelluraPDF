using Avalonia.Threading;

namespace VelluraPdf.App.Services;

/// <summary>
/// Letzte Verteidigungslinie gegen unerwartete Ausnahmen: Fehler im UI-Thread (auch aus <c>async void</c>) werden
/// abgefangen, in <see cref="LogPath"/> protokolliert und gemeldet – die App läuft weiter, ungespeicherte Tabs bleiben
/// offen. Ausnahmen anderer Threads lassen sich nicht abfangen; sie werden vor dem Beenden wenigstens protokolliert.
/// </summary>
public static class ErrorReporter
{
    public const string Title = "Unerwarteter Fehler";
    private const long MaxLogBytes = 512 * 1024;
    private static bool _showing;

    /// <summary>Protokolldatei (nur lokal, wird nirgends hin gesendet).</summary>
    public static string LogPath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VelluraPDF", "error.log");

    /// <summary>Zeigt die Meldung an (Titel, Text); null = nur protokollieren.</summary>
    public static Func<string, string, Task>? Show { get; set; }

    public static void Install()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            e.Handled = true;
            Report(e.Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log(e.Exception, "Task");
            e.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log(e.ExceptionObject as Exception, "Absturz");
    }

    /// <summary>Protokollieren und – falls nicht schon eine Meldung offen ist – dem Benutzer zeigen.</summary>
    public static void Report(Exception e)
    {
        Log(e, "UI");
        if (_showing || Show is not { } show) return;
        _showing = true;
        Dispatcher.UIThread.Post(async () =>
        {
            try { await show(Title, Message(e)); }
            catch (Exception inner) { Log(inner, "Meldung"); }
            finally { _showing = false; }
        });
    }

    public static string Message(Exception e) =>
        $"{e.Message}\n\nVelluraPDF läuft weiter. Geänderte Dokumente sicherheitshalber gleich speichern, am besten unter " +
        $"neuem Namen.\n\nDetails stehen in „{LogPath}“.";

    public static void Log(Exception? e, string source)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            var info = new FileInfo(LogPath);
            if (info.Exists && info.Length > MaxLogBytes) File.Move(LogPath, LogPath + ".old", overwrite: true);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}] {e}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception) { /* Protokollieren darf selbst nie scheitern */ }
    }
}
