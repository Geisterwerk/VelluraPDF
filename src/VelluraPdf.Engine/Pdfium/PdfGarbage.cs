namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Bereinigt eine von PDFium geschriebene Datei nach dem Schwärzen:
/// <list type="bullet">
/// <item>Tag-Struktur (<c>/StructTreeRoot</c>, <c>/MarkInfo</c>) entfernen – sie kann Text der Seite als
/// <c>/ActualText</c> oder <c>/Alt</c> enthalten.</item>
/// <item>XFA-Formulardaten (<c>/AcroForm /XFA</c>) entfernen – dort stehen Feldwerte ein zweites Mal.</item>
/// <item>Vorschaubilder (<c>/Thumb</c>) und Programmdaten (<c>/PieceInfo</c>) der Seiten entfernen.</item>
/// <item>Geschwärzte Formularfelder im ganzen Feldbaum leeren – Wert, Vorgabe- und Rich-Text-Wert stehen oft im
/// Eltern-Feld, das auch Widgets auf anderen Seiten mit Inhalt versorgt.</item>
/// <item>Alle Objekte weglassen, die vom Trailer aus nicht mehr erreichbar sind – PDFium schreibt auch verwaiste
/// Objekte (z. B. gelöschte Anmerkungen oder alte Seitenbilder).</item>
/// </list>
/// </summary>
internal static class PdfGarbage
{
    private static readonly string[] CatalogKeys = ["StructTreeRoot", "MarkInfo"];
    private static readonly string[] PageKeys = ["Thumb", "PieceInfo", "StructParents"];

    public static byte[] Collect(byte[] pdf, IReadOnlySet<string>? clearedFields = null)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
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
                            ClearFields(file, body, bodies, clearedFields);
                        }
                    }
                    else if (value.TrimStart().StartsWith("<<", StringComparison.Ordinal))
                    {
                        entries.Add((key, WithoutXfa(value)));
                        ClearFields(file, value, bodies, clearedFields);
                        continue;
                    }
                }
                entries.Add((key, value));
            }
            bodies[root] = PdfSyntax.BuildDict(entries);

            if (PdfSyntax.TryReference(catalog.FirstOrDefault(e => e.Key == "Pages").Value ?? "", out int pages, out _))
                ScrubPages(file, pages, bodies, [], 0);
            return file.Write(bodies);
        }
        catch (FormatException) { throw Fail(); }
    }

    private static readonly string[] FieldValueKeys = ["V", "DV", "RV", "AP"];

    /// <summary>Feldbaum ab <c>/AcroForm /Fields</c> durchlaufen und die genannten Felder samt Unterfeldern und Widgets leeren.</summary>
    private static void ClearFields(PdfObjectFile file, string acroForm, Dictionary<int, string> bodies, IReadOnlySet<string>? names)
    {
        if (names is not { Count: > 0 }) return;
        var fields = PdfSyntax.ParseDict(acroForm).FirstOrDefault(e => e.Key == "Fields").Value;
        if (fields is null) return;
        if (PdfSyntax.TryReference(fields, out int arrayNum, out _)) fields = file.Body(arrayNum) ?? throw Fail();
        var visited = new HashSet<int>();
        foreach (var field in PdfObjectFile.References(fields)) Walk(field, "", false, 0);

        void Walk(int num, string parentName, bool clear, int depth)
        {
            if (depth > 64 || !visited.Add(num)) return;
            var body = bodies.TryGetValue(num, out var changed) ? changed : file.Body(num);
            if (body is null || !body.TrimStart().StartsWith("<<", StringComparison.Ordinal)) return;
            var dict = PdfSyntax.ParseDict(body);
            var t = dict.FirstOrDefault(e => e.Key == "T").Value;
            var name = t is null ? parentName : parentName.Length > 0 ? parentName + "." + PdfSyntax.DecodeString(t) : PdfSyntax.DecodeString(t);
            clear |= t is not null && names.Contains(name);
            if (clear && dict.Any(e => FieldValueKeys.Contains(e.Key)))
                bodies[num] = PdfSyntax.BuildDict(dict.Where(e => !FieldValueKeys.Contains(e.Key)));
            var kids = dict.FirstOrDefault(e => e.Key == "Kids").Value;
            if (kids is null) return;
            if (PdfSyntax.TryReference(kids, out int kidsNum, out _)) kids = file.Body(kidsNum) ?? throw Fail();
            foreach (var kid in PdfObjectFile.References(kids)) Walk(kid, name, clear, depth + 1);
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
        new("Das geschwärzte Dokument konnte nicht sicher bereinigt werden. Es wurde nicht gespeichert.");
}
