using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace VelluraPdf.Core;

/// <summary>
/// Eine laufende Instanz je Benutzer: Wird VelluraPDF mit Dateien gestartet (z. B. Doppelklick auf ein PDF), reicht
/// der neue Prozess die Pfade über eine benannte Pipe an die laufende Instanz weiter und beendet sich wieder.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly string _name;
    private readonly Action<IReadOnlyList<string>> _onFiles;
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Pipe-Name je Benutzer und Anmeldesitzung (Benutzername nur als Hash).</summary>
    public static string DefaultName
    {
        get
        {
            var user = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName + "\\" + Environment.UserName)))[..16];
            return $"VelluraPDF-{user}-{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
        }
    }

    private SingleInstance(string name, Action<IReadOnlyList<string>> onFiles)
    {
        _name = name;
        _onFiles = onFiles;
    }

    /// <summary>
    /// Dateien an eine laufende Instanz übergeben. true = angekommen (dieser Prozess kann sich beenden),
    /// false = keine Instanz erreichbar.
    /// </summary>
    public static bool TryForward(string name, IReadOnlyList<string> files, int timeoutMs = 400)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(timeoutMs);
            var payload = Encoding.UTF8.GetBytes(string.Join('\n', files) + "\n");
            pipe.Write(payload);
            pipe.Flush();
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Auf weitergereichte Dateien warten; <paramref name="onFiles"/> läuft in einem Hintergrund-Thread.</summary>
    public static SingleInstance Listen(string name, Action<IReadOnlyList<string>> onFiles)
    {
        var instance = new SingleInstance(name, onFiles);
        _ = Task.Run(instance.Loop);
        return instance;
    }

    private async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                var text = await reader.ReadToEndAsync(_stop.Token);
                var files = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (files.Length > 0) _onFiles(files);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                // Pipe schon vergeben (zweite Instanz) oder Verbindung abgebrochen: kurz warten, weiter lauschen.
                try { await Task.Delay(500, _stop.Token); } catch (OperationCanceledException) { return; }
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
