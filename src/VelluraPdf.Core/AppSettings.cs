using System.Text.Json;
using System.Text.Json.Serialization;

namespace VelluraPdf.Core;

/// <summary>Erscheinungsbild: wie das Betriebssystem, immer hell oder immer dunkel.</summary>
public enum ThemeChoice { System, Light, Dark }

/// <summary>Zoom, mit dem ein frisch geöffnetes Dokument angezeigt wird.</summary>
public enum OpenZoom { PageWidth, WholePage, ActualSize }

/// <summary>Tab der Seitenleiste beim Öffnen: „Inhalt“, falls das Dokument Lesezeichen hat (sonst „Seiten“), oder immer „Seiten“.</summary>
public enum OpenSidebar { Contents, Pages }

/// <summary>Sprache der Oberfläche: wie das Betriebssystem (Deutsch, sonst Englisch), Deutsch oder Englisch.</summary>
public enum UiLanguage { System, German, English }

/// <summary>Einstellungen der App (Dialog „Einstellungen“).</summary>
/// <param name="CheckForUpdates">Beim Start bei GitHub nach einer neueren Version fragen.</param>
/// <param name="SkippedUpdate">Version, deren Hinweis weggeklickt wurde (erst eine noch neuere wird wieder gemeldet).</param>
/// <param name="Language">Sprache der Oberfläche; gilt ab dem nächsten Start.</param>
/// <param name="OpenSidebar">Tab der Seitenleiste für frisch geöffnete Dokumente.</param>
public sealed record AppSettings(ThemeChoice Theme = ThemeChoice.System, OpenZoom OpenZoom = OpenZoom.PageWidth, bool StampWithDate = true,
    bool CheckForUpdates = true, string? SkippedUpdate = null, UiLanguage Language = UiLanguage.System, OpenSidebar OpenSidebar = OpenSidebar.Contents);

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
        AppPaths.File("settings.json");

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
                Language = Enum.IsDefined(s.Language) ? s.Language : UiLanguage.System,
                OpenSidebar = Enum.IsDefined(s.OpenSidebar) ? s.OpenSidebar : OpenSidebar.Contents,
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
