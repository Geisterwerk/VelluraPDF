using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.Tests;

public sealed class SignatureTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private static SavedSignature Sample() => SavedSignature.FromStrokes(
        [[new PdfPoint(50, 20), new PdfPoint(150, 70)], [new PdfPoint(60, 60)]], "#1E3A8A", 2.5)!;

    [Fact]
    public void Strokes_are_moved_to_the_origin_and_a_dot_becomes_a_short_stroke()
    {
        var s = Sample();
        Assert.Equal(100, s.Width, 3);
        Assert.Equal(50, s.Height, 3);
        Assert.Equal(new PdfPoint(0, 0), s.Strokes[0][0]);
        Assert.Equal(new PdfPoint(100, 50), s.Strokes[0][1]);
        Assert.Equal(2, s.Strokes[1].Count);
        Assert.Null(SavedSignature.FromStrokes([], "#000000", 2));
    }

    [Fact]
    public void Fit_keeps_the_aspect_ratio_and_centers()
    {
        var (strokes, bounds) = Sample().FitInto(new PdfRect(0, 0, 400, 100));
        Assert.Equal(new PdfRect(100, 0, 300, 100), bounds); // 2:1 in 4:1 → 200×100, mittig
        Assert.Equal(new PdfPoint(100, 0), strokes[0][0]);
        Assert.Equal(new PdfPoint(300, 100), strokes[0][1]);
    }

    [Fact]
    public void Store_persists_newest_first_and_limits_count()
    {
        var path = _tmp.File("store/signatures.json");
        var store = new SignatureStore(path, max: 2);
        var a = Sample(); var b = Sample(); var c = Sample();
        store.Add(a); store.Add(b); store.Add(c);
        Assert.Equal([c.Id, b.Id], store.Items.Select(s => s.Id));

        var reloaded = new SignatureStore(path, max: 2);
        Assert.Equal([c.Id, b.Id], reloaded.Items.Select(s => s.Id));
        Assert.Equal(c.Strokes[0], reloaded.Items[0].Strokes[0]);
        Assert.Equal("#1E3A8A", reloaded.Items[0].Color);

        reloaded.Remove(c.Id);
        Assert.Equal([b.Id], new SignatureStore(path).Items.Select(s => s.Id));
    }

    [Fact]
    public void Broken_store_file_is_ignored()
    {
        var path = _tmp.File("signatures.json");
        File.WriteAllText(path, "{ kaputt");
        Assert.Empty(new SignatureStore(path).Items);
        File.WriteAllText(path, """[{"Id":"x","Width":0,"Height":5,"Color":"#000000","LineWidth":2,"Strokes":[[{"X":0,"Y":0}]]}]""");
        Assert.Empty(new SignatureStore(path).Items);
        File.WriteAllText(path, "VELLURA-DPAPI1:kein-base64!");            // beschädigte verschlüsselte Datei
        Assert.Empty(new SignatureStore(path).Items);
    }

    [Fact]
    public void Signatures_are_not_stored_as_plain_text_and_old_plain_files_are_converted()
    {
        var path = _tmp.File("signatures.json");
        var store = new SignatureStore(path);
        var s = Sample();
        store.Add(s);
        var raw = File.ReadAllText(path);
        if (LocalProtection.IsAvailable)
        {
            Assert.StartsWith("VELLURA-DPAPI1:", raw);
            Assert.DoesNotContain(s.Id, raw);                                 // keine Strichdaten im Klartext
            Assert.DoesNotContain("Strokes", raw);
        }
        else if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Equal(s.Id, Assert.Single(new SignatureStore(path).Items).Id);

        // Datei aus einer älteren Version (Klartext): wird gelesen und gleich verschlüsselt neu geschrieben
        var legacy = _tmp.File("alt.json");
        File.WriteAllText(legacy, System.Text.Json.JsonSerializer.Serialize(new[] { s }));
        Assert.Equal(s.Id, Assert.Single(new SignatureStore(legacy).Items).Id);
        if (LocalProtection.IsAvailable) Assert.DoesNotContain(s.Id, File.ReadAllText(legacy));
        Assert.Equal(s.Id, Assert.Single(new SignatureStore(legacy).Items).Id);
    }

    [Fact]
    public void Store_files_move_from_the_old_place_once()
    {
        var oldDir = _tmp.File("Roaming");
        var newDir = _tmp.File("Local");
        Directory.CreateDirectory(oldDir);
        File.WriteAllText(Path.Combine(oldDir, "recent.json"), "alt");
        File.WriteAllText(Path.Combine(oldDir, "session.json"), "alt");

        var recent = AppPaths.Migrate("recent.json", newDir, oldDir);
        Assert.Equal(Path.Combine(newDir, "recent.json"), recent);
        Assert.Equal("alt", File.ReadAllText(recent));
        Assert.False(File.Exists(Path.Combine(oldDir, "recent.json")));
        Assert.True(Directory.Exists(oldDir));                                  // session.json liegt noch dort

        File.WriteAllText(Path.Combine(newDir, "session.json"), "neu");          // neuer Ort gewinnt, alte Kopie geht
        AppPaths.Migrate("session.json", newDir, oldDir);
        Assert.Equal("neu", File.ReadAllText(Path.Combine(newDir, "session.json")));
        Assert.False(Directory.Exists(oldDir));                                 // leerer alter Ordner entfernt

        Assert.Equal(Path.Combine(newDir, "x.json"), AppPaths.Migrate("x.json", newDir, oldDir)); // nichts zu tun
        Assert.Equal(Path.Combine(newDir, "x.json"), AppPaths.Migrate("x.json", newDir, null));
    }
}
