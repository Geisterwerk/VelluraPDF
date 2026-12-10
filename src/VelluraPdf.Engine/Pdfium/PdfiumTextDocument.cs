namespace VelluraPdf.Engine.Pdfium;

/// <summary>Neues PDF nur aus Textzeilen (Standardschrift Helvetica) – etwa die Zusammenfassung der Kommentare.</summary>
public sealed partial class PdfiumEngine
{
    public unsafe void WriteTextDocument(string path, double width, double height, IReadOnlyList<IReadOnlyList<TextStamp>> pages)
    {
        if (pages.Count == 0 || width <= 0 || height <= 0) throw new PdfEditException(Strings.Content_NoText);
        if (pages.SelectMany(p => p).Any(s => StandardFontText.FirstUnsupported(s.Text) is not null))
            throw new PdfEditException(Strings.Content_TextUnsupportedChars);
        var target = Path.GetFullPath(path);
        lock (Pdfium.Sync)
        {
            var doc = Native.FPDF_CreateNewDocument();
            if (doc == 0) throw new PdfEditException(Strings.Pdf_SerializeFailed);
            try
            {
                for (int i = 0; i < pages.Count; i++)
                {
                    var page = Native.FPDFPage_New(doc, i, width, height);
                    if (page == 0) throw new PdfEditException(Strings.Pdf_SerializeFailed);
                    try
                    {
                        var geo = new PdfiumDocument.Geometry(page);
                        foreach (var stamp in pages[i].Where(s => s.Text.Length > 0))
                        {
                            var obj = PdfiumDocument.CreateLine(doc, stamp);
                            PdfiumDocument.Place(obj, stamp, geo);
                            Native.FPDFPage_InsertObject(page, obj);
                        }
                        if (Native.FPDFPage_GenerateContent(page) == 0) throw new PdfEditException(Strings.Pdf_SerializeFailed);
                    }
                    finally
                    {
                        Native.FPDF_ClosePage(page);
                    }
                }
                var temp = PdfiumDocument.WriteTemp(doc, target);
                PdfiumDocument.MoveIntoPlace(temp, target);
            }
            finally
            {
                Native.FPDF_CloseDocument(doc);
            }
        }
    }
}
