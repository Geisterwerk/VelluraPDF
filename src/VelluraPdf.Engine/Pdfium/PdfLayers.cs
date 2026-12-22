using System.Globalization;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Ebenen (Optional Content Groups) direkt in der Datei: PDFium bietet dafür keine Funktionen, rendert aber nach der
/// Standardkonfiguration <c>/OCProperties /D</c>. <see cref="Read"/> liest Ebenen, Reihenfolge und Sichtbarkeit,
/// <see cref="SetVisibility"/> schreibt eine geänderte Sichtbarkeit in <c>/D</c>, <see cref="DefaultConfig"/> und
/// <see cref="RestoreDefault"/> sichern und setzen den ursprünglichen <c>/D</c>-Eintrag unverändert zurück.
/// </summary>
internal static class PdfLayers
{
    /// <summary>Ursprünglicher <c>/D</c>-Eintrag: als Objekt (Nummer) oder direkt in <c>/OCProperties</c>.</summary>
    internal sealed record Config(int? Num, string Value);

    private const int MaxEntries = 2000;

    public static IReadOnlyList<PdfLayer> Read(byte[] pdf)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            if (Properties(file) is not { } props) return [];
            var ocgs = PdfObjectFile.References(Resolve(file, Value(props.Dict, "OCGs") ?? "[]")).Distinct().ToList();
            if (ocgs.Count == 0) return [];
            var d = PdfSyntax.ParseDict(Resolve(file, Value(props.Dict, "D") ?? "<< >>"));
            var off = Refs(file, d, "OFF");
            var on = Refs(file, d, "ON");
            var locked = Refs(file, d, "Locked");
            bool baseOff = Value(d, "BaseState")?.Trim() == "/OFF";
            bool Visible(int id) => baseOff ? on.Contains(id) : !off.Contains(id);

            var fixedState = new Dictionary<int, bool>();
            foreach (int id in ocgs) if (OwnState(file, id) is { } state) fixedState[id] = state;
            bool Shown(int id) => fixedState.TryGetValue(id, out var s) ? s : Visible(id);

            var names = new Dictionary<int, string>();
            foreach (int id in ocgs)
            {
                var dict = file.Body(id) is { } body && body.TrimStart().StartsWith("<<", StringComparison.Ordinal) ? PdfSyntax.ParseDict(body) : [];
                var name = Value(dict, "Name") is { } n ? PdfSyntax.DecodeString(n).Trim() : "";
                names[id] = name.Length > 0 ? name : string.Format(CultureInfo.InvariantCulture, Strings.Layers_Unnamed, names.Count + 1);
            }

            var result = new List<PdfLayer>();
            var listed = new HashSet<int>();
            void Walk(string array, int depth)
            {
                if (depth > 16 || result.Count >= MaxEntries) return;
                var items = PdfSyntax.ArrayItems(Resolve(file, array));
                for (int i = 0; i < items.Count && result.Count < MaxEntries; i++)
                {
                    var item = items[i].Trim();
                    if (PdfSyntax.TryReference(item, out int id, out _))
                    {
                        if (names.TryGetValue(id, out var name) && listed.Add(id))
                            result.Add(new PdfLayer(id, name, Shown(id), depth, locked.Contains(id)));
                    }
                    else if (item.StartsWith('['))
                    {
                        // Unterliste: mit Text am Anfang eine benannte Gruppe, sonst die Kinder der vorigen Ebene
                        var sub = PdfSyntax.ArrayItems(item);
                        if (sub.Count > 0 && sub[0].TrimStart() is ['(' or '<', ..] && !sub[0].TrimStart().StartsWith("<<", StringComparison.Ordinal))
                        {
                            var label = PdfSyntax.DecodeString(sub[0]).Trim();
                            if (label.Length > 0) result.Add(new PdfLayer(0, label, true, depth));
                            Walk("[" + string.Join(' ', sub.Skip(1)) + "]", label.Length > 0 ? depth + 1 : depth);
                        }
                        else Walk(item, depth + 1);
                    }
                }
            }
            if (Value(d, "Order") is { } order) Walk(order, 0);
            // Ebenen, die in /Order fehlen, ans Ende
            foreach (int id in ocgs.Where(id => !listed.Contains(id)).Take(MaxEntries))
                result.Add(new PdfLayer(id, names[id], Shown(id), 0, locked.Contains(id)));
            return result;
        }
        catch (Exception e) when (e is FormatException or PdfEditException) { return []; } // kaputte Ebenenangaben: keine Liste statt Fehler
    }

    private static readonly (string Original, string Parked)[] OwnStateKeys = [("Usage", "VelluraUsage"), ("Intent", "VelluraIntent")];

    /// <summary>
    /// Vorgabe der Ebene selbst, die PDFium vor der Standardkonfiguration beachtet: <c>/Usage /View /ViewState</c>, und
    /// Ebenen, deren <c>/Intent</c> nicht die Ansicht ist, zeigt es immer. null = es gilt die Konfiguration.
    /// </summary>
    private static bool? OwnState(PdfObjectFile file, int id)
    {
        if (file.Body(id) is not { } body || !body.TrimStart().StartsWith("<<", StringComparison.Ordinal)) return null;
        var ocg = PdfSyntax.ParseDict(body);
        if (Value(ocg, "Intent") is { } intent && Resolve(file, intent) is var names && !names.Contains("/View", StringComparison.Ordinal) && !names.Contains("/All", StringComparison.Ordinal)) return true;
        if (Value(ocg, "Usage") is not { } usage || Value(PdfSyntax.ParseDict(Resolve(file, usage)), "View") is not { } view) return null;
        return Value(PdfSyntax.ParseDict(Resolve(file, view)), "ViewState") is { } state ? Resolve(file, state).Trim() != "/OFF" : null;
    }

    /// <summary>Beim Umschalten beiseitegelegte Vorgaben der Ebenen zurückbenennen, z. B. in kopierten Seiten.</summary>
    public static byte[] RestoreUsage(byte[] pdf)
    {
        var file = PdfObjectFile.Parse(pdf, Fail);
        var bodies = new Dictionary<int, string>();
        RestoreUsage(file, bodies);
        return bodies.Count == 0 ? pdf : file.Write(bodies);
    }

    private static void RestoreUsage(PdfObjectFile file, Dictionary<int, string> bodies)
    {
        foreach (int num in file.Objects)
        {
            if (file.Body(num) is not { } body || !body.StartsWith("<<", StringComparison.Ordinal) || !OwnStateKeys.Any(k => body.Contains("/" + k.Parked, StringComparison.Ordinal))
                || file.TryGetStream(num, out _, out _)) continue;
            bodies[num] = PdfSyntax.BuildDict(PdfSyntax.ParseDict(body).Select(e => (OwnStateKeys.FirstOrDefault(k => k.Parked == e.Key).Original ?? e.Key, e.Value)));
        }
    }

    /// <summary>Aktueller <c>/D</c>-Eintrag zum späteren Zurücksetzen; null ohne Ebenen.</summary>
    public static Config? DefaultConfig(byte[] pdf)
    {
        var file = PdfObjectFile.Parse(pdf, Fail);
        if (Properties(file) is not { } props || Value(props.Dict, "D") is not { } d) return null;
        return PdfSyntax.TryReference(d, out int num, out _) ? new Config(num, file.Body(num) ?? throw Fail()) : new Config(null, d);
    }

    /// <summary>Sichtbarkeit der angegebenen Ebenen ändern (übrige Einträge von <c>/D</c> bleiben).</summary>
    public static byte[] SetVisibility(byte[] pdf, IReadOnlyDictionary<int, bool> visible)
    {
        if (visible.Count == 0) return pdf;
        var file = PdfObjectFile.Parse(pdf, Fail);
        if (Properties(file) is not { } props) return pdf;
        var ocgs = PdfObjectFile.References(Resolve(file, Value(props.Dict, "OCGs") ?? "[]")).Distinct().ToList();
        var dValue = Value(props.Dict, "D");
        bool indirect = dValue is not null && PdfSyntax.TryReference(dValue, out _, out _);
        PdfSyntax.TryReference(dValue ?? "", out int dNum, out _);
        var d = PdfSyntax.ParseDict(dValue is null ? "<< >>" : Resolve(file, dValue));

        // Bisherige Sichtbarkeit aller Ebenen, dann die Änderungen – geschrieben als BaseState /ON plus /OFF-Liste.
        var off = Refs(file, d, "OFF");
        var on = Refs(file, d, "ON");
        bool baseOff = Value(d, "BaseState")?.Trim() == "/OFF";
        var hidden = ocgs.Where(id => visible.TryGetValue(id, out var v) ? !v : baseOff ? !on.Contains(id) : off.Contains(id)).ToList();
        d.RemoveAll(e => e.Key is "BaseState" or "ON" or "OFF");
        d.Add(("BaseState", "/ON"));
        d.Add(("OFF", "[" + string.Join(' ', hidden.Select(id => $"{id} {file.Generation(id)} R")) + "]"));

        var bodies = new Dictionary<int, string>();
        var dict = PdfSyntax.BuildDict(d);
        if (indirect) bodies[dNum] = dict;
        else WriteProperties(file, bodies, props, props.Dict.Where(e => e.Key != "D").Append(("D", dict)));
        // Umgeschaltete Ebenen: eigene Vorgaben beiseitelegen (umbenennen), sonst gingen sie der Konfiguration vor
        foreach (int id in ocgs.Where(visible.ContainsKey))
            if (file.Body(id) is { } body && body.StartsWith("<<", StringComparison.Ordinal) && PdfSyntax.ParseDict(body) is var ocg && ocg.Any(e => OwnStateKeys.Any(k => k.Original == e.Key)))
                bodies[id] = PdfSyntax.BuildDict(ocg.Select(e => (OwnStateKeys.FirstOrDefault(k => k.Original == e.Key).Parked ?? e.Key, e.Value)));
        return file.Write(bodies);
    }

    /// <summary>Ursprünglichen <c>/D</c>-Eintrag wieder einsetzen (beim Speichern).</summary>
    public static byte[] RestoreDefault(byte[] pdf, Config original)
    {
        var file = PdfObjectFile.Parse(pdf, Fail);
        if (Properties(file) is not { } props) return pdf;
        var bodies = new Dictionary<int, string>();
        if (original.Num is { } num) bodies[num] = original.Value;
        else WriteProperties(file, bodies, props, props.Dict.Where(e => e.Key != "D").Append(("D", original.Value)));
        RestoreUsage(file, bodies);
        return file.Write(bodies);
    }

    private sealed record Props(int Root, List<(string Key, string Value)> Catalog, int? Num, List<(string Key, string Value)> Dict);

    private static Props? Properties(PdfObjectFile file)
    {
        var trailer = PdfSyntax.ParseDict(file.Trailer);
        if (!PdfSyntax.TryReference(Value(trailer, "Root") ?? "", out int root, out _)) throw Fail();
        var catalog = PdfSyntax.ParseDict(file.Body(root) ?? throw Fail());
        if (Value(catalog, "OCProperties") is not { } value) return null;
        int? num = PdfSyntax.TryReference(value, out int n, out _) ? n : null;
        var body = num is { } k ? file.Body(k) : value;
        if (body is null || !body.TrimStart().StartsWith("<<", StringComparison.Ordinal)) return null;
        return new Props(root, catalog, num, PdfSyntax.ParseDict(body));
    }

    private static void WriteProperties(PdfObjectFile file, Dictionary<int, string> bodies, Props props, IEnumerable<(string Key, string Value)> entries)
    {
        var dict = PdfSyntax.BuildDict(entries);
        if (props.Num is { } num) bodies[num] = dict;
        else bodies[props.Root] = PdfSyntax.BuildDict(props.Catalog.Select(e => e.Key == "OCProperties" ? (e.Key, dict) : e));
    }

    private static HashSet<int> Refs(PdfObjectFile file, List<(string Key, string Value)> dict, string key) =>
        Value(dict, key) is { } v ? PdfObjectFile.References(Resolve(file, v)).ToHashSet() : [];

    private static string Resolve(PdfObjectFile file, string value) =>
        PdfSyntax.TryReference(value, out int num, out _) ? file.Body(num) ?? throw Fail() : value;

    private static string? Value(List<(string Key, string Value)> dict, string key) => dict.FirstOrDefault(e => e.Key == key).Value;

    private static PdfEditException Fail() => new(Strings.Layers_Failed);
}
