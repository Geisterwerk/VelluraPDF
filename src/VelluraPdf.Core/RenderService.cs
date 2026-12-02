using VelluraPdf.Engine;

namespace VelluraPdf.Core;

public enum RenderChannel { View, Thumbnail }

/// <summary>
/// Asynchrones Rendering mit LRU-Cache. <typeparamref name="TImage"/> ist der Bildtyp der UI
/// (z. B. Avalonia-Bitmap); die Umwandlung läuft per Fabrik im Worker-Thread.
/// Veraltete Aufträge (alte Revision / aus dem Bild gescrollt) werden ohne Rendern verworfen.
/// </summary>
public sealed class RenderService<TImage>(DocumentWorker worker, Func<RasterImage, TImage> factory, long maxCacheBytes = 384L << 20)
    where TImage : class
{
    public const long MaxPixels = 32_000_000;

    private readonly record struct Key(int Revision, int Page, int ScaleBucket);
    private sealed record Entry(TImage Image, long Bytes, double Scale);

    private readonly LinkedList<(Key Key, Entry Entry)> _lru = new();
    private readonly Dictionary<Key, LinkedListNode<(Key Key, Entry Entry)>> _cache = new();
    private readonly HashSet<Key> _pending = [];
    private readonly HashSet<(int Revision, int Page)> _failed = [];
    private readonly Lock _visibleLock = new();
    private readonly Dictionary<RenderChannel, HashSet<int>?> _visible = new();
    private IPdfDocument? _doc;
    private volatile int _revision;
    private long _bytes;

    /// <summary>Kanal, Seite, Revision – wird im UI-Thread ausgelöst.</summary>
    public event Action<RenderChannel, int, int>? Rendered;
    public event Action<int, string>? RenderFailed;

    public int Revision => _revision;

    public void Reset(IPdfDocument? doc, int revision)
    {
        _doc = doc;
        _revision = revision;
        _lru.Clear();
        _cache.Clear();
        _pending.Clear();
        _failed.Clear();
        _bytes = 0;
    }

    public void SetVisible(RenderChannel channel, IEnumerable<int>? pages)
    {
        lock (_visibleLock) _visible[channel] = pages is null ? null : [.. pages];
    }

    private static int Bucket(double scale) => (int)Math.Round(scale * 1000);

    public TImage? GetCached(int page, double scale)
    {
        if (!_cache.TryGetValue(new Key(_revision, page, Bucket(scale)), out var node)) return null;
        _lru.Remove(node);
        _lru.AddLast(node);
        return node.Value.Entry.Image;
    }

    /// <summary>Bestes vorhandenes Bild einer Seite (beliebige Skalierung) als Platzhalter beim Zoomen.</summary>
    public TImage? GetBestAvailable(int page)
    {
        Entry? best = null;
        foreach (var (key, entry) in _lru)
            if (key.Revision == _revision && key.Page == page && (best is null || entry.Scale > best.Scale))
                best = entry;
        return best?.Image;
    }

    /// <summary>Liefert das Bild aus dem Cache oder plant das Rendern ein (Ergebnis über <see cref="Rendered"/>).</summary>
    public TImage? Request(int page, double scale, RenderChannel channel)
    {
        if (GetCached(page, scale) is { } img) return img;
        var doc = _doc;
        if (doc is null) return null;
        var key = new Key(_revision, page, Bucket(scale));
        if (_pending.Contains(key) || _failed.Contains((key.Revision, page))) return null;
        _pending.Add(key);
        var prio = channel == RenderChannel.View ? WorkPriority.View : WorkPriority.Thumbnail;
        _ = CompleteAsync(worker.Run(prio, () => RenderJob(doc, key, scale, channel)), key, channel);
        return null;
    }

    private (TImage Image, long Bytes, double Scale)? RenderJob(IPdfDocument doc, Key key, double scale, RenderChannel channel)
    {
        if (key.Revision != _revision) return null;
        lock (_visibleLock)
            if (_visible.TryGetValue(channel, out var vis) && vis is not null && !vis.Contains(key.Page)) return null;
        if (key.Page >= doc.PageCount) return null;
        var raster = doc.Render(key.Page, scale, MaxPixels);
        return (factory(raster), raster.Pixels.LongLength, raster.Scale);
    }

    private async Task CompleteAsync(Task<(TImage Image, long Bytes, double Scale)?> task, Key key, RenderChannel channel)
    {
        (TImage Image, long Bytes, double Scale)? result;
        try
        {
            result = await task;
        }
        catch (Exception e)
        {
            _pending.Remove(key);
            if (key.Revision != _revision) return;
            _failed.Add((key.Revision, key.Page));
            RenderFailed?.Invoke(key.Page, e.Message);
            return;
        }
        _pending.Remove(key);
        if (result is not { } r || key.Revision != _revision) return;

        var node = _lru.AddLast((key, new Entry(r.Image, r.Bytes, r.Scale)));
        _cache[key] = node;
        _bytes += r.Bytes;
        while (_bytes > maxCacheBytes && _lru.Count > 1)
        {
            var oldest = _lru.First!;
            _lru.RemoveFirst();
            _cache.Remove(oldest.Value.Key);
            _bytes -= oldest.Value.Entry.Bytes;
            // Kein Dispose: Das Bild kann noch in einer laufenden Zeichenoperation stecken; der GC räumt auf.
        }
        Rendered?.Invoke(channel, key.Page, key.Revision);
    }
}
