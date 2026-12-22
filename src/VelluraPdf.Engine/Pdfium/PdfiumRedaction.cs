namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Schwärzen: Die Seite wird samt Anmerkungen und Formularfeldern als Bild gerendert, die Bereiche werden schwarz
/// gefüllt und der gesamte bisherige Inhalt (Text, Bilder, Vektoren, Anmerkungen) durch dieses Bild ersetzt.
/// So bleibt vom geschwärzten Inhalt nichts in der Seite zurück – auch nicht unter dem schwarzen Balken.
/// </summary>
internal sealed unsafe partial class PdfiumDocument
{
    /// <summary>Auflösung, in der geschwärzte Seiten neu entstehen.</summary>
    public const double RedactionDpi = 300;

    public void Redact(int pageIndex, IReadOnlyList<PdfRect> areas)
    {
        if (areas.Count == 0) return;
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            _redacted = true;
            var image = Render(pageIndex, RedactionDpi / 72.0, 80_000_000, highlightFields: false);
            foreach (var a in areas) BlackOut(image, a);

            double width, height;
            var clearedFields = new HashSet<string>();
            var page = LoadPage(pageIndex);
            try
            {
                width = Native.FPDF_GetPageWidthF(page);
                height = Native.FPDF_GetPageHeightF(page);
                // Alle Seitenobjekte entfernen (Indizes verschieben sich -> von hinten).
                for (int i = Native.FPDFPage_CountObjects(page) - 1; i >= 0; i--)
                {
                    var obj = Native.FPDFPage_GetObject(page, i);
                    if (obj == 0 || Native.FPDFPage_RemoveObject(page, obj) == 0)
                        throw new PdfEditException(Strings.Redact_ContentRemoveFailed);
                    Native.FPDFPageObj_Destroy(obj);
                }
                // Anmerkungen und Formularfelder stecken jetzt im Bild. Feldwerte leeren, weil das Formular
                // (AcroForm) die Felder auch ohne Seite noch kennt.
                for (int i = Native.FPDFPage_GetAnnotCount(page) - 1; i >= 0; i--)
                {
                    var annot = Native.FPDFPage_GetAnnot(page, i);
                    if (annot != 0)
                    {
                        if (Native.FPDFAnnot_GetSubtype(annot) == Native.FPDF_ANNOT_WIDGET)
                        {
                            if (_form != 0 && ReadFormString(annot, &Native.FPDFAnnot_GetFormFieldName) is { Length: > 0 } field)
                                clearedFields.Add(field);
                            ClearFieldValue(annot);
                        }
                        Native.FPDFPage_CloseAnnot(annot);
                    }
                    if (Native.FPDFPage_RemoveAnnot(page, i) == 0)
                        throw new PdfEditException(Strings.Redact_AnnotRemoveFailed);
                }
                Commit(page);
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
            InsertImage(pageIndex, image, new PdfRect(0, 0, width, height), Native.FPDFBitmap_BGRx); // deckend, ohne Maske
            _clearedFields.UnionWith(clearedFields);
            ClearOtherWidgets(pageIndex, clearedFields);
        }
    }

    /// <summary>
    /// Ein Feld kann Widgets auf mehreren Seiten haben (gleicher Name, gemeinsamer Wert im Eltern-Feld). Die übrigen
    /// Widgets dürfen den Wert nicht weiter zeigen: Textfelder werden über das Formular geleert (das setzt auch den
    /// gemeinsamen Wert und erneuert alle Erscheinungsbilder), sonst wird das Erscheinungsbild entfernt. Eltern-Felder
    /// ohne <c>/Type /Annot</c> erreicht die PDFium-Schnittstelle nicht – dort leert <see cref="PdfGarbage"/> beim Speichern.
    /// </summary>
    private void ClearOtherWidgets(int redactedPage, HashSet<string> fields)
    {
        if (fields.Count == 0 || _form == 0) return;
        int count = Native.FPDF_GetPageCount(Doc);
        for (int p = 0; p < count; p++)
        {
            if (p == redactedPage) continue;
            var page = LoadPage(p);
            try
            {
                Native.FORM_OnAfterLoadPage(page, _form);
                int n = Native.FPDFPage_GetAnnotCount(page);
                for (int i = 0; i < n; i++)
                {
                    var annot = Native.FPDFPage_GetAnnot(page, i);
                    if (annot == 0) continue;
                    try
                    {
                        if (Native.FPDFAnnot_GetSubtype(annot) != Native.FPDF_ANNOT_WIDGET
                            || !fields.Contains(ReadFormString(annot, &Native.FPDFAnnot_GetFormFieldName))) continue;
                        if (Native.FPDFAnnot_GetFormFieldType(_form, annot) == Native.FPDF_FORMFIELD_TEXTFIELD
                            && Native.FORM_SetFocusedAnnot(_form, annot) != 0)
                        {
                            Native.FORM_SelectAllText(_form, page);
                            fixed (char* empty = "\0") Native.FORM_ReplaceSelection(_form, page, empty);
                            Native.FORM_ForceToKillFocus(_form);
                        }
                        if (ReadFormString(annot, &Native.FPDFAnnot_GetFormFieldValue).Length > 0) ClearFieldValue(annot);
                    }
                    finally
                    {
                        Native.FPDFPage_CloseAnnot(annot);
                    }
                }
            }
            finally
            {
                Native.FORM_ForceToKillFocus(_form);
                Native.FORM_OnBeforeClosePage(page, _form);
                Native.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>
    /// Stand vor dem Schwärzen (ganze Datei) und die Feldwerte auf allen Seiten direkt danach. <paramref name="Protection"/>:
    /// Stand des Passwortschutzes, zu dem die Datei passt.
    /// </summary>
    private sealed record RedactionState(byte[] Before, bool Redacted, int Protection, IReadOnlyList<IReadOnlyList<FormField>> FieldsAfter);

    /// <summary>Zählt Änderungen des Passwortschutzes; ein älterer Dateistand hätte sonst den falschen Schutz.</summary>
    private int _protectionVersion;

    public object RedactPages(IReadOnlyDictionary<int, IReadOnlyList<PdfRect>> areas)
    {
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            using var ms = new MemoryStream();
            PdfStreamWriter.Save(Doc, ms, Native.FPDF_NO_INCREMENTAL);
            var before = ms.ToArray();
            if (SaveTransform() is { } transform) before = transform(before);
            bool redacted = _redacted;
            foreach (var (page, list) in areas.OrderBy(a => a.Key)) Redact(page, list);
            return new RedactionState(before, redacted, _protectionVersion, FieldsOfAllPages());
        }
    }

    public void RestoreRedaction(object state)
    {
        if (state is not RedactionState s) throw new ArgumentException("Kein Zustand von RedactPages", nameof(state));
        lock (Pdfium.Sync)
        {
            // Der alte Dateistand hätte den alten (oder gar keinen) Schutz – das nächste Speichern würde ihn übernehmen.
            if (s.Protection != _protectionVersion) throw new PdfEditException(Strings.Redact_UndoProtectionChanged);
            ReleaseFormPage();
            var now = FieldsOfAllPages();
            RewriteAndReopen(_ => s.Before);
            _redacted = s.Redacted;
            ReapplyInput(s.FieldsAfter, now);
        }
    }

    private IReadOnlyList<IReadOnlyList<FormField>> FieldsOfAllPages() =>
        _form == 0 ? [] : Enumerable.Range(0, Native.FPDF_GetPageCount(Doc)).Select(GetFormFields).ToList();

    /// <summary>
    /// Formulareingaben sind kein Schritt im Verlauf: Was seit dem Schwärzen eingegeben wurde (Unterschied zwischen
    /// <paramref name="after"/> und <paramref name="now"/>), nach dem Wiederherstellen erneut eintragen.
    /// </summary>
    private void ReapplyInput(IReadOnlyList<IReadOnlyList<FormField>> after, IReadOnlyList<IReadOnlyList<FormField>> now)
    {
        for (int page = 0; page < Math.Min(after.Count, now.Count); page++)
        {
            if (after[page].Count != now[page].Count) continue;
            for (int i = 0; i < now[page].Count; i++)
            {
                var (old, field) = (after[page][i], now[page][i]);
                if (old.Value == field.Value && old.IsChecked == field.IsChecked) continue;
                var current = GetFormFields(page);
                int index = current.ToList().FindIndex(f => f.Name == field.Name && f.Bounds == field.Bounds);
                if (index >= 0) SetInput(page, current[index], field);
            }
        }
        ReleaseFormPage();
    }

    /// <summary>Feld wie durch eine Eingabe auf den Wert von <paramref name="wanted"/> setzen.</summary>
    private void SetInput(int pageIndex, FormField current, FormField wanted)
    {
        var center = new PdfPoint((current.Bounds.X0 + current.Bounds.X1) / 2, (current.Bounds.Y0 + current.Bounds.Y1) / 2);
        if (current.Kind is FormFieldKind.CheckBox or FormFieldKind.RadioButton)
        {
            // Optionsfelder: Den gewählten Knopf anklicken genügt, die übrigen der Gruppe schaltet PDFium um.
            if (current.IsChecked == wanted.IsChecked || (current.Kind == FormFieldKind.RadioButton && !wanted.IsChecked)) return;
            FormMouse(pageIndex, FormMouseAction.Down, center, FormModifiers.None);
            FormMouse(pageIndex, FormMouseAction.Up, center, FormModifiers.None);
            return;
        }
        if (current.Value == wanted.Value) return;
        var page = ActivateFormPage(pageIndex, []);
        var annot = WidgetAt(page, current);
        if (annot == 0) return;
        try
        {
            if (current.Kind is FormFieldKind.ComboBox or FormFieldKind.ListBox)
            {
                for (int k = 0, n = Native.FPDFAnnot_GetOptionCount(_form, annot); k < n; k++)
                {
                    if (Native.FORM_SetFocusedAnnot(_form, annot) == 0) return;
                    Native.FORM_SetIndexSelected(_form, page, k, 1);
                    Native.FORM_ForceToKillFocus(_form); // erst damit übernimmt PDFium die Auswahl
                    if (ReadFormString(annot, &Native.FPDFAnnot_GetFormFieldValue) == wanted.Value) return;
                }
                if (current.Kind == FormFieldKind.ListBox) return;
            }
            // Textfeld bzw. eigener Text in einer Auswahlliste
            if (Native.FORM_SetFocusedAnnot(_form, annot) == 0) return;
            Native.FORM_SelectAllText(_form, page);
            fixed (char* text = wanted.Value + "\0") Native.FORM_ReplaceSelection(_form, page, text);
            Native.FORM_ForceToKillFocus(_form);
        }
        finally
        {
            Native.FPDFPage_CloseAnnot(annot);
        }
    }

    /// <summary>Widget eines Felds auf der Seite (0 = nicht gefunden); der Aufrufer schließt es.</summary>
    private nint WidgetAt(nint page, FormField field)
    {
        var geo = new Geometry(page);
        for (int i = 0, n = Native.FPDFPage_GetAnnotCount(page); i < n; i++)
        {
            var annot = Native.FPDFPage_GetAnnot(page, i);
            if (annot == 0) continue;
            FS_RECTF r;
            if (Native.FPDFAnnot_GetSubtype(annot) == Native.FPDF_ANNOT_WIDGET && Native.FPDFAnnot_GetRect(annot, &r) != 0
                && geo.ToDisplay(r.Left, r.Top, r.Right, r.Bottom) == field.Bounds
                && ReadFormString(annot, &Native.FPDFAnnot_GetFormFieldName) == field.Name) return annot;
            Native.FPDFPage_CloseAnnot(annot);
        }
        return 0;
    }

    /// <summary>Wert, Vorgabewert, formatierter Wert (Rich Text), gewählte Einträge und Zustand eines Felds.</summary>
    private static readonly byte[][] ValueKeys =
        ["V\0"u8.ToArray(), "DV\0"u8.ToArray(), "RV\0"u8.ToArray(), "I\0"u8.ToArray(), "AS\0"u8.ToArray()];

    /// <summary>Wert des Felds leeren – im Widget und in übergeordneten Feldern (/Parent), die das Formular weiter kennt.</summary>
    private static void ClearFieldValue(nint annot)
    {
        fixed (char* empty = "\0")
        {
            foreach (var key in ValueKeys.Append("Contents\0"u8.ToArray()))
                fixed (byte* k = key) Native.FPDFAnnot_SetStringValue(annot, k, empty);
            for (int mode = 0; mode < 3; mode++) Native.FPDFAnnot_SetAP(annot, mode, null);
            var parentKey = "Parent\0"u8.ToArray();
            nint current = 0;
            for (int depth = 0; depth < 8; depth++)
            {
                nint parent;
                fixed (byte* k = parentKey) parent = Native.FPDFAnnot_GetLinkedAnnot(current == 0 ? annot : current, k);
                if (current != 0) Native.FPDFPage_CloseAnnot(current);
                current = parent;
                if (current == 0) break;
                foreach (var key in ValueKeys)
                    fixed (byte* k = key) Native.FPDFAnnot_SetStringValue(current, k, empty);
            }
            if (current != 0) Native.FPDFPage_CloseAnnot(current);
        }
    }

    /// <summary>Bereich (Anzeige-Koordinaten in Punkten) im Rasterbild deckend schwarz füllen.</summary>
    private static void BlackOut(RasterImage image, PdfRect area)
    {
        int x0 = Math.Clamp((int)Math.Floor(Math.Min(area.X0, area.X1) * image.Scale), 0, image.Width);
        int x1 = Math.Clamp((int)Math.Ceiling(Math.Max(area.X0, area.X1) * image.Scale), 0, image.Width);
        int y0 = Math.Clamp((int)Math.Floor(Math.Min(area.Y0, area.Y1) * image.Scale), 0, image.Height);
        int y1 = Math.Clamp((int)Math.Ceiling(Math.Max(area.Y0, area.Y1) * image.Scale), 0, image.Height);
        for (int y = y0; y < y1; y++)
        {
            var row = image.Pixels.AsSpan(y * image.Stride + x0 * 4, (x1 - x0) * 4);
            for (int i = 0; i < row.Length; i += 4)
            {
                row[i] = row[i + 1] = row[i + 2] = 0;
                row[i + 3] = 255;
            }
        }
    }
}
