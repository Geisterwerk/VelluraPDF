using System.Runtime.InteropServices;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>Anmerkungen (fpdf_annot.h). Alle öffentlichen Koordinaten sind Anzeige-Koordinaten (siehe <see cref="Annotation"/>).</summary>
internal sealed unsafe partial class PdfiumDocument
{
    private static readonly PdfColor DefaultColor = new(229, 57, 53);
    private const string ColorKey = "VelluraColor";
    private const string FillKey = "VelluraFill";
    /// <summary>Markiert Stempel, deren Erscheinungsbild VelluraPDF aus Text und Farbe erzeugt (fremde Stempel bleiben unangetastet).</summary>
    private const string StampKey = "VelluraStamp";
    /// <summary>Kennzeichnet Freihand-Anmerkungen, die Linien bzw. Pfeile sind („line“, „arrow“); Wert siehe <see cref="ShapeName"/>.</summary>
    private const string ShapeKey = "VelluraShape";

    private static string ShapeName(AnnotationKind kind) => kind == AnnotationKind.Arrow ? "arrow" : "line";

    /// <summary>Umrechnung Seitenraum (PDF, y nach oben, ungedreht) ⇄ Anzeige (Punkte, gedreht, y nach unten).</summary>
    internal readonly struct Geometry(nint page)
    {
        // FPDF_PageToDevice rundet auf ganze Pixel -> mit Faktor 100 rechnen.
        private readonly int _sx = (int)Math.Round(Native.FPDF_GetPageWidthF(page) * 100);
        private readonly int _sy = (int)Math.Round(Native.FPDF_GetPageHeightF(page) * 100);

        public PdfPoint ToDisplay(double x, double y)
        {
            int dx, dy;
            Native.FPDF_PageToDevice(page, 0, 0, _sx, _sy, 0, x, y, &dx, &dy);
            return new PdfPoint(dx / 100.0, dy / 100.0);
        }

        public (float X, float Y) ToPage(PdfPoint p)
        {
            double x, y;
            Native.FPDF_DeviceToPage(page, 0, 0, _sx, _sy, 0, (int)Math.Round(p.X * 100), (int)Math.Round(p.Y * 100), &x, &y);
            return ((float)x, (float)y);
        }

        public PdfRect ToDisplay(float left, float top, float right, float bottom)
        {
            var a = ToDisplay(left, top);
            var b = ToDisplay(right, bottom);
            return new PdfRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        }

        public FS_RECTF ToPage(PdfRect r)
        {
            var (x1, y1) = ToPage(new PdfPoint(r.X0, r.Y0));
            var (x2, y2) = ToPage(new PdfPoint(r.X1, r.Y1));
            return new FS_RECTF { Left = Math.Min(x1, x2), Right = Math.Max(x1, x2), Bottom = Math.Min(y1, y2), Top = Math.Max(y1, y2) };
        }
    }

    // ------------------------------------------------------------------ Lesen
    public IReadOnlyList<Annotation> GetAnnotations(int pageIndex)
    {
        lock (Pdfium.Sync)
        {
            var page = LoadPage(pageIndex);
            try
            {
                var geo = new Geometry(page);
                var result = new List<Annotation>();
                var seen = new Dictionary<string, int>();
                int n = Native.FPDFPage_GetAnnotCount(page);
                for (int i = 0; i < n; i++)
                {
                    var annot = Native.FPDFPage_GetAnnot(page, i);
                    if (annot == 0) continue;
                    try
                    {
                        var id = AnnotationId(annot, seen);
                        if (ReadAnnotation(annot, geo, id) is { } a) result.Add(a);
                    }
                    catch (Exception e) when (e is FormatException or OverflowException or ArgumentException)
                    {
                        // Kaputte Werte in einer fremden Anmerkung: nur diese weglassen, nicht die ganze Seite
                    }
                    finally
                    {
                        Native.FPDFPage_CloseAnnot(annot);
                    }
                }
                return result;
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }
    }

    public IReadOnlyDictionary<string, AnnotationInfo> GetAnnotationInfo(int pageIndex)
    {
        lock (Pdfium.Sync)
        {
            var page = LoadPage(pageIndex);
            try
            {
                var result = new Dictionary<string, AnnotationInfo>();
                var seen = new Dictionary<string, int>();
                int n = Native.FPDFPage_GetAnnotCount(page);
                for (int i = 0; i < n; i++)
                {
                    var annot = Native.FPDFPage_GetAnnot(page, i);
                    if (annot == 0) continue;
                    try
                    {
                        var id = AnnotationId(annot, seen); // gleiche Reihenfolge wie GetAnnotations -> gleiche Ids
                        result[id] = new AnnotationInfo(GetString(annot, "T").Trim(), PdfDate.Parse(GetString(annot, "M")));
                    }
                    catch (Exception e) when (e is FormatException or OverflowException or ArgumentException) { }
                    finally
                    {
                        Native.FPDFPage_CloseAnnot(annot);
                    }
                }
                return result;
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>
    /// Stabile Kennung: /NM, sonst aus Art, Lage und Inhalt abgeleitet (gleiche Anmerkungen werden durchgezählt) –
    /// ohne beim bloßen Lesen etwas ins Dokument zu schreiben. Muss für jede Anmerkung der Seite in Reihenfolge
    /// aufgerufen werden (auch für übersprungene), damit Lesen und Suchen dieselben Kennungen erhalten.
    /// </summary>
    private static string AnnotationId(nint annot, Dictionary<string, int> seen)
    {
        var nm = GetString(annot, "NM");
        if (nm.Length > 0) return nm;
        FS_RECTF r;
        if (Native.FPDFAnnot_GetRect(annot, &r) == 0) r = default;
        var key = string.Create(CultureInfo.InvariantCulture,
            $"{Native.FPDFAnnot_GetSubtype(annot)}|{r.Left:0.##}|{r.Top:0.##}|{r.Right:0.##}|{r.Bottom:0.##}|{GetString(annot, "Contents")}");
        int count = seen.TryGetValue(key, out var c) ? c : 0;
        seen[key] = count + 1;
        return "auto-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key + "|" + count)))[..20].ToLowerInvariant();
    }

    private static Annotation? ReadAnnotation(nint annot, Geometry geo, string id)
    {
        int subtype = Native.FPDFAnnot_GetSubtype(annot);
        if (subtype is 0 or Native.FPDF_ANNOT_LINK or Native.FPDF_ANNOT_POPUP or 20 /* Widget */) return null;
        if ((Native.FPDFAnnot_GetFlags(annot) & Native.FPDF_ANNOT_FLAG_HIDDEN) != 0) return null;

        var kind = subtype switch
        {
            Native.FPDF_ANNOT_HIGHLIGHT => AnnotationKind.Highlight,
            Native.FPDF_ANNOT_UNDERLINE => AnnotationKind.Underline,
            Native.FPDF_ANNOT_STRIKEOUT => AnnotationKind.StrikeOut,
            Native.FPDF_ANNOT_SQUARE => AnnotationKind.Rectangle,
            Native.FPDF_ANNOT_CIRCLE => AnnotationKind.Ellipse,
            Native.FPDF_ANNOT_INK => GetString(annot, ShapeKey) switch
            {
                "line" => AnnotationKind.Line,
                "arrow" => AnnotationKind.Arrow,
                _ => AnnotationKind.Ink,
            },
            Native.FPDF_ANNOT_TEXT => AnnotationKind.Note,
            Native.FPDF_ANNOT_FREETEXT => AnnotationKind.FreeText,
            Native.FPDF_ANNOT_STAMP when GetString(annot, StampKey) == "1" => AnnotationKind.Stamp,
            _ => AnnotationKind.Other,
        };

        FS_RECTF r;
        if (Native.FPDFAnnot_GetRect(annot, &r) == 0) return null;
        var bounds = geo.ToDisplay(r.Left, r.Top, r.Right, r.Bottom);

        // PDFium liefert die Farbe nicht, sobald ein Erscheinungsbild existiert -> eigene Kopie in /VelluraColor.
        uint cr, cg, cb, ca2;
        var color = PdfColor.TryFromHex(GetString(annot, ColorKey)) is { } own ? own
            : Native.FPDFAnnot_GetColor(annot, Native.COLORTYPE_Color, &cr, &cg, &cb, &ca2) != 0 ? new PdfColor((byte)cr, (byte)cg, (byte)cb)
            : kind == AnnotationKind.Highlight ? new PdfColor(255, 214, 0)
            : DefaultColor;

        // Deckkraft (/CA) und Füllfarbe (/IC; eigene Kopie aus demselben Grund wie bei der Farbe)
        float ca;
        double opacity;
        fixed (byte* key = "CA\0"u8)
            opacity = Native.FPDFAnnot_GetNumberValue(annot, key, &ca) != 0 && ca is > 0 and <= 1 ? Math.Round(ca, 2) : 1;
        PdfColor? fill = null;
        if (kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse)
            fill = PdfColor.TryFromHex(GetString(annot, FillKey)) is { } ownFill ? ownFill
                : Native.FPDFAnnot_GetColor(annot, Native.COLORTYPE_Interior, &cr, &cg, &cb, &ca2) != 0 ? new PdfColor((byte)cr, (byte)cg, (byte)cb)
                : null;

        float hr, vr, width;
        double lineWidth = Native.FPDFAnnot_GetBorder(annot, &hr, &vr, &width) != 0 && width > 0 ? width : 1;
        double fontSize = 14;
        var contents = GetString(annot, "Contents");

        List<PdfRect>? quads = null;
        List<IReadOnlyList<PdfPoint>>? strokes = null;
        switch (kind)
        {
            case AnnotationKind.Highlight or AnnotationKind.Underline or AnnotationKind.StrikeOut:
                quads = [];
                nuint count = Native.FPDFAnnot_CountAttachmentPoints(annot);
                for (nuint q = 0; q < count; q++)
                {
                    FS_QUADPOINTSF qp;
                    if (Native.FPDFAnnot_GetAttachmentPoints(annot, q, &qp) == 0) continue;
                    var pts = new[] { geo.ToDisplay(qp.X1, qp.Y1), geo.ToDisplay(qp.X2, qp.Y2), geo.ToDisplay(qp.X3, qp.Y3), geo.ToDisplay(qp.X4, qp.Y4) };
                    quads.Add(new PdfRect(pts.Min(p => p.X), pts.Min(p => p.Y), pts.Max(p => p.X), pts.Max(p => p.Y)));
                }
                if (quads.Count == 0) quads.Add(bounds);
                break;

            case AnnotationKind.Ink or AnnotationKind.Line or AnnotationKind.Arrow:
                strokes = [];
                var paths = Native.FPDFAnnot_GetInkListCount(annot).Value;
                for (nuint s = 0; s < paths; s++)
                {
                    var len = Native.FPDFAnnot_GetInkListPath(annot, new CULong(s), null, new CULong(0)).Value;
                    if (len == 0) continue;
                    var buf = new FS_POINTF[(int)len];
                    fixed (FS_POINTF* b = buf) Native.FPDFAnnot_GetInkListPath(annot, new CULong(s), b, new CULong(len));
                    strokes.Add(buf.Select(p => geo.ToDisplay(p.X, p.Y)).ToArray());
                }
                // Linie/Pfeil: der erste Strich ist die Linie (die Spitze wird beim Schreiben neu berechnet)
                if (kind != AnnotationKind.Ink)
                {
                    if (strokes is [{ Count: >= 2 } line, ..]) strokes = [[line[0], line[^1]]];
                    else kind = AnnotationKind.Ink;
                }
                break;

            case AnnotationKind.FreeText:
                (fontSize, color) = ParseDefaultAppearance(GetString(annot, "DA"), color);
                break;
        }

        return new Annotation(id, kind, bounds, color, contents, lineWidth, fontSize, quads, strokes,
            kind == AnnotationKind.FreeText ? 1 : opacity, fill);
    }

    private static readonly Regex DaSize = new(@"([\d.]+)\s+Tf", RegexOptions.CultureInvariant);
    private static readonly Regex DaColor = new(@"([\d.]+)\s+([\d.]+)\s+([\d.]+)\s+rg", RegexOptions.CultureInvariant);

    private static (double Size, PdfColor Color) ParseDefaultAppearance(string da, PdfColor fallback)
    {
        double size = 14;
        var color = new PdfColor(0, 0, 0);
        if (DaSize.Match(da) is { Success: true } m && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0)
            size = s;
        if (DaColor.Match(da) is { Success: true } c)
        {
            byte Comp(int g) => double.TryParse(c.Groups[g].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)
                ? (byte)Math.Clamp(Math.Round(v * 255), 0, 255) : (byte)0; // z. B. „1.2.3“ aus einem kaputten /DA
            color = new PdfColor(Comp(1), Comp(2), Comp(3));
        }
        else if (da.Length == 0) color = fallback;
        return (size, color);
    }

    // ------------------------------------------------------------------ Schreiben
    /// <summary>Verfasser, Änderungs- und Erstellungsdatum, Betreff.</summary>
    private static readonly string[] MetaKeys = ["T", "M", "CreationDate", "Subj"];

    /// <summary>
    /// Angaben entfernter Anmerkungen. Ändern heißt hier entfernen und mit derselben Kennung neu anlegen; auch Rückgängig
    /// legt neu an – so behalten Kommentare anderer Personen ihren Verfasser.
    /// </summary>
    private readonly Dictionary<(int Page, string Id), (string Key, string Value)[]> _annotationMeta = [];

    public void AddAnnotation(int pageIndex, Annotation a)
    {
        if (!a.IsEditable) throw new PdfEditException(Strings.Annot_CannotCreateKind);
        int subtype = a.Kind switch
        {
            AnnotationKind.Highlight => Native.FPDF_ANNOT_HIGHLIGHT,
            AnnotationKind.Underline => Native.FPDF_ANNOT_UNDERLINE,
            AnnotationKind.StrikeOut => Native.FPDF_ANNOT_STRIKEOUT,
            AnnotationKind.Rectangle => Native.FPDF_ANNOT_SQUARE,
            AnnotationKind.Ellipse => Native.FPDF_ANNOT_CIRCLE,
            AnnotationKind.Ink or AnnotationKind.Line or AnnotationKind.Arrow => Native.FPDF_ANNOT_INK,
            AnnotationKind.Note => Native.FPDF_ANNOT_TEXT,
            AnnotationKind.Stamp => Native.FPDF_ANNOT_STAMP,
            _ => Native.FPDF_ANNOT_FREETEXT,
        };
        if (a.Kind == AnnotationKind.Stamp && StampLayout.Lines(a.Contents).Length == 0)
            throw new PdfEditException(Strings.Annot_StampNoText);

        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            var page = LoadPage(pageIndex);
            try
            {
                var geo = new Geometry(page);
                var annot = Native.FPDFPage_CreateAnnot(page, subtype);
                if (annot == 0) throw new PdfEditException(Strings.Annot_CreateFailed);
                bool complete = false;
                try
                {
                    SetString(annot, "NM", a.Id);
                    if (_annotationMeta.TryGetValue((pageIndex, a.Id), out var meta))
                        foreach (var (key, value) in meta) SetString(annot, key, value);
                    SetString(annot, ColorKey, a.Color.ToHex());
                    Native.FPDFAnnot_SetFlags(annot, Native.FPDF_ANNOT_FLAG_PRINT);
                    if (a.Contents.Length > 0) SetString(annot, "Contents", a.Contents);
                    // Der Alphawert von FPDFAnnot_SetColor landet als Deckkraft in /CA.
                    uint alpha = a.HasOpacity ? (uint)Math.Clamp(Math.Round(a.Opacity * 255), 1, 255) : 255;
                    if (a.Kind != AnnotationKind.FreeText)
                        Native.FPDFAnnot_SetColor(annot, Native.COLORTYPE_Color, a.Color.R, a.Color.G, a.Color.B, alpha);
                    if (a.CanFill && a.Fill is { } f)
                    {
                        Native.FPDFAnnot_SetColor(annot, Native.COLORTYPE_Interior, f.R, f.G, f.B, alpha);
                        SetString(annot, FillKey, f.ToHex());
                    }

                    var bounds = a.Bounds;
                    switch (a.Kind)
                    {
                        case AnnotationKind.Highlight or AnnotationKind.Underline or AnnotationKind.StrikeOut:
                            var quads = a.Quads is { Count: > 0 } q ? q : [a.Bounds];
                            foreach (var rect in quads)
                            {
                                var (x1, y1) = geo.ToPage(new PdfPoint(rect.X0, rect.Y0));
                                var (x2, y2) = geo.ToPage(new PdfPoint(rect.X1, rect.Y1));
                                float l = Math.Min(x1, x2), r = Math.Max(x1, x2), b = Math.Min(y1, y2), t = Math.Max(y1, y2);
                                var qp = new FS_QUADPOINTSF { X1 = l, Y1 = t, X2 = r, Y2 = t, X3 = l, Y3 = b, X4 = r, Y4 = b };
                                Native.FPDFAnnot_AppendAttachmentPoints(annot, &qp);
                            }
                            bounds = Union(quads);
                            break;

                        case AnnotationKind.Ink or AnnotationKind.Line or AnnotationKind.Arrow:
                            var strokes = a.Kind == AnnotationKind.Ink ? a.Strokes ?? [] : LineShape.Strokes(a);
                            if (a.Kind != AnnotationKind.Ink)
                            {
                                if (strokes.Count == 0) throw new PdfEditException(Strings.Annot_InkSaveFailed);
                                SetString(annot, ShapeKey, ShapeName(a.Kind));
                            }
                            foreach (var stroke in strokes.Where(s => s.Count > 0))
                            {
                                var pts = stroke.Select(p => { var (x, y) = geo.ToPage(p); return new FS_POINTF { X = x, Y = y }; }).ToArray();
                                fixed (FS_POINTF* pp = pts)
                                    if (Native.FPDFAnnot_AddInkStroke(annot, pp, (nuint)pts.Length) < 0)
                                        throw new PdfEditException(Strings.Annot_InkSaveFailed);
                            }
                            var all = strokes.SelectMany(s => s).ToArray();
                            if (all.Length > 0)
                            {
                                double pad = a.LineWidth / 2 + 1;
                                bounds = new PdfRect(all.Min(p => p.X) - pad, all.Min(p => p.Y) - pad, all.Max(p => p.X) + pad, all.Max(p => p.Y) + pad);
                            }
                            Native.FPDFAnnot_SetBorder(annot, 0, 0, (float)a.LineWidth);
                            break;

                        case AnnotationKind.Rectangle or AnnotationKind.Ellipse:
                            Native.FPDFAnnot_SetBorder(annot, 0, 0, (float)a.LineWidth);
                            break;

                        case AnnotationKind.FreeText:
                            var inv = CultureInfo.InvariantCulture;
                            SetString(annot, "DA", string.Create(inv,
                                $"{a.Color.R / 255.0:0.###} {a.Color.G / 255.0:0.###} {a.Color.B / 255.0:0.###} rg /Helv {a.FontSize:0.##} Tf"));
                            Native.FPDFAnnot_SetBorder(annot, 0, 0, 0);
                            break;
                    }

                    var pageRect = geo.ToPage(bounds);
                    Native.FPDFAnnot_SetRect(annot, &pageRect);
                    if (a.Kind == AnnotationKind.Stamp)
                    {
                        SetString(annot, StampKey, "1");
                        BuildStampAppearance(annot, geo, a);
                    }
                    FailBeforeCompleteForTests?.Invoke(a);
                    complete = true;
                }
                finally
                {
                    // Scheitert der Aufbau mittendrin, darf keine halbe Anmerkung (ohne Rückgängig-Eintrag) bleiben.
                    int index = complete ? -1 : Native.FPDFPage_GetAnnotIndex(page, annot);
                    Native.FPDFPage_CloseAnnot(annot);
                    if (index >= 0) Native.FPDFPage_RemoveAnnot(page, index);
                }
                GenerateAppearances(page);
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>
    /// Erscheinungsbild des Stempels: abgerundeter Rahmen und Text (Helvetica-Bold) in der Stempelfarbe, als Objekte
    /// im Stempel selbst (nicht im Seiteninhalt). Koordinaten über <see cref="Geometry"/> – aufrecht auch auf gedrehten Seiten.
    /// </summary>
    /// <summary>Nur für Tests: simuliert einen Fehler mitten im Aufbau einer Anmerkung.</summary>
    [ThreadStatic] internal static Action<Annotation>? FailBeforeCompleteForTests;

    private void BuildStampAppearance(nint annot, Geometry geo, Annotation a)
    {
        var b = a.Bounds;
        var layout = StampLayout.Layout(a.Contents, b.Width, b.Height);
        (float X, float Y) P(double x, double y) => geo.ToPage(new PdfPoint(b.X0 + x, b.Y0 + y));

        // Rahmen: Rechteck mit abgerundeten Ecken, halbe Strichstärke nach innen versetzt.
        double h = layout.Border / 2, w = b.Width - h, ht = b.Height - h, r = Math.Min(layout.Radius, Math.Min(b.Width, b.Height) / 2 - h);
        const double k = 0.5523; // Kreisnäherung durch Bézierkurven
        var start = P(h + r, h);
        var path = Native.FPDFPageObj_CreateNewPath(start.X, start.Y);
        if (path == 0) throw new PdfEditException(Strings.Annot_StampDrawFailed);
        void Line(double x, double y) { var p = P(x, y); Native.FPDFPath_LineTo(path, p.X, p.Y); }
        void Corner(double x1, double y1, double x2, double y2, double x3, double y3)
        {
            var (p1, p2, p3) = (P(x1, y1), P(x2, y2), P(x3, y3));
            Native.FPDFPath_BezierTo(path, p1.X, p1.Y, p2.X, p2.Y, p3.X, p3.Y);
        }
        Line(w - r, h);
        Corner(w - r + r * k, h, w, h + r - r * k, w, h + r);
        Line(w, ht - r);
        Corner(w, ht - r + r * k, w - r + r * k, ht, w - r, ht);
        Line(h + r, ht);
        Corner(h + r - r * k, ht, h, ht - r + r * k, h, ht - r);
        Line(h, h + r);
        Corner(h, h + r - r * k, h + r - r * k, h, h + r, h);
        Native.FPDFPath_Close(path);
        Native.FPDFPath_SetDrawMode(path, 0, 1);
        Native.FPDFPageObj_SetStrokeColor(path, a.Color.R, a.Color.G, a.Color.B, 255);
        Native.FPDFPageObj_SetStrokeWidth(path, (float)layout.Border);
        if (Native.FPDFAnnot_AppendObject(annot, path) == 0)
        {
            Native.FPDFPageObj_Destroy(path);
            throw new PdfEditException(Strings.Annot_StampDrawFailed);
        }

        // Richtungsvektoren „rechts“ und „oben“ der Anzeige im Seitenraum
        var o = P(0, 0);
        var right = P(100, 0);
        var up = P(0, -100);
        double ax = (right.X - o.X) / 100.0, ay = (right.Y - o.Y) / 100.0, cx = (up.X - o.X) / 100.0, cy = (up.Y - o.Y) / 100.0;
        var fontName = "Helvetica-Bold\0"u8.ToArray();
        foreach (var line in layout.Lines)
        {
            nint text;
            fixed (byte* f = fontName) text = Native.FPDFPageObj_NewTextObj(Doc, f, (float)line.Size);
            if (text == 0) throw new PdfEditException(Strings.Annot_StampTextFailed);
            fixed (char* t = line.Text + "\0")
            {
                if (Native.FPDFText_SetText(text, t) == 0)
                {
                    Native.FPDFPageObj_Destroy(text);
                    throw new PdfEditException(Strings.Annot_StampUnsupportedChars);
                }
            }
            Native.FPDFPageObj_SetFillColor(text, a.Color.R, a.Color.G, a.Color.B, 255);
            var at = P(line.X, line.Baseline);
            Native.FPDFPageObj_Transform(text, ax, ay, cx, cy, at.X, at.Y);
            if (Native.FPDFAnnot_AppendObject(annot, text) == 0)
            {
                Native.FPDFPageObj_Destroy(text);
                throw new PdfEditException(Strings.Annot_StampTextFailed);
            }
        }
    }

    /// <summary>
    /// PDFium erzeugt fehlende Erscheinungsbilder (/AP) beim Rendern. Ein Mini-Rendering sorgt dafür, dass sie sofort
    /// im Dokument stehen – auch wenn die Seite vor dem Speichern nie angezeigt wird (andere Programme zeigen sie dann korrekt).
    /// </summary>
    private static void GenerateAppearances(nint page)
    {
        uint pixel = 0;
        var bmp = Native.FPDFBitmap_CreateEx(1, 1, Native.FPDFBitmap_BGRA, &pixel, 4);
        if (bmp == 0) return;
        Native.FPDF_RenderPageBitmap(bmp, page, 0, 0, 1, 1, 0, Native.FPDF_ANNOT);
        Native.FPDFBitmap_Destroy(bmp);
    }

    public void RemoveAnnotation(int pageIndex, string id)
    {
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            var page = LoadPage(pageIndex);
            try
            {
                var seen = new Dictionary<string, int>();
                int n = Native.FPDFPage_GetAnnotCount(page);
                for (int i = 0; i < n; i++)
                {
                    var annot = Native.FPDFPage_GetAnnot(page, i);
                    if (annot == 0) continue;
                    int popup = -1;
                    bool match;
                    try
                    {
                        match = AnnotationId(annot, seen) == id;
                        if (match)
                        {
                            var meta = MetaKeys.Select(k => (Key: k, Value: GetString(annot, k))).Where(m => m.Value.Length > 0).ToArray();
                            if (meta.Length > 0) _annotationMeta[(pageIndex, id)] = meta;
                            // Zugehöriges Popup (Kommentarfenster fremder Programme) mit entfernen.
                            fixed (byte* key = "Popup\0"u8)
                            {
                                var linked = Native.FPDFAnnot_GetLinkedAnnot(annot, key);
                                if (linked != 0)
                                {
                                    popup = Native.FPDFPage_GetAnnotIndex(page, linked);
                                    Native.FPDFPage_CloseAnnot(linked);
                                }
                            }
                        }
                    }
                    finally
                    {
                        Native.FPDFPage_CloseAnnot(annot);
                    }
                    if (!match) continue;

                    foreach (var idx in new[] { i, popup }.Where(x => x >= 0).OrderDescending())
                        if (Native.FPDFPage_RemoveAnnot(page, idx) == 0)
                            throw new PdfEditException(Strings.Annot_RemoveFailed);
                    return;
                }
                throw new PdfEditException(Strings.Annot_NotFound);
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }
    }

    // ------------------------------------------------------------------ Textauswahl
    public IReadOnlyList<PdfRect> GetTextRects(int pageIndex, PdfPoint from, PdfPoint to) =>
        WithTextPage<IReadOnlyList<PdfRect>>(pageIndex, [], (text, geo) => Range(text, geo, from, to) is var (start, count) ? Rects(text, geo, start, count) : []);

    public TextSpan GetText(int pageIndex, PdfPoint from, PdfPoint to) =>
        WithTextPage(pageIndex, TextSpan.Empty, (text, geo) => Range(text, geo, from, to) is var (start, count)
            ? new TextSpan(Rects(text, geo, start, count), ReadText(text, start, count))
            : TextSpan.Empty);

    public TextSpan GetPageText(int pageIndex) =>
        WithTextPage(pageIndex, TextSpan.Empty, (text, geo) => Native.FPDFText_CountChars(text) is var n and > 0
            ? new TextSpan(Rects(text, geo, 0, n), ReadText(text, 0, n))
            : TextSpan.Empty);

    public IReadOnlyList<TextWord> GetWords(int pageIndex) =>
        WithTextPage<IReadOnlyList<TextWord>>(pageIndex, [], (text, geo) =>
        {
            int n = Native.FPDFText_CountChars(text);
            if (n <= 0) return [];
            var buf = new char[n + 1];
            fixed (char* b = buf) Native.FPDFText_GetText(text, 0, n, b);
            var words = new List<TextWord>();
            var sb = new StringBuilder();
            double x0 = 0, y0 = 0, x1 = 0, y1 = 0;
            void Flush()
            {
                if (sb.Length > 0) words.Add(new TextWord(sb.ToString(), new PdfRect(x0, y0, x1, y1)));
                sb.Clear();
            }
            for (int i = 0; i < n; i++)
            {
                char c = buf[i];
                if (char.IsWhiteSpace(c) || char.IsControl(c) || c is '\uFFFE' or '\uFFFF') { Flush(); continue; }
                double l, r, bo, t;
                if (Native.FPDFText_GetCharBox(text, i, &l, &r, &bo, &t) == 0) { Flush(); continue; }
                var box = geo.ToDisplay((float)l, (float)t, (float)r, (float)bo);
                // Großer Sprung in der Zeile (z. B. Tabellenspalten ohne Leerzeichen) beendet das Wort ebenfalls.
                if (sb.Length > 0 && (box.X0 - x1 > Math.Max(2, (y1 - y0) * 0.6) || box.Y0 > y1 || box.Y1 < y0)) Flush();
                if (sb.Length == 0) { x0 = box.X0; y0 = box.Y0; x1 = box.X1; y1 = box.Y1; }
                else { x0 = Math.Min(x0, box.X0); y0 = Math.Min(y0, box.Y0); x1 = Math.Max(x1, box.X1); y1 = Math.Max(y1, box.Y1); }
                sb.Append(c);
            }
            Flush();
            return words;
        });

    private T WithTextPage<T>(int pageIndex, T empty, Func<nint, Geometry, T> body)
    {
        lock (Pdfium.Sync)
        {
            var page = LoadPage(pageIndex);
            var text = Native.FPDFText_LoadPage(page);
            try
            {
                if (text == 0) return empty;
                return body(text, new Geometry(page));
            }
            finally
            {
                if (text != 0) Native.FPDFText_ClosePage(text);
                Native.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Zeichenbereich zwischen zwei Punkten (Reihenfolge egal); null, wenn kein Text in der Nähe ist.</summary>
    private static (int Start, int Count)? Range(nint text, Geometry geo, PdfPoint from, PdfPoint to)
    {
        int a = CharAt(text, geo, from), b = CharAt(text, geo, to);
        if (a < 0 || b < 0) return null;
        return (Math.Min(a, b), Math.Abs(a - b) + 1);
    }

    private static List<PdfRect> Rects(nint text, Geometry geo, int start, int count)
    {
        int n = Native.FPDFText_CountRects(text, start, count);
        var result = new List<PdfRect>(n);
        for (int i = 0; i < n; i++)
        {
            double l, t, r, bo;
            if (Native.FPDFText_GetRect(text, i, &l, &t, &r, &bo) != 0)
                result.Add(geo.ToDisplay((float)l, (float)t, (float)r, (float)bo));
        }
        return result;
    }

    /// <summary>Text eines Zeichenbereichs. PDFium liefert Zeilenumbrüche als \r\n; Steuerzeichen (z. B. weiche Trennstriche) entfallen.</summary>
    private static string ReadText(nint text, int start, int count)
    {
        var buf = new char[count + 1];
        int len;
        fixed (char* b = buf) len = Native.FPDFText_GetText(text, start, count, b);
        var sb = new StringBuilder(Math.Max(len, 0));
        for (int i = 0; i < len - 1 && i < count; i++)
        {
            char c = buf[i];
            if (c is '\r' or '\n' or '\t' || !char.IsControl(c) && c != '\uFFFE' && c != '\uFFFF') sb.Append(c);
        }
        return sb.ToString().Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
    }

    private static int CharAt(nint text, Geometry geo, PdfPoint p)
    {
        var (x, y) = geo.ToPage(p);
        int hit = Native.FPDFText_GetCharIndexAtPos(text, x, y, 3, 3);
        if (hit >= 0) return hit;

        // Neben dem Text (z. B. rechts vom Zeilenende): nächstgelegenes Zeichen, Zeilenabstand zählt stärker.
        int best = -1, n = Native.FPDFText_CountChars(text);
        double bestDist = double.MaxValue;
        for (int i = 0; i < n; i++)
        {
            double l, r, b, t;
            if (Native.FPDFText_GetCharBox(text, i, &l, &r, &b, &t) == 0 || r <= l) continue;
            double dx = x < l ? l - x : x > r ? x - r : 0;
            double dy = y < b ? b - y : y > t ? y - t : 0;
            if (dy > 30) continue; // nur Text auf (fast) gleicher Höhe
            double d = dx * dx + 9 * dy * dy;
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    // ------------------------------------------------------------------ Hilfen
    private static PdfRect Union(IEnumerable<PdfRect> rects)
    {
        var list = rects.ToList();
        return new PdfRect(list.Min(r => r.X0), list.Min(r => r.Y0), list.Max(r => r.X1), list.Max(r => r.Y1));
    }

    private static string GetString(nint annot, string key)
    {
        var k = Encoding.ASCII.GetBytes(key + "\0");
        fixed (byte* kp = k)
        {
            var len = (int)Native.FPDFAnnot_GetStringValue(annot, kp, null, new CULong(0)).Value;
            if (len <= 2) return "";
            var buf = new char[len / 2];
            fixed (char* b = buf) Native.FPDFAnnot_GetStringValue(annot, kp, b, new CULong((nuint)len));
            return new string(buf, 0, buf.Length - 1);
        }
    }

    private static void SetString(nint annot, string key, string value)
    {
        var k = Encoding.ASCII.GetBytes(key + "\0");
        fixed (byte* kp = k)
        fixed (char* v = value + "\0")
            Native.FPDFAnnot_SetStringValue(annot, kp, v);
    }
}
