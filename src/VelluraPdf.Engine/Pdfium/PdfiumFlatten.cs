namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Anmerkungen und Formularfelder reduzieren (Flatten): ihr Erscheinungsbild wird fester Seiteninhalt
/// (<c>FPDFPage_Flatten</c>), die Anmerkungen selbst verschwinden. Links bleiben erhalten
/// (<see cref="PdfFlattenLinks"/>). Felder ohne Widget fallen danach aus dem Formular (<see cref="PdfFormFieldWriter.PruneOrphans"/>).
/// </summary>
internal sealed unsafe partial class PdfiumDocument
{
    public object FlattenPages(IReadOnlyList<int> indices)
    {
        lock (Pdfium.Sync)
        {
            if (IsEncrypted) throw new PdfEditException(Strings.Flatten_Encrypted);
            int count = Native.FPDF_GetPageCount(Doc);
            var pages = indices.Distinct().Order().ToArray();
            if (pages.Any(p => p < 0 || p >= count)) throw new ArgumentOutOfRangeException(nameof(indices));
            ReleaseFormPage();

            // Stand vor dem Reduzieren für Rückgängig (mit allem, was erst beim Speichern geschrieben wird)
            byte[] before;
            using (var ms = new MemoryStream())
            {
                PdfStreamWriter.Save(Doc, ms, Native.FPDF_NO_INCREMENTAL);
                before = ms.ToArray();
            }
            if (SaveTransform() is { } transform) before = transform(before);

            try
            {
                // Links beiseitelegen (PDFium würde sie mit reduzieren), Seiten reduzieren, Links wieder anhängen und
                // das Formular aufräumen; das Neuöffnen sorgt dafür, dass PDFium nur noch die verbliebenen Felder kennt.
                RewriteAndReopen(bytes => PdfFlattenLinks.Detach(bytes, count, pages));
                foreach (int index in pages)
                {
                    var page = LoadPage(index);
                    try
                    {
                        if (_form != 0) Native.FORM_OnAfterLoadPage(page, _form); // fehlende Feld-Erscheinungsbilder erzeugen
                        int result = Native.FPDFPage_Flatten(page, Native.FLAT_NORMALDISPLAY);
                        if (_form != 0) Native.FORM_OnBeforeClosePage(page, _form);
                        if (result == Native.FLATTEN_FAIL) throw new PdfEditException(string.Format(Strings.Flatten_Failed, index + 1));
                    }
                    finally
                    {
                        Native.FPDF_ClosePage(page);
                    }
                }
                RewriteAndReopen(bytes => PdfFormFieldWriter.PruneOrphans(PdfFlattenLinks.Reattach(bytes, count), count));
            }
            catch
            {
                RewriteAndReopen(_ => before); // nichts halb reduziert zurücklassen
                throw;
            }
            return before;
        }
    }

    public void RestoreFlatten(object state)
    {
        if (state is not byte[] before) throw new ArgumentException("Kein Zustand von FlattenPages", nameof(state));
        lock (Pdfium.Sync) RewriteAndReopen(_ => before);
    }
}
