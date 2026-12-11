namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Versteckte Daten in einer von PDFium geschriebenen Datei finden und entfernen:
/// <list type="bullet">
/// <item>Metadaten: Dokumentinfo (<c>/Info</c>), XMP-Metadaten (<c>/Metadata</c>), Programmdaten (<c>/PieceInfo</c>,
/// <c>/LastModified</c>) und Vorschaubilder (<c>/Thumb</c>) – in allen Objekten, auch in Bildern.</item>
/// <item>Kommentare: alle Anmerkungen außer Links und Formularfeldern (samt Popups).</item>
/// <item>Anhänge: <c>/Names /EmbeddedFiles</c>, Dateianhang-Anmerkungen und zugeordnete Dateien (<c>/AF</c>).</item>
/// <item>Skripte und Aktionen: <c>/Names /JavaScript</c>, Zusatzaktionen (<c>/AA</c>), XFA und Aktionen, die
/// Code ausführen, Programme starten, Daten senden oder fremde Dateien öffnen (<c>/OpenAction</c>, <c>/A</c>, <c>/Next</c>).</item>
/// </list>
/// Objekte, auf die danach nichts mehr verweist (auch alte Fassungen), schreibt <see cref="PdfObjectFile.Write"/> nicht mit.
/// </summary>
internal static class PdfSanitizer
{
    private static readonly string[] MetadataKeys = ["Metadata", "PieceInfo", "LastModified", "Thumb"];
    private static readonly string[] DangerousActions = ["JavaScript", "Launch", "SubmitForm", "ImportData", "GoToR", "GoToE", "Rendition", "RichMediaExecute"];
    private static readonly string[] KeptAnnotations = ["Link", "Widget"];

    public static HiddenDataReport Inspect(byte[] pdf)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            var (root, catalog) = Catalog(file);
            int metadata = 0, comments = 0, attachments = 0, scripts = 0;

            var info = Value(PdfSyntax.ParseDict(file.Trailer), "Info");
            if (info is not null && Resolve(file, info) is { } infoDict && IsDict(infoDict))
                metadata += PdfSyntax.ParseDict(infoDict).Count(e => e.Value.Trim() is not ("()" or "<>"));

            foreach (int num in file.Objects)
            {
                if (Dict(file, num) is not { } dict) continue;
                metadata += dict.Count(e => MetadataKeys.Contains(e.Key));
                scripts += dict.Count(e => e.Key == "AA" || (e.Key == "XFA" && num != root));
                if (dict.Any(e => e.Key == "Type" && e.Value.Trim() == "/Annot") || dict.Any(e => e.Key == "Subtype") && dict.Any(e => e.Key == "Rect"))
                {
                    var subtype = Name(Value(dict, "Subtype"));
                    if (subtype == "FileAttachment") attachments++;
                    else if (subtype is not null && subtype != "Popup" && !KeptAnnotations.Contains(subtype)) comments++;
                }
                foreach (var key in new[] { "A", "OpenAction", "Next" })
                    if (Value(dict, key) is { } action && IsDangerous(file, action)) scripts++;
            }
            if (Names(file, catalog) is { } names)
            {
                attachments += CountNameTree(file, Value(names, "EmbeddedFiles"));
                scripts += CountNameTree(file, Value(names, "JavaScript"));
            }
            return new HiddenDataReport(metadata, comments, attachments, scripts);
        }
        catch (FormatException) { throw Fail(); }
    }

    public static byte[] Apply(byte[] pdf, HiddenData remove)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            var (root, _) = Catalog(file);
            var bodies = new Dictionary<int, string>();
            bool meta = remove.HasFlag(HiddenData.Metadata), comments = remove.HasFlag(HiddenData.Comments),
                 files = remove.HasFlag(HiddenData.Attachments), scripts = remove.HasFlag(HiddenData.Scripts);

            // Welche Anmerkungen fallen weg?
            var droppedAnnots = new HashSet<int>();
            foreach (int num in file.Objects)
            {
                if (Dict(file, num) is not { } dict || Name(Value(dict, "Subtype")) is not { } subtype || !dict.Any(e => e.Key == "Rect")) continue;
                if ((files && subtype == "FileAttachment") || (comments && subtype != "FileAttachment" && !KeptAnnotations.Contains(subtype)))
                    droppedAnnots.Add(num);
            }

            foreach (int num in file.Objects)
            {
                var body = file.Body(num);
                if (body is null || !IsDict(body)) continue;
                bool isStream = file.TryGetStream(num, out var streamDict, out var data);
                var dict = PdfSyntax.ParseDict(isStream ? streamDict : body);
                var result = new List<(string Key, string Value)>();
                bool changed = false;
                foreach (var (key, value) in dict)
                {
                    bool drop = (meta && MetadataKeys.Contains(key))
                        || (files && key == "AF")
                        || (scripts && (key is "AA" or "XFA" || (key is "A" or "OpenAction" or "Next" && IsDangerous(file, value))));
                    if (drop) { changed = true; continue; }
                    if (key == "Annots" && droppedAnnots.Count > 0 && !isStream)
                    {
                        if (PdfSyntax.TryReference(value, out int arrayNum, out _))
                        {
                            if (file.Body(arrayNum) is { } array && FilterArray(array, droppedAnnots) is { } filtered) bodies[arrayNum] = filtered;
                        }
                        else if (FilterArray(value, droppedAnnots) is { } filtered)
                        {
                            result.Add((key, filtered));
                            changed = true;
                            continue;
                        }
                    }
                    if (key == "Popup" && comments) { changed = true; continue; } // Popup eines entfernten Kommentars
                    result.Add((key, value));
                }
                if (num == root && (files || scripts))
                {
                    int i = result.FindIndex(e => e.Key == "Names");
                    if (i >= 0)
                    {
                        if (PdfSyntax.TryReference(result[i].Value, out int namesNum, out _))
                        {
                            if (file.Body(namesNum) is { } names && IsDict(names)) bodies[namesNum] = CleanNames(names, files, scripts);
                        }
                        else if (IsDict(result[i].Value))
                        {
                            result[i] = ("Names", CleanNames(result[i].Value, files, scripts));
                            changed = true;
                        }
                    }
                }
                if (changed && !bodies.ContainsKey(num))
                    bodies[num] = isStream ? PdfObjectFile.StreamBody(result, data) : PdfSyntax.BuildDict(result);
            }

            var trailer = PdfSyntax.ParseDict(file.Trailer);
            string? newTrailer = meta ? PdfSyntax.BuildDict(trailer.Where(e => e.Key != "Info")) : null;
            return file.Write(bodies, newTrailer);
        }
        catch (FormatException) { throw Fail(); }
    }

    private static string CleanNames(string names, bool files, bool scripts) =>
        PdfSyntax.BuildDict(PdfSyntax.ParseDict(names).Where(e => !(files && e.Key == "EmbeddedFiles") && !(scripts && e.Key == "JavaScript")));

    /// <summary>Verweise aus einem Array entfernen; null, wenn nichts entfernt wurde oder es kein reines Verweis-Array ist.</summary>
    private static string? FilterArray(string array, HashSet<int> dropped)
    {
        var trimmed = array.Trim();
        if (!trimmed.StartsWith('[') || !trimmed.EndsWith(']')) return null;
        var refs = PdfObjectFile.ReferencesWithGen(trimmed).ToList();
        if (!refs.Any(r => dropped.Contains(r.Num))) return null;
        // Direkte Anmerkungs-Wörterbücher im Array: lieber nichts ändern als falsch schneiden
        if (System.Text.RegularExpressions.Regex.Replace(trimmed[1..^1], @"\d+\s+\d+\s+R", "").Trim().Length > 0) return null;
        return "[" + string.Join(' ', refs.Where(r => !dropped.Contains(r.Num)).Select(r => $"{r.Num} {r.Gen} R")) + "]";
    }

    private static bool IsDangerous(PdfObjectFile file, string action, int depth = 0)
    {
        if (depth > 16) return true;
        var resolved = Resolve(file, action);
        if (resolved is null) return false;
        var t = resolved.TrimStart();
        if (t.StartsWith('['))
            return PdfObjectFile.References(t).Any(r => file.Body(r) is { } b && IsDict(b) && IsDangerous(file, b, depth + 1));
        if (!IsDict(t)) return false; // z. B. Sprungziel-Array bei /OpenAction
        var dict = PdfSyntax.ParseDict(t);
        if (Name(Value(dict, "S")) is { } s && DangerousActions.Contains(s)) return true;
        return Value(dict, "Next") is { } next && IsDangerous(file, next, depth + 1);
    }

    private static int CountNameTree(PdfObjectFile file, string? node, int depth = 0)
    {
        if (node is null || depth > 32 || Resolve(file, node) is not { } body || !IsDict(body)) return 0;
        var dict = PdfSyntax.ParseDict(body);
        int count = 0;
        if (Value(dict, "Names") is { } names && Resolve(file, names) is { } arr)
            count += PdfObjectFile.References(arr).Count(); // Werte sind Verweise auf Dateien bzw. Skripte
        if (Value(dict, "Kids") is { } kids && Resolve(file, kids) is { } kidArr)
            foreach (int kid in PdfObjectFile.References(kidArr)) count += CountNameTree(file, $"{kid} 0 R", depth + 1);
        return count;
    }

    private static (int Root, List<(string Key, string Value)> Catalog) Catalog(PdfObjectFile file)
    {
        if (!PdfSyntax.TryReference(Value(PdfSyntax.ParseDict(file.Trailer), "Root") ?? "", out int root, out _)) throw Fail();
        return (root, PdfSyntax.ParseDict(file.Body(root) ?? throw Fail()));
    }

    private static List<(string Key, string Value)>? Names(PdfObjectFile file, List<(string Key, string Value)> catalog) =>
        Value(catalog, "Names") is { } v && Resolve(file, v) is { } body && IsDict(body) ? PdfSyntax.ParseDict(body) : null;

    private static List<(string Key, string Value)>? Dict(PdfObjectFile file, int num)
    {
        var body = file.Body(num);
        if (body is null || !IsDict(body)) return null;
        return file.TryGetStream(num, out var d, out _) ? PdfSyntax.ParseDict(d) : PdfSyntax.ParseDict(body);
    }

    private static string? Resolve(PdfObjectFile file, string value) =>
        PdfSyntax.TryReference(value, out int num, out _) ? file.Body(num) : value;

    private static string? Value(List<(string Key, string Value)> dict, string key) =>
        dict.FirstOrDefault(e => e.Key == key).Value;

    private static string? Name(string? value) =>
        value?.Trim() is { Length: > 1 } v && v[0] == '/' ? v[1..] : null;

    private static bool IsDict(string s) => s.TrimStart().StartsWith("<<", StringComparison.Ordinal);

    private static PdfSaveException Fail() => new(Strings.Sanitize_Failed);
}
