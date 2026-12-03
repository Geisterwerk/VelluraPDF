using System.Text.Json;

namespace VelluraPdf.Core;

public sealed record RecentFile(string Path, DateTime LastOpened, int LastPage = 0);

/// <summary>
/// Zuletzt geöffnete Dateien inkl. zuletzt angezeigter Seite. Wird lokal als JSON gespeichert (nur auf diesem Rechner);
/// Lese- und Schreibfehler werden ignoriert – die Liste ist Komfort, nie ein Grund für einen Fehler.
/// </summary>
public sealed class RecentFiles
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _storePath;
    private readonly int _max;
    private List<RecentFile> _items;

    public RecentFiles(string storePath, int max = 12)
    {
        _storePath = storePath;
        _max = max;
        _items = Load(storePath);
    }

    /// <summary>Standardablage: %APPDATA%/VelluraPDF/recent.json bzw. ~/.config/VelluraPDF/recent.json.</summary>
    public static string DefaultPath =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VelluraPDF", "recent.json");

    /// <summary>Neueste zuerst.</summary>
    public IReadOnlyList<RecentFile> Items => _items;

    public RecentFile? Find(string path) => _items.FirstOrDefault(i => Same(i.Path, path));

    /// <summary>An den Anfang setzen; eine gemerkte Seite bleibt erhalten.</summary>
    public void Add(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        var old = Find(path);
        _items.RemoveAll(i => Same(i.Path, path));
        _items.Insert(0, new RecentFile(path, DateTime.Now, old?.LastPage ?? 0));
        if (_items.Count > _max) _items.RemoveRange(_max, _items.Count - _max);
        Save();
    }

    public void SetLastPage(string path, int page)
    {
        int i = _items.FindIndex(x => Same(x.Path, path));
        if (i < 0 || _items[i].LastPage == page) return;
        _items[i] = _items[i] with { LastPage = Math.Max(0, page) };
        Save();
    }

    public void Remove(string path)
    {
        if (_items.RemoveAll(i => Same(i.Path, path)) > 0) Save();
    }

    public void Clear()
    {
        _items.Clear();
        Save();
    }

    private static bool Same(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static List<RecentFile> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            var list = JsonSerializer.Deserialize<List<RecentFile>>(File.ReadAllText(path), Json) ?? [];
            // Von Hand bearbeitete Dateien: leere Einträge (null) und negative Seiten nicht übernehmen
            return list.Where(i => !string.IsNullOrWhiteSpace(i?.Path)).Select(i => i with { LastPage = Math.Max(0, i.LastPage) }).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return []; // beschädigt oder nicht lesbar: neu beginnen
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_storePath)!);
            var temp = _storePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_items, Json));
            File.Move(temp, _storePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Komfortfunktion – Fehler beim Merken nicht melden.
        }
    }
}
