using System.Runtime.InteropServices;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Druckfassung: eigenständige, unverschlüsselte Kopie im Speicher. Beim Anlegen erzeugt eine Formularumgebung
/// fehlende Erscheinungsbilder von Feldern, danach werden Felder und druckbare Anmerkungen in den Seiteninhalt
/// eingebrannt (<c>FPDFPage_Flatten</c>). Nötig, weil PDFium beim GDI-Druck keine Formularfelder zeichnet.
/// </summary>
internal sealed unsafe class PdfiumPrintCopy : IPrintDocument
{
    private nint _doc;
    private byte* _data;

    private PdfiumPrintCopy(nint doc, byte* data)
    {
        _doc = doc;
        _data = data;
    }

    /// <summary>Kopie aus serialisiertem PDF laden, auf <paramref name="keep"/> (aufsteigend) kürzen und einbrennen. Aufruf unter Pdfium.Sync.</summary>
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
            copy.Flatten();
            return copy;
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }

    private void Flatten()
    {
        var info = (FPDF_FORMFILLINFO*)NativeMemory.AllocZeroed((nuint)sizeof(FPDF_FORMFILLINFO));
        info->Version = 1;
        nint form = Native.FPDF_GetFormType(_doc) != Native.FORMTYPE_NONE ? Native.FPDFDOC_InitFormFillEnvironment(_doc, info) : 0;
        try
        {
            int n = Native.FPDF_GetPageCount(_doc);
            for (int i = 0; i < n; i++)
            {
                var page = Native.FPDF_LoadPage(_doc, i);
                if (page == 0) continue; // defekte Seite: unverändert drucken
                if (form != 0) Native.FORM_OnAfterLoadPage(page, form); // erzeugt fehlende Feld-Erscheinungsbilder
                Native.FPDFPage_Flatten(page, Native.FLAT_PRINT);
                if (form != 0) Native.FORM_OnBeforeClosePage(page, form);
                Native.FPDF_ClosePage(page);
            }
        }
        finally
        {
            if (form != 0) Native.FPDFDOC_ExitFormFillEnvironment(form);
            NativeMemory.Free(info);
        }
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

    public void RenderToDeviceContext(int index, nint hdc, int x, int y, int width, int height, bool rotate = false)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Drucken über GDI gibt es nur unter Windows.");
        lock (Pdfium.Sync)
        {
            var page = LoadPage(index);
            try { Native.FPDF_RenderPage(hdc, page, x, y, width, height, rotate ? 1 : 0, Native.FPDF_ANNOT | Native.FPDF_PRINTING); }
            finally { Native.FPDF_ClosePage(page); }
        }
    }

    public void SaveAs(string path)
    {
        lock (Pdfium.Sync)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            PdfStreamWriter.Save(Doc, fs);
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
            if (_doc != 0) Native.FPDF_CloseDocument(_doc);
            _doc = 0;
            if (_data != null) NativeMemory.Free(_data);
            _data = null;
        }
    }
}
