namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Entfernt aus einer von PDFium geschriebenen Datei alle Objekte, die vom Trailer aus nicht mehr erreichbar sind.
/// PDFium schreibt beim Speichern auch verwaiste Objekte (z. B. gelöschte Anmerkungen oder alte Seitenbilder) –
/// nach dem Schwärzen dürfen die nicht in der Datei bleiben.
/// </summary>
internal static class PdfGarbage
{
    public static byte[] Collect(byte[] pdf) => PdfObjectFile.Parse(pdf, Fail).Write();

    private static PdfSaveException Fail() =>
        new("Das geschwärzte Dokument konnte nicht sicher bereinigt werden. Es wurde nicht gespeichert.");
}
