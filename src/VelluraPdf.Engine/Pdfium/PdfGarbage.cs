namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Bereinigt eine von PDFium geschriebene Datei nach dem Schwärzen:
/// <list type="bullet">
/// <item>Tag-Struktur (<c>/StructTreeRoot</c>, <c>/MarkInfo</c>) entfernen – sie kann Text der Seite als
/// <c>/ActualText</c> oder <c>/Alt</c> enthalten.</item>
/// <item>XFA-Formulardaten (<c>/AcroForm /XFA</c>) entfernen – dort stehen Feldwerte ein zweites Mal.</item>
/// <item>Vorschaubilder (<c>/Thumb</c>) und Programmdaten (<c>/PieceInfo</c>) der Seiten entfernen.</item>
/// <item>Geschwärzte Formularfelder im ganzen Feldbaum leeren – Wert, Vorgabe- und Rich-Text-Wert stehen oft im
/// Eltern-Feld, das auch Widgets auf anderen Seiten mit Inhalt versorgt; dazu der Zustand von Auswahllisten (<c>/I</c>)
/// und Kontrollkästchen (<c>/AS</c>).</item>
/// <item>Alle Objekte weglassen, die vom Trailer aus nicht mehr erreichbar sind – PDFium schreibt auch verwaiste
/// Objekte (z. B. gelöschte Anmerkungen oder alte Seitenbilder).</item>
/// </list>
/// </summary>
internal static class PdfGarbage
{
    private static readonly string[] CatalogKeys = ["StructTreeRoot", "MarkInfo"];
    private static readonly string[] PageKeys = ["Thumb", "PieceInfo", "StructParents"];

    /// <summary>
    /// Zu leerende Objekte des Feldbaums: die genannten Felder samt Unterfeldern und Widgets (<see cref="Fields"/>) und
    /// ihre übergeordneten Felder (<see cref="Ancestors"/>), von denen sie einen Wert geerbt haben können.
    /// </summary>
    internal sealed record FieldTargets(IReadOnlySet<int> Fields, IReadOnlySet<int> Ancestors);

    /// <summary>
    /// Objektnummern der Felder mit den angegebenen Namen. In verschlüsselten Dateien sind auch die Feldnamen
    /// verschlüsselt; dort mit einer unverschlüsselt geschriebenen Fassung desselben Dokuments aufrufen – PDFium
    /// behält die Objektnummern bei.
    /// </summary>
    public static FieldTargets FindFields(byte[] pdf, IReadOnlySet<string> names)
    {
        try { return FindFields(PdfObjectFile.Parse(pdf, Fail), names); }
        catch (FormatException) { throw Fail(); }
    }

    /// <param name="targets">Zu leerende Felder; null = über <paramref name="clearedFields"/> in dieser Datei suchen.</param>
    public static byte[] Collect(byte[] pdf, IReadOnlySet<string>? clearedFields = null, FieldTargets? targets = null)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            targets ??= FindFields(file, clearedFields ?? new HashSet<string>());
            var bodies = new Dictionary<int, string>();
            var trailer = PdfSyntax.ParseDict(file.Trailer);
            if (!PdfSyntax.TryReference(trailer.FirstOrDefault(e => e.Key == "Root").Value ?? "", out int root, out _)) throw Fail();
            var catalog = PdfSyntax.ParseDict(file.Body(root) ?? throw Fail());

            var entries = new List<(string Key, string Value)>();
            foreach (var (key, value) in catalog)
            {
                if (CatalogKeys.Contains(key)) continue;
                if (key == "AcroForm")
                {
                    if (PdfSyntax.TryReference(value, out int form, out _))
                    {
                        if (file.Body(form) is { } body && body.TrimStart().StartsWith("<<", StringComparison.Ordinal))
                        {
                            bodies[form] = WithoutXfa(body);
                        }
                    }
                    else if (value.TrimStart().StartsWith("<<", StringComparison.Ordinal))
                    {
                        entries.Add((key, WithoutXfa(value)));
                        continue;
                    }
                }
                entries.Add((key, value));
            }
            bodies[root] = PdfSyntax.BuildDict(entries);
            foreach (int num in targets.Fields) Clear(file, num, FieldValueKeys, bodies);
            foreach (int num in targets.Ancestors) Clear(file, num, InheritedValueKeys, bodies);

            if (PdfSyntax.TryReference(catalog.FirstOrDefault(e => e.Key == "Pages").Value ?? "", out int pages, out _))
                ScrubPages(file, pages, bodies, [], 0);
            return file.Write(bodies);
        }
        catch (FormatException) { throw Fail(); }
    }

    /// <summary>Wert, Vorgabe, Rich Text, gewählte Einträge, Zustand und Erscheinungsbild eines Felds bzw. Widgets.</summary>
    private static readonly string[] FieldValueKeys = ["V", "DV", "RV", "I", "AS", "AP"];
    /// <summary>Einträge, die Unterfelder von einem übergeordneten Feld erben können.</summary>
    private static readonly string[] InheritedValueKeys = ["V", "DV", "RV", "I"];

    private static void Clear(PdfObjectFile file, int num, string[] keys, Dictionary<int, string> bodies)
    {
        // Fehlt das Objekt, passt die Datei nicht zu den ermittelten Feldern – lieber nicht speichern als einen Wert behalten.
        var body = (bodies.TryGetValue(num, out var changed) ? changed : file.Body(num)) ?? throw Fail();
        var dict = PdfSyntax.ParseDict(body);
        if (dict.Any(e => keys.Contains(e.Key))) bodies[num] = PdfSyntax.BuildDict(dict.Where(e => !keys.Contains(e.Key)));
    }

    /// <summary>Feldbaum ab <c>/AcroForm /Fields</c> nach den genannten Feldern durchsuchen.</summary>
    private static FieldTargets FindFields(PdfObjectFile file, IReadOnlySet<string> names)
    {
        var found = new HashSet<int>();
        var ancestors = new HashSet<int>();
        var targets = new FieldTargets(found, ancestors);
        if (names.Count == 0) return targets;
        string? Resolve(string? value) => value is not null && PdfSyntax.TryReference(value, out int n, out _) ? file.Body(n) : value;
        static string? Value(string dict, string key) => PdfSyntax.ParseDict(dict).FirstOrDefault(e => e.Key == key).Value;

        var catalog = Resolve(Value(file.Trailer, "Root")) ?? throw Fail();
        if (Resolve(Value(catalog, "AcroForm")) is not { } form || !form.TrimStart().StartsWith("<<", StringComparison.Ordinal)) return targets;
        if (Value(form, "Fields") is not { } fields) return targets;
        var visited = new HashSet<int>();
        foreach (var field in PdfObjectFile.References(Resolve(fields) ?? throw Fail())) Walk(field, "", false, 0);
        return targets;

        // Liefert, ob das Feld selbst oder eines darunter geleert wird.
        bool Walk(int num, string parentName, bool clear, int depth)
        {
            if (depth > 64 || !visited.Add(num)) return false;
            var body = file.Body(num);
            if (body is null || !body.TrimStart().StartsWith("<<", StringComparison.Ordinal)) return false;
            var dict = PdfSyntax.ParseDict(body);
            var t = Resolve(dict.FirstOrDefault(e => e.Key == "T").Value);
            var name = t is null ? parentName : parentName.Length > 0 ? parentName + "." + PdfSyntax.DecodeString(t) : PdfSyntax.DecodeString(t);
            clear |= t is not null && names.Contains(name);
            if (clear) found.Add(num);
            bool below = false;
            if (dict.FirstOrDefault(e => e.Key == "Kids").Value is { } kids)
                foreach (var kid in PdfObjectFile.References(Resolve(kids) ?? throw Fail())) below |= Walk(kid, name, clear, depth + 1);
            if (below && !clear) ancestors.Add(num);
            return clear || below;
        }
    }

    private static string WithoutXfa(string dict) =>
        PdfSyntax.BuildDict(PdfSyntax.ParseDict(dict).Where(e => e.Key != "XFA"));

    /// <summary>Seitenbaum durchlaufen und Vorschaubilder, Programmdaten und Struktur-Verweise entfernen.</summary>
    private static void ScrubPages(PdfObjectFile file, int num, Dictionary<int, string> bodies, HashSet<int> visited, int depth)
    {
        if (depth > 64 || !visited.Add(num)) throw Fail();
        var dict = PdfSyntax.ParseDict(file.Body(num) ?? throw Fail());
        if (dict.Any(e => PageKeys.Contains(e.Key)))
            bodies[num] = PdfSyntax.BuildDict(dict.Where(e => !PageKeys.Contains(e.Key)));
        var kids = dict.FirstOrDefault(e => e.Key == "Kids").Value;
        if (kids is null) return;
        if (PdfSyntax.TryReference(kids, out int arrayNum, out _)) kids = file.Body(arrayNum) ?? throw Fail();
        foreach (var kid in PdfObjectFile.References(kids)) ScrubPages(file, kid, bodies, visited, depth + 1);
    }

    private static PdfSaveException Fail() =>
        new(Strings.Redact_CleanupFailed);
}
