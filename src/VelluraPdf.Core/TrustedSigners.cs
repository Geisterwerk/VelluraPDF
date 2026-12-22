using System.Text.Json;

namespace VelluraPdf.Core;

/// <summary>Zertifikat, dem der Nutzer vertraut: Fingerabdruck (SHA-256) und der Name zur Anzeige.</summary>
public sealed record TrustedSigner(string Fingerprint, string Name);

/// <summary>
/// Zertifikate, denen der Nutzer beim Prüfen von Signaturen vertraut. Liegt lokal als JSON neben den Einstellungen;
/// ohne Pfad nur im Speicher. Eine beschädigte Datei bedeutet: niemandem vertrauen.
/// </summary>
public sealed class TrustedSigners(string? storePath = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly List<TrustedSigner> _items = Load(storePath);

    public static string DefaultPath => AppPaths.File("trusted-signers.json");

    public IReadOnlySet<string> Fingerprints => _items.Select(i => i.Fingerprint).ToHashSet();

    public void Add(string fingerprint, string name)
    {
        if (fingerprint.Length != 64 || _items.Any(i => i.Fingerprint == fingerprint)) return;
        _items.Add(new TrustedSigner(fingerprint, name));
        Save();
    }

    public void Remove(string fingerprint)
    {
        if (_items.RemoveAll(i => i.Fingerprint == fingerprint) > 0) Save();
    }

    private static List<TrustedSigner> Load(string? path)
    {
        try
        {
            if (path is null || !File.Exists(path)) return [];
            return (JsonSerializer.Deserialize<List<TrustedSigner?>>(File.ReadAllText(path), Json) ?? [])
                .OfType<TrustedSigner>().Where(i => i.Fingerprint is { Length: 64 }).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return []; }
    }

    private void Save()
    {
        if (storePath is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(storePath)!);
            var temp = storePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_items, Json));
            LocalProtection.RestrictToOwner(temp);
            File.Move(temp, storePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* gilt dann nur bis zum Beenden */ }
    }
}
