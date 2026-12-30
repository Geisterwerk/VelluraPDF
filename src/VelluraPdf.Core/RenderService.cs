using VelluraPdf.Engine;

namespace VelluraPdf.Core;

public enum RenderChannel { View, Thumbnail }

/// <summary>Eine Kachel: Seite und Kachelindex bei einer bestimmten Skalierung.</summary>
public readonly record struct TileId(int Page, int X, int Y);

/// <summary>
/// Asynchrones Rendering mit LRU-Cache. <typeparamref name="TImage"/> ist der Bildtyp der UI
/// (z. B. Avalonia-Bitmap); die Umwandlung läuft per Fabrik im Worker-Thread.
/// Veraltete Aufträge (alte Revision / aus dem Bild gescrollt) werden ohne Rendern verworfen.
/// Bei hohem Zoom wird statt der ganzen Seite in Kacheln (<see cref="TileSize"/>²) gerendert.
/// </summary>
public sealed class RenderService<TImage>(DocumentWorker worker, Func<RasterImage, TImage> factory, long maxCacheBytes = 384L << 20)
    where TImage : class
{
    public const long MaxPixels = 32_000_000;
    public const int TileSize = 512;
    /// <summary>Ab dieser Pixelzahl einer Seite wird gekachelt.</summary>
    public const long TileThreshold = 6_000_000;
    /// <summary>Pixelzahl des festen Hintergrundbilds gekachelter Seiten (Platzhalter während Kacheln laden).</summary>
    public const long BackgroundPixels = 3_000_000;

    /// <summary><paramref name="Epoch"/>: Stand der einzelnen Seite (steigt bei <see cref="InvalidatePage"/>).</summary>
    private readonly record struct Key(int Revision, int Page, int Epoch, int ScaleBucket, int TileX = -1, int TileY = -1);
    private sealed record Entry(TImage Image, long Bytes, double Scale, bool Thumbnail);

    private readonly LinkedList<(Key Key, Entry Entry)> _lru = new();
    private readonly Dictionary<Key, LinkedListNode<(Key Key, Entry Entry)>> _cache = new();
    private readonly HashSet<Key> _pending = [];
    private readonly HashSet<(int Revision, int Page)> _failed = [];
    private readonly Lock _visibleLock = new();
    private readonly Dictionary<RenderChannel, HashSet<int>?> _visible = new();
    private HashSet<(TileId Tile, int Bucket)> _visibleTiles = [];
    private readonly Dictionary<int, int> _epochs = [];
    private IPdfDocument? _doc;
    private volatile int _revision;
    private long _bytes;

    /// <summary>Kanal, Seite, Revision – wird im UI-Thread ausgelöst (auch für Kacheln).</summary>
    public event Action<RenderChannel, int, int>? Rendered;
    public event Action<int, string>? RenderFailed;

    public int Revision => _revision;
    public int CachedTileCount => _cache.Keys.Count(k => k.TileX >= 0 && k.Revision == _revision);

    /// <summary>Epoche veralteter Bilder, die nach einer Änderung nur noch als Platzhalter dienen.</summary>
    private const int StaleEpoch = -1;

    /// <summary>
    /// Neue Revision. <paramref name="keepPlaceholders"/>: Die Seitenanordnung ist gleich geblieben (nur Inhalt geändert) –
    /// die bisherigen Seitenbilder bleiben als Platzhalter (<see cref="GetBestAvailable"/>), bis die neuen gerendert sind.
    /// So flackert die Ansicht nach einer Bearbeitung nicht.
    /// </summary>
    public void Reset(IPdfDocument? doc, int revision, bool keepPlaceholders = false)
    {
        var keep = keepPlaceholders && doc is not null && doc == _doc
            ? _lru.Where(n => n.Key.TileX < 0 && n.Key.Revision == _revision).ToList()
            : [];
        _doc = doc;
        _revision = revision;
        _lru.Clear();
        _cache.Clear();
        _bytes = 0;
        foreach (var (key, entry) in keep)
        {
            var stale = key with { Revision = revision, Epoch = StaleEpoch };
            if (_cache.ContainsKey(stale)) continue;
            _cache[stale] = _lru.AddLast((stale, entry));
            _bytes += entry.Bytes;
        }
        _pending.Clear();
        _failed.Clear();
        _epochs.Clear();
    }

    private int Epoch(int page) => _epochs.GetValueOrDefault(page);

    /// <summary>
    /// Eine Seite hat sich geändert (z. B. Formulareingabe): neu rendern. Die alten Bilder bleiben als
    /// Platzhalter (<see cref="GetBestAvailable"/>) im Zwischenspeicher, bis die neuen da sind – kein Flackern.
    /// </summary>
    public void InvalidatePage(int page)
    {
        _epochs[page] = Epoch(page) + 1;
        _failed.Remove((_revision, page));
    }

    public void SetVisible(RenderChannel channel, IEnumerable<int>? pages)
    {
        lock (_visibleLock) _visible[channel] = pages is null ? null : [.. pages];
    }

    /// <summary>Gerade sichtbare Kacheln; Aufträge für andere Kacheln werden verworfen.</summary>
    public void SetVisibleTiles(IEnumerable<TileId> tiles, double scale)
    {
        int bucket = Bucket(scale);
        var set = tiles.Select(t => (t, bucket)).ToHashSet();
        lock (_visibleLock) _visibleTiles = set;
    }

    private static int Bucket(double scale) => (int)Math.Round(scale * 1000);

    /// <summary>Soll die Seite bei dieser Skalierung gekachelt werden?</summary>
    public static bool ShouldTile(double width, double height, double scale) => width * scale * height * scale > TileThreshold;

    /// <summary>Feste Skalierung des Hintergrundbilds einer gekachelten Seite (unabhängig vom Zoom → nur einmal gerendert).</summary>
    public static double BackgroundScale(double width, double height) => Math.Sqrt(BackgroundPixels / Math.Max(width * height, 1));

    public TImage? GetCached(int page, double scale) => Lookup(new Key(_revision, page, Epoch(page), Bucket(scale)));

    public TImage? GetCachedTile(TileId tile, double scale) => Lookup(new Key(_revision, tile.Page, Epoch(tile.Page), Bucket(scale), tile.X, tile.Y));

    /// <summary>Neuester vorhandener Stand einer Kachel als Platzhalter, bis die aktuelle gerendert ist.</summary>
    public TImage? GetStaleTile(TileId tile, double scale)
    {
        int bucket = Bucket(scale);
        Entry? best = null;
        int bestEpoch = int.MinValue;
        foreach (var (key, entry) in _lru)
        {
            if (key.Revision != _revision || key.Page != tile.Page || key.TileX != tile.X || key.TileY != tile.Y || key.ScaleBucket != bucket) continue;
            if (best is not null && key.Epoch <= bestEpoch) continue;
            best = entry;
            bestEpoch = key.Epoch;
        }
        return best?.Image;
    }

    private TImage? Lookup(Key key)
    {
        if (!_cache.TryGetValue(key, out var node)) return null;
        _lru.Remove(node);
        _lru.AddLast(node);
        return node.Value.Entry.Image;
    }

    /// <summary>
    /// Ein Bild ist fertig: die früheren Stände verwerfen, die es ersetzt – sonst könnte ein älteres, aber schärferes Bild
    /// (z. B. mit inzwischen gelöschtem Feldtext) wieder auftauchen. Damit nichts flackert, bleibt stehen, was noch keinen
    /// gleichwertigen Ersatz hat: Eine Miniatur ersetzt nur Miniaturen, eine Kachel nur sich selbst, und ein Seitenbild
    /// lässt die gerade sichtbaren Kacheln stehen. Maßgeblich ist der Stand des fertigen Bilds, nicht der aktuelle: Bei
    /// schnell folgenden Änderungen (Maustaste drücken und loslassen) ist es selbst schon überholt, aber das beste vorhandene.
    /// </summary>
    private void RemoveReplaced(Key done, bool thumbnail)
    {
        HashSet<(TileId Tile, int Bucket)> visibleTiles;
        lock (_visibleLock) visibleTiles = _visibleTiles;
        for (var n = _lru.First; n is not null;)
        {
            var next = n.Next;
            var (key, entry) = n.Value;
            bool replaced = key.Page == done.Page && key.Epoch < done.Epoch &&
                (done.TileX >= 0 ? key with { Epoch = done.Epoch } == done
                : thumbnail ? entry.Thumbnail
                : key.TileX < 0 || !visibleTiles.Contains((new TileId(key.Page, key.TileX, key.TileY), key.ScaleBucket)));
            if (replaced)
            {
                _lru.Remove(n);
                _cache.Remove(key);
                _bytes -= entry.Bytes;
            }
            n = next;
        }
    }

    /// <summary>
    /// Bestes vorhandenes Bild einer ganzen Seite (beliebige Skalierung) als Platzhalter beim Zoomen oder nach einer
    /// Änderung: der neueste Stand der Seite zuerst (aktuell vor früheren Ständen vor veralteten Platzhaltern),
    /// innerhalb desselben Stands das schärfste. Miniaturen nur, wenn es kein anderes Bild gibt.
    /// </summary>
    public TImage? GetBestAvailable(int page)
    {
        Entry? best = null;
        int bestEpoch = int.MinValue;
        foreach (var (key, entry) in _lru)
        {
            if (key.Revision != _revision || key.Page != page || key.TileX >= 0) continue;
            if (best is null || (!entry.Thumbnail, key.Epoch, entry.Scale).CompareTo((!best.Thumbnail, bestEpoch, best.Scale)) > 0)
            {
                best = entry;
                bestEpoch = key.Epoch;
            }
        }
        return best?.Image;
    }

    /// <summary>Liefert das Bild aus dem Cache oder plant das Rendern ein (Ergebnis über <see cref="Rendered"/>).</summary>
    public TImage? Request(int page, double scale, RenderChannel channel)
    {
        var key = new Key(_revision, page, Epoch(page), Bucket(scale));
        if (Lookup(key) is { } img) return img;
        var doc = _doc;
        if (doc is null || _pending.Contains(key) || _failed.Contains((key.Revision, page))) return null;
        _pending.Add(key);
        var prio = channel == RenderChannel.View ? WorkPriority.View : WorkPriority.Thumbnail;
        _ = CompleteAsync(worker.Run(prio, () => RenderJob(doc, key, scale, channel)), key, channel);
        return null;
    }

    /// <summary>Kachel aus dem Cache oder einplanen.</summary>
    public TImage? RequestTile(TileId tile, double scale)
    {
        var key = new Key(_revision, tile.Page, Epoch(tile.Page), Bucket(scale), tile.X, tile.Y);
        if (Lookup(key) is { } img) return img;
        var doc = _doc;
        if (doc is null || _pending.Contains(key) || _failed.Contains((key.Revision, tile.Page))) return null;
        _pending.Add(key);
        _ = CompleteAsync(worker.Run(WorkPriority.View, () => RenderTileJob(doc, key, tile, scale)), key, RenderChannel.View);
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

    private (TImage Image, long Bytes, double Scale)? RenderTileJob(IPdfDocument doc, Key key, TileId tile, double scale)
    {
        if (key.Revision != _revision) return null;
        lock (_visibleLock)
            if (!_visibleTiles.Contains((tile, key.ScaleBucket))) return null; // inzwischen weggescrollt/gezoomt
        if (tile.Page >= doc.PageCount) return null;
        var raster = doc.RenderRegion(tile.Page, scale, tile.X * TileSize, tile.Y * TileSize, TileSize, TileSize);
        return (factory(raster), raster.Pixels.LongLength, scale);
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

        var node = _lru.AddLast((key, new Entry(r.Image, r.Bytes, r.Scale, channel == RenderChannel.Thumbnail)));
        _cache[key] = node;
        _bytes += r.Bytes;
        RemoveReplaced(key, channel == RenderChannel.Thumbnail);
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
