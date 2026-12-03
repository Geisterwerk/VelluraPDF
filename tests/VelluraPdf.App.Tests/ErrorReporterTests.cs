using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using VelluraPdf.App.Services;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Globaler Fehlerfänger: protokolliert, meldet höchstens eine Meldung gleichzeitig.</summary>
public sealed class ErrorReporterTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly string _oldLog = ErrorReporter.LogPath;

    public ErrorReporterTests() => ErrorReporter.LogPath = _tmp.File(Path.Combine("sub", "error.log"));

    public void Dispose()
    {
        ErrorReporter.Show = null;
        ErrorReporter.LogPath = _oldLog;
        _tmp.Dispose();
    }

    [AvaloniaFact]
    public void Report_logs_and_shows_one_message_at_a_time()
    {
        var shown = new List<string>();
        var open = new TaskCompletionSource();
        ErrorReporter.Show = (title, message) => { shown.Add(message); return open.Task; };

        ErrorReporter.Report(new InvalidOperationException("Erster Fehler"));
        ErrorReporter.Report(new InvalidOperationException("Zweiter Fehler")); // während die erste Meldung offen ist
        Dispatcher.UIThread.RunJobs();
        Assert.Single(shown);
        Assert.Contains("Erster Fehler", shown[0]);
        Assert.Contains("läuft weiter", shown[0]);

        open.SetResult(); // Meldung geschlossen
        Dispatcher.UIThread.RunJobs();
        ErrorReporter.Report(new InvalidOperationException("Dritter Fehler"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, shown.Count);

        var log = File.ReadAllText(ErrorReporter.LogPath);
        Assert.Contains("Erster Fehler", log);
        Assert.Contains("Zweiter Fehler", log); // protokolliert wird jeder Fehler
        Assert.Contains("Dritter Fehler", log);
    }

    [AvaloniaFact]
    public void A_failing_message_box_does_not_throw()
    {
        ErrorReporter.Show = (_, _) => throw new InvalidOperationException("Dialog kaputt");
        ErrorReporter.Report(new InvalidOperationException("Fehler"));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Dialog kaputt", File.ReadAllText(ErrorReporter.LogPath));
    }
}
