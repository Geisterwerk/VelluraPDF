using System.Runtime.InteropServices;

namespace VelluraPdf.Engine.Pdfium;

internal sealed unsafe partial class PdfiumDocument
{
    public IReadOnlyList<PdfRect> GetImageAreas(int pageIndex)
    {
        lock (Pdfium.Sync)
        {
            var page = LoadPage(pageIndex);
            try
            {
                var geo = new Geometry(page);
                var areas = new List<PdfRect>();
                int count = Native.FPDFPage_CountObjects(page);
                for (int k = 0; k < count; k++)
                    CollectImageAreas(Native.FPDFPage_GetObject(page, k), (1, 0, 0, 1, 0, 0), geo, areas, 0);
                return areas;
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }
    }

    private static void CollectImageAreas(nint obj, (double A, double B, double C, double D, double E, double F) p,
        Geometry geo, List<PdfRect> areas, int depth)
    {
        if (obj == 0 || depth > 16) return;
        FS_MATRIX m;
        if (Native.FPDFPageObj_GetMatrix(obj, &m) == 0) return;
        // Objekt-Matrix × Matrix des umgebenden Formulars (Zeilenvektoren wie im PDF)
        var t = (A: m.A * p.A + m.B * p.C, B: m.A * p.B + m.B * p.D,
                 C: m.C * p.A + m.D * p.C, D: m.C * p.B + m.D * p.D,
                 E: m.E * p.A + m.F * p.C + p.E, F: m.E * p.B + m.F * p.D + p.F);
        switch (Native.FPDFPageObj_GetType(obj))
        {
            case Native.FPDF_PAGEOBJ_IMAGE:
            {
                // Einheitsquadrat des Bildes → Seite → Anzeige
                var corners = new[] { (0.0, 0.0), (1.0, 0.0), (0.0, 1.0), (1.0, 1.0) }
                    .Select(c => geo.ToDisplay(c.Item1 * t.A + c.Item2 * t.C + t.E, c.Item1 * t.B + c.Item2 * t.D + t.F))
                    .ToArray();
                var r = new PdfRect(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y));
                if (r.Width > 1 && r.Height > 1) areas.Add(r);
                break;
            }
            case Native.FPDF_PAGEOBJ_FORM:
            {
                int count = Native.FPDFFormObj_CountObjects(obj);
                for (int k = 0; k < count; k++)
                    CollectImageAreas(Native.FPDFFormObj_GetObject(obj, new CULong((nuint)k)), t, geo, areas, depth + 1);
                break;
            }
        }
    }
}
