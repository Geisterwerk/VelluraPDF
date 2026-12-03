using System.Text.Json;

namespace VelluraPdf.Core;

/// <summary>Ein Tab der gemerkten Sitzung.</summary>
public sealed record SessionTab(string Path, bool Encrypted = false);

/// <summary>Gemerkte Sitzung: offene Dateien in Tab-Reihenfolge, aktiver Tab, und ob beim Start wiederhergestellt wird.</summary>
public sealed record SavedSession(IReadOnlyList<SessionTab> Tabs, int Current = 0, bool Enabled = true);

/// <summary>
/// Merkt sich die beim Beenden offenen Tabs (nur Pfade, nie Passwörter oder Inhalte) lokal als JSON.
/// Fehler beim Lesen oder Schreiben werden ignoriert – die Sitzung ist Komfort.
/// </summary>
public sealed class SessionStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _storePath;

    public SessionStore(string storePath)
    {
        _storePath = storePath;
        Last = Load(storePath);
    }

    /// <summary>Standardablage: %APPDATA%/VelluraPDF/session.json bzw. ~/.config/VelluraPDF/session.json.</summary>
    public static string DefaultPath =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VelluraPDF", "session.json");

    /// <summary>Zuletzt gespeicherte Sitzung (beim Start: die des letzten Programmlaufs).</summary>
    public SavedSession Last { get; private set; }

    /// <summary>Beim Start die letzte Sitzung wiederherstellen?</summary>
    public bool Enabled
    {
        get => Last.Enabled;
        set
        {
            if (value == Last.Enabled) return;
            Last = Last with { Enabled = value };
            Write();
        }
    }

    /// <summary>Tabs merken (Reihenfolge wie übergeben; leere Pfade entfallen).</summary>
    public void Save(IEnumerable<SessionTab> tabs, int current)
    {
        var list = tabs.Where(t => !string.IsNullOrWhiteSpace(t.Path)).ToList();
        Last = new SavedSession(list, Math.Clamp(current, 0, Math.Max(0, list.Count - 1)), Last.Enabled);
        Write();
    }

    /// <summary>Wiederherzustellende Tabs: vorhandene, nicht verschlüsselte Dateien (Passwörter werden nie gespeichert).</summary>
    public IReadOnlyList<SessionTab> ToRestore() =>
        Last.Enabled ? Last.Tabs.Where(t => !t.Encrypted && File.Exists(t.Path)).ToList() : [];

    private static SavedSession Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new SavedSession([]);
            var s = JsonSerializer.Deserialize<SavedSession>(File.ReadAllText(path), Json);
            if (s is null) return new SavedSession([]);
            var tabs = s.Tabs?.Where(t => !string.IsNullOrWhiteSpace(t?.Path)).ToList() ?? [];
            return s with { Tabs = tabs, Current = Math.Clamp(s.Current, 0, Math.Max(0, tabs.Count - 1)) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return new SavedSession([]);
        }
    }

    private void Write()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_storePath)!);
            var temp = _storePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(Last, Json));
            File.Move(temp, _storePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Komfortfunktion – Fehler beim Merken nicht melden.
        }
    }
}
