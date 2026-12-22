using System.Runtime.InteropServices;
using System.Text;

namespace VelluraPdf.Engine.Pdfium;

public sealed partial class PdfiumEngine : IPdfEngine
{
    public string Name => "PDFium";

    public PdfOpenResult Open(string path, string? password = null)
    {
        var fullPath = System.IO.Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new PdfOpenException(string.Format(Strings.Pdf_FileNotFound, fullPath));

        FileStream stream;
        try
        {
            // FileShare.Delete: Die Quelle kann beim Speichern ersetzt werden, obwohl sie geöffnet ist.
            stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.RandomAccess);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new PdfOpenException(string.Format(Strings.Pdf_FileCannotRead, e.Message), e);
        }
        if (stream.Length == 0)
        {
            stream.Dispose();
            throw new PdfOpenException(Strings.Pdf_FileEmpty);
        }
        if (stream.Length > StreamSource.MaxLength)
        {
            var size = stream.Length;
            stream.Dispose();
            throw new PdfOpenException(StreamSource.TooLarge(size));
        }

        Pdfium.EnsureInitialized();
        PdfiumDocument? doc = null;
        lock (Pdfium.Sync)
        {
            var source = new StreamSource(stream);
            nint handle = PdfiumDocument.LoadFrom(source, password, out int error);
            if (handle == 0)
            {
                source.Dispose();
                throw error switch
                {
                    Native.FPDF_ERR_PASSWORD when password is null => new PdfPasswordRequiredException(fullPath),
                    Native.FPDF_ERR_PASSWORD => new PdfWrongPasswordException(fullPath),
                    Native.FPDF_ERR_SECURITY => new PdfOpenException(Strings.Pdf_UnsupportedEncryption),
                    Native.FPDF_ERR_FILE => new PdfOpenException(Strings.Pdf_FileReadFailed),
                    _ => new PdfOpenException(Strings.Pdf_InvalidPdf),
                };
            }
            try
            {
                doc = new PdfiumDocument(handle, source, fullPath, password);
                if (doc.PageCount == 0) throw new PdfOpenException(Strings.Pdf_NoPages);
                var pages = doc.GetPageInfos();
                var outline = doc.GetOutline();
                return new PdfOpenResult(doc, pages, outline, []);
            }
            catch (PdfException)
            {
                doc?.Dispose();
                throw;
            }
            catch (Exception e)
            {
                doc?.Dispose();
                throw new PdfOpenException(string.Format(Strings.Pdf_PageTreeDamaged, e.Message), e);
            }
        }
    }
}

internal sealed unsafe partial class PdfiumDocument : IPdfDocument
{
    private nint _doc;
    private StreamSource? _source;
    private byte[]? _password; // nur im Speicher, für das Wiederöffnen nach dem Speichern
    private string? _backingTemp; // falls Ersetzen beim Speichern scheiterte
    private bool _ownerUnlocked;  // Berechtigungspasswort nachträglich bestätigt oder Schutz selbst angelegt
    private bool _redacted;       // geschwärzt -> beim Speichern verwaiste Objekte entfernen
    private readonly HashSet<string> _clearedFields = []; // geschwärzte Felder -> beim Speichern im ganzen Feldbaum leeren

    public string Path { get; private set; }

    internal PdfiumDocument(nint doc, StreamSource source, string path, string? password)
    {
        _doc = doc;
        _source = source;
        Path = path;
        _password = password is null ? null : Encoding.UTF8.GetBytes(password + "\0");
        InitForm();
    }

    internal static nint LoadFrom(StreamSource source, string? password, out int error)
    {
        byte[]? pw = password is null ? null : Encoding.UTF8.GetBytes(password + "\0");
        return LoadFrom(source, pw, out error);
    }

    private static nint LoadFrom(StreamSource source, byte[]? password, out int error)
    {
        fixed (byte* pw = password)
        {
            var handle = Native.FPDF_LoadCustomDocument(source.Access, pw);
            error = handle == 0 ? Pdfium.LastError() : 0;
            return handle;
        }
    }

    private nint Doc => _doc != 0 ? _doc : throw new ObjectDisposedException(nameof(PdfiumDocument));

    public int PageCount
    {
        get { lock (Pdfium.Sync) return Native.FPDF_GetPageCount(Doc); }
    }

    public bool IsEncrypted
    {
        get { lock (Pdfium.Sync) return Native.FPDF_GetSecurityHandlerRevision(Doc) != -1; }
    }

    public bool IsSigned
    {
        get
        {
            lock (Pdfium.Sync)
            {
                // Gezählt werden auch leere Unterschriftfelder; signiert ist nur, was einen Signaturinhalt hat.
                for (int i = 0, n = Native.FPDF_GetSignatureCount(Doc); i < n; i++)
                    if (Native.FPDF_GetSignatureObject(Doc, i) is var signature and not 0
                        && Native.FPDFSignatureObj_GetContents(signature, null, new CULong(0)).Value > 0) return true;
                return NestedSignatures().Count > 0;
            }
        }
    }

    public PdfPermissions Permissions
    {
        get
        {
            lock (Pdfium.Sync)
            {
                if (Native.FPDF_GetSecurityHandlerRevision(Doc) == -1) return PdfPermissions.All;
                return ToPermissions((uint)Native.FPDF_GetDocUserPermissions(Doc).Value);
            }
        }
    }

    /// <summary>/P-Bits (1-basiert): 3 Drucken, 4 Ändern, 5 Kopieren.</summary>
    private static PdfPermissions ToPermissions(uint p) =>
        ((p & (1 << 2)) != 0 ? PdfPermissions.Print : 0)
        | ((p & (1 << 4)) != 0 ? PdfPermissions.Copy : 0)
        | ((p & (1 << 3)) != 0 ? PdfPermissions.Modify : 0);

    /// <summary>Rechte, mit denen das Dokument geöffnet ist: mit dem Berechtigungspasswort alle.</summary>
    private static bool OpenedAsOwner(nint doc) =>
        ToPermissions((uint)Native.FPDF_GetDocPermissions(doc).Value) == PdfPermissions.All;

    public bool HasFullAccess
    {
        get
        {
            lock (Pdfium.Sync)
                return _ownerUnlocked || Native.FPDF_GetSecurityHandlerRevision(Doc) == -1
                    || OpenedAsOwner(Doc) || Permissions == PdfPermissions.All;
        }
    }

    public bool UnlockWithOwnerPassword(string password)
    {
        lock (Pdfium.Sync)
        {
            if (HasFullAccess) return true;
            // Die geöffnete Datei ein zweites Mal mit diesem Passwort laden: volle Rechte nur mit dem Berechtigungspasswort.
            var file = _backingTemp ?? Path;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.RandomAccess);
            using var source = new StreamSource(stream);
            var handle = LoadFrom(source, password, out _);
            if (handle == 0) return false;
            try
            {
                _ownerUnlocked = OpenedAsOwner(handle);
                return _ownerUnlocked;
            }
            finally
            {
                Native.FPDF_CloseDocument(handle);
            }
        }
    }

    // ------------------------------------------------------------------ Lesen
    private nint LoadPage(int index)
    {
        var page = Native.FPDF_LoadPage(Doc, index);
        if (page == 0) throw new PdfException(string.Format(Strings.Pdf_PageDamaged, index + 1));
        return page;
    }

    public IReadOnlyList<PageInfo> GetPageInfos()
    {
        lock (Pdfium.Sync)
        {
            int n = Native.FPDF_GetPageCount(Doc);
            var list = new PageInfo[n];
            for (int i = 0; i < n; i++)
            {
                var page = Native.FPDF_LoadPage(Doc, i);
                if (page == 0)
                {
                    list[i] = new PageInfo(i, 595, 842, 0); // defekte Seite: A4-Platzhalter
                    continue;
                }
                list[i] = new PageInfo(i, Native.FPDF_GetPageWidthF(page), Native.FPDF_GetPageHeightF(page), Native.FPDFPage_GetRotation(page) * 90);
                Native.FPDF_ClosePage(page);
            }
            return list;
        }
    }

    public RasterImage Render(int pageIndex, double scale, long maxPixels = 32_000_000, bool highlightFields = true)
    {
        lock (Pdfium.Sync)
        {
            var page = AcquirePage(pageIndex, out bool owned);
            try
            {
                double w = Native.FPDF_GetPageWidthF(page), h = Native.FPDF_GetPageHeightF(page);
                if (w * scale * h * scale > maxPixels) scale = Math.Sqrt(maxPixels / Math.Max(w * h, 1));
                int pw = Math.Max(1, (int)Math.Round(w * scale)), ph = Math.Max(1, (int)Math.Round(h * scale));
                int stride = pw * 4;
                var pixels = GC.AllocateUninitializedArray<byte>(stride * ph);
                fixed (byte* buffer = pixels)
                {
                    // Direkt in das verwaltete Array rendern -> keine zusätzliche Kopie.
                    var bmp = Native.FPDFBitmap_CreateEx(pw, ph, Native.FPDFBitmap_BGRA, buffer, stride);
                    if (bmp == 0) throw new PdfException(Strings.Pdf_RenderOutOfMemory);
                    try
                    {
                        Native.FPDFBitmap_FillRect(bmp, 0, 0, pw, ph, 0xFFFFFFFF);
                        Native.FPDF_RenderPageBitmap(bmp, page, 0, 0, pw, ph, 0, Native.FPDF_ANNOT);
                        DrawForm(bmp, page, 0, 0, pw, ph, highlightFields);
                    }
                    finally
                    {
                        Native.FPDFBitmap_Destroy(bmp);
                    }
                }
                return new RasterImage(pw, ph, stride, pixels, scale);
            }
            finally
            {
                ReturnPage(page, owned);
            }
        }
    }

    public RasterImage RenderRegion(int pageIndex, double scale, int x, int y, int width, int height)
    {
        lock (Pdfium.Sync)
        {
            var page = AcquirePage(pageIndex, out bool owned);
            try
            {
                long fw = (long)Math.Round(Native.FPDF_GetPageWidthF(page) * scale), fh = (long)Math.Round(Native.FPDF_GetPageHeightF(page) * scale);
                if (fw > int.MaxValue / 2 || fh > int.MaxValue / 2) throw new PdfException(Strings.Pdf_ZoomTooHigh);
                // Ausschnitt auf die Seite begrenzen
                width = (int)Math.Min(width, fw - x);
                height = (int)Math.Min(height, fh - y);
                if (x < 0 || y < 0 || width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(x), "Ausschnitt liegt außerhalb der Seite.");
                int stride = width * 4;
                var pixels = GC.AllocateUninitializedArray<byte>(stride * height);
                fixed (byte* buffer = pixels)
                {
                    var bmp = Native.FPDFBitmap_CreateEx(width, height, Native.FPDFBitmap_BGRA, buffer, stride);
                    if (bmp == 0) throw new PdfException(Strings.Pdf_RenderOutOfMemory);
                    try
                    {
                        Native.FPDFBitmap_FillRect(bmp, 0, 0, width, height, 0xFFFFFFFF);
                        // Ganze Seite virtuell in voller Größe, verschoben um den Ausschnitt -> PDFium zeichnet nur den sichtbaren Teil.
                        Native.FPDF_RenderPageBitmap(bmp, page, -x, -y, (int)fw, (int)fh, 0, Native.FPDF_ANNOT);
                        DrawForm(bmp, page, -x, -y, (int)fw, (int)fh);
                    }
                    finally
                    {
                        Native.FPDFBitmap_Destroy(bmp);
                    }
                }
                return new RasterImage(width, height, stride, pixels, scale);
            }
            finally
            {
                ReturnPage(page, owned);
            }
        }
    }

    public IPrintDocument CreatePrintCopy(IReadOnlyList<int> pages)
    {
        lock (Pdfium.Sync)
        {
            ReleaseFormPage(); // laufende Feldeingabe übernehmen
            var keep = CheckIndices(pages);
            using var ms = new MemoryStream();
            PdfStreamWriter.Save(Doc, ms, Native.FPDF_REMOVE_SECURITY);
            return PdfiumPrintCopy.Load(ms.ToArray(), keep);
        }
    }

    public IReadOnlyList<PdfRect> Search(int pageIndex, string query, SearchOptions options = SearchOptions.None)
    {
        if (string.IsNullOrEmpty(query)) return [];
        lock (Pdfium.Sync)
        {
            var page = LoadPage(pageIndex);
            var text = Native.FPDFText_LoadPage(page);
            var result = new List<PdfRect>();
            try
            {
                if (text == 0) return result;
                // Seitenkoordinaten (y nach oben, ungedreht) -> Anzeige-Koordinaten über FPDF_PageToDevice.
                // Auflösung x100, weil die Funktion auf ganze Pixel rundet.
                double w = Native.FPDF_GetPageWidthF(page), h = Native.FPDF_GetPageHeightF(page);
                int sx = (int)Math.Round(w * 100), sy = (int)Math.Round(h * 100);
                fixed (char* q = query)
                {
                    var find = Native.FPDFText_FindStart(text, q, new CULong((uint)(options & (SearchOptions.MatchCase | SearchOptions.WholeWord))), 0);
                    if (find == 0) return result;
                    try
                    {
                        while (Native.FPDFText_FindNext(find) != 0)
                        {
                            int start = Native.FPDFText_GetSchResultIndex(find), count = Native.FPDFText_GetSchCount(find);
                            int rects = Native.FPDFText_CountRects(text, start, count);
                            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                            for (int i = 0; i < rects; i++)
                            {
                                double l, t, r, b;
                                if (Native.FPDFText_GetRect(text, i, &l, &t, &r, &b) == 0) continue;
                                int x1, y1, x2, y2;
                                Native.FPDF_PageToDevice(page, 0, 0, sx, sy, 0, l, t, &x1, &y1);
                                Native.FPDF_PageToDevice(page, 0, 0, sx, sy, 0, r, b, &x2, &y2);
                                minX = Math.Min(minX, Math.Min(x1, x2)); maxX = Math.Max(maxX, Math.Max(x1, x2));
                                minY = Math.Min(minY, Math.Min(y1, y2)); maxY = Math.Max(maxY, Math.Max(y1, y2));
                            }
                            if (rects > 0 && minX <= maxX)
                                result.Add(new PdfRect(minX / 100, minY / 100, maxX / 100, maxY / 100));
                        }
                    }
                    finally
                    {
                        Native.FPDFText_FindClose(find);
                    }
                }
                return result;
            }
            finally
            {
                if (text != 0) Native.FPDFText_ClosePage(text);
                Native.FPDF_ClosePage(page);
            }
        }
    }

    // ------------------------------------------------------------------ Seitenoperationen
    private int[] CheckIndices(IReadOnlyList<int> indices)
    {
        int n = Native.FPDF_GetPageCount(Doc);
        var idx = indices.Distinct().Order().ToArray();
        if (idx.Length == 0 || idx[0] < 0 || idx[^1] >= n)
            throw new PdfEditException(string.Format(Strings.Pdf_InvalidPageSelection, string.Join(", ", indices)));
        return idx;
    }

    public void RotatePages(IReadOnlyList<int> indices, int delta)
    {
        if (delta % 90 != 0) throw new PdfEditException(Strings.Pdf_RotateStep);
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            foreach (var i in CheckIndices(indices))
            {
                var page = LoadPage(i);
                int quarter = ((Native.FPDFPage_GetRotation(page) + delta / 90) % 4 + 4) % 4;
                Native.FPDFPage_SetRotation(page, quarter);
                Native.FPDF_ClosePage(page);
            }
        }
    }

    public IPageSnapshot SnapshotPages(IReadOnlyList<int> indices)
    {
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            var idx = CheckIndices(indices);
            var tmp = Native.FPDF_CreateNewDocument();
            try
            {
                fixed (int* p = idx)
                {
                    if (Native.FPDF_ImportPagesByIndex(tmp, Doc, p, new CULong((nuint)idx.Length), 0) == 0)
                        throw new PdfEditException(Strings.Pdf_CopyPagesFailed);
                }
                CarryLinks(tmp, idx); // Ziele als Seiten der Kopie; echte Ziele schreibt erst das Speichern
                using var ms = new MemoryStream();
                PdfStreamWriter.Save(tmp, ms);
                var data = ms.ToArray();
                if (_layerOverrides.Count > 0) data = PdfLayers.RestoreUsage(data);
                var plain = new Lazy<byte[]>(PlainBytes);
                data = PdfSnapshotFields.Detach(data, () => plain.Value, () => new PdfEditException(Strings.Pdf_CopyPagesFailed));
                if (PdfiumSnapshot.HasWidgets(data)) data = PdfFormAdopter.Prepare(data, idx.Length, plain.Value);
                return new PdfiumSnapshot(data, idx.Length);
            }
            finally
            {
                Native.FPDF_CloseDocument(tmp);
            }
        }
    }

    public void InsertFromSnapshot(IPageSnapshot snapshot, int snapshotIndex, int at)
    {
        if (snapshot is not PdfiumSnapshot snap) throw new ArgumentException("Fremder Snapshot", nameof(snapshot));
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            fixed (byte* data = snap.Data)
            {
                var src = Native.FPDF_LoadMemDocument64(data, (nuint)snap.Data.Length, null);
                if (src == 0) throw new PdfEditException(Strings.Pdf_SnapshotDamaged);
                try
                {
                    int i = snapshotIndex;
                    if (Native.FPDF_ImportPagesByIndex(Doc, src, &i, new CULong(1), at) == 0)
                        throw new PdfEditException(Strings.Pdf_RestorePageFailed);
                    RemapOutline(p => p >= at ? p + 1 : p, at, 1);
                    PlaceInsertedLinks(at, 1, null); // einzelne Seite: Ziele setzt RestoreLinkTargets
                }
                finally
                {
                    Native.FPDF_CloseDocument(src);
                }
            }
        }
    }

    public object? InsertSnapshotForUndo(IPageSnapshot snapshot, int at)
    {
        if (snapshot is not PdfiumSnapshot snap) throw new ArgumentException("Fremder Snapshot", nameof(snapshot));
        lock (Pdfium.Sync)
        {
            int count = Native.FPDF_GetPageCount(Doc);
            at = Math.Clamp(at, 0, count);
            // Verschlüsselte Dateien lassen sich nicht umschreiben: Dort bleiben neue Felder ohne Eintrag im Formular.
            if (!snap.HasFields || IsEncrypted)
            {
                InsertSnapshot(snapshot, at);
                return null;
            }
            var pages = Enumerable.Range(0, at).Concat(Enumerable.Repeat(-1, snap.PageCount)).Concat(Enumerable.Range(at, count - at)).ToArray();
            return WithFileState(() =>
            {
                InsertSnapshot(snapshot, at);
                RewriteAndReopen(bytes => PdfFormAdopter.Adopt(bytes, count + snap.PageCount, snap.Data));
            }, pages);
        }
    }

    /// <summary>Seiten einfügen, ohne ihre Formularfelder einzutragen.</summary>
    private void InsertSnapshot(IPageSnapshot snapshot, int at)
    {
        if (snapshot is not PdfiumSnapshot snap) throw new ArgumentException("Fremder Snapshot", nameof(snapshot));
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            at = Math.Clamp(at, 0, Native.FPDF_GetPageCount(Doc));
            fixed (byte* data = snap.Data)
            {
                var src = Native.FPDF_LoadMemDocument64(data, (nuint)snap.Data.Length, null);
                if (src == 0) throw new PdfEditException(Strings.Pdf_InsertSourceDamaged);
                try
                {
                    // indices = null -> alle Seiten der Quelle
                    int before = Native.FPDF_GetPageCount(Doc);
                    if (Native.FPDF_ImportPagesByIndex(Doc, src, null, new CULong(0), at) == 0)
                        throw new PdfEditException(Strings.Pdf_InsertPagesFailed);
                    int added = Native.FPDF_GetPageCount(Doc) - before;
                    RemapOutline(p => p >= at ? p + added : p, at, added);
                    PlaceInsertedLinks(at, added, at);
                }
                finally
                {
                    Native.FPDF_CloseDocument(src);
                }
            }
        }
    }

    public void InsertBlankPage(int at, double width, double height)
    {
        if (width < 3 || height < 3 || width > 14400 || height > 14400) throw new ArgumentOutOfRangeException(nameof(width));
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            at = Math.Clamp(at, 0, Native.FPDF_GetPageCount(Doc));
            var page = Native.FPDFPage_New(Doc, at, width, height);
            if (page == 0) throw new PdfEditException(Strings.Pdf_InsertPagesFailed);
            Native.FPDF_ClosePage(page);
            RemapOutline(p => p >= at ? p + 1 : p);
        }
    }

    public void ExportPages(IReadOnlyList<int> indices, string path)
    {
        var target = System.IO.Path.GetFullPath(path);
        if (IsSameFile(target, Path))
            throw new PdfSaveException(Strings.Pdf_ExportTargetIsSource);
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            int n = Native.FPDF_GetPageCount(Doc);
            var order = indices.ToArray();
            if (order.Length == 0 || order.Any(i => i < 0 || i >= n))
                throw new PdfEditException(Strings.Pdf_InvalidExportSelection);
            var newDoc = Native.FPDF_CreateNewDocument();
            try
            {
                fixed (int* p = order)
                {
                    if (Native.FPDF_ImportPagesByIndex(newDoc, Doc, p, new CULong((nuint)order.Length), 0) == 0)
                        throw new PdfEditException(Strings.Pdf_ExportCopyFailed);
                }
                bool links = CarryLinks(newDoc, order), layers = _layerOverrides.Count > 0;
                var temp = WriteTemp(newDoc, target, bytes =>
                {
                    if (links) bytes = PdfLinkWriter.Apply(bytes, order.Length);
                    if (layers) bytes = PdfLayers.RestoreUsage(bytes);
                    return PdfiumSnapshot.HasWidgets(bytes) ? WithFields(bytes, order.Length) : bytes;
                });
                MoveIntoPlace(temp, target);
            }
            finally
            {
                Native.FPDF_CloseDocument(newDoc);
            }
        }
    }

    /// <summary>Formularfelder exportierter Seiten in deren eigenes Formular eintragen, damit sie ausfüllbar bleiben.</summary>
    private byte[] WithFields(byte[] exported, int pageCount)
    {
        var source = PlainBytes();
        try
        {
            var detached = PdfSnapshotFields.Detach(exported, () => source, () => new PdfEditException(Strings.Pdf_ExportCopyFailed), PdfFormAdopter.LevelSeparator);
            return PdfFormAdopter.Adopt(detached, pageCount, source);
        }
        catch (PdfEditException) { return exported; } // Felder nicht lesbar: Die Seiten selbst sind trotzdem in Ordnung
    }

    /// <summary>Aktueller Stand des Dokuments ohne Verschlüsselung; PDFium behält die Objektnummern bei.</summary>
    private byte[] PlainBytes()
    {
        using var ms = new MemoryStream();
        PdfStreamWriter.Save(Doc, ms, Native.FPDF_REMOVE_SECURITY);
        return ms.ToArray();
    }

    private static bool IsSameFile(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>
    /// Dokument vollständig in eine Temp-Datei neben dem Ziel schreiben, ohne Ziel in eine private im Temp-Ordner. Gibt es
    /// das Ziel schon, kann auch die Temp-Datei nur der Benutzer lesen – seine Rechte bekommt sie erst beim Ersetzen.
    /// </summary>
    internal static string WriteTemp(nint doc, string? target, Func<byte[], byte[]>? transform = null, uint flags = Native.FPDF_NO_INCREMENTAL)
    {
        var real = target is null ? null : RealPath(target);
        var temp = real is null ? PrivateTemp.NewPath()
            : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(real) ?? ".", $".vellura-{Guid.NewGuid():N}.pdf.tmp"); // gleiches Laufwerk wie das eigentliche Ziel
        try
        {
            using var fs = real is null || File.Exists(real) ? PrivateTemp.Create(temp) : new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            if (transform is not null)
            {
                // z. B. nach dem Schwärzen: verwaiste Objekte (alte Inhalte) dürfen nicht mit in die Datei.
                using var ms = new MemoryStream();
                lock (Pdfium.Sync)
                {
                    PdfStreamWriter.Save(doc, ms, flags);
                    fs.Write(transform(ms.ToArray()));
                }
            }
            else
            {
                lock (Pdfium.Sync) PdfStreamWriter.Save(doc, fs, flags);
            }
            fs.Flush(flushToDisk: true);
            return temp;
        }
        catch (Exception e)
        {
            TryDelete(temp);
            if (e is PdfSaveException or PdfEditException) throw; // z. B. Formularfeld-Name vergeben
            throw new PdfSaveException(string.Format(Strings.Pdf_WriteFailed, e.Message), e);
        }
    }

    /// <summary>Ziel eines symbolischen Links (sonst der Pfad selbst): Gespeichert wird in die verlinkte Datei, der Link bleibt.</summary>
    private static string RealPath(string path)
    {
        try { return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return path; }
    }

    /// <summary>Geschriebene Temp-Datei an die Stelle der Datei setzen; unter Linux/macOS mit deren Zugriffsrechten.</summary>
    private static void ReplaceFile(string temp, string target)
    {
        target = RealPath(target);
        if (!OperatingSystem.IsWindows() && File.Exists(target)) File.SetUnixFileMode(temp, File.GetUnixFileMode(target));
        File.Move(temp, target, overwrite: true);
    }

    internal static void MoveIntoPlace(string temp, string target)
    {
        try
        {
            ReplaceFile(temp, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            throw new PdfSaveException(ReplaceError(e), e);
        }
    }

    public void DeletePages(IReadOnlyList<int> indices)
    {
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            var idx = CheckIndices(indices);
            if (idx.Length >= Native.FPDF_GetPageCount(Doc))
                throw new PdfEditException(Strings.Pdf_KeepOnePage);
            for (int k = idx.Length - 1; k >= 0; k--) Native.FPDFPage_Delete(Doc, idx[k]);
            var deleted = idx.ToHashSet();
            RemapOutline(i => deleted.Contains(i) ? -1 : i - idx.Count(d => d < i));
        }
    }

    public void MovePage(int source, int target)
    {
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            int n = Native.FPDF_GetPageCount(Doc);
            if (source < 0 || source >= n || target < 0 || target >= n) throw new PdfEditException(Strings.Pdf_InvalidPagePosition);
            if (source == target) return;
            if (Native.FPDF_MovePages(Doc, &source, new CULong(1), target) == 0)
                throw new PdfEditException(Strings.Pdf_MovePageFailed);
            int s = source, t = target;
            RemapOutline(i => i == s ? t : s < t ? (i > s && i <= t ? i - 1 : i) : (i >= t && i < s ? i + 1 : i));
        }
    }

    // ------------------------------------------------------------------ Speichern
    public void Save(string path)
    {
        var target = System.IO.Path.GetFullPath(path);
        lock (Pdfium.Sync)
        {
            ReleaseFormPage(); // laufende Feldeingabe übernehmen
            // Geänderte Lesezeichen schreibt PdfOutlineWriter; nach dem Schwärzen bereinigt PdfGarbage die Datei
            // zuletzt (Tag-Struktur, XFA, Vorschaubilder, verwaiste Objekte).
            var temp = WriteTemp(Doc, target, SaveTransform());
            if (!IsSameFile(target, Path))
            {
                MoveIntoPlace(temp, target);
                Path = target;
                return;
            }

            // Quelle überschreiben: Die Temp-Datei enthält alle Änderungen. Dokument schließen,
            // ersetzen und neu öffnen – schlägt das Ersetzen fehl, arbeiten wir mit der Temp-Datei weiter.
            CloseHandles(deleteBackingTemp: false);
            _clearedFields.Clear(); // ab hier wird nur noch die bereinigte Datei geöffnet
            var oldBacking = _backingTemp;
            try
            {
                ReplaceFile(temp, target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Reopen(temp);
                _backingTemp = temp;
                if (oldBacking != null) TryDelete(oldBacking);
                throw new PdfSaveException(ReplaceError(e), e);
            }
            try
            {
                ReopenAfterSave(target);
            }
            finally
            {
                if (oldBacking != null && oldBacking != _backingTemp) TryDelete(oldBacking);
            }
        }
    }

    /// <summary>Änderungen, die PDFium nicht selbst schreibt (Lesezeichen, Eigenschaften, Bereinigung nach dem Schwärzen).</summary>
    private Func<byte[], byte[]>? SaveTransform()
    {
        var outline = _outline;
        var info = _info;
        int pageCount = Native.FPDF_GetPageCount(Doc);
        bool redacted = _redacted;
        bool links = _pendingLinks;
        var labels = _pageLabels;
        var clearedFields = _clearedFields.ToHashSet();
        // In verschlüsselten Dateien sind auch die Feldnamen verschlüsselt: Felder in einer unverschlüsselten Fassung suchen.
        PdfGarbage.FieldTargets? targets = null;
        if (redacted && clearedFields.Count > 0 && IsEncrypted)
        {
            targets = PdfGarbage.FindFields(PlainBytes(), clearedFields);
        }
        bool layers = _layerOverrides.Count > 0;
        bool signed = IsSigned; // die Datei wird neu geschrieben: vorhandene Signaturen gelten danach nicht mehr
        return !signed && outline is null && info is null && !redacted && !links && labels is null && !layers ? null : bytes =>
        {
            if (signed) bytes = PdfSignatureRemover.Apply(bytes);
            if (layers) bytes = RestoreLayerDefault(bytes); // Ebenen: in die Datei kommt die ursprüngliche Sichtbarkeit
            if (labels is not null) bytes = PdfPageLabelWriter.Apply(bytes, labels);
            if (outline is not null) bytes = PdfOutlineWriter.Apply(bytes, outline, pageCount);
            if (info is not null) bytes = PdfInfoWriter.Apply(bytes, info);
            if (links) bytes = PdfLinkWriter.Apply(bytes, pageCount);
            return redacted ? PdfGarbage.Collect(bytes, clearedFields, targets) : bytes;
        };
    }

    public void SaveWithProtection(string path, PdfProtection? protection)
    {
        var target = System.IO.Path.GetFullPath(path);
        if (protection is not null)
        {
            PdfEncryptor.Password(protection.OpenPassword ?? ""); // zu lang -> ArgumentException, bevor etwas geschrieben wird
            PdfEncryptor.Password(protection.OwnerPassword ?? "");
        }
        lock (Pdfium.Sync)
        {
            // Einschränkungen des Erstellers nur mit seinem Berechtigungspasswort aufheben
            if (!HasFullAccess) throw new PdfSaveException(Strings.Pdf_OwnerPasswordRequired);
            ReleaseFormPage();
            // Unverschlüsselt schreiben, eigene Änderungen anwenden, dann (neu) verschlüsseln.
            var transform = SaveTransform();
            var temp = WriteTemp(Doc, target, bytes =>
            {
                if (transform is not null) bytes = transform(bytes);
                return protection is null ? bytes
                    : PdfEncryptor.Encrypt(bytes, protection, () => new PdfSaveException(Strings.Pdf_ProtectFailed));
            }, Native.FPDF_REMOVE_SECURITY);

            // Die gespeicherte Datei mit dem neuen Passwort öffnen – auch unter neuem Namen, damit Anzeige und
            // weiteres Speichern zum neuen Schutz passen.
            var oldPassword = _password;
            ReplaceAndReopen(temp, target, string.IsNullOrEmpty(protection?.OpenPassword) ? null : Encoding.UTF8.GetBytes(protection.OpenPassword + "\0"));
            if (oldPassword is not null) Array.Clear(oldPassword);
            _protectionVersion++;
            _ownerUnlocked = true; // wer den Schutz gerade festgelegt hat, darf ihn auch wieder ändern
        }
    }

    public HiddenDataReport InspectHiddenData()
    {
        lock (Pdfium.Sync)
        {
            if (IsEncrypted) throw new PdfEditException(Strings.Sanitize_Encrypted);
            ReleaseFormPage();
            using var ms = new MemoryStream();
            PdfStreamWriter.Save(Doc, ms, Native.FPDF_NO_INCREMENTAL);
            var bytes = ms.ToArray();
            if (SaveTransform() is { } transform) bytes = transform(bytes);
            return PdfSanitizer.Inspect(bytes);
        }
    }

    public void SaveSanitized(string path, HiddenData remove)
    {
        var target = System.IO.Path.GetFullPath(path);
        lock (Pdfium.Sync)
        {
            if (IsEncrypted) throw new PdfSaveException(Strings.Sanitize_Encrypted);
            ReleaseFormPage();
            var transform = SaveTransform();
            var temp = WriteTemp(Doc, target, bytes =>
            {
                if (transform is not null) bytes = transform(bytes);
                return PdfSanitizer.Apply(bytes, remove);
            });
            ReplaceAndReopen(temp, target, _password);
        }
    }

    /// <summary>
    /// Geschriebene Temp-Datei (anderer Schutz bzw. ohne versteckte Daten) an die Stelle von <paramref name="target"/> setzen
    /// und als aktuelles Dokument öffnen. Klappt das Ersetzen nicht, bleibt das Dokument, wie es war – es darf dann nicht
    /// mit der geänderten Fassung unter dem alten Pfad weitergehen.
    /// </summary>
    private void ReplaceAndReopen(string temp, string target, byte[]? password)
    {
        var oldBacking = _backingTemp;
        if (!IsSameFile(target, Path))
        {
            MoveIntoPlace(temp, target); // scheitert, bevor am geöffneten Dokument etwas geschieht
            CloseHandles(deleteBackingTemp: false);
        }
        else
        {
            // Die geöffnete Datei selbst: Zum Ersetzen muss sie zu sein. Den bisherigen Stand vorher zur Seite legen.
            string current;
            try { current = WriteTemp(Doc, null, SaveTransform()); }
            catch { TryDelete(temp); throw; }
            CloseHandles(deleteBackingTemp: false);
            try
            {
                ReplaceFile(temp, target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                TryDelete(temp);
                Reopen(current);
                _backingTemp = current;
                if (oldBacking != null) TryDelete(oldBacking);
                ReapplyLayers();
                throw new PdfSaveException(ReplaceError(e), e);
            }
            TryDelete(current);
        }
        _clearedFields.Clear();
        _password = password;
        Path = target;
        try
        {
            ReopenAfterSave(target);
        }
        finally
        {
            if (oldBacking != null && oldBacking != _backingTemp) TryDelete(oldBacking);
        }
    }

    /// <summary>
    /// Nach dem Ersetzen die gespeicherte Datei wieder öffnen. Kurze Sperren (Virenscanner, Indexdienst) werden
    /// abgewartet; klappt es dann nicht, wird mit einer privaten Kopie weitergearbeitet. Scheitert auch das, ist die
    /// Datei trotzdem gespeichert – das wird verständlich gemeldet statt als rohe Ein-/Ausgabe-Ausnahme.
    /// </summary>
    private void ReopenAfterSave(string target)
    {
        Exception? last = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (attempt > 0) Thread.Sleep(100 * attempt);
            try
            {
                Reopen(target);
                _backingTemp = null;
                ReapplyLayers();
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { last = e; }
        }
        var copy = PrivateTemp.NewPath();
        try
        {
            // Nicht File.Copy: Das übernähme unter Linux auch die Rechte der Datei
            using (var source = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var file = PrivateTemp.Create(copy))
                source.CopyTo(file);
            Reopen(copy);
            _backingTemp = copy;
            ReapplyLayers();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PdfSaveException)
        {
            TryDelete(copy);
            _backingTemp = null;
            throw new PdfSaveException(
                string.Format(Strings.Pdf_ReopenAfterSaveFailed, last?.Message ?? e.Message), last ?? e);
        }
    }

    /// <summary>Nur für Tests: simuliert eine gesperrte Datei beim Wiederöffnen.</summary>
    [ThreadStatic] internal static Action<string>? BeforeReopenForTests;

    private static string ReplaceError(Exception e) =>
        string.Format(Strings.Pdf_ReplaceFailed, e.Message);

    private void Reopen(string file)
    {
        BeforeReopenForTests?.Invoke(file);
        var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.RandomAccess);
        var source = new StreamSource(stream);
        var handle = LoadFrom(source, _password, out int error);
        if (handle == 0)
        {
            source.Dispose();
            throw new PdfSaveException(string.Format(Strings.Pdf_ReopenError, error));
        }
        _doc = handle;
        _source = source;
        _outline = null; // die gespeicherte Datei enthält Lesezeichen und Eigenschaften jetzt selbst
        _info = null;
        _pendingLinks = false; // … und echte Sprungziele der neuen Links
        _pageLabels = null;    // … und die Seitennummern
        _fileVersion++;
        InitForm();
    }

    private void CloseHandles(bool deleteBackingTemp)
    {
        ExitForm();
        if (_doc != 0) Native.FPDF_CloseDocument(_doc);
        _doc = 0;
        _source?.Dispose();
        _source = null;
        if (deleteBackingTemp && _backingTemp != null)
        {
            TryDelete(_backingTemp);
            _backingTemp = null;
        }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch { /* best effort */ }
    }

    public void Dispose()
    {
        lock (Pdfium.Sync)
        {
            CloseHandles(deleteBackingTemp: true);
            FreeFormInfo();
        }
        if (_password != null) Array.Clear(_password);
    }
}

internal sealed class PdfiumSnapshot(byte[] data, int pageCount) : IPageSnapshot
{
    public byte[] Data { get; } = data;
    /// <summary>Enthält die Kopie Formularfelder (Widgets)?</summary>
    public bool HasFields { get; } = HasWidgets(data);
    public static bool HasWidgets(byte[] pdf) => pdf.AsSpan().IndexOf("/Widget"u8) >= 0;
    public int PageCount { get; } = pageCount;
}
