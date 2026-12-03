using System.Text.Json;
using System.Text.Json.Serialization;

namespace VelluraPdf.Core;

/// <summary>Erscheinungsbild: wie das Betriebssystem, immer hell oder immer dunkel.</summary>
public enum ThemeChoice { System, Light, Dark }

/// <summary>Zoom, mit dem ein frisch geöffnetes Dokument angezeigt wird.</summary>
public enum OpenZoom { PageWidth, WholePage, ActualSize }

/// <summary>Einstellungen der App (Dialog „Einstellungen“).</summary>
/// <param name="CheckForUpdates">Beim Start bei GitHub nach einer neueren Version fragen.</param>
/// <param name="SkippedUpdate">Version, deren Hinweis weggeklickt wurde (erst eine noch neuere wird wieder gemeldet).</param>
public sealed record AppSettings(ThemeChoice Theme = ThemeChoice.System, OpenZoom OpenZoom = OpenZoom.PageWidth, bool StampWithDate = true,
    bool CheckForUpdates = true, string? SkippedUpdate = null);

/// <summary>
/// Ablage der Einstellungen als settings.json neben recent.json (nur lokal). Ohne Pfad (Tests) nur im Speicher.
/// Lese- und Schreibfehler werden ignoriert – dann gelten die Standardwerte.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly string? _storePath;

    public SettingsStore(string? storePath = null)
    {
        _storePath = storePath;
        Current = storePath is null ? new AppSettings() : Load(storePath);
    }

    /// <summary>Standardablage: %APPDATA%/VelluraPDF/settings.json bzw. ~/.config/VelluraPDF/settings.json.</summary>
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VelluraPDF", "settings.json");

    public AppSettings Current { get; private set; }

    /// <summary>Ändern und sofort speichern.</summary>
    public void Update(Func<AppSettings, AppSettings> change)
    {
        var next = change(Current);
        if (next == Current) return;
        Current = next;
        Save();
    }

    private static AppSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new AppSettings();
            var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new AppSettings();
            // Unbekannte Werte (z. B. aus einer neueren Version) auf den Standard zurücksetzen
            return s with
            {
                Theme = Enum.IsDefined(s.Theme) ? s.Theme : ThemeChoice.System,
                OpenZoom = Enum.IsDefined(s.OpenZoom) ? s.OpenZoom : OpenZoom.PageWidth,
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return new AppSettings();
        }
    }

    private void Save()
    {
        if (_storePath is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_storePath)!);
            var temp = _storePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(Current, Json));
            File.Move(temp, _storePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Komfortfunktion – Fehler beim Merken nicht melden.
        }
    }
}
