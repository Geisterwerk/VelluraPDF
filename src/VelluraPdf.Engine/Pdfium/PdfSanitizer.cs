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
/// Durchsucht werden auch direkt eingebettete Wörterbücher und Arrays. Entfernte Anmerkungen werden geleert, denn in
/// getaggten Dateien verweist auch die Tag-Struktur auf sie.
/// Objekte, auf die danach nichts mehr verweist (auch alte Fassungen), schreibt <see cref="PdfObjectFile.Write"/> nicht mit.
/// </summary>
internal static class PdfSanitizer
{
    private static readonly string[] MetadataKeys = ["Metadata", "PieceInfo", "LastModified", "Thumb"];
    private static readonly string[] DangerousActions = ["JavaScript", "Launch", "SubmitForm", "ImportData", "GoToR", "GoToE", "Rendition", "RichMediaExecute"];
    private static readonly string[] KeptAnnotations = ["Link", "Widget"];

    /// <summary>
    /// Wörterbücher, deren Schlüssel frei gewählte Namen sind (Schriften, Bilder, Glyphen …): Eine Schrift „/AA“ ist keine
    /// Zusatzaktion. Die Werte darunter sind wieder gewöhnliche Wörterbücher.
    /// </summary>
    private static readonly string[] NameMaps = ["Font", "XObject", "ExtGState", "ColorSpace", "Pattern", "Shading", "Properties",
        "CharProcs", "RoleMap", "ClassMap", "Dests", "Colorants"];
    /// <summary>Texte eines Strukturelements, die den Inhalt eines entfernten Kommentars wiederholen können.</summary>
    private static readonly string[] StructureTexts = ["Alt", "ActualText", "E", "T"];

    /// <summary>Art eines Wörterbuchs: gewöhnlich, freie Namen als Schlüssel oder <c>/AP</c> (dessen Zustände freie Namen haben).</summary>
    private enum Level { Normal, Names, Appearance }

    private static Level Below(Level level, string key) =>
        level == Level.Names ? Level.Normal
        : level == Level.Appearance || NameMaps.Contains(key) ? Level.Names
        : key == "AP" ? Level.Appearance : Level.Normal;

    /// <summary>Eigene Objekte, die von einem <c>/Font</c>, <c>/AP</c> usw. aus erreicht werden und keine gewöhnlichen Wörterbücher sind.</summary>
    private static Dictionary<int, Level> SpecialLevels(PdfObjectFile file)
    {
        var levels = new Dictionary<int, Level>();
        void Visit(string value, Level level)
        {
            if (IsArray(value)) foreach (var item in PdfSyntax.ArrayItems(value)) Visit(item, Level.Normal);
            if (!IsDict(value)) return;
            foreach (var (key, v) in PdfSyntax.ParseDict(value))
            {
                var below = Below(level, key);
                if (!PdfSyntax.TryReference(v, out int num, out _)) Visit(v, below);
                else if (below != Level.Normal && !file.TryGetStream(num, out _, out _) && levels.TryAdd(num, below) && file.Body(num) is { } body)
                    Visit(body, below); // z. B. /AP als eigenes Objekt mit /N als eigenem Objekt
            }
        }
        foreach (int num in file.Objects)
            if (DictOrArray(file, num) is { } body) Visit(body, Level.Normal);
        return levels;
    }

    public static HiddenDataReport Inspect(byte[] pdf)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            var (_, catalog) = Catalog(file);
            var levels = SpecialLevels(file);
            int metadata = 0, comments = 0, attachments = 0, scripts = 0;

            var info = Value(PdfSyntax.ParseDict(file.Trailer), "Info");
            if (info is not null && Resolve(file, info) is { } infoDict && IsDict(infoDict))
                metadata += PdfSyntax.ParseDict(infoDict).Count(e => e.Value.Trim() is not ("()" or "<>"));

            void Count(string value, Level level)
            {
                if (IsArray(value)) foreach (var item in PdfSyntax.ArrayItems(value)) Count(item, Level.Normal);
                if (!IsDict(value)) return;
                var dict = PdfSyntax.ParseDict(value);
                if (level == Level.Normal)
                {
                    metadata += dict.Count(e => MetadataKeys.Contains(e.Key));
                    scripts += dict.Count(e => IsScript(file, e.Key, e.Value));
                    var kind = AnnotationType(dict);
                    if (kind == "FileAttachment") attachments++;
                    else if (kind is not null && kind != "Popup" && !KeptAnnotations.Contains(kind)) comments++;
                }
                foreach (var (key, v) in dict) Count(v, Below(level, key));
            }
            foreach (int num in file.Objects)
                if (DictOrArray(file, num) is { } body) Count(body, levels.GetValueOrDefault(num));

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
            var bodies = new Cleaner(file, remove).Run();
            var trailer = PdfSyntax.ParseDict(file.Trailer);
            string? newTrailer = remove.HasFlag(HiddenData.Metadata) ? PdfSyntax.BuildDict(trailer.Where(e => e.Key != "Info")) : null;
            return file.Write(bodies, newTrailer);
        }
        catch (FormatException) { throw Fail(); }
    }

    /// <summary>Entfernt die gewählten Daten aus allen Objekten, auch aus direkt eingebetteten Wörterbüchern und Arrays.</summary>
    private sealed class Cleaner(PdfObjectFile file, HiddenData remove)
    {
        private readonly bool _meta = remove.HasFlag(HiddenData.Metadata), _comments = remove.HasFlag(HiddenData.Comments),
            _files = remove.HasFlag(HiddenData.Attachments), _scripts = remove.HasFlag(HiddenData.Scripts);
        /// <summary>Objekte, die ganz wegfallen: Anmerkungen und die Verweise der Tag-Struktur darauf (<c>/OBJR</c>).</summary>
        private readonly HashSet<int> _dropped = [];

        public Dictionary<int, string> Run()
        {
            foreach (int num in file.Objects)
                if (Dict(file, num) is { } dict && IsDropped(dict)) _dropped.Add(num);
            // Popup-Fenster gehören zu ihrer Anmerkung, Strukturverweise zu ihrem Ziel
            foreach (int num in file.Objects)
                if (!_dropped.Contains(num) && Dict(file, num) is { } dict
                    && ((AnnotationType(dict) == "Popup" && Refers(dict, "Parent")) || IsDroppedReference(dict))) _dropped.Add(num);

            var bodies = new Dictionary<int, string>();
            var levels = SpecialLevels(file);
            var (root, catalog) = Catalog(file);
            foreach (int num in file.Objects)
            {
                if (_dropped.Contains(num))
                {
                    // Nicht nur den Verweis der Seite streichen: Auch andere Stellen können noch auf das Objekt zeigen.
                    bodies[num] = "null";
                    continue;
                }
                if (DictOrArray(file, num) is not { } body) continue;
                var cleaned = Clean(body, levels.GetValueOrDefault(num));
                if (num == root) cleaned = CleanCatalog(cleaned);
                if (cleaned == body) continue;
                bodies[num] = file.TryGetStream(num, out _, out var data) ? PdfObjectFile.StreamBody(PdfSyntax.ParseDict(cleaned), data) : cleaned;
            }
            if ((_files || _scripts) && PdfSyntax.TryReference(Value(catalog, "Names") ?? "", out int namesNum, out _)
                && (bodies.GetValueOrDefault(namesNum) ?? file.Body(namesNum)) is { } names && IsDict(names))
                bodies[namesNum] = CleanNames(names, _files, _scripts);
            return bodies;
        }

        private string CleanCatalog(string body)
        {
            var catalog = PdfSyntax.ParseDict(body);
            int i = catalog.FindIndex(e => e.Key == "Names");
            if (i < 0 || !IsDict(catalog[i].Value) || !(_files || _scripts)) return body;
            catalog[i] = ("Names", CleanNames(catalog[i].Value, _files, _scripts));
            return PdfSyntax.BuildDict(catalog);
        }

        /// <summary>Wert ohne die gewählten Daten; unverändert (gleicher Text), wenn nichts zu entfernen war.</summary>
        private string Clean(string value, Level level)
        {
            if (IsArray(value))
            {
                var items = PdfSyntax.ArrayItems(value);
                var kept = items.Where(i => !IsDroppedItem(i)).Select(i => Clean(i, Level.Normal)).ToList();
                return kept.SequenceEqual(items) ? value : "[" + string.Join(' ', kept) + "]";
            }
            if (!IsDict(value)) return value;
            var dict = PdfSyntax.ParseDict(value);
            // Strukturelement, das nur aus entfernten Anmerkungen bestand: Sein Text beschreibt den Kommentar
            bool described = level == Level.Normal && Value(dict, "K") is { } k && OnlyDropped(k);
            var result = new List<(string Key, string Value)>();
            foreach (var (key, v) in dict)
            {
                if (level == Level.Normal && ((_meta && MetadataKeys.Contains(key)) || (_files && key == "AF") || (_scripts && IsScript(file, key, v))
                    || (described && (key == "K" || StructureTexts.Contains(key))))) continue;
                if (IsDroppedItem(v)) continue; // z. B. /Popup oder /IRT
                result.Add((key, Clean(v, Below(level, key))));
            }
            return result.SequenceEqual(dict) ? value : PdfSyntax.BuildDict(result);
        }

        private bool IsDropped(List<(string Key, string Value)> dict) => AnnotationType(dict) is { } type
            && (type == "FileAttachment" ? _files : _comments && !KeptAnnotations.Contains(type));

        private bool Refers(List<(string Key, string Value)> dict, string key) =>
            PdfSyntax.TryReference(Value(dict, key) ?? "", out int num, out _) && _dropped.Contains(num);

        private bool IsDroppedReference(List<(string Key, string Value)> dict) => Name(Value(dict, "Type")) == "OBJR" && Refers(dict, "Obj");

        private bool IsDroppedItem(string value)
        {
            if (PdfSyntax.TryReference(value, out int num, out _)) return _dropped.Contains(num);
            return IsDict(value) && PdfSyntax.ParseDict(value) is var dict && (IsDropped(dict) || IsDroppedReference(dict));
        }

        private bool OnlyDropped(string kids)
        {
            if (IsDroppedItem(kids)) return true;
            return Resolve(file, kids) is { } value && IsArray(value) && PdfSyntax.ArrayItems(value) is { Count: > 0 } items && items.All(IsDroppedItem);
        }
    }

    /// <summary>Unterart einer Anmerkung; null, wenn das Wörterbuch keine ist.</summary>
    private static string? AnnotationType(List<(string Key, string Value)> dict) =>
        Value(dict, "Rect") is not null && Name(Value(dict, "Type")) is null or "Annot" ? Name(Value(dict, "Subtype")) : null;

    private static bool IsScript(PdfObjectFile file, string key, string value) =>
        key is "AA" or "XFA" || (key is "A" or "OpenAction" or "Next" && IsDangerous(file, value));

    /// <summary>Wörterbuch (auch das eines Streams) oder Array eines Objekts; null bei anderen Werten.</summary>
    private static string? DictOrArray(PdfObjectFile file, int num)
    {
        if (file.Body(num) is not { } body) return null;
        if (IsArray(body)) return body;
        if (!IsDict(body)) return null;
        if (file.TryGetStream(num, out var dict, out _)) return dict;
        // Ein Stream mit unklarer Länge ginge beim Umschreiben verloren – dann lieber abbrechen
        return body[PdfSyntax.SkipValue(body, body.IndexOf("<<", StringComparison.Ordinal))..].Trim().Length > 0 ? throw Fail() : body;
    }

    private static bool IsArray(string s) => s.TrimStart().StartsWith('[');

    private static string CleanNames(string names, bool files, bool scripts) =>
        PdfSyntax.BuildDict(PdfSyntax.ParseDict(names).Where(e => !(files && e.Key == "EmbeddedFiles") && !(scripts && e.Key == "JavaScript")));

    private static bool IsDangerous(PdfObjectFile file, string action, int depth = 0)
    {
        if (depth > 16) return true;
        var resolved = Resolve(file, action);
        if (resolved is null) return false;
        var t = resolved.TrimStart();
        if (t.StartsWith('['))
            return PdfSyntax.ArrayItems(t).Any(item => Resolve(file, item) is { } b && IsDict(b) && IsDangerous(file, b, depth + 1));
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
            count += PdfSyntax.ArrayItems(arr).Count / 2; // Name und Datei bzw. Skript im Wechsel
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
