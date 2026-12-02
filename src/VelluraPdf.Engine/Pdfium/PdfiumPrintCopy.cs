using System.Runtime.InteropServices;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Druckfassung: eigenständige, unverschlüsselte Kopie im Speicher. Vor der ersten Verwendung einer Seite erzeugt
/// eine Formularumgebung fehlende Erscheinungsbilder von Feldern, danach werden Felder und druckbare Anmerkungen
/// in den Seiteninhalt eingebrannt (<c>FPDFPage_Flatten</c>). Nötig, weil PDFium beim GDI-Druck keine
/// Formularfelder zeichnet. Das Einbrennen geschieht erst bei Bedarf, damit die Vorschau großer Dokumente
/// sofort erscheint.
/// </summary>
internal sealed unsafe class PdfiumPrintCopy : IPrintDocument
{
    private nint _doc;
    private byte* _data;
    private nint _form;
    private FPDF_FORMFILLINFO* _formInfo;
    private bool[] _flat = [];

    private PdfiumPrintCopy(nint doc, byte* data)
    {
        _doc = doc;
        _data = data;
    }

    /// <summary>Kopie aus serialisiertem PDF laden und auf <paramref name="keep"/> (aufsteigend) kürzen. Aufruf unter Pdfium.Sync.</summary>
    internal static PdfiumPrintCopy Load(byte[] pdf, int[] keep)
    {
        // PDFium liest aus dem Puffer, solange das Dokument offen ist -> nativer Speicher.
        var data = (byte*)NativeMemory.Alloc((nuint)pdf.Length);
        pdf.CopyTo(new Span<byte>(data, pdf.Length));
        var doc = Native.FPDF_LoadMemDocument64(data, (nuint)pdf.Length, null);
        if (doc == 0)
        {
            NativeMemory.Free(data);
            throw new PdfException("Die Druckfassung konnte nicht erstellt werden.");
        }
        var copy = new PdfiumPrintCopy(doc, data);
        try
        {
            var set = keep.ToHashSet();
            for (int i = Native.FPDF_GetPageCount(doc) - 1; i >= 0; i--)
                if (!set.Contains(i)) Native.FPDFPage_Delete(doc, i);
            copy._flat = new bool[Native.FPDF_GetPageCount(doc)];
            if (Native.FPDF_GetFormType(doc) != Native.FORMTYPE_NONE)
            {
                copy._formInfo = (FPDF_FORMFILLINFO*)NativeMemory.AllocZeroed((nuint)sizeof(FPDF_FORMFILLINFO));
                copy._formInfo->Version = 1;
                copy._form = Native.FPDFDOC_InitFormFillEnvironment(doc, copy._formInfo);
            }
            return copy;
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }

    /// <summary>Seite einbrennen, falls noch nicht geschehen. Aufruf unter Pdfium.Sync.</summary>
    private void EnsureFlat(int index)
    {
        if ((uint)index >= (uint)_flat.Length) throw new ArgumentOutOfRangeException(nameof(index));
        if (_flat[index]) return;
        _flat[index] = true;
        var page = Native.FPDF_LoadPage(Doc, index);
        if (page == 0) return; // defekte Seite: unverändert drucken
        if (_form != 0) Native.FORM_OnAfterLoadPage(page, _form); // erzeugt fehlende Feld-Erscheinungsbilder
        Native.FPDFPage_Flatten(page, Native.FLAT_PRINT);
        if (_form != 0) Native.FORM_OnBeforeClosePage(page, _form);
        Native.FPDF_ClosePage(page);
    }

    private nint Doc => _doc != 0 ? _doc : throw new ObjectDisposedException(nameof(PdfiumPrintCopy));

    public int PageCount
    {
        get { lock (Pdfium.Sync) return Native.FPDF_GetPageCount(Doc); }
    }

    public (double Width, double Height) PageSize(int index)
    {
        lock (Pdfium.Sync)
        {
            var page = LoadPage(index);
            try { return (Native.FPDF_GetPageWidthF(page), Native.FPDF_GetPageHeightF(page)); }
            finally { Native.FPDF_ClosePage(page); }
        }
    }

    public RasterImage Render(int index, double scale, bool rotate = false, bool grayscale = false)
    {
        lock (Pdfium.Sync)
        {
            EnsureFlat(index);
            var page = LoadPage(index);
            try
            {
                double w = Native.FPDF_GetPageWidthF(page), h = Native.FPDF_GetPageHeightF(page);
                if (rotate) (w, h) = (h, w);
                const double MaxPixels = 16_000_000;
                if (w * scale * h * scale > MaxPixels) scale = Math.Sqrt(MaxPixels / Math.Max(w * h, 1));
                int pw = Math.Max(1, (int)Math.Round(w * scale)), ph = Math.Max(1, (int)Math.Round(h * scale));
                int stride = pw * 4;
                var pixels = GC.AllocateUninitializedArray<byte>(stride * ph);
                fixed (byte* buffer = pixels)
                {
                    var bmp = Native.FPDFBitmap_CreateEx(pw, ph, Native.FPDFBitmap_BGRA, buffer, stride);
                    if (bmp == 0) throw new PdfException("Nicht genug Speicher für die Druckvorschau.");
                    try
                    {
                        Native.FPDFBitmap_FillRect(bmp, 0, 0, pw, ph, 0xFFFFFFFF);
                        Native.FPDF_RenderPageBitmap(bmp, page, 0, 0, pw, ph, rotate ? 1 : 0, Native.FPDF_ANNOT | Native.FPDF_PRINTING);
                    }
                    finally
                    {
                        Native.FPDFBitmap_Destroy(bmp);
                    }
                }
                if (grayscale) ToGray(pixels);
                return new RasterImage(pw, ph, stride, pixels, scale);
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>BGRA in Graustufen umrechnen (Luminanz nach ITU-R BT.601).</summary>
    private static void ToGray(byte[] bgra)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            byte g = (byte)((bgra[i] * 29 + bgra[i + 1] * 150 + bgra[i + 2] * 77) >> 8);
            bgra[i] = bgra[i + 1] = bgra[i + 2] = g;
        }
    }

    public void RenderToDeviceContext(int index, nint hdc, int x, int y, int width, int height, bool rotate = false, bool grayscale = false)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Drucken über GDI gibt es nur unter Windows.");
        lock (Pdfium.Sync)
        {
            EnsureFlat(index);
            var page = LoadPage(index);
            try { Native.FPDF_RenderPage(hdc, page, x, y, width, height, rotate ? 1 : 0, Native.FPDF_ANNOT | Native.FPDF_PRINTING | (grayscale ? Native.FPDF_GRAYSCALE : 0)); }
            finally { Native.FPDF_ClosePage(page); }
        }
    }

    public void SaveAs(string path, IReadOnlyList<int>? pages = null)
    {
        lock (Pdfium.Sync)
        {
            int n = Native.FPDF_GetPageCount(Doc);
            var list = (pages ?? Enumerable.Range(0, n).ToArray()).ToArray();
            if (list.Length == 0) throw new ArgumentException("Keine Seiten ausgewählt.", nameof(pages));
            foreach (int i in list) EnsureFlat(i);
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            if (list.SequenceEqual(Enumerable.Range(0, n)))
            {
                PdfStreamWriter.Save(Doc, fs);
                return;
            }
            var target = Native.FPDF_CreateNewDocument();
            if (target == 0) throw new PdfException("Die Druckfassung konnte nicht erstellt werden.");
            try
            {
                fixed (int* indices = list)
                    if (Native.FPDF_ImportPagesByIndex(target, Doc, indices, new CULong((uint)list.Length), 0) == 0)
                        throw new PdfException("Die Seiten der Druckfassung konnten nicht übernommen werden.");
                PdfStreamWriter.Save(target, fs);
            }
            finally
            {
                Native.FPDF_CloseDocument(target);
            }
        }
    }

    private nint LoadPage(int index)
    {
        var page = Native.FPDF_LoadPage(Doc, index);
        return page != 0 ? page : throw new PdfException($"Seite {index + 1} kann nicht gedruckt werden.");
    }

    public void Dispose()
    {
        lock (Pdfium.Sync)
        {
            if (_form != 0) Native.FPDFDOC_ExitFormFillEnvironment(_form);
            _form = 0;
            if (_formInfo != null) NativeMemory.Free(_formInfo);
            _formInfo = null;
            if (_doc != 0) Native.FPDF_CloseDocument(_doc);
            _doc = 0;
            if (_data != null) NativeMemory.Free(_data);
            _data = null;
        }
    }
}
