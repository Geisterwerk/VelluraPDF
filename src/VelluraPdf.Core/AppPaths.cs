namespace VelluraPdf.Core;

/// <summary>
/// Ablageort der Programmdaten (Einstellungen, zuletzt geöffnet, Sitzung, Unterschriften, Fehlerprotokoll).
/// Unter Windows %LOCALAPPDATA%\VelluraPDF – nicht der Roaming-Ordner, der in Firmennetzen auf einen Server
/// wandern kann; Dateien aus dem früheren Ort %APPDATA%\VelluraPDF werden beim ersten Zugriff dorthin verschoben.
/// Unter Linux/macOS unverändert ~/.config/VelluraPDF bzw. ~/Library/Application Support/VelluraPDF.
/// </summary>
public static class AppPaths
{
    private const string Folder = "VelluraPDF";

    public static string Directory => Path.Combine(Environment.GetFolderPath(OperatingSystem.IsWindows()
        ? Environment.SpecialFolder.LocalApplicationData : Environment.SpecialFolder.ApplicationData), Folder);

    /// <summary>Früherer Ablageort (nur Windows: Roaming); null, wenn es keinen anderen gab.</summary>
    private static string? LegacyDirectory => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Folder) : null;

    /// <summary>Pfad einer Ablagedatei; zieht sie bei Bedarf vom früheren Ort um.</summary>
    public static string File(string name) => Migrate(name, Directory, LegacyDirectory);

    /// <summary>
    /// <paramref name="name"/> aus <paramref name="legacyDirectory"/> nach <paramref name="directory"/> verschieben,
    /// falls dort noch keine Datei liegt; eine alte Kopie neben einer neuen wird gelöscht, ein leerer alter Ordner
    /// ebenfalls. Fehler werden ignoriert (dann gilt einfach der neue Ort).
    /// </summary>
    public static string Migrate(string name, string directory, string? legacyDirectory)
    {
        var target = Path.Combine(directory, name);
        if (legacyDirectory is null || string.Equals(Path.GetFullPath(directory), Path.GetFullPath(legacyDirectory), StringComparison.OrdinalIgnoreCase))
            return target;
        var old = Path.Combine(legacyDirectory, name);
        try
        {
            if (System.IO.File.Exists(old))
            {
                if (System.IO.File.Exists(target)) System.IO.File.Delete(old);
                else
                {
                    System.IO.Directory.CreateDirectory(directory);
                    System.IO.File.Move(old, target);
                }
            }
            if (System.IO.Directory.Exists(legacyDirectory) && !System.IO.Directory.EnumerateFileSystemEntries(legacyDirectory).Any())
                System.IO.Directory.Delete(legacyDirectory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // z. B. gerade von einer anderen Instanz verschoben – neuer Ort gilt
        }
        return target;
    }
}
