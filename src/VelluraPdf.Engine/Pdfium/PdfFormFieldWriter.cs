using System.Globalization;
using System.Text;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Formularfelder in einer von PDFium geschriebenen Datei anlegen und entfernen (PDFium kann keine Widgets erzeugen).
/// Ein neues Feld ist ein Feld-Widget-Objekt (Feld und Widget in einem) mit eigenem Erscheinungsbild; es kommt in
/// <c>/AcroForm /Fields</c> und in <c>/Annots</c> der Seite. <c>/DR</c> bekommt bei Bedarf Helvetica (<c>/Helv</c>)
/// und ZapfDingbats (<c>/ZaDb</c>). Nach dem Schreiben öffnet das Dokument die Datei neu, damit PDFium das Feld kennt.
/// </summary>
internal static class PdfFormFieldWriter
{
    private const int FlagRequired = 1 << 1, FlagMultiline = 1 << 12, FlagCombo = 1 << 17;
    private const string Border = "0.55 G";

    /// <summary>Rechteck in PDF-Koordinaten (ungedreht) und Drehung der Seite in Vierteln.</summary>
    public static byte[] Add(byte[] pdf, int pageCount, FormFieldDefinition field, (float L, float B, float R, float T) rect, int quarter)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            var bodies = new Dictionary<int, string>();
            int next = file.Size;
            var pageRefs = PdfOutlineWriter.PageRefs(file, pageCount, Fail);
            var pageRef = pageRefs[field.PageIndex];
            if (!PdfSyntax.TryReference(pageRef, out int pageNum, out _)) throw Fail();

            var trailer = PdfSyntax.ParseDict(file.Trailer);
            if (!PdfSyntax.TryReference(Value(trailer, "Root") ?? "", out int root, out _)) throw Fail();
            var catalog = PdfSyntax.ParseDict(file.Body(root) ?? throw Fail());
            if (Names(file, catalog).Contains(field.Name)) throw new PdfEditException(string.Format(Strings.Field_NameTaken, field.Name));
            // „Gruppe.Name“: unter die vorhandene Feldgruppe hängen
            int dot = field.Name.LastIndexOf('.');
            int? group = dot > 0 ? FindField(file, FormDict(file, catalog), field.Name[..dot])?.Num : null;

            int fieldNum = next++;
            string helv = $"{next++} 0 R", zadb = $"{next++} 0 R";
            bodies[int.Parse(helv.Split(' ')[0], CultureInfo.InvariantCulture)] = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";
            bodies[int.Parse(zadb.Split(' ')[0], CultureInfo.InvariantCulture)] = "<< /Type /Font /Subtype /Type1 /BaseFont /ZapfDingbats >>";

            // Erscheinungsbilder (BBox in ungedrehten Feldkoordinaten; bei gedrehter Seite dreht /MK /R den Inhalt)
            double w = rect.R - rect.L, h = rect.T - rect.B;
            bool turned = quarter % 2 == 1;
            double bw = turned ? h : w, bh = turned ? w : h;
            string matrix = quarter switch
            {
                1 => $"/Matrix [0 1 -1 0 {F(w)} 0] ",
                2 => $"/Matrix [-1 0 0 -1 {F(w)} {F(h)}] ",
                3 => $"/Matrix [0 -1 1 0 0 {F(h)}] ",
                _ => "",
            };
            string frame = $"{Border} 1 w 0.5 0.5 {F(bw - 1)} {F(bh - 1)} re S\n";
            string Stream(string content, string resources) =>
                PdfObjectFile.StreamBody([("Type", "/XObject"), ("Subtype", "/Form"), ("BBox", $"[0 0 {F(bw)} {F(bh)}]"),
                    ("Matrix", matrix.Length > 0 ? matrix[8..^1] : "[1 0 0 1 0 0]"), ("Resources", resources), ("Length", Encoding.Latin1.GetByteCount(content).ToString(CultureInfo.InvariantCulture))],
                    Encoding.Latin1.GetBytes(content));

            double fontSize = field.FontSize > 0 ? field.FontSize : 0;
            var entries = new List<(string Key, string Value)>
            {
                ("Type", "/Annot"), ("Subtype", "/Widget"), ("F", "4"), ("P", pageRef),
                ("Rect", $"[{F(rect.L)} {F(rect.B)} {F(rect.R)} {F(rect.T)}]"),
                ("T", PdfOutlineWriter.Utf16Hex(group is null ? field.Name.Replace('.', '_') : field.Name[(dot + 1)..])),
            };
            if (group is { } parentNum) entries.Add(("Parent", $"{parentNum} {file.Generation(parentNum)} R"));
            var mk = new StringBuilder("<< /BC [0.55 0.55 0.55]");
            if (quarter != 0) mk.Append(" /R ").Append(quarter * 90);
            int flags = field.Required ? FlagRequired : 0;
            switch (field.Kind)
            {
                case FormFieldKind.Text:
                {
                    entries.Add(("FT", "/Tx"));
                    if (field.Multiline) flags |= FlagMultiline;
                    entries.Add(("DA", $"(/Helv {F(fontSize)} Tf 0 g)"));
                    if (field.Value.Length > 0) entries.Add(("V", PdfOutlineWriter.Utf16Hex(field.Value)));
                    int ap = next++;
                    bodies[ap] = Stream(frame + "/Tx BMC\nEMC\n", "<< >>");
                    entries.Add(("AP", $"<< /N {ap} 0 R >>"));
                    break;
                }
                case FormFieldKind.CheckBox:
                {
                    entries.Add(("FT", "/Btn"));
                    entries.Add(("DA", "(/ZaDb 0 Tf 0 g)"));
                    mk.Append(" /CA (4)");
                    double size = Math.Max(4, Math.Min(bw, bh) * 0.75);
                    double tx = (bw - size * 0.846) / 2, ty = (bh - size * 0.7) / 2 + size * 0.05; // Haken (ZapfDingbats „4“) mittig
                    int on = next++, off = next++;
                    bodies[on] = Stream(frame + $"0 g BT /ZaDb {F(size)} Tf {F(tx)} {F(ty)} Td (4) Tj ET\n", $"<< /Font << /ZaDb {zadb} >> >>");
                    bodies[off] = Stream(frame, "<< >>");
                    entries.Add(("AP", $"<< /N << /Yes {on} 0 R /Off {off} 0 R >> >>"));
                    var state = field.IsChecked ? "/Yes" : "/Off";
                    entries.Add(("V", state));
                    entries.Add(("AS", state));
                    break;
                }
                case FormFieldKind.ComboBox:
                {
                    var options = (field.Options ?? []).Select(o => o.Trim()).Where(o => o.Length > 0).Distinct().ToList();
                    if (options.Count == 0) throw new PdfEditException(Strings.Field_NoOptions);
                    entries.Add(("FT", "/Ch"));
                    flags |= FlagCombo;
                    entries.Add(("DA", $"(/Helv {F(fontSize)} Tf 0 g)"));
                    entries.Add(("Opt", "[" + string.Join(' ', options.Select(PdfOutlineWriter.Utf16Hex)) + "]"));
                    if (options.Contains(field.Value)) entries.Add(("V", PdfOutlineWriter.Utf16Hex(field.Value)));
                    int ap = next++;
                    bodies[ap] = Stream(frame + "/Tx BMC\nEMC\n", "<< >>");
                    entries.Add(("AP", $"<< /N {ap} 0 R >>"));
                    break;
                }
                default:
                    throw new ArgumentException("Nicht unterstützte Feldart", nameof(field));
            }
            if (flags != 0) entries.Add(("Ff", flags.ToString(CultureInfo.InvariantCulture)));
            entries.Add(("MK", mk.Append(" >>").ToString()));
            bodies[fieldNum] = PdfSyntax.BuildDict(entries);
            var fieldRef = $"{fieldNum} 0 R";

            // Seite: Widget in /Annots
            var page = PdfSyntax.ParseDict(file.Body(pageNum) ?? throw Fail());
            AppendToArray(file, bodies, page, "Annots", fieldRef);
            bodies[pageNum] = PdfSyntax.BuildDict(page);

            if (group is { } g)
            {
                var parent = PdfSyntax.ParseDict(file.Body(g) ?? throw Fail());
                AppendToArray(file, bodies, parent, "Kids", fieldRef);
                bodies[g] = PdfSyntax.BuildDict(parent);
            }

            // Katalog: /AcroForm mit /Fields, /DR und /DA
            var catalogEntries = catalog.ToList();
            int formIndex = catalogEntries.FindIndex(e => e.Key == "AcroForm");
            if (formIndex < 0)
            {
                catalogEntries.Add(("AcroForm", $"<< /Fields [{fieldRef}] /DR << /Font << /Helv {helv} /ZaDb {zadb} >> >> /DA (/Helv 0 Tf 0 g) /NeedAppearances true >>"));
            }
            else if (PdfSyntax.TryReference(catalogEntries[formIndex].Value, out int formNum, out _))
            {
                var form = PdfSyntax.ParseDict(file.Body(formNum) ?? throw Fail());
                UpdateForm(file, bodies, form, group is null ? fieldRef : null, helv, zadb);
                bodies[formNum] = PdfSyntax.BuildDict(form);
            }
            else
            {
                var form = PdfSyntax.ParseDict(catalogEntries[formIndex].Value);
                UpdateForm(file, bodies, form, group is null ? fieldRef : null, helv, zadb);
                catalogEntries[formIndex] = ("AcroForm", PdfSyntax.BuildDict(form));
            }
            bodies[root] = PdfSyntax.BuildDict(catalogEntries);
            return file.Write(bodies);
        }
        catch (FormatException) { throw Fail(); }
    }

    public static byte[] Remove(byte[] pdf, int pageCount, string name)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            var bodies = new Dictionary<int, string>();
            var trailer = PdfSyntax.ParseDict(file.Trailer);
            if (!PdfSyntax.TryReference(Value(trailer, "Root") ?? "", out int root, out _)) throw Fail();
            var catalog = PdfSyntax.ParseDict(file.Body(root) ?? throw Fail());
            var formValue = Value(catalog, "AcroForm") ?? throw new PdfEditException(string.Format(Strings.Field_NotFound, name));
            bool formIndirect = PdfSyntax.TryReference(formValue, out int formNum, out _);
            var form = PdfSyntax.ParseDict(formIndirect ? file.Body(formNum) ?? throw Fail() : formValue);
            if (FindField(file, form, name) is not { } hit) throw new PdfEditException(string.Format(Strings.Field_NotFound, name));

            // Widgets: das Feld selbst und alle Nachkommen
            var widgets = new HashSet<int>();
            void Collect(int num, int depth)
            {
                if (depth > 32 || !widgets.Add(num) || file.Body(num) is not { } body || !body.TrimStart().StartsWith("<<", StringComparison.Ordinal)) return;
                if (Value(PdfSyntax.ParseDict(body), "Kids") is { } kids)
                {
                    if (PdfSyntax.TryReference(kids, out int arr, out _)) kids = file.Body(arr) ?? "[]";
                    foreach (int k in PdfObjectFile.References(kids)) Collect(k, depth + 1);
                }
            }
            Collect(hit.Num, 0);

            // Aus /Fields bzw. /Kids des Eltern-Felds streichen
            if (hit.Parent < 0)
            {
                RemoveFromArray(file, bodies, form, "Fields", new HashSet<int> { hit.Num });
                if (formIndirect) bodies[formNum] = PdfSyntax.BuildDict(form);
                else bodies[root] = PdfSyntax.BuildDict(catalog.Select(e => e.Key == "AcroForm" ? (e.Key, PdfSyntax.BuildDict(form)) : e));
            }
            else
            {
                var parent = PdfSyntax.ParseDict(file.Body(hit.Parent) ?? throw Fail());
                RemoveFromArray(file, bodies, parent, "Kids", new HashSet<int> { hit.Num });
                bodies[hit.Parent] = PdfSyntax.BuildDict(parent);
            }

            // Aus den /Annots aller Seiten streichen
            foreach (var pageRef in PdfOutlineWriter.PageRefs(file, pageCount, Fail))
            {
                if (!PdfSyntax.TryReference(pageRef, out int pageNum, out _)) continue;
                var page = PdfSyntax.ParseDict(bodies.TryGetValue(pageNum, out var changed) ? changed : file.Body(pageNum) ?? throw Fail());
                if (RemoveFromArray(file, bodies, page, "Annots", widgets)) bodies[pageNum] = PdfSyntax.BuildDict(page);
            }
            return file.Write(bodies);
        }
        catch (FormatException) { throw Fail(); }
    }

    /// <summary>
    /// Nach dem Reduzieren (Flatten): Felder, von denen kein Widget mehr in den <c>/Annots</c> einer Seite steht, aus
    /// <c>/AcroForm /Fields</c> bzw. den <c>/Kids</c> streichen – sonst behalten andere Programme unsichtbare Felder
    /// samt Werten. Ein XFA-Formular wird entfernt, weil es die eingebrannten Felder sonst wieder darüberlegt.
    /// Ohne Änderung kommen die Bytes unverändert zurück.
    /// </summary>
    public static byte[] PruneOrphans(byte[] pdf, int pageCount)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            var trailer = PdfSyntax.ParseDict(file.Trailer);
            if (!PdfSyntax.TryReference(Value(trailer, "Root") ?? "", out int root, out _)) throw Fail();
            var catalog = PdfSyntax.ParseDict(file.Body(root) ?? throw Fail());
            if (Value(catalog, "AcroForm") is not { } formValue) return pdf;
            bool formIndirect = PdfSyntax.TryReference(formValue, out int formNum, out _);
            var form = PdfSyntax.ParseDict(formIndirect ? file.Body(formNum) ?? throw Fail() : formValue);

            string Resolve(string value) => PdfSyntax.TryReference(value, out int n, out _) ? file.Body(n) ?? "[]" : value;

            // Widgets, die noch auf einer Seite stehen
            var onPage = new HashSet<int>();
            foreach (var pageRef in PdfOutlineWriter.PageRefs(file, pageCount, Fail))
            {
                if (!PdfSyntax.TryReference(pageRef, out int pageNum, out _) || file.Body(pageNum) is not { } body) continue;
                if (Value(PdfSyntax.ParseDict(body), "Annots") is { } annots)
                    foreach (int a in PdfObjectFile.References(Resolve(annots))) onPage.Add(a);
            }

            var bodies = new Dictionary<int, string>();
            var visited = new HashSet<int>();
            bool changed = false;

            // Array (direkt oder als Verweis) auf erhaltene Einträge kürzen; liefert, ob etwas übrig bleibt.
            bool Filter(List<(string Key, string Value)> dict, string key, int depth, out bool dictChanged)
            {
                dictChanged = false;
                int i = dict.FindIndex(e => e.Key == key);
                if (i < 0) return false;
                bool indirect = PdfSyntax.TryReference(dict[i].Value, out int arrNum, out _);
                var refs = PdfObjectFile.ReferencesWithGen(Resolve(dict[i].Value)).ToList();
                var kept = refs.Where(r => Keep(r.Num, depth + 1)).ToList();
                if (kept.Count == refs.Count) return kept.Count > 0;
                changed = true;
                var array = "[" + string.Join(' ', kept.Select(r => $"{r.Num} {r.Gen} R")) + "]";
                if (indirect) bodies[arrNum] = array;
                else { dict[i] = (key, array); dictChanged = true; }
                return kept.Count > 0;
            }

            bool Keep(int num, int depth)
            {
                if (depth > 32 || !visited.Add(num) || file.Body(num) is not { } body || !body.TrimStart().StartsWith("<<", StringComparison.Ordinal))
                    return false;
                var dict = PdfSyntax.ParseDict(body);
                bool keep = onPage.Contains(num);
                if (Value(dict, "Kids") is not null)
                {
                    keep |= Filter(dict, "Kids", depth, out bool dictChanged);
                    if (dictChanged) bodies[num] = PdfSyntax.BuildDict(dict);
                }
                return keep;
            }

            Filter(form, "Fields", 0, out bool formChanged);
            if (Value(form, "XFA") is not null)
            {
                form.RemoveAll(e => e.Key == "XFA");
                formChanged = changed = true;
            }
            if (!changed) return pdf;
            if (formChanged)
            {
                if (formIndirect) bodies[formNum] = PdfSyntax.BuildDict(form);
                else bodies[root] = PdfSyntax.BuildDict(catalog.Select(e => e.Key == "AcroForm" ? (e.Key, PdfSyntax.BuildDict(form)) : e));
            }
            return file.Write(bodies);
        }
        catch (FormatException) { throw Fail(); }
    }

    private static List<(string Key, string Value)> FormDict(PdfObjectFile file, List<(string Key, string Value)> catalog) =>
        Value(catalog, "AcroForm") is not { } value ? []
            : PdfSyntax.ParseDict(PdfSyntax.TryReference(value, out int num, out _) ? file.Body(num) ?? "<< >>" : value);

    /// <summary>Feld im Baum ab <c>/Fields</c> suchen: Objekt und Eltern-Objekt (-1 = steht direkt in <c>/Fields</c>).</summary>
    private static (int Num, int Parent)? FindField(PdfObjectFile file, List<(string Key, string Value)> form, string name)
    {
        (int Num, int Parent)? found = null;
        var visited = new HashSet<int>();
        void Walk(string array, int parent, string prefix, int depth)
        {
            if (depth > 32) return;
            if (PdfSyntax.TryReference(array, out int arrNum, out _)) array = file.Body(arrNum) ?? "[]";
            foreach (int kid in PdfObjectFile.References(array))
            {
                if (found is not null || !visited.Add(kid) || file.Body(kid) is not { } body || !body.TrimStart().StartsWith("<<", StringComparison.Ordinal)) continue;
                var dict = PdfSyntax.ParseDict(body);
                var t = Value(dict, "T");
                var full = t is null ? prefix : prefix.Length > 0 ? prefix + "." + PdfSyntax.DecodeString(t) : PdfSyntax.DecodeString(t);
                if (t is not null && full == name) { found = (kid, parent); return; }
                if (Value(dict, "Kids") is { } kids) Walk(kids, kid, full, depth + 1);
            }
        }
        Walk(Value(form, "Fields") ?? "[]", -1, "", 0);
        return found;
    }

    /// <summary>Vollständige Namen aller Felder und Feldgruppen; leer, wenn sich der Feldbaum nicht lesen lässt.</summary>
    public static IReadOnlySet<string> AllNames(byte[] pdf)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            if (!PdfSyntax.TryReference(Value(PdfSyntax.ParseDict(file.Trailer), "Root") ?? "", out int root, out _)) return new HashSet<string>();
            return Names(file, PdfSyntax.ParseDict(file.Body(root) ?? throw Fail()));
        }
        catch (Exception e) when (e is FormatException or PdfEditException) { return new HashSet<string>(); }
    }

    /// <summary>Vollständige Namen aller Felder (für die Prüfung auf doppelte Namen).</summary>
    private static HashSet<string> Names(PdfObjectFile file, List<(string Key, string Value)> catalog)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (Value(catalog, "AcroForm") is not { } formValue) return names;
        if (PdfSyntax.TryReference(formValue, out int formNum, out _)) formValue = file.Body(formNum) ?? "<< >>";
        var visited = new HashSet<int>();
        void Walk(string array, string prefix, int depth)
        {
            if (depth > 32) return;
            if (PdfSyntax.TryReference(array, out int arrNum, out _)) array = file.Body(arrNum) ?? "[]";
            foreach (int kid in PdfObjectFile.References(array))
            {
                if (!visited.Add(kid) || file.Body(kid) is not { } body || !body.TrimStart().StartsWith("<<", StringComparison.Ordinal)) continue;
                var dict = PdfSyntax.ParseDict(body);
                var t = Value(dict, "T");
                var full = t is null ? prefix : prefix.Length > 0 ? prefix + "." + PdfSyntax.DecodeString(t) : PdfSyntax.DecodeString(t);
                if (t is not null) names.Add(full);
                if (Value(dict, "Kids") is { } kids) Walk(kids, full, depth + 1);
            }
        }
        Walk(Value(PdfSyntax.ParseDict(formValue), "Fields") ?? "[]", "", 0);
        return names;
    }

    private static void UpdateForm(PdfObjectFile file, Dictionary<int, string> bodies, List<(string Key, string Value)> form, string? fieldRef, string helv, string zadb)
    {
        if (fieldRef is not null) AppendToArray(file, bodies, form, "Fields", fieldRef);
        if (Value(form, "DA") is null) form.Add(("DA", "(/Helv 0 Tf 0 g)"));
        // Erscheinungsbild für Werte (Text, Auswahl) erzeugt der Betrachter – PDFium beim Öffnen, andere Programme ebenso
        int need = form.FindIndex(e => e.Key == "NeedAppearances");
        if (need >= 0) form[need] = ("NeedAppearances", "true"); else form.Add(("NeedAppearances", "true"));
        int dr = form.FindIndex(e => e.Key == "DR");
        if (dr < 0)
        {
            form.Add(("DR", $"<< /Font << /Helv {helv} /ZaDb {zadb} >> >>"));
            return;
        }
        // /DR und darin /Font können direkt oder indirekt stehen
        bool drIndirect = PdfSyntax.TryReference(form[dr].Value, out int drNum, out _);
        var resources = PdfSyntax.ParseDict(drIndirect ? file.Body(drNum) ?? "<< >>" : form[dr].Value);
        int fi = resources.FindIndex(e => e.Key == "Font");
        if (fi < 0) resources.Add(("Font", $"<< /Helv {helv} /ZaDb {zadb} >>"));
        else
        {
            bool fontIndirect = PdfSyntax.TryReference(resources[fi].Value, out int fontNum, out _);
            var fonts = PdfSyntax.ParseDict(fontIndirect ? file.Body(fontNum) ?? "<< >>" : resources[fi].Value);
            if (Value(fonts, "Helv") is null) fonts.Add(("Helv", helv));
            if (Value(fonts, "ZaDb") is null) fonts.Add(("ZaDb", zadb));
            if (fontIndirect) bodies[fontNum] = PdfSyntax.BuildDict(fonts);
            else resources[fi] = ("Font", PdfSyntax.BuildDict(fonts));
        }
        if (drIndirect) bodies[drNum] = PdfSyntax.BuildDict(resources);
        else form[dr] = ("DR", PdfSyntax.BuildDict(resources));
    }

    /// <summary>Verweis an ein Array anhängen, das direkt, indirekt oder noch gar nicht im Wörterbuch steht.</summary>
    private static void AppendToArray(PdfObjectFile file, Dictionary<int, string> bodies, List<(string Key, string Value)> dict, string key, string reference)
    {
        int i = dict.FindIndex(e => e.Key == key);
        if (i < 0) { dict.Add((key, $"[{reference}]")); return; }
        if (PdfSyntax.TryReference(dict[i].Value, out int arrNum, out _))
        {
            var array = (bodies.TryGetValue(arrNum, out var b) ? b : file.Body(arrNum) ?? "[]").Trim();
            if (!array.EndsWith(']')) throw Fail();
            bodies[arrNum] = array[..^1].TrimEnd() + " " + reference + "]";
        }
        else
        {
            var array = dict[i].Value.Trim();
            if (!array.StartsWith('[') || !array.EndsWith(']')) throw Fail();
            dict[i] = (key, array[..^1].TrimEnd() + " " + reference + "]");
        }
    }

    /// <summary>Verweise aus einem Array streichen (nur reine Verweis-Arrays); true, wenn sich etwas geändert hat.</summary>
    private static bool RemoveFromArray(PdfObjectFile file, Dictionary<int, string> bodies, List<(string Key, string Value)> dict, string key, IReadOnlySet<int> remove)
    {
        int i = dict.FindIndex(e => e.Key == key);
        if (i < 0) return false;
        bool indirect = PdfSyntax.TryReference(dict[i].Value, out int arrNum, out _);
        var array = indirect ? (bodies.TryGetValue(arrNum, out var b) ? b : file.Body(arrNum) ?? "[]") : dict[i].Value;
        var refs = PdfObjectFile.ReferencesWithGen(array).ToList();
        if (!refs.Any(r => remove.Contains(r.Num))) return false;
        var kept = "[" + string.Join(' ', refs.Where(r => !remove.Contains(r.Num)).Select(r => $"{r.Num} {r.Gen} R")) + "]";
        if (indirect) { bodies[arrNum] = kept; return false; }
        dict[i] = (key, kept);
        return true;
    }

    private static string? Value(List<(string Key, string Value)> dict, string key) => dict.FirstOrDefault(e => e.Key == key).Value;

    private static string F(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

    private static PdfEditException Fail() => new(Strings.Field_Failed);
}
