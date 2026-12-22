using VelluraPdf.App.Services;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Geöffnete Anhänge liegen nur so lange im Temp-Ordner, wie VelluraPDF läuft.</summary>
public sealed class OpenedAttachmentsTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Files_disappear_on_exit()
    {
        var opened = new OpenedAttachments(_tmp.Path);
        var a = opened.Write("liste.txt", [1, 2]);
        var b = opened.Write("liste.txt", [3]);
        Assert.NotEqual(a, b);
        Assert.Equal([1, 2], File.ReadAllBytes(a));
        Assert.True(File.GetAttributes(a).HasFlag(FileAttributes.ReadOnly));
        if (!OperatingSystem.IsWindows())
        {
            var root = Path.GetDirectoryName(Path.GetDirectoryName(a)!)!;
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(root));
            Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(a));
        }
        opened.Dispose();
        Assert.Empty(Directory.GetFileSystemEntries(_tmp.Path));
        Assert.True(File.Exists(opened.Write("neu.txt", [4]))); // danach wieder benutzbar
        opened.Dispose();
    }

    [Fact]
    public void Start_removes_leftovers_but_not_files_of_a_running_instance()
    {
        using var running = new OpenedAttachments(_tmp.Path);
        var inUse = running.Write("offen.txt", [1]);

        // Nach einem Absturz: Ordner mit Sperrdatei, die niemand mehr offen hat
        var crashed = new OpenedAttachments(_tmp.Path);
        var leftover = crashed.Write("rest.txt", [2]);
        using (var other = OperatingSystem.IsWindows() ? new FileStream(leftover, FileMode.Open, FileAccess.Read, FileShare.Read) : null)
        {
            crashed.Dispose(); // ein anderes Programm sperrt die Datei noch (nur Windows)
            Assert.Equal(OperatingSystem.IsWindows(), File.Exists(leftover));
        }
        var old = Path.Combine(_tmp.Path, "VelluraPDF", "Anhaenge", "abc");
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "alt.txt"), "x");
        File.SetAttributes(Path.Combine(old, "alt.txt"), FileAttributes.ReadOnly);
        var foreign = _tmp.File("fremd.txt");
        File.WriteAllText(foreign, "x");
        if (Directory.Exists(Path.GetDirectoryName(Path.GetDirectoryName(leftover)!)!))
            Directory.SetCreationTimeUtc(Path.GetDirectoryName(Path.GetDirectoryName(leftover)!)!, DateTime.UtcNow.AddDays(-1));

        OpenedAttachments.CleanUp(_tmp.Path);
        Assert.True(File.Exists(inUse));
        Assert.True(File.Exists(foreign));
        Assert.False(File.Exists(leftover));
        Assert.Equal(OperatingSystem.IsLinux(), Directory.Exists(old));
    }

    [Fact]
    public void Start_removes_the_folder_of_a_crashed_instance()
    {
        var opened = new OpenedAttachments(_tmp.Path);
        var file = opened.Write("rest.txt", [2]);
        var folder = Path.GetDirectoryName(Path.GetDirectoryName(file)!)!;
        // Kopie des Ordners mit unbenutzter Sperrdatei = Stand nach einem Absturz
        var crashed = Path.Combine(_tmp.Path, "VelluraPDF-Anhang-abgestuerzt");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(crashed);
        else Directory.CreateDirectory(crashed, File.GetUnixFileMode(folder));
        File.WriteAllText(Path.Combine(crashed, ".benutzt"), "");
        File.WriteAllText(Path.Combine(crashed, "rest.txt"), "x");
        OpenedAttachments.CleanUp(_tmp.Path);
        Assert.False(Directory.Exists(crashed));
        Assert.True(File.Exists(file));
        opened.Dispose();
    }
}
