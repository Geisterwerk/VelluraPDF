using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>
/// Aus PDFs geöffnete Anhänge: Damit ein anderes Programm sie anzeigen kann, liegen sie unverschlüsselt im Temp-Ordner –
/// auch die aus passwortgeschützten Dokumenten. Jede laufende Instanz hat dafür einen eigenen Ordner, den nur der aktuelle
/// Benutzer lesen kann. Er wird beim Beenden gelöscht; was dann noch gesperrt ist oder nach einem Absturz liegen blieb,
/// räumt der nächste Start weg (<see cref="CleanUp"/>). Eine offene Sperrdatei zeigt, dass ein Ordner noch benutzt wird.
/// </summary>
public sealed class OpenedAttachments(string? tempFolder = null) : IDisposable
{
    private const string Prefix = "VelluraPDF-Anhang-";
    private const string LockName = ".benutzt";
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    public static OpenedAttachments Shared { get; } = new();

    private readonly Lock _sync = new();
    private string? _folder;
    private FileStream? _inUse;

    /// <summary>Anhang schreibgeschützt ablegen (Änderungen landen nicht im PDF); liefert den Pfad zum Öffnen.</summary>
    public string Write(string fileName, byte[] data)
    {
        lock (_sync)
        {
            if (_folder is null || !Directory.Exists(_folder))
            {
                _inUse?.Dispose();
                _folder = CreatePrivateFolder(tempFolder ?? Path.GetTempPath());
                _inUse = PrivateTemp.Create(Path.Combine(_folder, LockName));
            }
            // Je Öffnen ein Unterordner: Derselbe Name darf mehrmals vorkommen
            var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_folder, Guid.NewGuid().ToString("N"))).FullName, fileName);
            using (var file = PrivateTemp.Create(path)) file.Write(data);
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
            return path;
        }
    }

    private static string CreatePrivateFolder(string temp)
    {
        var path = Path.Combine(temp, Prefix + Guid.NewGuid().ToString("N"));
        return (OperatingSystem.IsWindows() ? Directory.CreateDirectory(path) : Directory.CreateDirectory(path, Private)).FullName;
    }

    /// <summary>Beim Beenden: eigene Anhänge löschen, soweit kein anderes Programm sie sperrt.</summary>
    public void Dispose()
    {
        lock (_sync)
        {
            _inUse?.Dispose();
            _inUse = null;
            if (_folder is not null) Delete(_folder);
            _folder = null;
        }
    }

    /// <summary>Beim Start: Ordner löschen, die keine laufende Instanz mehr benutzt.</summary>
    public static void CleanUp(string? tempFolder = null)
    {
        var temp = tempFolder ?? Path.GetTempPath();
        try
        {
            foreach (var folder in Directory.GetDirectories(temp, Prefix + "*"))
                if (IsOwn(folder) && !IsInUse(folder)) Delete(folder);
            // Ablage bis Version 1.9.0. Nicht unter Linux: /tmp ist für alle beschreibbar, ein fester Name könnte dort untergeschoben sein.
            var old = Path.Combine(temp, "VelluraPDF", "Anhaenge");
            if (!OperatingSystem.IsLinux() && Directory.Exists(old) && !IsLink(old) && !IsLink(Path.GetDirectoryName(old)!)) Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* beim nächsten Start wieder */ }
    }

    private static bool IsLink(string folder) => File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint);

    /// <summary>Unter Linux/macOS nur Ordner, die wie die eigenen ausschließlich ihrem Besitzer offenstehen.</summary>
    private static bool IsOwn(string folder) => !IsLink(folder) && (OperatingSystem.IsWindows() || File.GetUnixFileMode(folder) == Private);

    private static bool IsInUse(string folder)
    {
        var path = Path.Combine(folder, LockName);
        try
        {
            // Ohne Sperrdatei: vielleicht gerade erst angelegt
            if (!File.Exists(path)) return DateTime.UtcNow - Directory.GetCreationTimeUtc(folder) < TimeSpan.FromHours(1);
            using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>So viel wie möglich löschen; gesperrte Dateien bleiben liegen.</summary>
    private static void Delete(string folder)
    {
        try
        {
            foreach (var sub in Directory.GetDirectories(folder))
                if (IsLink(sub)) Directory.Delete(sub);
                else Delete(sub);
            foreach (var file in Directory.GetFiles(folder))
            {
                try
                {
                    if (OperatingSystem.IsWindows()) File.SetAttributes(file, FileAttributes.Normal); // sonst verhindert der Schreibschutz das Löschen
                    File.Delete(file);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            Directory.Delete(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
