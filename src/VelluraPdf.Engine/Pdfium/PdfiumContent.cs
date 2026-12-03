using System.Text;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>Fester Seiteninhalt (fpdf_edit.h): Bilder und Text einfügen bzw. wieder entfernen.</summary>
internal sealed unsafe partial class PdfiumDocument
{
    public PageObjectRange InsertImage(int pageIndex, RasterImage image, PdfRect target) =>
        InsertImage(pageIndex, image, target, Native.FPDFBitmap_BGRA);

    private PageObjectRange InsertImage(int pageIndex, RasterImage image, PdfRect target, int format)
    {
        if (image.Width <= 0 || image.Height <= 0 || target.Width <= 0 || target.Height <= 0)
            throw new PdfEditException("Das Bild ist leer.");
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            var page = LoadPage(pageIndex);
            try
            {
                var geo = new Geometry(page);
                int first = Native.FPDFPage_CountObjects(page);
                var obj = Native.FPDFPageObj_NewImageObj(Doc);
                if (obj == 0) throw new PdfEditException("Das Bild konnte nicht angelegt werden.");
                bool inserted = false;
                try
                {
                    fixed (byte* px = image.Pixels)
                    {
                        var bmp = Native.FPDFBitmap_CreateEx(image.Width, image.Height, format, px, image.Stride);
                        if (bmp == 0) throw new PdfEditException("Nicht genug Speicher für das Bild.");
                        try
                        {
                            if (Native.FPDFImageObj_SetBitmap(&page, 1, obj, bmp) == 0)
                                throw new PdfEditException("Das Bild konnte nicht übernommen werden.");
                        }
                        finally
                        {
                            Native.FPDFBitmap_Destroy(bmp);
                        }
                    }
                    // Einheitsquadrat des Bildes auf das Ziel abbilden – so steht es auch auf gedrehten Seiten aufrecht.
                    var (blx, bly) = geo.ToPage(new PdfPoint(target.X0, target.Y1));
                    var (brx, bry) = geo.ToPage(new PdfPoint(target.X1, target.Y1));
                    var (tlx, tly) = geo.ToPage(new PdfPoint(target.X0, target.Y0));
                    Native.FPDFImageObj_SetMatrix(obj, brx - blx, bry - bly, tlx - blx, tly - bly, blx, bly);
                    Native.FPDFPage_InsertObject(page, obj);
                    inserted = true;
                }
                finally
                {
                    if (!inserted) Native.FPDFPageObj_Destroy(obj);
                }
                Commit(page);
                return new PageObjectRange(first, 1);
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }
    }

    public PageObjectRange InsertText(int pageIndex, string text, PdfPoint topLeft, double fontSize, PdfColor color, StandardFont font = StandardFont.Helvetica)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (fontSize <= 0 || lines.All(string.IsNullOrWhiteSpace)) throw new PdfEditException("Kein Text angegeben.");
        var fontName = Encoding.ASCII.GetBytes(font switch
        {
            StandardFont.TimesRoman => "Times-Roman",
            StandardFont.Courier => "Courier",
            _ => "Helvetica",
        } + "\0");

        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            var page = LoadPage(pageIndex);
            try
            {
                var geo = new Geometry(page);
                int first = Native.FPDFPage_CountObjects(page), count = 0;
                // Richtungsvektoren „rechts“ und „oben“ der Anzeige im Seitenraum (für gedrehte Seiten).
                var (ox, oy) = geo.ToPage(topLeft);
                var (rx, ry) = geo.ToPage(new PdfPoint(topLeft.X + 100, topLeft.Y));
                var (ux, uy) = geo.ToPage(new PdfPoint(topLeft.X, topLeft.Y - 100));
                double ax = (rx - ox) / 100.0, ay = (ry - oy) / 100.0, cx = (ux - ox) / 100.0, cy = (uy - oy) / 100.0;

                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Length == 0) continue;
                    nint obj;
                    fixed (byte* f = fontName) obj = Native.FPDFPageObj_NewTextObj(Doc, f, (float)fontSize);
                    if (obj == 0) throw new PdfEditException("Der Text konnte nicht angelegt werden.");
                    fixed (char* t = lines[i] + "\0")
                    {
                        if (Native.FPDFText_SetText(obj, t) == 0)
                        {
                            Native.FPDFPageObj_Destroy(obj);
                            throw new PdfEditException("Der Text enthält Zeichen, die die Schrift nicht darstellen kann.");
                        }
                    }
                    Native.FPDFPageObj_SetFillColor(obj, color.R, color.G, color.B, 255);
                    // Grundlinie: Oberkante + Oberlänge (≈ 0,8 × Größe), danach Zeilenabstand 1,25.
                    double down = fontSize * (0.8 + 1.25 * i);
                    Native.FPDFPageObj_Transform(obj, ax, ay, cx, cy, ox - cx * down, oy - cy * down);
                    Native.FPDFPage_InsertObject(page, obj);
                    count++;
                }
                Commit(page);
                return new PageObjectRange(first, count);
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }
    }

    public PageObjectRange InsertInvisibleText(int pageIndex, IReadOnlyList<RecognizedWord> words)
    {
        var fontName = "Helvetica\0"u8.ToArray();
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            var page = LoadPage(pageIndex);
            try
            {
                var geo = new Geometry(page);
                int first = Native.FPDFPage_CountObjects(page), count = 0;
                foreach (var word in words)
                {
                    var box = word.Box;
                    if (box.Width <= 0.5 || box.Height <= 0.5 || string.IsNullOrWhiteSpace(word.Text)) continue;
                    double size = box.Height;
                    nint obj;
                    fixed (byte* f = fontName) obj = Native.FPDFPageObj_NewTextObj(Doc, f, (float)size);
                    if (obj == 0) continue;
                    var text = word.Text.Trim();
                    if (!SetText(obj, text) && !SetText(obj, text = Simplify(text)))
                    {
                        Native.FPDFPageObj_Destroy(obj);
                        continue;
                    }
                    // Breite in Schriftgröße messen, dann auf das Wortrechteck strecken
                    float l, b, r, t;
                    double natural = Native.FPDFPageObj_GetBounds(obj, &l, &b, &r, &t) != 0 ? r - l : 0;
                    double stretch = natural > 0.01 ? box.Width / natural : 1;
                    // Leerzeichen danach, damit Suche und Kopieren Wörter trennen (über das Rechteck hinaus, unsichtbar)
                    if (!word.LineEnd) SetText(obj, text + " ");
                    Native.FPDFTextObj_SetTextRenderMode(obj, Native.FPDF_TEXTRENDERMODE_INVISIBLE);

                    var (ox, oy) = geo.ToPage(new PdfPoint(box.X0, box.Y0));
                    var (rx, ry) = geo.ToPage(new PdfPoint(box.X0 + 100, box.Y0));
                    var (ux, uy) = geo.ToPage(new PdfPoint(box.X0, box.Y0 - 100));
                    double ax = (rx - ox) / 100.0, ay = (ry - oy) / 100.0, cx = (ux - ox) / 100.0, cy = (uy - oy) / 100.0;
                    double down = size * 0.8;   // Grundlinie ≈ Oberkante + Oberlänge
                    Native.FPDFPageObj_Transform(obj, ax * stretch, ay * stretch, cx, cy, ox - cx * down, oy - cy * down);
                    Native.FPDFPage_InsertObject(page, obj);
                    count++;
                }
                if (count > 0) Commit(page);
                return new PageObjectRange(first, count);
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }

        static bool SetText(nint obj, string text)
        {
            fixed (char* p = text + "\0") return Native.FPDFText_SetText(obj, p) != 0;
        }

        // Zeichen außerhalb der Standardschrift (z. B. kyrillisch) ersetzen; Suche nach lateinischem Text klappt weiter.
        static string Simplify(string text)
        {
            var d = text.Normalize(System.Text.NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (var ch in d)
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark)
                    sb.Append(ch <= 0xFF ? ch : '?');
            return sb.ToString().Normalize(System.Text.NormalizationForm.FormC);
        }
    }

    public void RemovePageObjects(int pageIndex, PageObjectRange range)
    {
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            var page = LoadPage(pageIndex);
            try
            {
                int n = Native.FPDFPage_CountObjects(page);
                if (range.First < 0 || range.Count <= 0 || range.First + range.Count > n)
                    throw new PdfEditException("Die eingefügten Inhalte wurden nicht mehr gefunden.");
                // Erst alle Handles holen, dann entfernen (Indizes verschieben sich beim Entfernen).
                var objs = Enumerable.Range(range.First, range.Count).Select(i => Native.FPDFPage_GetObject(page, i)).ToArray();
                foreach (var obj in objs)
                {
                    if (obj == 0 || Native.FPDFPage_RemoveObject(page, obj) == 0)
                        throw new PdfEditException("Inhalt konnte nicht entfernt werden.");
                    Native.FPDFPageObj_Destroy(obj);
                }
                Commit(page);
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }
    }

    private static void Commit(nint page)
    {
        if (Native.FPDFPage_GenerateContent(page) == 0)
            throw new PdfEditException("Der Seiteninhalt konnte nicht aktualisiert werden.");
    }
}
