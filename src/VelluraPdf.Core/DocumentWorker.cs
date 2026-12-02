namespace VelluraPdf.Core;

public enum WorkPriority
{
    Edit = 0,   // Öffnen, Bearbeiten, Speichern – strikt in Einreichungsreihenfolge
    View = 1,   // sichtbare Seiten
    Search = 2,
    Thumbnail = 3,
}

/// <summary>
/// Ein Hintergrund-Thread mit Prioritätswarteschlange. Alle Dokumentzugriffe laufen seriell hier,
/// der UI-Thread blockiert nie. Fortsetzungen von <c>await</c> laufen über den SynchronizationContext
/// des Aufrufers (in der App also wieder im UI-Thread).
/// </summary>
public sealed class DocumentWorker : IDisposable
{
    private readonly PriorityQueue<Action, (int Priority, long Seq)> _queue = new();
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Thread _thread;
    private long _seq;
    private bool _stopping;

    public DocumentWorker()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "vellura-document-worker" };
        _thread.Start();
    }

    public Task<T> Run<T>(WorkPriority priority, Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(priority, () =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception e) { tcs.SetException(e); }
        });
        return tcs.Task;
    }

    public Task Run(WorkPriority priority, Action work) => Run(priority, () => { work(); return true; });

    private void Enqueue(WorkPriority priority, Action action)
    {
        lock (_lock)
        {
            if (_stopping) throw new ObjectDisposedException(nameof(DocumentWorker));
            _queue.Enqueue(action, ((int)priority, _seq++));
        }
        _signal.Release();
    }

    private void Run()
    {
        while (true)
        {
            _signal.Wait();
            Action? next;
            lock (_lock)
            {
                if (!_queue.TryDequeue(out next, out _))
                {
                    if (_stopping) return;
                    continue;
                }
            }
            next();
        }
    }

    public void Dispose()
    {
        // Bereits eingereihte Arbeit (z. B. Schließen) wird noch abgearbeitet.
        lock (_lock) _stopping = true;
        _signal.Release();
        _thread.Join(TimeSpan.FromSeconds(5));
    }
}
