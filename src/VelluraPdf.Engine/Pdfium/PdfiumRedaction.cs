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
            var image = Render(pageIndex, RedactionDpi / 72.0, 80_000_000);
            foreach (var a in areas) BlackOut(image, a);

            double width, height;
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
                        throw new PdfEditException("Der Seiteninhalt konnte nicht entfernt werden.");
                    Native.FPDFPageObj_Destroy(obj);
                }
                // Anmerkungen und Formularfelder stecken jetzt im Bild. Feldwerte leeren, weil das Formular
                // (AcroForm) die Felder auch ohne Seite noch kennt.
                for (int i = Native.FPDFPage_GetAnnotCount(page) - 1; i >= 0; i--)
                {
                    var annot = Native.FPDFPage_GetAnnot(page, i);
                    if (annot != 0)
                    {
                        if (Native.FPDFAnnot_GetSubtype(annot) == Native.FPDF_ANNOT_WIDGET) ClearFieldValue(annot);
                        Native.FPDFPage_CloseAnnot(annot);
                    }
                    if (Native.FPDFPage_RemoveAnnot(page, i) == 0)
                        throw new PdfEditException("Eine Anmerkung konnte nicht entfernt werden.");
                }
                Commit(page);
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
            InsertImage(pageIndex, image, new PdfRect(0, 0, width, height), Native.FPDFBitmap_BGRx); // deckend, ohne Maske
        }
    }

    /// <summary>Wert des Felds leeren – im Widget und in übergeordneten Feldern (/Parent), die das Formular weiter kennt.</summary>
    /// <summary>Wert, Vorgabewert und formatierter Wert (Rich Text) eines Felds.</summary>
    private static readonly byte[][] ValueKeys = ["V\0"u8.ToArray(), "DV\0"u8.ToArray(), "RV\0"u8.ToArray()];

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
