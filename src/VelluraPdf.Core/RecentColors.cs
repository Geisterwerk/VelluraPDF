using System.Text.Json;

namespace VelluraPdf.Core;

/// <summary>
/// Zuletzt frei gewählte Farben (Hex, „#RRGGBB“), neueste zuerst. Lokal als JSON gespeichert wie <see cref="RecentFiles"/>;
/// Lese- und Schreibfehler werden ignoriert.
/// </summary>
public sealed class RecentColors
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _storePath;
    private readonly int _max;
    private readonly List<string> _items;

    public RecentColors(string storePath, int max = 6)
    {
        _storePath = storePath;
        _max = max;
        _items = Load(storePath).Take(max).ToList();
    }

    /// <summary>Standardablage neben der Liste „Zuletzt geöffnet“.</summary>
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VelluraPDF", "colors.json");

    public IReadOnlyList<string> Items => _items;

    /// <summary>An den Anfang setzen (ohne Doppelte); ungültige Werte werden ignoriert.</summary>
    public void Add(string hex)
    {
        if (Normalize(hex) is not { } h) return;
        _items.RemoveAll(i => i == h);
        _items.Insert(0, h);
        if (_items.Count > _max) _items.RemoveRange(_max, _items.Count - _max);
        Save();
    }

    public void Clear()
    {
        _items.Clear();
        Save();
    }

    /// <summary>„#rrggbb“ / „rrggbb“ → „#RRGGBB“; sonst null.</summary>
    public static string? Normalize(string? hex)
    {
        var s = hex?.Trim().TrimStart('#') ?? "";
        return s.Length == 6 && s.All(Uri.IsHexDigit) ? "#" + s.ToUpperInvariant() : null;
    }

    private static List<string> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path), Json) ?? [];
            return list.Select(Normalize).OfType<string>().Distinct().ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return [];
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_storePath)!);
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
