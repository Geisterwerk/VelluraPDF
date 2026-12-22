namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Rückgängig über den Dateistand: Für Änderungen, die sich nicht einzeln zurücknehmen lassen (Schwärzen, Reduzieren,
/// Formularfelder ändern oder entfernen, Löschen von Seiten mit Formularfeldern), wird der Stand davor im Speicher gehalten und später neu geöffnet.
/// </summary>
internal sealed unsafe partial class PdfiumDocument
{
    /// <summary>
    /// Stand vor der Änderung (ganze Datei) und die Feldwerte auf allen Seiten direkt danach. <paramref name="Protection"/>:
    /// Stand des Passwortschutzes, zu dem die Datei passt. <paramref name="Pages"/>: früherer Index jeder Seite.
    /// </summary>
    private sealed record FileState(byte[] Before, bool Redacted, int Protection, IReadOnlyList<IReadOnlyList<FormField>> FieldsAfter, IReadOnlyList<int> Pages);

    /// <summary>Zählt Änderungen des Passwortschutzes; ein älterer Dateistand hätte sonst den falschen Schutz.</summary>
    private int _protectionVersion;

    /// <summary>
    /// Änderung ausführen und den Stand davor liefern; scheitert sie mittendrin, wird er sofort wiederhergestellt.
    /// <paramref name="pages"/>: Index jeder Seite danach im Stand davor (-1 = neu), wenn sich die Seiten ändern.
    /// </summary>
    private FileState WithFileState(Action change, IReadOnlyList<int>? pages = null)
    {
        ReleaseFormPage();
        using var ms = new MemoryStream();
        PdfStreamWriter.Save(Doc, ms, Native.FPDF_NO_INCREMENTAL);
        var before = ms.ToArray();
        if (SaveTransform() is { } transform) before = transform(before);
        bool redacted = _redacted;
        pages ??= Enumerable.Range(0, Native.FPDF_GetPageCount(Doc)).ToArray();
        try
        {
            change();
        }
        catch
        {
            RewriteAndReopen(_ => before);
            _redacted = redacted;
            throw;
        }
        return new FileState(before, redacted, _protectionVersion, FieldsOfAllPages(), pages);
    }

    /// <summary>
    /// Stand vor der Änderung wieder öffnen; Formulareingaben seitdem bleiben. false, wenn der Passwortschutz inzwischen
    /// geändert wurde: Der alte Stand hätte den alten (oder gar keinen) Schutz, und das nächste Speichern übernähme ihn.
    /// </summary>
    private bool RestoreFileState(object state)
    {
        if (state is not FileState s) throw new ArgumentException("Fremder Zustand", nameof(state));
        lock (Pdfium.Sync)
        {
            if (s.Protection != _protectionVersion) return false;
            ReleaseFormPage();
            var now = FieldsOfAllPages();
            RewriteAndReopen(_ => s.Before);
            _redacted = s.Redacted;
            ReapplyInput(s.FieldsAfter, now, s.Pages);
            return true;
        }
    }

    /// <summary>Wie <see cref="RestoreFileState"/>, nach geändertem Passwortschutz mit einer Meldung für Nutzer.</summary>
    private void RestoreOrThrow(object state)
    {
        if (!RestoreFileState(state)) throw new PdfEditException(Strings.Undo_ProtectionChanged);
    }

    public object? DeletePagesForUndo(IReadOnlyList<int> indices)
    {
        lock (Pdfium.Sync)
        {
            var idx = CheckIndices(indices);
            // Den ganzen Stand nur halten, wenn es nötig ist – sonst genügen die Seiten-Kopie des Befehls und die Linkziele.
            // In verschlüsselte Dateien lassen sich Linkziele nicht nachträglich schreiben.
            var links = CaptureLinkTargets(idx);
            if (idx.Any(p => GetFormFields(p).Count > 0) || (links is not null && IsEncrypted))
                return WithFileState(() => DeletePages(idx), Enumerable.Range(0, Native.FPDF_GetPageCount(Doc)).Except(idx).ToArray());
            DeletePages(idx);
            return links;
        }
    }

    public bool RestorePages(object state) => state is FileState && RestoreFileState(state);

    private IReadOnlyList<IReadOnlyList<FormField>> FieldsOfAllPages() =>
        _form == 0 ? [] : Enumerable.Range(0, Native.FPDF_GetPageCount(Doc)).Select(GetFormFields).ToList();

    /// <summary>
    /// Formulareingaben sind kein Schritt im Verlauf: Was seit der Änderung eingegeben wurde (Unterschied zwischen
    /// <paramref name="after"/> und <paramref name="now"/>), nach dem Wiederherstellen erneut eintragen.
    /// <paramref name="pages"/>: Index jeder Seite im wiederhergestellten Stand.
    /// </summary>
    private void ReapplyInput(IReadOnlyList<IReadOnlyList<FormField>> after, IReadOnlyList<IReadOnlyList<FormField>> now, IReadOnlyList<int> pages)
    {
        for (int page = 0; page < Math.Min(after.Count, now.Count); page++)
        {
            if (pages[page] < 0 || after[page].Count != now[page].Count) continue;
            for (int i = 0; i < now[page].Count; i++)
            {
                var (old, field) = (after[page][i], now[page][i]);
                if (old.Value == field.Value && old.IsChecked == field.IsChecked) continue;
                var current = GetFormFields(pages[page]);
                int index = current.ToList().FindIndex(f => f.Name == field.Name && f.Bounds == field.Bounds);
                if (index >= 0) SetInput(pages[page], current[index], field);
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
}
