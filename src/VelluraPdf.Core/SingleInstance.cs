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
    private readonly TimeSpan _readTimeout;

    /// <summary>Größte angenommene Nachricht (Pfadliste); längere werden verworfen.</summary>
    public const int MaxMessageBytes = 1024 * 1024;

    /// <summary>Pipe-Name je Benutzer und Anmeldesitzung (Benutzername nur als Hash).</summary>
    public static string DefaultName
    {
        get
        {
            var user = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName + "\\" + Environment.UserName)))[..16];
            return $"VelluraPDF-{user}-{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
        }
    }

    private SingleInstance(string name, Action<IReadOnlyList<string>> onFiles, TimeSpan readTimeout)
    {
        _name = name;
        _onFiles = onFiles;
        _readTimeout = readTimeout;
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

    /// <summary>
    /// Auf weitergereichte Dateien warten; <paramref name="onFiles"/> läuft in einem Hintergrund-Thread. Eine
    /// Verbindung, die nach <paramref name="readTimeout"/> (Standard 5 s) nicht fertig ist, wird verworfen – sonst
    /// könnte ein hängender Prozess alle weiteren Weitergaben blockieren.
    /// </summary>
    public static SingleInstance Listen(string name, Action<IReadOnlyList<string>> onFiles, TimeSpan? readTimeout = null)
    {
        var instance = new SingleInstance(name, onFiles, readTimeout ?? TimeSpan.FromSeconds(5));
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
                using var read = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                read.CancelAfter(_readTimeout);
                if (await ReadMessageAsync(pipe, read.Token) is not { } text) continue; // zu lang
                var files = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (files.Length > 0) _onFiles(files);
            }
            catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
            {
                // Verbindung zu langsam: verwerfen und weiter lauschen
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

    /// <summary>Nachricht bis zum Verbindungsende lesen; null, wenn sie länger als <see cref="MaxMessageBytes"/> ist.</summary>
    private static async Task<string?> ReadMessageAsync(Stream pipe, CancellationToken cancel)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int n;
        while ((n = await pipe.ReadAsync(chunk, cancel)) > 0)
        {
            if (buffer.Length + n > MaxMessageBytes) return null;
            buffer.Write(chunk, 0, n);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
