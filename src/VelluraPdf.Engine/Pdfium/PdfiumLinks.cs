using System.Runtime.InteropServices;
using System.Text;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Links lesen (fpdf_doc.h, fpdf_text.h): Link-Anmerkungen mit Ziel im Dokument (/Dest oder /GoTo) bzw. /URI, dazu
/// Adressen, die nur als Text auf der Seite stehen (PDFium erkennt „http(s)://“, „www.“ und E-Mail-Adressen).
/// /GoToR, /Launch und JavaScript werden bewusst nicht geliefert – ein Klick soll keine Dateien öffnen oder Programme starten.
/// </summary>
internal sealed unsafe partial class PdfiumDocument
{
    private const int MaxLinksPerPage = 2000;

    public IReadOnlyList<PdfLink> GetLinks(int pageIndex)
    {
        lock (Pdfium.Sync)
        {
            var page = LoadPage(pageIndex);
            try
            {
                var geo = new Geometry(page);
                var result = new List<PdfLink>();
                var targets = new Dictionary<int, nint>(); // Zielseiten, für die Umrechnung der Sprungposition
                try
                {
                    ReadLinkAnnotations(page, geo, result, targets);
                }
                finally
                {
                    foreach (var p in targets.Values) if (p != 0) Native.FPDF_ClosePage(p);
                }
                int annotationLinks = result.Count;
                ReadWebLinks(page, geo, result, annotationLinks);
                return result;
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }
    }

    private void ReadLinkAnnotations(nint page, Geometry geo, List<PdfLink> result, Dictionary<int, nint> targets)
    {
        int pos = 0;
        nint link;
        while (result.Count < MaxLinksPerPage && Native.FPDFLink_Enumerate(page, &pos, &link) != 0)
        {
            FS_RECTF r;
            if (link == 0 || Native.FPDFLink_GetAnnotRect(link, &r) == 0) continue;
            var bounds = geo.ToDisplay(r.Left, r.Top, r.Right, r.Bottom);
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;

            var action = Native.FPDFLink_GetAction(link);
            uint type = action != 0 ? (uint)Native.FPDFAction_GetType(action).Value : 0;
            if (type == Native.PDFACTION_URI)
            {
                if (ReadUri(action) is { } uri) result.Add(new PdfLink(bounds, Uri: uri));
                continue;
            }
            // Ohne Aktion: /Dest direkt am Link; mit /GoTo-Aktion: deren Ziel. Andere Aktionen ignorieren.
            if (action != 0 && type != Native.PDFACTION_GOTO) continue;
            var dest = Native.FPDFLink_GetDest(Doc, link);
            if (dest == 0 && action != 0) dest = Native.FPDFAction_GetDest(Doc, action);
            if (dest == 0) continue;
            int target = Native.FPDFDest_GetDestPageIndex(Doc, dest);
            if (target < 0 || target >= PageCount) continue;
            result.Add(new PdfLink(bounds, target, DestTop(dest, target, targets)));
        }
    }

    /// <summary>Zielposition (Anzeige-Koordinaten der Zielseite) oder null = Seitenanfang.</summary>
    private double? DestTop(nint dest, int target, Dictionary<int, nint> targets)
    {
        int hasX, hasY, hasZoom;
        float x, y, zoom;
        if (Native.FPDFDest_GetLocationInPage(dest, &hasX, &hasY, &hasZoom, &x, &y, &zoom) == 0 || hasY == 0) return null;
        if (!targets.TryGetValue(target, out var page))
            targets[target] = page = Native.FPDF_LoadPage(Doc, target);
        if (page == 0) return null;
        return Math.Max(0, new Geometry(page).ToDisplay(hasX != 0 ? x : 0, y).Y);
    }

    private string? ReadUri(nint action)
    {
        int len = (int)Native.FPDFAction_GetURIPath(Doc, action, null, new CULong(0)).Value;
        if (len <= 1 || len > 64 * 1024) return null;
        var buf = new byte[len];
        fixed (byte* p = buf) Native.FPDFAction_GetURIPath(Doc, action, p, new CULong((nuint)len));
        // Laut Spezifikation 7-Bit-ASCII; manche Erzeuger schreiben UTF-8 hinein.
        var uri = Encoding.UTF8.GetString(buf, 0, len - 1).Trim();
        return uri.Length > 0 ? uri : null;
    }

    /// <summary>Als Text geschriebene Adressen; übersprungen, wo schon eine Link-Anmerkung liegt.</summary>
    private void ReadWebLinks(nint page, Geometry geo, List<PdfLink> result, int annotationLinks)
    {
        var text = Native.FPDFText_LoadPage(page);
        if (text == 0) return;
        var links = Native.FPDFLink_LoadWebLinks(text);
        try
        {
            if (links == 0) return;
            int n = Native.FPDFLink_CountWebLinks(links);
            for (int i = 0; i < n && result.Count < MaxLinksPerPage; i++)
            {
                int chars = Native.FPDFLink_GetURL(links, i, null, 0);
                if (chars <= 1 || chars > 8192) continue;
                var buf = new char[chars];
                fixed (char* b = buf) Native.FPDFLink_GetURL(links, i, b, chars);
                var url = new string(buf, 0, chars - 1).Trim();
                if (url.Length == 0) continue;
                int rects = Native.FPDFLink_CountRects(links, i);
                for (int k = 0; k < rects; k++)
                {
                    double l, t, r, bo;
                    if (Native.FPDFLink_GetRect(links, i, k, &l, &t, &r, &bo) == 0) continue;
                    var bounds = geo.ToDisplay((float)l, (float)t, (float)r, (float)bo);
                    if (bounds.Width <= 0 || bounds.Height <= 0) continue;
                    if (Overlaps(result, annotationLinks, bounds)) continue;
                    result.Add(new PdfLink(bounds, Uri: url));
                }
            }
        }
        finally
        {
            if (links != 0) Native.FPDFLink_CloseWebLinks(links);
            Native.FPDFText_ClosePage(text);
        }
    }

    private static bool Overlaps(List<PdfLink> links, int count, PdfRect b)
    {
        for (int i = 0; i < count; i++)
        {
            var a = links[i].Bounds;
            double w = Math.Min(a.X1, b.X1) - Math.Max(a.X0, b.X0), h = Math.Min(a.Y1, b.Y1) - Math.Max(a.Y0, b.Y0);
            if (w > 0 && h > 0 && w * h >= 0.5 * b.Width * b.Height) return true;
        }
        return false;
    }
}
