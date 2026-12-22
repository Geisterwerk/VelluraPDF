using VelluraPdf.Engine;

namespace VelluraPdf.Core;

public enum OpenOutcome { Opened, PasswordRequired, WrongPassword, Failed }

public sealed record OpenResult(OpenOutcome Outcome, string? Error = null);

/// <summary>
/// Zentraler Dokumentzustand: Dokument, Seiten, Revision, Undo/Redo. Öffentliche Methoden werden aus dem
/// UI-Thread aufgerufen, alle Engine-Zugriffe laufen über den <see cref="DocumentWorker"/>.
/// </summary>
public sealed class DocumentSession<TImage> : IDisposable where TImage : class
{
    private readonly IPdfEngine _engine;
    private int _busy;

    public DocumentWorker Worker { get; } = new();
    public RenderService<TImage> Render { get; }
    public SearchService Search { get; }
    public EditHistory History { get; } = new();

    public IPdfDocument? Document { get; private set; }
    public IReadOnlyList<PageInfo> Pages { get; private set; } = [];
    public IReadOnlyList<OutlineItem> Outline { get; private set; } = [];
    public int Revision { get; private set; }
    public bool IsSaving { get; private set; }
    public bool IsEncrypted { get; private set; }
    /// <summary>Digital signiert, und die Signatur ist noch gültig, weil seit dem Öffnen nicht gespeichert wurde.</summary>
    public bool IsSigned { get; private set; }
    private (DateTime Written, long Length)? _fileStamp; // Stand der Datei beim Öffnen bzw. nach dem letzten Speichern
    /// <summary>Neues Dokument (z. B. Ergebnis des Zusammenführens) ohne eigenen Speicherort.</summary>
    public bool IsUntitled { get; private set; }
    private string _untitledName = "";

    /// <summary>Pfad der geöffneten Datei; bei unbenannten Dokumenten null.</summary>
    public string? FilePath => IsUntitled ? null : Document?.Path;
    public string DisplayName => IsUntitled ? _untitledName : FilePath is { } p ? System.IO.Path.GetFileName(p) : "";
    public bool HasDocument => Document is not null;
    public bool IsDirty => Document is not null && (IsUntitled || History.IsDirty || FormDirty);
    /// <summary>Formularfelder wurden seit dem Öffnen/Speichern ausgefüllt (nicht Teil des Rückgängig-Verlaufs).</summary>
    public bool FormDirty { get; private set; }
    /// <summary>Hat ein Formularfeld gerade den Eingabefokus?</summary>
    public bool FormFocused { get; private set; }
    private int? _formFocusPage;
    /// <summary>
    /// Läuft eine Texterkennung? Solange ist Bearbeiten gesperrt – die erkannten Wörter gehören zu Seitenindex und
    /// Seitenmaßen vom Start; eine gelöschte, verschobene oder gedrehte Seite bekäme sonst falschen Text.
    /// </summary>
    public bool IsRecognizing { get; private set; }
    public bool CanEdit => Document is not null && !IsSaving && !IsRecognizing;

    public event Action? Opened;
    public event Action? Closed;
    /// <summary>Sitzung wird freigegeben (Tab geschlossen) – abhängige Fenster müssen sich schließen.</summary>
    public event Action? Disposed;
    public event Action? PagesChanged;
    /// <summary>Lesezeichen haben sich geändert (eigene Änderung, Rückgängig oder Seitenoperation).</summary>
    public event Action? OutlineChanged;
    /// <summary>Ein Bearbeitungsschritt (auch Rückgängig/Wiederholen) ist durch – erfolgreich oder nicht.</summary>
    public event Action? Edited;
    /// <summary>Darstellung aller Seiten hat sich geändert, ohne dass das Dokument bearbeitet wurde (z. B. Ebenen).</summary>
    public event Action? ContentRefreshed;
    /// <summary>Pfad, ungespeichert-Status, Undo/Redo-Verfügbarkeit, Speichern-Status.</summary>
    public event Action? StateChanged;
    public event Action<bool, string>? BusyChanged;
    public event Action<string>? EditFailed;

    public DocumentSession(IPdfEngine engine, Func<RasterImage, TImage> imageFactory)
    {
        _engine = engine;
        Render = new RenderService<TImage>(Worker, imageFactory);
        Search = new SearchService(Worker);
    }

    private void SetBusy(bool on, string message = "")
    {
        _busy += on ? 1 : -1;
        BusyChanged?.Invoke(_busy > 0, on ? message : "");
    }

    // ------------------------------------------------------------------ Öffnen / Schließen
    public async Task<OpenResult> OpenAsync(string path, string? password = null) => await OpenAsync(path, password, null);

    private async Task<OpenResult> OpenAsync(string path, string? password, string? busyName)
    {
        SetBusy(true, string.Format(Strings.Session_Opening, busyName ?? System.IO.Path.GetFileName(path)));
        PdfOpenResult res;
        bool encrypted, signed;
        (DateTime, long)? stamp;
        try
        {
            (res, encrypted, signed, stamp) = await Worker.Run(WorkPriority.Edit, () =>
            {
                var s = Stamp(path); // vor dem Öffnen: Eine Änderung währenddessen soll auffallen
                var r = _engine.Open(path, password);
                return (r, r.Document.IsEncrypted, r.Document.IsSigned, s);
            });
        }
        catch (PdfWrongPasswordException) { return new OpenResult(OpenOutcome.WrongPassword); }
        catch (PdfPasswordRequiredException) { return new OpenResult(OpenOutcome.PasswordRequired); }
        catch (PdfException e) { return new OpenResult(OpenOutcome.Failed, e.Message); }
        catch (Exception e) { return new OpenResult(OpenOutcome.Failed, string.Format(Strings.Session_UnexpectedOpenError, e.Message)); }
        finally { SetBusy(false); }

        CloseCurrent();
        Document = res.Document;
        Pages = res.Pages;
        Outline = res.Outline;
        IsEncrypted = encrypted;
        IsSigned = signed;
        _fileStamp = stamp;
        Revision++;
        History.Clear();
        FormDirty = FormFocused = false;
        Render.Reset(Document, Revision);
        Opened?.Invoke();
        StateChanged?.Invoke();
        return new OpenResult(OpenOutcome.Opened);
    }

    private void CloseCurrent()
    {
        Search.Cancel();
        if (Document is { } doc) _ = Worker.Run(WorkPriority.Edit, doc.Dispose);
        Document = null;
        Pages = [];
        Outline = [];
        IsEncrypted = false;
        IsSigned = false;
        _fileStamp = null;
        IsUntitled = false;
        FormDirty = FormFocused = false;
        Revision++;
        Render.Reset(null, Revision);
    }

    public void Close()
    {
        if (Document is null) return;
        CloseCurrent();
        History.Clear();
        Closed?.Invoke();
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Macht das aktuelle Dokument zu einem neuen, unbenannten Dokument (Verlauf wird geleert).
    /// Speichern ist danach nur über „Speichern unter“ möglich.
    /// </summary>
    public void MarkUntitled(string name)
    {
        if (Document is null) return;
        IsUntitled = true;
        _untitledName = name;
        History.Clear();
        StateChanged?.Invoke();
    }

    // ------------------------------------------------------------------ Zusammenführen / Teilen
    /// <summary>
    /// Fügt alle Seiten der Datei <paramref name="path"/> ab Position <paramref name="at"/> ein (rückgängig machbar).
    /// Die Quelldatei wird nur gelesen und sofort wieder geschlossen.
    /// </summary>
    public async Task<OpenResult> InsertFileAsync(string path, string? password, int at)
    {
        if (!CanEdit) return new OpenResult(OpenOutcome.Failed, Strings.Session_NoEditableDocument);
        var name = System.IO.Path.GetFileName(path);
        IPageSnapshot snapshot;
        SetBusy(true, string.Format(Strings.Session_Reading, name));
        try
        {
            snapshot = await Worker.Run(WorkPriority.Edit, () =>
            {
                var src = _engine.Open(path, password);
                try
                {
                    return src.Document.SnapshotPages(Enumerable.Range(0, src.Document.PageCount).ToArray());
                }
                finally
                {
                    src.Document.Dispose();
                }
            });
        }
        catch (PdfWrongPasswordException) { return new OpenResult(OpenOutcome.WrongPassword); }
        catch (PdfPasswordRequiredException) { return new OpenResult(OpenOutcome.PasswordRequired); }
        catch (PdfException e) { return new OpenResult(OpenOutcome.Failed, e.Message); }
        catch (Exception e) { return new OpenResult(OpenOutcome.Failed, string.Format(Strings.Session_ReadFailed, name, e.Message)); }
        finally { SetBusy(false); }

        if (!CanEdit) return new OpenResult(OpenOutcome.Failed, Strings.Session_DocumentClosed);
        await Execute(new InsertPagesCommand(snapshot, at, name));
        return new OpenResult(OpenOutcome.Opened);
    }

    /// <summary>Alle Seiten im aktuellen Stand (auch ungespeicherte Änderungen) als Kopie, z. B. zum Zusammenführen von Tabs.</summary>
    public async Task<IPageSnapshot?> SnapshotAllPagesAsync()
    {
        if (Document is not { } doc) return null;
        return await Worker.Run(WorkPriority.Edit, () => doc.SnapshotPages(Enumerable.Range(0, doc.PageCount).ToArray()));
    }

    /// <summary>Seiten-Kopie (z. B. aus einem anderen Tab) ab Position <paramref name="at"/> einfügen – ein Schritt im Verlauf.</summary>
    public async Task<OpenResult> InsertSnapshotAsync(IPageSnapshot snapshot, int at, string sourceName)
    {
        if (!CanEdit) return new OpenResult(OpenOutcome.Failed, Strings.Session_NoEditableDocument);
        await Execute(new InsertPagesCommand(snapshot, at, sourceName));
        return new OpenResult(OpenOutcome.Opened);
    }

    /// <summary>Neues, unbenanntes Dokument aus mehreren Seiten-Kopien (in dieser Reihenfolge).</summary>
    public async Task<OpenResult> OpenSnapshotsAsync(IReadOnlyList<IPageSnapshot> parts, string untitledName)
    {
        if (parts.Count == 0) return new OpenResult(OpenOutcome.Failed, Strings.Session_NoEditableDocument);
        var temp = PrivateTemp.NewPath();
        try
        {
            await Worker.Run(WorkPriority.Edit, () => _engine.WriteSnapshot(parts[0], temp));
        }
        catch (Exception e)
        {
            return new OpenResult(OpenOutcome.Failed, string.Format(Strings.Session_NewDocumentFailed, e.Message));
        }
        var result = await OpenAsync(temp, null, untitledName);
        try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (result.Outcome != OpenOutcome.Opened) return result;
        foreach (var part in parts.Skip(1)) await Execute(new InsertPagesCommand(part, Pages.Count, untitledName));
        MarkUntitled(untitledName); // Ausgangsstand des neuen Dokuments (leert den Verlauf)
        return result;
    }

    /// <summary>
    /// Fügt je Bild eine neue Seite ab Position <paramref name="at"/> ein – ein Schritt im Verlauf.
    /// <paramref name="decode"/> wandelt Nicht-JPEG-Bilder in Pixel um (läuft im Worker-Thread).
    /// </summary>
    public async Task<OpenResult> InsertImagesAsync(IReadOnlyList<string> paths, int at, Func<string, RasterImage> decode)
    {
        if (!CanEdit) return new OpenResult(OpenOutcome.Failed, Strings.Session_NoEditableDocument);
        if (paths.Count == 0) return new OpenResult(OpenOutcome.Opened);
        var (snapshot, error) = await CreateImagePagesAsync(paths, decode);
        if (snapshot is null) return new OpenResult(OpenOutcome.Failed, error);
        if (!CanEdit) return new OpenResult(OpenOutcome.Failed, Strings.Session_DocumentClosed);
        await Execute(new InsertPagesCommand(snapshot, at, System.IO.Path.GetFileName(paths[0]), ImagePages.Label(paths)));
        return new OpenResult(OpenOutcome.Opened);
    }

    /// <summary>Neues, unbenanntes Dokument aus Bildern (je Bild eine Seite). „Speichern“ fragt danach nach einem Ziel.</summary>
    public async Task<OpenResult> OpenImagesAsync(IReadOnlyList<string> paths, Func<string, RasterImage> decode, string untitledName)
    {
        if (paths.Count == 0) return new OpenResult(OpenOutcome.Failed, Strings.Session_NoImages);
        var (snapshot, error) = await CreateImagePagesAsync(paths, decode);
        if (snapshot is null) return new OpenResult(OpenOutcome.Failed, error);
        var temp = PrivateTemp.NewPath();
        try
        {
            await Worker.Run(WorkPriority.Edit, () => _engine.WriteSnapshot(snapshot, temp));
        }
        catch (Exception e)
        {
            return new OpenResult(OpenOutcome.Failed, string.Format(Strings.Session_NewDocumentFailed, e.Message));
        }
        var result = await OpenAsync(temp, null, untitledName);
        // Die Engine liest weiter aus der offenen Datei; löschen geht trotzdem (FileShare.Delete).
        try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (result.Outcome == OpenOutcome.Opened) MarkUntitled(untitledName);
        return result;
    }

    private async Task<(IPageSnapshot? Snapshot, string? Error)> CreateImagePagesAsync(IReadOnlyList<string> paths, Func<string, RasterImage> decode)
    {
        SetBusy(true, paths.Count == 1 ? string.Format(Strings.Session_Reading, System.IO.Path.GetFileName(paths[0])) : string.Format(Strings.Session_ReadingImages, paths.Count));
        try
        {
            var snapshot = await Worker.Run(WorkPriority.Edit,
                () => _engine.CreateImagePages(paths.Select(p => ImagePages.Load(p, decode)).ToList()));
            return (snapshot, null);
        }
        catch (PdfException e) { return (null, e.Message); }
        catch (Exception e) { return (null, string.Format(Strings.Session_ImagesFailed, e.Message)); }
        finally { SetBusy(false); }
    }

    /// <summary>
    /// Vergleicht das geöffnete Dokument (in seinem aktuellen Stand) mit einer weiteren Datei. Bei Erfolg gehört
    /// die zurückgegebene <see cref="ComparisonSession"/> dem Aufrufer (Dispose schließt die zweite Datei).
    /// </summary>
    public async Task<(OpenResult Result, ComparisonSession? Comparison)> CompareWithAsync(string path, string? password)
    {
        if (Document is not { } doc) return (new OpenResult(OpenOutcome.Failed, Strings.Session_NoDocument), null);
        var name = System.IO.Path.GetFileName(path);
        SetBusy(true, string.Format(Strings.Session_Comparing, name));
        try
        {
            var (other, result) = await Worker.Run(WorkPriority.Edit, () =>
            {
                var src = _engine.Open(path, password);
                try
                {
                    return (src.Document, PdfComparer.Compare(doc, src.Document));
                }
                catch
                {
                    src.Document.Dispose();
                    throw;
                }
            });
            return (new OpenResult(OpenOutcome.Opened), new ComparisonSession(doc, DisplayName, other, name, result));
        }
        catch (PdfWrongPasswordException) { return (new OpenResult(OpenOutcome.WrongPassword), null); }
        catch (PdfPasswordRequiredException) { return (new OpenResult(OpenOutcome.PasswordRequired), null); }
        catch (PdfException e) { return (new OpenResult(OpenOutcome.Failed, e.Message), null); }
        catch (Exception e) { return (new OpenResult(OpenOutcome.Failed, string.Format(Strings.Session_CompareFailed, name, e.Message)), null); }
        finally { SetBusy(false); }
    }

    /// <summary>
    /// Schreibt die geplanten Teile als neue PDFs. Liefert null bei Erfolg, sonst eine Fehlermeldung
    /// (bereits geschriebene Teile bleiben erhalten und werden in der Meldung genannt).
    /// </summary>
    public async Task<string?> ExportAsync(IReadOnlyList<SplitPart> parts)
    {
        if (Document is not { } doc) return Strings.Session_NoDocument;
        int done = 0;
        try
        {
            foreach (var part in parts)
            {
                SetBusy(true, parts.Count == 1
                    ? string.Format(Strings.Session_Saving, System.IO.Path.GetFileName(part.Path))
                    : string.Format(Strings.Session_SavingFileOf, done + 1, parts.Count));
                try
                {
                    await Worker.Run(WorkPriority.Edit, () => doc.ExportPages(part.Pages, part.Path));
                }
                finally { SetBusy(false); }
                done++;
            }
            return null;
        }
        catch (Exception e)
        {
            var failed = System.IO.Path.GetFileName(parts[done].Path);
            return done > 0
                ? string.Format(Strings.Session_ExportFailedPartial, done, parts.Count, failed, e.Message)
                : string.Format(Strings.Session_ExportFailed, failed, e.Message);
        }
    }

    // ------------------------------------------------------------------ Komprimieren
    /// <summary>
    /// Komprimierte Fassung des aktuellen Stands (mit allen ungespeicherten Änderungen) im Speicher erzeugen.
    /// Das Dokument selbst bleibt unverändert. Wirft bei Fehlern (z. B. verschlüsselte Dokumente).
    /// </summary>
    public async Task<CompressionResult> CompressAsync(CompressionOptions options, IImageCodec codec)
    {
        if (Document is not { } doc) throw new InvalidOperationException(Strings.Session_NoDocument);
        SetBusy(true, string.Format(Strings.Session_Compressing, DisplayName));
        try
        {
            return await Worker.Run(WorkPriority.Edit, () => doc.CreateCompressedCopy(options, codec));
        }
        finally { SetBusy(false); }
    }

    // ------------------------------------------------------------------ Texterkennung
    /// <summary>
    /// Seiten rendern, Text erkennen und unsichtbar darüberlegen (ein Schritt für Rückgängig). Nur Wörter, die noch
    /// nicht als Text an derselben Stelle stehen, kommen dazu – so lassen sich Scans, Text in Bildern und in Pfade
    /// umgewandelte Schrift erfassen, ohne vorhandenen Text zu verdoppeln. Liefert die Anzahl neuer Wörter und Seiten.
    /// <paramref name="cancel"/> bricht vor der nächsten Seite ab (<see cref="OperationCanceledException"/>); dann
    /// wird nichts geändert.
    /// </summary>
    public async Task<(int Words, int Pages)> RecognizeTextAsync(IReadOnlyList<int> pages, ITextRecognizer ocr, double dpi = 300, CancellationToken cancel = default)
    {
        if (Document is not { } doc || !CanEdit) return (0, 0);
        var words = new Dictionary<int, IReadOnlyList<RecognizedWord>>();
        int total = 0;
        IsRecognizing = true;
        StateChanged?.Invoke();
        try
        {
            for (int k = 0; k < pages.Count; k++)
            {
                cancel.ThrowIfCancellationRequested();
                int page = pages[k];
                SetBusy(true, pages.Count == 1 ? Strings.Session_Ocr : string.Format(Strings.Session_OcrPage, k + 1, pages.Count));
                try
                {
                    var info = Pages[page];
                    double scale = Math.Min(dpi / 72, ocr.MaxImageDimension / Math.Max(info.Width, info.Height));
                    var (image, existing) = await Worker.Run(WorkPriority.Edit, () => (doc.Render(page, scale), doc.GetWords(page)));
                    if (doc != Document) return (0, 0);
                    double sx = info.Width / image.Width, sy = info.Height / image.Height;   // Pixel → Punkte (Anzeige)
                    var found = await Task.Run(() => ocr.Recognize(image), cancel);
                    var placed = OcrPlanner.WithoutExisting(
                        found.Select(w => w with { Box = new PdfRect(w.Box.X0 * sx, w.Box.Y0 * sy, w.Box.X1 * sx, w.Box.Y1 * sy) }).ToList(),
                        existing);   // schon vorhandenen Text (z. B. digitale Kopfzeile) nicht doppelt anlegen
                    if (placed.Count == 0) continue;
                    words[page] = placed;
                    total += placed.Count;
                }
                finally { SetBusy(false); }
            }
            cancel.ThrowIfCancellationRequested();
        }
        finally
        {
            IsRecognizing = false;
            StateChanged?.Invoke();
        }
        if (words.Count == 0) return (0, 0);
        // Speichern bleibt während der Erkennung möglich – erst danach den Text einfügen.
        while (IsSaving && doc == Document) await Task.Delay(50, CancellationToken.None);
        if (doc != Document || !CanEdit) return (0, 0);
        await Execute(new RecognizeTextCommand(words));
        return (total, words.Count);
    }

    // ------------------------------------------------------------------ Anmerkungen (lesend)
    /// <summary>Anmerkungen der Seiten <paramref name="first"/>..<paramref name="last"/>; null, wenn sich das Dokument inzwischen geändert hat.</summary>
    public async Task<IReadOnlyList<(int Page, Annotation Annotation)>?> GetAnnotationsAsync(int first, int last, WorkPriority priority = WorkPriority.View)
    {
        if (Document is not { } doc) return null;
        int revision = Revision;
        try
        {
            var list = await Worker.Run(priority, () =>
            {
                var result = new List<(int, Annotation)>();
                for (int p = first; p <= last && p < doc.PageCount; p++)
                    foreach (var a in doc.GetAnnotations(p)) result.Add((p, a));
                return result;
            });
            return doc == Document && revision == Revision ? list : null;
        }
        catch (Exception)
        {
            return doc == Document && revision == Revision ? [] : null;
        }
    }

    // ------------------------------------------------------------------ Export
    /// <summary>Seite für den Export rendern (mit Anmerkungen und Formularfeldern); null ohne Dokument.</summary>
    public async Task<RasterImage?> RenderForExportAsync(int page, double scale)
    {
        if (Document is not { } doc) return null;
        return await Worker.Run(WorkPriority.Edit, () => page < doc.PageCount ? doc.Render(page, scale, highlightFields: false) : null);
    }

    /// <summary>Textzeilen einer Seite mit Schriftgröße und Fettdruck (Lesezeichen aus Überschriften); leer ohne Dokument.</summary>
    public async Task<IReadOnlyList<TextLine>> GetTextLinesAsync(int page)
    {
        if (Document is not { } doc) return [];
        return await Worker.Run(WorkPriority.Edit, () => page < doc.PageCount ? doc.GetTextLines(page) : []);
    }

    /// <summary>Eingebettete Bilder einer Seite für den Export; leer ohne Dokument.</summary>
    public async Task<IReadOnlyList<EmbeddedImage>> GetEmbeddedImagesAsync(int page, int minSide = 16)
    {
        if (Document is not { } doc) return [];
        return await Worker.Run(WorkPriority.Edit, () => page < doc.PageCount ? doc.GetEmbeddedImages(page, minSide) : []);
    }

    // ------------------------------------------------------------------ Dokumenteigenschaften
    /// <summary>Eigenschaften und PDF-Version (z. B. 17); null ohne Dokument.</summary>
    public async Task<(DocumentInfo Info, int PdfVersion)?> GetInfoAsync()
    {
        if (Document is not { } doc) return null;
        return await Worker.Run(WorkPriority.Edit, () => (doc.GetInfo(), doc.PdfVersion));
    }

    // ------------------------------------------------------------------ Zuschneiden
    /// <summary>Welche der Seiten zugeschnitten sind (für „Zuschnitt aufheben“).</summary>
    public async Task<IReadOnlyList<int>> CroppedPagesAsync(IEnumerable<int> pages)
    {
        if (Document is not { } doc) return [];
        var list = pages.ToArray();
        return await Worker.Run(WorkPriority.Edit, () => list.Where(p => p >= 0 && p < doc.PageCount && doc.IsCropped(p)).ToArray());
    }

    // ------------------------------------------------------------------ Links
    /// <summary>Links einer Seite; null, wenn sich das Dokument inzwischen geändert hat.</summary>
    public async Task<IReadOnlyList<PdfLink>?> GetLinksAsync(int page)
    {
        if (Document is not { } doc) return null;
        int revision = Revision;
        try
        {
            var list = await Worker.Run(WorkPriority.View, () => page < doc.PageCount ? doc.GetLinks(page) : []);
            return doc == Document && revision == Revision ? list : null;
        }
        catch (Exception)
        {
            return doc == Document && revision == Revision ? [] : null;
        }
    }

    // ------------------------------------------------------------------ Formulare
    /// <summary>Formularfelder einer Seite; null, wenn sich das Dokument inzwischen geändert hat.</summary>
    public async Task<IReadOnlyList<FormField>?> GetFormFieldsAsync(int page)
    {
        if (Document is not { } doc) return null;
        int revision = Revision;
        try
        {
            var list = await Worker.Run(WorkPriority.View, () => page < doc.PageCount ? doc.GetFormFields(page) : []);
            return doc == Document && revision == Revision ? list : null;
        }
        catch (Exception)
        {
            return doc == Document && revision == Revision ? [] : null;
        }
    }

    /// <summary>
    /// Formular-Ereignis im Worker ausführen. Betroffene Seiten werden neu gerendert.
    /// <paramref name="edits"/>: Das Ereignis verändert (wahrscheinlich) einen Feldinhalt – PDFium meldet Änderungen
    /// an Textfeldern erst beim Verlassen, das Dokument soll aber schon während der Eingabe als geändert gelten.
    /// </summary>
    public async Task<FormResult> FormAsync(Func<IPdfDocument, FormResult> action, bool edits = false)
    {
        if (Document is not { } doc || !CanEdit) return FormResult.None;
        FormResult result;
        try { result = await Worker.Run(WorkPriority.Edit, () => action(doc)); }
        catch (Exception) { return FormResult.None; }
        if (doc != Document) return FormResult.None;
        foreach (var page in result.Repaint) Render.InvalidatePage(page);
        _formFocusPage = result.FocusPage;
        bool dirty = FormDirty || result.Changed || (edits && result.Handled);
        bool focused = result.FocusPage is not null;
        if (dirty != FormDirty || focused != FormFocused)
        {
            FormDirty = dirty;
            FormFocused = focused;
            StateChanged?.Invoke();
        }
        return result;
    }

    // ------------------------------------------------------------------ Drucken
    /// <summary>
    /// Druckfassung aller Seiten im Worker erzeugen; der Aufrufer gibt sie frei. Laufende Feldeingaben werden dabei
    /// übernommen. Die Fassung ist vom Dokument unabhängig und kann aus jedem Thread verwendet werden.
    /// </summary>
    public async Task<IPrintDocument> CreatePrintCopyAsync()
    {
        if (Document is not { } doc) throw new InvalidOperationException(Strings.Session_NoDocument);
        var copy = await Worker.Run(WorkPriority.Edit, () => doc.CreatePrintCopy(Enumerable.Range(0, doc.PageCount).ToArray()));
        if (doc == Document && FormFocused)
        {
            FormFocused = false;
            if (_formFocusPage is { } fp) Render.InvalidatePage(fp);
            _formFocusPage = null;
            StateChanged?.Invoke();
        }
        return copy;
    }

    public async Task<IReadOnlyList<PdfRect>> GetTextRectsAsync(int page, PdfPoint from, PdfPoint to)
    {
        if (Document is not { } doc) return [];
        try { return await Worker.Run(WorkPriority.View, () => doc.GetTextRects(page, from, to)); }
        catch (Exception) { return []; }
    }

    /// <summary>Text zwischen zwei Punkten (Textauswahl); <see cref="TextSpan.Empty"/>, wenn dort keiner ist.</summary>
    public async Task<TextSpan> GetTextAsync(int page, PdfPoint from, PdfPoint to)
    {
        if (Document is not { } doc) return TextSpan.Empty;
        try { return await Worker.Run(WorkPriority.View, () => page < doc.PageCount ? doc.GetText(page, from, to) : TextSpan.Empty); }
        catch (Exception) { return TextSpan.Empty; }
    }

    /// <summary>Alle Fundstellen eines Begriffs im ganzen Dokument (z. B. zum Schwärzen).</summary>
    public async Task<IReadOnlyList<(int Page, IReadOnlyList<PdfRect> Rects)>> SearchAllAsync(string query, SearchOptions options = SearchOptions.None)
    {
        if (Document is not { } doc || string.IsNullOrWhiteSpace(query)) return [];
        return await Worker.Run(WorkPriority.Search, () =>
        {
            var hits = new List<(int, IReadOnlyList<PdfRect>)>();
            for (int p = 0; p < doc.PageCount; p++)
                if (doc.Search(p, query, options) is { Count: > 0 } r) hits.Add((p, r));
            return (IReadOnlyList<(int, IReadOnlyList<PdfRect>)>)hits;
        });
    }

    /// <summary>Gesamter Text einer Seite samt Zeilenrechtecken.</summary>
    public async Task<TextSpan> GetPageTextAsync(int page)
    {
        if (Document is not { } doc) return TextSpan.Empty;
        try { return await Worker.Run(WorkPriority.View, () => page < doc.PageCount ? doc.GetPageText(page) : TextSpan.Empty); }
        catch (Exception) { return TextSpan.Empty; }
    }

    // ------------------------------------------------------------------ Bearbeiten
    // Der Verlauf wird sofort (optimistisch) im UI-Thread angepasst; der Worker arbeitet die Befehle in
    // exakt dieser Reihenfolge ab (FIFO bei gleicher Priorität). Schlägt ein Schritt fehl, wird der
    // Verlauf verworfen, damit er nie vom tatsächlichen Dokumentzustand abweicht.
    public Task Execute(IEditCommand cmd)
    {
        if (!CanEdit) return Task.CompletedTask;
        History.Push(cmd);
        return Apply(cmd, undo: false);
    }

    public Task Undo() => CanEdit && History.PopUndo() is { } cmd ? Apply(cmd, undo: true) : Task.CompletedTask;
    public Task Redo() => CanEdit && History.PopRedo() is { } cmd ? Apply(cmd, undo: false) : Task.CompletedTask;

    private async Task Apply(IEditCommand cmd, bool undo)
    {
        Search.Cancel();
        var doc = Document!;
        StateChanged?.Invoke();
        try
        {
            var (pages, outline) = await Worker.Run(WorkPriority.Edit, () =>
            {
                if (undo) cmd.Undo(doc); else cmd.Do(doc);
                return (doc.GetPageInfos(), doc.GetOutline());
            });
            if (doc == Document)
            {
                UpdatePages(pages, cmd.KeepsPageOrder);
                UpdateOutline(outline);
            }
        }
        catch (Exception e)
        {
            if (doc != Document) return;
            History.Clear(clean: false);
            EditFailed?.Invoke(string.Format(Strings.Session_EditFailed, cmd.Label, e.Message));
            try
            {
                var (pages, outline) = await Worker.Run(WorkPriority.Edit, () => (doc.GetPageInfos(), doc.GetOutline()));
                if (doc == Document)
                {
                    UpdatePages(pages, keepsPageOrder: false); // unklar, was der Befehl noch geändert hat
                    UpdateOutline(outline);
                }
            }
            catch { StateChanged?.Invoke(); }
        }
        finally
        {
            if (doc == Document) Edited?.Invoke();
        }
    }

    // ------------------------------------------------------------------ Ebenen
    public Task<IReadOnlyList<PdfLayer>> GetLayersAsync() =>
        Document is { } doc ? Worker.Run(WorkPriority.View, doc.GetLayers) : Task.FromResult<IReadOnlyList<PdfLayer>>([]);

    /// <summary>
    /// Ebene nur für die Ansicht ein- oder ausblenden: kein Bearbeitungsschritt, das Dokument bleibt unverändert.
    /// Liefert null bei Erfolg, sonst eine Fehlermeldung.
    /// </summary>
    public async Task<string?> SetLayerVisibleAsync(int id, bool visible)
    {
        if (Document is not { } doc) return null;
        try { await Worker.Run(WorkPriority.Edit, () => doc.SetLayerVisible(id, visible)); }
        catch (PdfException e) { return e.Message; }
        if (doc == Document)
        {
            Revision++;
            Render.Reset(Document, Revision, keepPlaceholders: true);
            // Eine laufende Eingabe ist übernommen, steht aber erst im geöffneten Stand: FormDirty bleibt bis zum Speichern.
            FormFocused = false;
            _formFocusPage = null;
            ContentRefreshed?.Invoke();
        }
        return null;
    }

    // ------------------------------------------------------------------ Dateianhänge
    public Task<IReadOnlyList<PdfAttachment>> GetAttachmentsAsync() =>
        Document is { } doc ? Worker.Run(WorkPriority.View, doc.GetAttachments) : Task.FromResult<IReadOnlyList<PdfAttachment>>([]);

    public Task<byte[]> GetAttachmentDataAsync(string name) =>
        Document is { } doc ? Worker.Run(WorkPriority.Edit, () => doc.GetAttachmentData(name)) : Task.FromResult(Array.Empty<byte>());

    private void UpdateOutline(IReadOnlyList<OutlineItem> outline)
    {
        if (OutlineItem.SameTree(outline, Outline)) return;
        Outline = outline;
        OutlineChanged?.Invoke();
    }

    /// <summary>Hat die letzte Änderung nur Inhalt geändert (Seitenzahl, -größen, Drehung und Reihenfolge gleich)?</summary>
    public bool LayoutUnchanged { get; private set; }

    private void UpdatePages(IReadOnlyList<PageInfo> pages, bool keepsPageOrder)
    {
        LayoutUnchanged = keepsPageOrder && pages.Count == Pages.Count &&
            pages.Zip(Pages).All(p => p.First.Width == p.Second.Width && p.First.Height == p.Second.Height && p.First.Rotation == p.Second.Rotation);
        Pages = pages;
        Revision++;
        Render.Reset(Document, Revision, keepPlaceholders: LayoutUnchanged);
        PagesChanged?.Invoke();
        StateChanged?.Invoke();
    }

    // ------------------------------------------------------------------ Speichern
    public static string SavingInProgress => Strings.Session_SavingInProgress;

    private static (DateTime Written, long Length)? Stamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Exists && info.ResolveLinkTarget(returnFinalTarget: true) is FileInfo target) info = target;
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Hat ein anderes Programm die geöffnete Datei seit dem Öffnen bzw. letzten Speichern geändert? Speichern würde diese
    /// Fassung ersetzen. false, wenn es die Datei nicht mehr gibt oder ihr Stand nicht lesbar ist.
    /// </summary>
    public async Task<bool> IsChangedOnDiskAsync()
    {
        if (FilePath is not { } path || _fileStamp is not { } known) return false;
        return await Task.Run(() => Stamp(path)) is { } now && now != known;
    }

    /// <summary>Speichert (optional unter neuem Pfad). Liefert null bei Erfolg, sonst eine Fehlermeldung.</summary>
    /// <remarks>Ein unverändertes signiertes Dokument wird an einen anderen Ort kopiert statt neu geschrieben – so bleibt die Signatur gültig.</remarks>
    public Task<string?> SaveAsync(string? path = null) => SaveCoreAsync(path, KeepsSignature(path) ? new UnchangedCopy() : null);

    private bool KeepsSignature(string? path) => path is not null && IsSigned && !IsDirty && Document is { } doc
        && !string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(doc.Path), StringComparison.OrdinalIgnoreCase);

    /// <summary>Digitale Signaturen prüfen; leer, wenn es keine gibt.</summary>
    public async Task<SignatureReport?> CheckSignaturesAsync(IReadOnlySet<string> trusted)
    {
        if (Document is not { } doc || !IsSigned) return null;
        var set = await Worker.Run(WorkPriority.Edit, doc.ReadSignatures);
        return set is null ? null : await Task.Run(() => SignatureCheck.Run(set, trusted));
    }

    /// <summary>
    /// Mit neuem Passwortschutz speichern (<paramref name="protection"/> null = Schutz entfernen); danach ist die
    /// gespeicherte Datei offen. Liefert null bei Erfolg, sonst eine Fehlermeldung.
    /// </summary>
    public Task<string?> SaveProtectedAsync(string path, PdfProtection? protection) =>
        SaveCoreAsync(path, new ProtectionChange(protection));

    /// <summary>Speichern ohne die gewählten versteckten Daten; danach wird die gespeicherte Datei bearbeitet.</summary>
    public Task<string?> SaveSanitizedAsync(string path, HiddenData remove) =>
        SaveCoreAsync(path, new SanitizeChange(remove));

    /// <summary>Versteckte Daten im aktuellen Stand zählen; null bei verschlüsselten Dokumenten.</summary>
    /// <summary>Beschriftung je Seite (null = keine eigenen Seitennummern).</summary>
    public Task<IReadOnlyList<string>?> GetPageLabelsAsync() =>
        Document is { } doc ? Worker.Run(WorkPriority.Edit, doc.GetPageLabels) : Task.FromResult<IReadOnlyList<string>?>(null);

    public Task<IReadOnlyList<PageLabelRange>> GetPageLabelRangesAsync() =>
        Document is { } doc ? Worker.Run(WorkPriority.Edit, doc.GetPageLabelRanges) : Task.FromResult<IReadOnlyList<PageLabelRange>>([]);

    public Task<HiddenDataReport?> InspectHiddenDataAsync() =>
        Document is { IsEncrypted: false } doc ? Worker.Run<HiddenDataReport?>(WorkPriority.Edit, doc.InspectHiddenData) : Task.FromResult<HiddenDataReport?>(null);

    /// <summary>Speichern, nach dem die Datei neu geöffnet wird (Schutz geändert bzw. Daten entfernt).</summary>
    private abstract record SaveChange;
    private sealed record UnchangedCopy : SaveChange;
    private sealed record ProtectionChange(PdfProtection? Protection) : SaveChange;
    private sealed record SanitizeChange(HiddenData Remove) : SaveChange;

    /// <summary>Darf der Schutz geändert werden, und was erlaubt er gerade?</summary>
    public Task<(bool FullAccess, PdfPermissions Permissions)> GetProtectionAsync() =>
        Document is { } doc ? Worker.Run(WorkPriority.Edit, () => (doc.HasFullAccess, doc.Permissions))
            : Task.FromResult((false, PdfPermissions.All));

    /// <summary>Berechtigungspasswort prüfen; true = Schutz darf geändert werden.</summary>
    public Task<bool> UnlockAsync(string ownerPassword) =>
        Document is { } doc ? Worker.Run(WorkPriority.Edit, () => doc.UnlockWithOwnerPassword(ownerPassword)) : Task.FromResult(false);

    /// <summary>Alle Kommentare (Anmerkungen) des Dokuments für die Zusammenfassung.</summary>
    public Task<IReadOnlyList<CommentEntry>> CollectCommentsAsync() =>
        Document is { } doc ? Worker.Run(WorkPriority.Edit, () => CommentSummary.Collect(doc)) : Task.FromResult<IReadOnlyList<CommentEntry>>([]);

    /// <summary>Zusammenfassung schreiben – „.txt“ als UTF-8-Text, sonst als PDF (A4).</summary>
    public Task WriteCommentSummaryAsync(string path, IReadOnlyList<CommentEntry> entries, DateTimeOffset created)
    {
        if (Document is not { } doc) return Task.CompletedTask;
        var name = DisplayName;
        return Worker.Run(WorkPriority.Edit, () =>
        {
            if (path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            {
                var temp = path + ".vellura-tmp";
                File.WriteAllText(temp, CommentSummary.ToText(name, entries, created), new System.Text.UTF8Encoding(true));
                File.Move(temp, path, overwrite: true);
            }
            else
            {
                const double w = 595.28, h = 841.89;
                _engine.WriteTextDocument(path, w, h, CommentSummary.ToPages(name, entries, created, w, h, doc.MeasureText));
            }
            return true;
        });
    }

    private async Task<string?> SaveCoreAsync(string? path, SaveChange? change)
    {
        if (Document is not { } doc) return Strings.Session_NoDocument;
        if (IsSaving) return SavingInProgress;
        if (path is null && IsUntitled) return Strings.Session_UseSaveAs;
        var target = path ?? doc.Path;
        IsSaving = true;
        SetBusy(true, string.Format(Strings.Session_Saving, System.IO.Path.GetFileName(target)));
        StateChanged?.Invoke();
        try
        {
            var (encrypted, stamp) = await Worker.Run(WorkPriority.Edit, () =>
            {
                switch (change)
                {
                    case ProtectionChange p: doc.SaveWithProtection(target, p.Protection); break;
                    case UnchangedCopy: doc.SaveUnchanged(target); break;
                    case SanitizeChange s: doc.SaveSanitized(target, s.Remove); break;
                    default: doc.Save(target); break;
                }
                return (doc.IsEncrypted, Stamp(target));
            });
            if (doc == Document)
            {
                _fileStamp = stamp;
                if (change is not UnchangedCopy) IsSigned = false; // die Datei wurde neu geschrieben, eine Signatur gilt nicht mehr
                if (change is not null and not UnchangedCopy)
                {
                    // Die Datei wurde neu geöffnet: Seiten neu zeichnen, Schutzstatus übernehmen.
                    IsEncrypted = encrypted;
                    Revision++;
                    Render.Reset(Document, Revision, keepPlaceholders: true);
                    PagesChanged?.Invoke();
                }
                // Entfernte Kommentare usw. lassen sich nicht zurückholen – ältere Schritte passen nicht mehr zur Datei.
                if (change is SanitizeChange) History.Clear();
                History.MarkClean();
                IsUntitled = false;
                FormDirty = FormFocused = false; // Speichern übernimmt die laufende Feldeingabe
                if (_formFocusPage is { } fp) Render.InvalidatePage(fp); // Schreibmarke entfernen
                _formFocusPage = null;
            }
            return null;
        }
        catch (Exception e)
        {
            return e.Message;
        }
        finally
        {
            IsSaving = false;
            SetBusy(false);
            StateChanged?.Invoke();
        }
    }

    public void Dispose()
    {
        CloseCurrent();
        Worker.Dispose();
        Disposed?.Invoke();
    }
}
