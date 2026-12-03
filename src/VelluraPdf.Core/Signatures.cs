using System.Text.Json;
using VelluraPdf.Engine;

namespace VelluraPdf.Core;

/// <summary>
/// Gezeichnete Unterschrift: Striche in eigenen Koordinaten, links oben bei (0, 0), Ausdehnung
/// <see cref="Width"/> × <see cref="Height"/>. Wird als Freihand-Anmerkung eingefügt – eine sichtbare Unterschrift,
/// keine digitale (zertifikatsbasierte) Signatur.
/// </summary>
public sealed record SavedSignature(string Id, double Width, double Height, string Color, double LineWidth, IReadOnlyList<IReadOnlyList<PdfPoint>> Strokes)
{
    /// <summary>Aus gezeichneten Strichen (beliebige Lage) eine Unterschrift erzeugen; null, wenn nichts gezeichnet wurde.</summary>
    public static SavedSignature? FromStrokes(IEnumerable<IReadOnlyList<PdfPoint>> strokes, string color, double lineWidth)
    {
        var list = strokes.Where(s => s.Count > 0)
            .Select(s => s.Count == 1 ? [s[0], new PdfPoint(s[0].X + 0.5, s[0].Y)] : s) // einzelner Punkt → kurzer Strich
            .ToList();
        if (list.Count == 0) return null;
        double minX = list.Min(s => s.Min(p => p.X)), minY = list.Min(s => s.Min(p => p.Y));
        double maxX = list.Max(s => s.Max(p => p.X)), maxY = list.Max(s => s.Max(p => p.Y));
        var moved = list.Select(s => (IReadOnlyList<PdfPoint>)s.Select(p => new PdfPoint(Math.Round(p.X - minX, 2), Math.Round(p.Y - minY, 2))).ToArray()).ToArray();
        return new SavedSignature(Guid.NewGuid().ToString("N"), Math.Max(maxX - minX, 1), Math.Max(maxY - minY, 1), color, lineWidth, moved);
    }

    /// <summary>Maßstab, mit dem die Unterschrift unverzerrt in ein Rechteck passt.</summary>
    public double ScaleToFit(PdfRect box) => Math.Min(box.Width / Width, box.Height / Height);

    /// <summary>Striche unverzerrt in das Rechteck einpassen (zentriert); liefert Striche und tatsächlich belegten Bereich.</summary>
    public (IReadOnlyList<IReadOnlyList<PdfPoint>> Strokes, PdfRect Bounds) FitInto(PdfRect box)
    {
        double s = ScaleToFit(box);
        double w = Width * s, h = Height * s;
        double x0 = box.X0 + (box.Width - w) / 2, y0 = box.Y0 + (box.Height - h) / 2;
        var strokes = Strokes.Select(st => (IReadOnlyList<PdfPoint>)st.Select(p => new PdfPoint(x0 + p.X * s, y0 + p.Y * s)).ToArray()).ToArray();
        return (strokes, new PdfRect(x0, y0, x0 + w, y0 + h));
    }
}

/// <summary>
/// Gespeicherte Unterschriften, neueste zuerst. Liegen nur lokal (signatures.json neben recent.json), unter Windows
/// mit DPAPI für den angemeldeten Benutzer verschlüsselt, sonst nur für den Eigentümer lesbar. Ältere unverschlüsselte
/// Dateien werden beim Laden gelesen und sofort verschlüsselt neu geschrieben. Lese- und Schreibfehler werden ignoriert.
/// </summary>
public sealed class SignatureStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    /// <summary>Kennung verschlüsselter Dateien; danach folgen die DPAPI-Daten in Base64.</summary>
    private const string ProtectedPrefix = "VELLURA-DPAPI1:";
    private readonly string _storePath;
    private readonly int _max;
    private readonly List<SavedSignature> _items;

    public SignatureStore(string storePath, int max = 5)
    {
        _storePath = storePath;
        _max = max;
        var (items, plain) = Load(storePath);
        _items = items.Take(max).ToList();
        if (plain && LocalProtection.IsAvailable) Save(); // alte Klartext-Datei sofort verschlüsseln
    }

    public static string DefaultPath => AppPaths.File("signatures.json");

    public IReadOnlyList<SavedSignature> Items => _items;

    public void Add(SavedSignature signature)
    {
        _items.RemoveAll(s => s.Id == signature.Id);
        _items.Insert(0, signature);
        if (_items.Count > _max) _items.RemoveRange(_max, _items.Count - _max);
        Save();
    }

    public void Remove(string id)
    {
        if (_items.RemoveAll(s => s.Id == id) > 0) Save();
    }

    public void Clear()
    {
        if (_items.Count == 0) return;
        _items.Clear();
        Save();
    }

    /// <summary>Unterschriften lesen; Plain = Datei lag unverschlüsselt vor.</summary>
    private static (List<SavedSignature> Items, bool Plain) Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return ([], false);
            var text = File.ReadAllText(path);
            bool plain = !text.StartsWith(ProtectedPrefix, StringComparison.Ordinal);
            if (!plain)
                text = System.Text.Encoding.UTF8.GetString(LocalProtection.Unprotect(Convert.FromBase64String(text[ProtectedPrefix.Length..].Trim())));
            var list = JsonSerializer.Deserialize<List<SavedSignature>>(text, Json) ?? [];
            return (list.Where(IsValid).ToList(), plain);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or FormatException)
        {
            return ([], false); // beschädigt oder von einem anderen Benutzer/Rechner: neu beginnen
        }
    }

    private static bool IsValid(SavedSignature? s) =>
        s is { Id.Length: > 0, Width: > 0, Height: > 0, LineWidth: > 0 } && s.Strokes is { Count: > 0 }
        && s.Strokes.All(st => st is { Count: > 0 }) && RecentColors.Normalize(s.Color) is not null;

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_storePath)!);
            var temp = _storePath + ".tmp";
            var json = JsonSerializer.Serialize(_items, Json);
            var content = LocalProtection.IsAvailable
                ? ProtectedPrefix + Convert.ToBase64String(LocalProtection.Protect(System.Text.Encoding.UTF8.GetBytes(json)))
                : json;
            File.WriteAllText(temp, "");
            LocalProtection.RestrictToOwner(temp); // vor dem Schreiben der Daten
            File.WriteAllText(temp, content);
            File.Move(temp, _storePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Komfortfunktion – Fehler beim Merken nicht melden.
        }
    }
}
