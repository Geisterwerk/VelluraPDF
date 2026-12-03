using System.IO.Pipes;
using VelluraPdf.Core;

namespace VelluraPdf.Tests;

/// <summary>Weitergabe an die laufende Instanz: ein hängender Prozess darf andere Weitergaben nicht blockieren.</summary>
public sealed class SingleInstanceTests
{
    [Fact]
    public async Task A_connection_that_never_finishes_does_not_block_later_files()
    {
        var name = "VelluraPDF-Test-" + Guid.NewGuid().ToString("N");
        var received = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var instance = SingleInstance.Listen(name, files => received.TrySetResult(files), TimeSpan.FromMilliseconds(300));

        // Verbindet sich, schickt etwas, schließt aber nie
        using var stuck = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
        await stuck.ConnectAsync(5000);
        stuck.Write("halb"u8);
        stuck.Flush();

        // Die Instanz muss die hängende Verbindung nach dem Zeitlimit verwerfen (sonst bliebe sie für immer belegt).
        var end = DateTime.UtcNow.AddSeconds(10);
        bool dropped = false;
        while (!dropped && DateTime.UtcNow < end)
        {
            try { stuck.Write("x"u8); stuck.Flush(); await Task.Delay(50); }
            catch (IOException) { dropped = true; }
        }
        Assert.True(dropped, "Hängende Verbindung wurde verworfen");

        // Danach kommen Dateien wieder an. Unter Linux (Unix-Sockets) kann eine Verbindung, die genau beim Neuaufbau
        // des Servers eintrifft, verloren gehen – daher hier bei Bedarf erneut versuchen.
        while (!received.Task.IsCompleted && DateTime.UtcNow < end.AddSeconds(10))
        {
            SingleInstance.TryForward(name, ["C:/a.pdf", "C:/b.pdf"], 200);
            await Task.WhenAny(received.Task, Task.Delay(500));
        }
        Assert.True(received.Task.IsCompleted, "Weitergabe nach verworfener Verbindung möglich");
        Assert.Equal(["C:/a.pdf", "C:/b.pdf"], await received.Task);
    }
}
