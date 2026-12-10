namespace VelluraPdf.Engine.Pdfium;

/// <summary>Wasserzeichen und Kopf-/Fußzeilen: einzelne Textzeilen, ausgerichtet, gedreht und ggf. halbtransparent.</summary>
internal sealed unsafe partial class PdfiumDocument
{
    public PageObjectRange InsertTextStamps(int pageIndex, IReadOnlyList<TextStamp> stamps)
    {
        if (stamps.Count == 0 || stamps.Any(s => string.IsNullOrWhiteSpace(s.Text) || s.FontSize <= 0))
            throw new PdfEditException(Strings.Content_NoText);
        // PDFium nimmt jedes Zeichen an, zeigt fehlende aber nur als leere Kästchen – vorher ablehnen.
        if (stamps.Any(s => StandardFontText.FirstUnsupported(s.Text) is not null))
            throw new PdfEditException(Strings.Content_TextUnsupportedChars);
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            var page = LoadPage(pageIndex);
            var created = new List<nint>();
            try
            {
                var geo = new Geometry(page);
                int first = Native.FPDFPage_CountObjects(page);
                foreach (var s in stamps)
                {
                    var obj = CreateLine(s);
                    created.Add(obj);
                    Place(obj, s, geo);
                }
                foreach (var obj in created) Native.FPDFPage_InsertObject(page, obj);
                created.Clear(); // gehören jetzt der Seite
                Commit(page);
                return new PageObjectRange(first, stamps.Count);
            }
            finally
            {
                foreach (var obj in created) Native.FPDFPageObj_Destroy(obj);
                Native.FPDF_ClosePage(page);
            }
        }
    }

    public double MeasureText(string text, bool bold)
    {
        if (text.Length == 0) return 0;
        lock (Pdfium.Sync)
            // Umrisse statt Laufweite: zwischen zwei „x“ gemessen heben sich die Seitenränder der Glyphen auf,
            // so zählen auch Leerzeichen und Punkte mit ihrer vollen Breite.
            return (Bounds("x" + text + "x", bold) - Bounds("xx", bold)) / 100;
    }

    private double Bounds(string text, bool bold)
    {
        var obj = CreateLine(new TextStamp(text, default, 100, new PdfColor(0, 0, 0), Bold: bold));
        try
        {
            float l, b, r, t;
            return Native.FPDFPageObj_GetBounds(obj, &l, &b, &r, &t) != 0 ? r - l : 0;
        }
        finally
        {
            Native.FPDFPageObj_Destroy(obj);
        }
    }

    private nint CreateLine(TextStamp s) => CreateLine(Doc, s);

    internal static nint CreateLine(nint doc, TextStamp s)
    {
        var fontName = s.Bold ? "Helvetica-Bold\0"u8 : "Helvetica\0"u8;
        nint obj;
        fixed (byte* f = fontName) obj = Native.FPDFPageObj_NewTextObj(doc, f, (float)s.FontSize);
        if (obj == 0) throw new PdfEditException(Strings.Content_TextCreateFailed);
        fixed (char* t = s.Text + "\0")
        {
            if (Native.FPDFText_SetText(obj, t) == 0)
            {
                Native.FPDFPageObj_Destroy(obj);
                throw new PdfEditException(Strings.Content_TextUnsupportedChars);
            }
        }
        byte alpha = (byte)Math.Clamp(Math.Round(s.Opacity * 255), 0, 255);
        Native.FPDFPageObj_SetFillColor(obj, s.Color.R, s.Color.G, s.Color.B, alpha);
        return obj;
    }

    /// <summary>Zeile in Schriftgröße messen und dann so transformieren, dass sie ausgerichtet am Anker steht.</summary>
    internal static void Place(nint obj, TextStamp s, Geometry geo)
    {
        float l, b, r, t;
        if (Native.FPDFPageObj_GetBounds(obj, &l, &b, &r, &t) == 0) (l, b, r, t) = (0, 0, 0, (float)s.FontSize);
        double width = Math.Max(r - l, 0.01);
        double k = s.FitWidth > 0 ? s.FitWidth / width : 1;          // Skalierung für „so breit wie“
        double dx = s.Align switch { StampAlign.Left => l, StampAlign.Right => r, _ => (l + r) / 2 };
        double dy = s.CenterVertically ? (b + t) / 2 : 0;

        // Richtungen „rechts“ und „oben“ der Anzeige im Seitenraum (gilt auch für gedrehte Seiten).
        var (ox, oy) = geo.ToPage(s.Anchor);
        var (rx, ry) = geo.ToPage(new PdfPoint(s.Anchor.X + 100, s.Anchor.Y));
        var (ux, uy) = geo.ToPage(new PdfPoint(s.Anchor.X, s.Anchor.Y - 100));
        double ax = (rx - ox) / 100.0, ay = (ry - oy) / 100.0, cx = (ux - ox) / 100.0, cy = (uy - oy) / 100.0;

        double rad = s.Angle * Math.PI / 180, cos = Math.Cos(rad), sin = Math.Sin(rad);
        // Spalten der Matrix: lokale x- bzw. y-Achse nach Drehung, im Seitenraum
        double xa = k * (cos * ax + sin * cx), xb = k * (cos * ay + sin * cy);
        double ya = k * (-sin * ax + cos * cx), yb = k * (-sin * ay + cos * cy);
        double e = ox - dx * xa - dy * ya, f = oy - dx * xb - dy * yb;
        Native.FPDFPageObj_Transform(obj, xa, xb, ya, yb, e, f);
    }
}
