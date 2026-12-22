using System.Globalization;
using System.Text.RegularExpressions;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Formularfelder kopierter Seiten in das Formular der neuen Datei aufnehmen. PDFium kopiert mit einer Seite nur ihre
/// Widgets; ohne Eintrag in <c>/AcroForm /Fields</c> kann sie niemand ausfüllen. Hier werden sie eingetragen, samt den
/// Schriften aus <c>/DR</c>, die ihre Vorgaben (<c>/DA</c>) nennen. Voraussetzung sind eigenständige Widgets
/// (<see cref="PdfSnapshotFields"/>). Gibt es einen Namen im Zieldokument schon, bekommt das neue Feld „_2“: Gleichnamige
/// Felder wären im PDF dasselbe Feld mit einem gemeinsamen Wert, einer der beiden Werte ginge also verloren.
/// </summary>
internal static partial class PdfFormAdopter
{
    /// <summary>Trennt in Feldnamen die Ebenen des Feldbaums; <see cref="Adopt"/> legt daraus wieder Gruppen an.</summary>
    internal const char LevelSeparator = '\u001F';

    /// <summary>Einträge, die bei mehreren Widgets eines Felds (z. B. Optionsfelder) an das gemeinsame Feld gehören.</summary>
    private static readonly string[] FieldKeys = ["FT", "Ff", "V", "DV", "RV", "Opt", "MaxLen", "TI", "I", "TU", "TM"];

    [GeneratedRegex(@"/([^\s/()<>\[\]{}%]+)(?=\s+[-+\d.]+\s+Tf)")]
    private static partial Regex FontName();

    /// <summary>
    /// Seiten-Kopie vorbereiten: Formular ohne Felder, aber mit Schriften und Vorgaben der Quelle. Eingetragen werden die
    /// Felder erst beim Einfügen oder Schreiben, denn PDFium verträgt beim Kopieren kein <c>/Parent</c>.
    /// </summary>
    public static byte[] Prepare(byte[] copy, int pageCount, byte[] source) => Run(copy, pageCount, source, register: false);

    /// <summary>Alle Widgets auf Seiten eintragen, die noch zu keinem Feld gehören; <paramref name="source"/>: Herkunft ihrer Schriften.</summary>
    public static byte[] Adopt(byte[] pdf, int pageCount, byte[]? source) => Run(pdf, pageCount, source, register: true);

    private sealed record Widget(int Num, List<(string Key, string Value)> Dict);

    private static byte[] Run(byte[] pdf, int pageCount, byte[]? source, bool register)
    {
        if (pdf.AsSpan().IndexOf("/Widget"u8) < 0) return pdf;
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            if (!PdfSyntax.TryReference(Value(PdfSyntax.ParseDict(file.Trailer), "Root") ?? "", out int root, out _)) return pdf;
            var catalog = PdfSyntax.ParseDict(file.Body(root) ?? throw Fail());
            var (formNum, form) = Form(file, catalog);
            var known = new HashSet<int>();
            var topNames = new HashSet<string>(StringComparer.Ordinal);
            CollectFields(file, Value(form, "Fields"), known, topNames, 0);

            var widgets = new List<Widget>();
            foreach (var pageRef in PdfOutlineWriter.PageRefs(file, pageCount, Fail))
            {
                if (!PdfSyntax.TryReference(pageRef, out int pageNum, out _) || Value(PdfSyntax.ParseDict(file.Body(pageNum) ?? throw Fail()), "Annots") is not { } annots) continue;
                foreach (var item in PdfSyntax.ArrayItems(Resolve(file, annots) ?? "[]"))
                    if (PdfSyntax.TryReference(item, out int num, out _) && Dict(file, num) is { } dict && IsFreeField(dict) && known.Add(num))
                        widgets.Add(new Widget(num, dict));
            }
            if (widgets.Count == 0) return pdf;

            var bodies = new Dictionary<int, string>();
            int next = file.Size;
            Defaults(file, form, widgets, source is null ? null : PdfObjectFile.Parse(source, Fail), bodies, ref next);
            var fields = PdfSyntax.ArrayItems(Resolve(file, Value(form, "Fields") ?? "[]") ?? "[]");
            if (register) fields.AddRange(Register(file, widgets, topNames, bodies, ref next));
            foreach (var w in widgets) bodies[w.Num] = PdfSyntax.BuildDict(w.Dict);
            Set(form, "Fields", "[" + string.Join(' ', fields) + "]");
            if (formNum is { } fn) bodies[fn] = PdfSyntax.BuildDict(form);
            else
            {
                Set(catalog, "AcroForm", PdfSyntax.BuildDict(form));
                bodies[root] = PdfSyntax.BuildDict(catalog);
            }
            return file.Write(bodies);
        }
        // Lieber eine Kopie mit nicht ausfüllbaren Feldern als gar keine
        catch (Exception e) when (e is FormatException or PdfEditException) { return pdf; }
    }

    /// <summary>Widget mit Feldangaben, aber ohne Eltern-Feld. Bereits unterschriebene Felder nicht: Die Signatur gilt in der Kopie nicht mehr.</summary>
    private static bool IsFreeField(List<(string Key, string Value)> dict) =>
        Value(dict, "Subtype")?.Trim() == "/Widget" && Value(dict, "FT")?.Trim() is { } type && Value(dict, "Parent") is null
        && Value(dict, "T") is not null && !(type == "/Sig" && Value(dict, "V") is not null);

    // ------------------------------------------------------------------ Feldbaum
    private static List<string> Register(PdfObjectFile file, List<Widget> widgets, HashSet<string> topNames, Dictionary<int, string> bodies, ref int next)
    {
        var fields = new List<string>();
        var groups = new Dictionary<string, (int Num, string Name, string? Parent, List<string> Kids)>(StringComparer.Ordinal);
        var roots = new Dictionary<string, string>(StringComparer.Ordinal);
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var same in widgets.GroupBy(w => (Name: PdfSyntax.DecodeString(Value(w.Dict, "T")!), Type: Value(w.Dict, "FT")!.Trim(), V: Value(w.Dict, "V"))))
        {
            var path = same.Key.Name.Split(LevelSeparator).Select(p => p.Replace('.', '_')).ToArray();
            if (!roots.TryGetValue(path[0], out var top))
                topNames.Add(roots[path[0]] = top = Unique(path[0], n => topNames.Contains(n)));
            path[0] = top;

            string? parent = null;
            for (int depth = 1; depth < path.Length; depth++)
            {
                var key = string.Join(LevelSeparator, path[..depth]);
                if (!groups.ContainsKey(key))
                {
                    int num = next++;
                    groups[key] = (num, path[depth - 1], parent, []);
                    taken.Add(key);
                    if (parent is null) fields.Add($"{num} 0 R"); else groups[parent].Kids.Add($"{num} 0 R");
                }
                parent = key;
            }
            // Derselbe Name mit anderer Art oder anderem Wert ist ein anderes Feld
            var prefix = parent is null ? "" : parent + LevelSeparator;
            var leaf = Unique(path[^1], n => taken.Contains(prefix + n) || (parent is null && n != top && topNames.Contains(n)));
            taken.Add(prefix + leaf);
            if (parent is null) topNames.Add(leaf);

            var members = same.ToList();
            string fieldRef;
            var owner = members[0].Dict;
            if (members.Count == 1) fieldRef = Ref(file, members[0].Num);
            else
            {
                int num = next++;
                fieldRef = $"{num} 0 R";
                owner = [];
                foreach (var key in FieldKeys)
                    if (members.Select(m => Value(m.Dict, key)).FirstOrDefault(v => v is not null) is { } value) owner.Add((key, value));
                owner.Add(("Kids", "[" + string.Join(' ', members.Select(m => Ref(file, m.Num))) + "]"));
                foreach (var m in members)
                {
                    m.Dict.RemoveAll(e => e.Key == "T" || FieldKeys.Contains(e.Key));
                    m.Dict.Add(("Parent", fieldRef));
                }
            }
            Set(owner, "T", PdfOutlineWriter.Utf16Hex(leaf));
            if (parent is null) fields.Add(fieldRef);
            else
            {
                owner.Add(("Parent", $"{groups[parent].Num} 0 R"));
                groups[parent].Kids.Add(fieldRef);
            }
            if (members.Count > 1) bodies[int.Parse(fieldRef.Split(' ')[0], CultureInfo.InvariantCulture)] = PdfSyntax.BuildDict(owner);
        }
        foreach (var (_, g) in groups)
        {
            var dict = new List<(string Key, string Value)> { ("T", PdfOutlineWriter.Utf16Hex(g.Name)), ("Kids", "[" + string.Join(' ', g.Kids) + "]") };
            if (g.Parent is { } up) dict.Add(("Parent", $"{groups[up].Num} 0 R"));
            bodies[g.Num] = PdfSyntax.BuildDict(dict);
        }
        return fields;
    }

    private static string Unique(string name, Func<string, bool> isTaken)
    {
        var unique = name;
        for (int k = 2; isTaken(unique); k++) unique = $"{name}_{k}";
        return unique;
    }

    private static void CollectFields(PdfObjectFile file, string? array, HashSet<int> known, HashSet<string> topNames, int depth)
    {
        if (array is null || depth > 32) return;
        foreach (var item in PdfSyntax.ArrayItems(Resolve(file, array) ?? "[]"))
        {
            if (!PdfSyntax.TryReference(item, out int num, out _) || !known.Add(num) || Dict(file, num) is not { } dict) continue;
            if (depth == 0 && Value(dict, "T") is { } t) topNames.Add(PdfSyntax.DecodeString(t));
            CollectFields(file, Value(dict, "Kids"), known, topNames, depth + 1);
        }
    }

    // ------------------------------------------------------------------ Schriften und Vorgaben
    private static void Defaults(PdfObjectFile file, List<(string Key, string Value)> form, List<Widget> widgets, PdfObjectFile? source, Dictionary<int, string> bodies, ref int next)
    {
        var resources = SubDict(file, form, "DR");
        var fonts = SubDict(file, resources, "Font");
        List<(string Key, string Value)> from = [], sourceFonts = [];
        if (source is not null && PdfSyntax.TryReference(Value(PdfSyntax.ParseDict(source.Trailer), "Root") ?? "", out int root, out _))
        {
            from = Form(source, PdfSyntax.ParseDict(source.Body(root) ?? throw Fail())).Dict;
            sourceFonts = SubDict(source, SubDict(source, from, "DR"), "Font");
        }

        var copied = new Dictionary<int, int>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        int free = next;
        string FontFor(string name)
        {
            if (names.TryGetValue(name, out var known)) return known;
            var target = name;
            bool standard = name is "Helv" or "ZaDb";
            if (Value(sourceFonts, name) is { } font && !(standard && Value(fonts, name) is not null))
            {
                target = Unique(name, n => Value(fonts, n) is not null); // gleicher Name, womöglich andere Schrift
                fonts.Add((target, Copy(source!, font, bodies, copied, ref free, 0)));
            }
            else if (standard && Value(fonts, name) is null)
            {
                bodies[free] = name == "Helv"
                    ? "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"
                    : "<< /Type /Font /Subtype /Type1 /BaseFont /ZapfDingbats >>";
                fonts.Add((name, $"{free++} 0 R"));
            }
            return names[name] = target;
        }

        foreach (var w in widgets)
        {
            // Vorgaben des ganzen Formulars gelten im neuen Dokument nicht mehr
            foreach (var key in new[] { "DA", "Q" })
                if (Value(w.Dict, key) is null && Value(from, key) is { } value && Resolve(source!, value) is { } resolved) w.Dict.Add((key, resolved));
            if (Value(w.Dict, "DA") is not { } da) continue;
            var text = PdfSyntax.DecodeString(Resolve(file, da) ?? "()");
            var changed = FontName().Replace(text, m => "/" + FontFor(m.Groups[1].Value));
            if (changed != text) Set(w.Dict, "DA", "(" + changed.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)") + ")");
        }
        if (Value(form, "DA") is null) form.Add(("DA", $"(/{FontFor("Helv")} 0 Tf 0 g)"));
        if (Value(from, "NeedAppearances")?.Trim() == "true") Set(form, "NeedAppearances", "true");
        next = free;
        Set(resources, "Font", PdfSyntax.BuildDict(fonts));
        Set(form, "DR", PdfSyntax.BuildDict(resources));
    }

    /// <summary>Wert samt allen Objekten, auf die er verweist, aus einer anderen Datei übernehmen.</summary>
    private static string Copy(PdfObjectFile source, string value, Dictionary<int, string> bodies, Dictionary<int, int> copied, ref int next, int depth)
    {
        if (depth > 64) throw Fail();
        if (PdfSyntax.TryReference(value, out int num, out _))
        {
            if (copied.TryGetValue(num, out int done)) return $"{done} 0 R";
            int target = copied[num] = next++;
            var body = source.Body(num) ?? "null";
            bodies[target] = source.TryGetStream(num, out var dict, out var data)
                ? PdfObjectFile.StreamBody(PdfSyntax.ParseDict(Copy(source, dict, bodies, copied, ref next, depth + 1)), data)
                : Copy(source, body, bodies, copied, ref next, depth + 1);
            return $"{target} 0 R";
        }
        var trimmed = value.TrimStart();
        if (trimmed.StartsWith("<<", StringComparison.Ordinal))
        {
            var entries = PdfSyntax.ParseDict(trimmed);
            for (int i = 0; i < entries.Count; i++) entries[i] = (entries[i].Key, Copy(source, entries[i].Value, bodies, copied, ref next, depth + 1));
            return PdfSyntax.BuildDict(entries);
        }
        if (!trimmed.StartsWith('[')) return value;
        var items = PdfSyntax.ArrayItems(trimmed);
        for (int i = 0; i < items.Count; i++) items[i] = Copy(source, items[i], bodies, copied, ref next, depth + 1);
        return "[" + string.Join(' ', items) + "]";
    }

    // ------------------------------------------------------------------ Helfer
    private static (int? Num, List<(string Key, string Value)> Dict) Form(PdfObjectFile file, List<(string Key, string Value)> catalog)
    {
        if (Value(catalog, "AcroForm") is not { } value) return (null, []);
        bool indirect = PdfSyntax.TryReference(value, out int num, out _);
        return (indirect ? num : null, Resolve(file, value) is { } body && IsDict(body) ? PdfSyntax.ParseDict(body) : []);
    }

    private static List<(string Key, string Value)> SubDict(PdfObjectFile file, List<(string Key, string Value)> dict, string key) =>
        Value(dict, key) is { } v && Resolve(file, v) is { } body && IsDict(body) ? PdfSyntax.ParseDict(body) : [];

    private static List<(string Key, string Value)>? Dict(PdfObjectFile file, int num) =>
        file.Body(num) is { } body && IsDict(body) && !file.TryGetStream(num, out _, out _) ? PdfSyntax.ParseDict(body) : null;

    private static bool IsDict(string s) => s.TrimStart().StartsWith("<<", StringComparison.Ordinal);

    private static string? Resolve(PdfObjectFile file, string value) => PdfSyntax.TryReference(value, out int num, out _) ? file.Body(num) : value;

    private static string Ref(PdfObjectFile file, int num) => $"{num} {file.Generation(num)} R";

    private static void Set(List<(string Key, string Value)> dict, string key, string value)
    {
        int i = dict.FindIndex(e => e.Key == key);
        if (i >= 0) dict[i] = (key, value); else dict.Add((key, value));
    }

    private static string? Value(List<(string Key, string Value)> dict, string key) => dict.FirstOrDefault(e => e.Key == key).Value;

    private static PdfEditException Fail() => new(Strings.Field_Failed);
}
