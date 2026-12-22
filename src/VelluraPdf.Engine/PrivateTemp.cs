namespace VelluraPdf.Engine;

/// <summary>
/// Temporäre Dateien, die nur der aktuelle Benutzer lesen kann. Unter Linux ist <c>/tmp</c> für alle da, und neue Dateien
/// sind je nach umask für andere lesbar – darin stehen aber ganze Dokumente. Unter Windows ist der Temp-Ordner ohnehin privat.
/// </summary>
public static class PrivateTemp
{
    /// <summary>Freier Dateipfad im Temp-Ordner (noch nicht angelegt).</summary>
    public static string NewPath() => Path.Combine(Path.GetTempPath(), $".vellura-{Guid.NewGuid():N}.pdf.tmp");

    /// <summary>Neue Datei zum Schreiben anlegen, unter Linux/macOS mit den Rechten 600.</summary>
    public static FileStream Create(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }
}
