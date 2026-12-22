using System.Text.RegularExpressions;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Formularfelder in einer Seiten-Kopie eigenständig machen. PDFium lässt beim Kopieren von Seiten <c>/Parent</c> von
/// Anmerkungen unverändert: In der Kopie steht die Objektnummer des Quelldokuments, und nach dem Einfügen verweist der
/// Eintrag intern auf die schon geschlossene Quelle – das nächste Laden der Seite stürzt ab. Deshalb entfällt
/// <c>/Parent</c>; Widgets bekommen vorher, was sie von ihrem Feld erben (Name, Art, Wert, Schrift …).
/// </summary>
internal static partial class PdfSnapshotFields
{
    /// <summary>Einträge, die ein Widget von übergeordneten Feldern übernimmt, wenn es sie nicht selbst hat.</summary>
    private static readonly string[] InheritedKeys = ["FT", "Ff", "V", "DV", "RV", "DA", "DS", "Q", "MaxLen", "Opt", "TI", "I", "TU"];

    [GeneratedRegex(@"/Parent\s+\d+\s+\d+\s+R(?![A-Za-z])")]
    private static partial Regex ParentEntry();

    [GeneratedRegex(@"(?<![\d.])(\d+)\s+\d+\s+R(?![A-Za-z])")]
    private static partial Regex Reference();

    /// <param name="snapshot">Von PDFium geschriebene Seiten-Kopie.</param>
    /// <param name="source">Quelldokument, unverschlüsselt und mit denselben Objektnummern; nur gelesen, wenn nötig.</param>
    /// <param name="separator">Verbindet die Ebenen verschachtelter Feldnamen, z. B. „Person_Ort“.</param>
    public static byte[] Detach(byte[] snapshot, Func<byte[]> source, Func<Exception> fail, char separator = '_')
    {
        // Nur Widgets und Popups haben /Parent (außer den Seiten selbst); große Dateien ohne sie nicht erst zerlegen.
        if (snapshot.AsSpan().IndexOf("/Widget"u8) < 0 && snapshot.AsSpan().IndexOf("/Popup"u8) < 0) return snapshot;
        try
        {
            var file = PdfObjectFile.Parse(snapshot, fail);
            var bodies = new Dictionary<int, string>();
            PdfObjectFile? src = null;
            foreach (int num in file.Objects)
            {
                if (file.Body(num) is not { } body || !body.Contains("/Parent", StringComparison.Ordinal) || file.TryGetStream(num, out _, out _)) continue;
                if (body.StartsWith('[')) // /Annots als eigenes Objekt mit direkten Anmerkungen
                {
                    bodies[num] = ParentEntry().Replace(body, "");
                    continue;
                }
                if (!body.StartsWith("<<", StringComparison.Ordinal)) continue;
                var dict = PdfSyntax.ParseDict(body);
                if (Value(dict, "Type")?.Trim() is "/Page" or "/Pages")
                {
                    int i = dict.FindIndex(e => e.Key == "Annots");
                    if (i < 0 || !ParentEntry().IsMatch(dict[i].Value)) continue;
                    dict[i] = ("Annots", ParentEntry().Replace(dict[i].Value, ""));
                }
                else
                {
                    if (Value(dict, "Parent") is not { } parent) continue;
                    dict.RemoveAll(e => e.Key == "Parent");
                    if (Value(dict, "Subtype")?.Trim() == "/Widget" && PdfSyntax.TryReference(parent, out int field, out _))
                        Inherit(src ??= PdfObjectFile.Parse(source(), fail), field, dict, separator);
                }
                bodies[num] = PdfSyntax.BuildDict(dict);
            }
            return bodies.Count == 0 ? snapshot : file.Write(bodies);
        }
        catch (FormatException) { throw fail(); }
    }

    private static void Inherit(PdfObjectFile source, int field, List<(string Key, string Value)> widget, char separator)
    {
        var names = new List<string>();
        if (Value(widget, "T") is { } own) names.Add(PdfSyntax.DecodeString(own));
        var visited = new HashSet<int>();
        for (int? num = field; num is { } n && visited.Count < 32 && visited.Add(n);)
        {
            if (source.Body(n) is not { } body || !body.StartsWith("<<", StringComparison.Ordinal)) break;
            var dict = PdfSyntax.ParseDict(body);
            foreach (var key in InheritedKeys)
                if (Value(widget, key) is null && Value(dict, key) is { } value && Inline(source, value, 0) is { } inline)
                    widget.Add((key, inline));
            if (Value(dict, "T") is { } t && Inline(source, t, 0) is { } name) names.Insert(0, PdfSyntax.DecodeString(name));
            num = PdfSyntax.TryReference(Value(dict, "Parent") ?? "", out int up, out _) ? up : null;
        }
        if (names.Count == 0) return;
        widget.RemoveAll(e => e.Key == "T");
        // Vollständiger Name; Punkte trennen im PDF Feldebenen und sind in einem einzelnen Namen nicht erlaubt.
        widget.Add(("T", PdfOutlineWriter.Utf16Hex(string.Join(separator, names))));
    }

    /// <summary>Wert ohne Verweise auf Objekte der Quelle; null, wenn das nicht geht (z. B. Verweis auf einen Stream).</summary>
    private static string? Inline(PdfObjectFile source, string value, int depth)
    {
        if (depth > 8) return null;
        if (value.TrimStart().StartsWith('(')) return value; // Text kann wie ein Verweis aussehen
        bool ok = true;
        var result = Reference().Replace(value, m =>
        {
            if (int.TryParse(m.Groups[1].Value, out int num) && source.Body(num) is { } body && !body.Contains("endstream", StringComparison.Ordinal)
                && Inline(source, body, depth + 1) is { } inline) return inline;
            ok = false;
            return "";
        });
        return ok ? result : null;
    }

    private static string? Value(List<(string Key, string Value)> dict, string key) => dict.FirstOrDefault(e => e.Key == key).Value;
}
