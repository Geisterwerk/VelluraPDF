using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Links lesen und anlegen (fpdf_doc.h, fpdf_text.h, fpdf_annot.h): Link-Anmerkungen mit Ziel im Dokument (/Dest oder /GoTo) bzw. /URI, dazu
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

    /// <summary>
    /// Eigenschaft neu angelegter Links mit Ziel im Dokument: „Seite“ oder „Seite y“ (y in PDF-Koordinaten der Zielseite).
    /// PDFium kann kein /Dest schreiben; beim Speichern macht <see cref="PdfLinkWriter"/> daraus ein echtes Ziel.
    /// </summary>
    internal const string PendingDestKey = "VelluraDest";
    private bool _pendingLinks; // seit dem letzten Speichern Links mit PendingDestKey angelegt

    private void ReadLinkAnnotations(nint page, Geometry geo, List<PdfLink> result, Dictionary<int, nint> targets)
    {
        int count = Native.FPDFPage_GetAnnotCount(page);
        for (int i = 0; i < count && result.Count < MaxLinksPerPage; i++)
        {
            var annot = Native.FPDFPage_GetAnnot(page, i);
            if (annot == 0) continue;
            try
            {
                if (Native.FPDFAnnot_GetSubtype(annot) != Native.FPDF_ANNOT_LINK) continue;
                if (ReadLink(annot, geo, targets) is { } link) result.Add(link);
            }
            finally
            {
                Native.FPDFPage_CloseAnnot(annot);
            }
        }
    }

    private PdfLink? ReadLink(nint annot, Geometry geo, Dictionary<int, nint> targets)
    {
        FS_RECTF r;
        if (Native.FPDFAnnot_GetRect(annot, &r) == 0) return null;
        var bounds = geo.ToDisplay(r.Left, r.Top, r.Right, r.Bottom);
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;
        var id = LinkId(annot, bounds);

        if (GetString(annot, PendingDestKey) is { Length: > 0 } pending)
        {
            if (!TryParsePending(pending, out int pPage, out double? pY) || pPage < 0 || pPage >= PageCount) return null;
            double? top = null;
            if (pY is { } y)
            {
                if (!targets.TryGetValue(pPage, out var tp)) targets[pPage] = tp = Native.FPDF_LoadPage(Doc, pPage);
                if (tp != 0) top = Math.Max(0, new Geometry(tp).ToDisplay(0, (float)y).Y);
            }
            return new PdfLink(bounds, pPage, top) { Id = id };
        }

        var link = Native.FPDFAnnot_GetLink(annot);
        if (link == 0) return null;
        var action = Native.FPDFLink_GetAction(link);
        uint type = action != 0 ? (uint)Native.FPDFAction_GetType(action).Value : 0;
        if (type == Native.PDFACTION_URI)
            return ReadUri(action) is { } uri ? new PdfLink(bounds, Uri: uri) { Id = id } : null;
        // Ohne Aktion: /Dest direkt am Link; mit /GoTo-Aktion: deren Ziel. Andere Aktionen ignorieren.
        if (action != 0 && type != Native.PDFACTION_GOTO) return null;
        var dest = Native.FPDFLink_GetDest(Doc, link);
        if (dest == 0 && action != 0) dest = Native.FPDFAction_GetDest(Doc, action);
        if (dest == 0) return null;
        int target = Native.FPDFDest_GetDestPageIndex(Doc, dest);
        if (target < 0 || target >= PageCount) return null;
        return new PdfLink(bounds, target, DestTop(dest, target, targets)) { Id = id };
    }

    /// <summary>/NM, sonst aus der Lage abgeleitet (vorhandene Links haben meist keinen Namen).</summary>
    private static string LinkId(nint annot, PdfRect bounds) =>
        GetString(annot, "NM") is { Length: > 0 } nm ? nm
            : string.Create(CultureInfo.InvariantCulture, $"link@{bounds.X0:0.#},{bounds.Y0:0.#},{bounds.X1:0.#},{bounds.Y1:0.#}");

    internal static bool TryParsePending(string value, out int page, out double? y)
    {
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        page = -1;
        y = null;
        if (parts.Length is < 1 or > 2 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out page)) return false;
        if (parts.Length == 2)
        {
            if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || !double.IsFinite(v)) return false;
            y = v;
        }
        return true;
    }

    private static string PendingValue(int page, double? y) =>
        y is { } v ? string.Create(CultureInfo.InvariantCulture, $"{page} {Math.Round(v, 2):0.##}") : page.ToString(CultureInfo.InvariantCulture);

    public void AddLink(int pageIndex, PdfLink link)
    {
        if (string.IsNullOrEmpty(link.Id)) throw new ArgumentException("Id fehlt", nameof(link));
        bool toPage = link.Uri is null;
        lock (Pdfium.Sync)
        {
            // Sprungziele schreibt erst das Speichern hinein – das geht bei verschlüsselten Dateien nicht.
            if (toPage && Native.FPDF_GetSecurityHandlerRevision(Doc) != -1) throw new PdfEditException(Strings.Link_EncryptedTarget);
            if (toPage && (link.PageIndex < 0 || link.PageIndex >= Native.FPDF_GetPageCount(Doc))) throw new PdfEditException(Strings.Link_InvalidTarget);
            ReleaseFormPage();
            var page = LoadPage(pageIndex);
            nint target = 0;
            try
            {
                var geo = new Geometry(page);
                var annot = Native.FPDFPage_CreateAnnot(page, Native.FPDF_ANNOT_LINK);
                if (annot == 0) throw new PdfEditException(Strings.Annot_CreateFailed);
                bool complete = false;
                try
                {
                    var rect = geo.ToPage(link.Bounds);
                    Native.FPDFAnnot_SetRect(annot, &rect);
                    Native.FPDFAnnot_SetBorder(annot, 0, 0, 0); // ohne /Border zeichnen manche Programme einen schwarzen Rahmen
                    SetString(annot, "NM", link.Id);
                    if (link.Uri is { } uri)
                    {
                        if (Native.FPDFAnnot_SetURI(annot, uri) == 0) throw new PdfEditException(Strings.Annot_CreateFailed);
                    }
                    else
                    {
                        double? y = null;
                        if (link.Top is { } top)
                        {
                            target = link.PageIndex == pageIndex ? 0 : Native.FPDF_LoadPage(Doc, link.PageIndex);
                            var tGeo = new Geometry(target != 0 ? target : page);
                            y = tGeo.ToPage(new PdfPoint(0, top)).Y;
                        }
                        SetString(annot, PendingDestKey, PendingValue(link.PageIndex, y));
                        _pendingLinks = true;
                    }
                    complete = true;
                }
                finally
                {
                    int index = complete ? -1 : Native.FPDFPage_GetAnnotIndex(page, annot);
                    Native.FPDFPage_CloseAnnot(annot);
                    if (index >= 0) Native.FPDFPage_RemoveAnnot(page, index);
                }
            }
            finally
            {
                if (target != 0) Native.FPDF_ClosePage(target);
                Native.FPDF_ClosePage(page);
            }
        }
    }

    public PdfLink? RemoveLink(int pageIndex, string id)
    {
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            var page = LoadPage(pageIndex);
            var targets = new Dictionary<int, nint>();
            try
            {
                var geo = new Geometry(page);
                int count = Native.FPDFPage_GetAnnotCount(page);
                for (int i = 0; i < count; i++)
                {
                    var annot = Native.FPDFPage_GetAnnot(page, i);
                    if (annot == 0) continue;
                    PdfLink? link = null;
                    try
                    {
                        if (Native.FPDFAnnot_GetSubtype(annot) == Native.FPDF_ANNOT_LINK && ReadLink(annot, geo, targets) is { } l && l.Id == id)
                            link = l;
                    }
                    finally
                    {
                        Native.FPDFPage_CloseAnnot(annot);
                    }
                    if (link is null) continue;
                    if (Native.FPDFPage_RemoveAnnot(page, i) == 0) throw new PdfEditException(Strings.Annot_RemoveFailed);
                    return link;
                }
                return null;
            }
            finally
            {
                foreach (var p in targets.Values) if (p != 0) Native.FPDF_ClosePage(p);
                Native.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>Links mit Ziel im Dokument: Seite, Position in deren Anmerkungen, Zielseite und Höhe in PDF-Koordinaten.</summary>
    private sealed record LinkTargets(IReadOnlyList<(int Page, int Annot, int Target, double? Y)> Links);

    /// <summary>
    /// Links von und zu den Seiten merken: Werden sie gelöscht und aus einer Kopie wiederhergestellt, sind es neue
    /// Seitenobjekte, und die Ziele zeigen ins Leere. null, wenn es keine gibt.
    /// </summary>
    private LinkTargets? CaptureLinkTargets(IReadOnlyCollection<int> pages)
    {
        var links = new List<(int, int, int, double?)>();
        for (int p = 0, n = Native.FPDF_GetPageCount(Doc); p < n; p++)
            ForEachLink(Doc, p, (index, annot) =>
            {
                if (LinkTarget(Doc, annot) is var (target, y) && (pages.Contains(p) || pages.Contains(target))) links.Add((p, index, target, y));
            });
        return links.Count > 0 ? new LinkTargets(links) : null;
    }

    public void RestoreLinkTargets(object state)
    {
        if (state is not LinkTargets s) return;
        lock (Pdfium.Sync)
        {
            if (IsEncrypted) return; // Ziele schreibt erst das Speichern hinein – das geht hier nicht
            foreach (var page in s.Links.GroupBy(l => l.Page))
                ForEachLink(Doc, page.Key, (index, annot) =>
                {
                    foreach (var link in page.Where(l => l.Annot == index)) SetString(annot, PendingDestKey, PendingValue(link.Target, link.Y));
                });
            _pendingLinks = true;
        }
    }

    /// <summary>
    /// Nach dem Kopieren von Seiten in <paramref name="target"/> (Seite <paramref name="order"/>[i] → i): PDFium lässt
    /// Linkziele weg, die es beim Kopieren noch nicht kannte, und vorgemerkte Ziele neuer Links zählen Seiten der Quelle.
    /// Beides als Ziel in der Kopie vormerken. true, wenn etwas vorzumerken war.
    /// </summary>
    private bool CarryLinks(nint target, int[] order)
    {
        bool any = false;
        for (int i = 0; i < order.Length; i++)
        {
            var links = new Dictionary<int, (bool Pending, (int Page, double? Y)? Target)>();
            ForEachLink(Doc, order[i], (index, annot) =>
            {
                bool pending = GetString(annot, PendingDestKey).Length > 0;
                var dest = LinkTarget(Doc, annot);
                if (pending || dest is not null) links[index] = (pending, dest);
            });
            if (links.Count == 0) continue;
            ForEachLink(target, i, (index, annot) =>
            {
                if (!links.TryGetValue(index, out var link)) return;
                int page = link.Target is { } t ? Array.IndexOf(order, t.Page) : -1;
                if (!link.Pending && (page < 0 || LinkTarget(target, annot)?.Page == page)) return; // Ziel fehlt oder stimmt schon
                SetString(annot, PendingDestKey, page < 0 ? "" : PendingValue(page, link.Target!.Value.Y));
                any = true;
            });
        }
        return any;
    }

    /// <summary>
    /// Vorgemerkte Ziele auf eingefügten Seiten zählen Seiten der Kopie: um <paramref name="offset"/> verschieben. null =
    /// verwerfen, ebenso in verschlüsselten Dokumenten, in die sich Ziele nicht schreiben lassen.
    /// </summary>
    private void PlaceInsertedLinks(int first, int count, int? offset)
    {
        for (int p = first; p < first + count; p++)
            ForEachLink(Doc, p, (_, annot) =>
            {
                if (GetString(annot, PendingDestKey) is not { Length: > 0 } v) return;
                bool valid = TryParsePending(v, out int page, out double? y) && page >= 0;
                SetString(annot, PendingDestKey, valid && offset is { } by && !IsEncrypted ? PendingValue(page + by, y) : "");
                _pendingLinks |= !IsEncrypted;
            });
    }

    private static void ForEachLink(nint doc, int pageIndex, Action<int, nint> visit)
    {
        var page = Native.FPDF_LoadPage(doc, pageIndex);
        if (page == 0) return;
        try
        {
            for (int i = 0, n = Native.FPDFPage_GetAnnotCount(page); i < n; i++)
            {
                var annot = Native.FPDFPage_GetAnnot(page, i);
                if (annot == 0) continue;
                try { if (Native.FPDFAnnot_GetSubtype(annot) == Native.FPDF_ANNOT_LINK) visit(i, annot); }
                finally { Native.FPDFPage_CloseAnnot(annot); }
            }
        }
        finally
        {
            Native.FPDF_ClosePage(page);
        }
    }

    /// <summary>Zielseite und Höhe (PDF-Koordinaten) eines Links; null ohne Ziel im Dokument.</summary>
    private static (int Page, double? Y)? LinkTarget(nint doc, nint annot)
    {
        if (GetString(annot, PendingDestKey) is { Length: > 0 } pending)
            return TryParsePending(pending, out int page, out double? top) && page >= 0 ? (page, top) : null;
        var link = Native.FPDFAnnot_GetLink(annot);
        if (link == 0) return null;
        var action = Native.FPDFLink_GetAction(link);
        if (action != 0 && (uint)Native.FPDFAction_GetType(action).Value != Native.PDFACTION_GOTO) return null;
        var dest = Native.FPDFLink_GetDest(doc, link);
        if (dest == 0 && action != 0) dest = Native.FPDFAction_GetDest(doc, action);
        int target = dest == 0 ? -1 : Native.FPDFDest_GetDestPageIndex(doc, dest);
        if (target < 0) return null;
        int hasX, hasY, hasZoom;
        float x, y, zoom;
        bool position = Native.FPDFDest_GetLocationInPage(dest, &hasX, &hasY, &hasZoom, &x, &y, &zoom) != 0 && hasY != 0;
        return (target, position ? y : null);
    }

    /// <summary>Ziele neu angelegter Links nach Seitenoperationen nachführen (-1 = Seite gelöscht).</summary>
    private void RemapLinks(Func<int, int> map, int skip, int skipCount)
    {
        if (!_pendingLinks) return;
        int pages = Native.FPDF_GetPageCount(Doc);
        for (int p = 0; p < pages; p++)
        {
            if (p >= skip && p < skip + skipCount) continue;
            var page = Native.FPDF_LoadPage(Doc, p);
            if (page == 0) continue;
            try
            {
                int count = Native.FPDFPage_GetAnnotCount(page);
                for (int i = 0; i < count; i++)
                {
                    var annot = Native.FPDFPage_GetAnnot(page, i);
                    if (annot == 0) continue;
                    try
                    {
                        if (Native.FPDFAnnot_GetSubtype(annot) != Native.FPDF_ANNOT_LINK) continue;
                        if (GetString(annot, PendingDestKey) is not { Length: > 0 } v || !TryParsePending(v, out int target, out double? y)) continue;
                        int mapped = target < 0 ? -1 : map(target);
                        if (mapped != target) SetString(annot, PendingDestKey, PendingValue(mapped, y));
                    }
                    finally
                    {
                        Native.FPDFPage_CloseAnnot(annot);
                    }
                }
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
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

/// <summary>
/// Macht beim Speichern aus vorgemerkten Sprungzielen neu angelegter Links (/VelluraDest) echte /Dest-Einträge –
/// PDFium bietet dafür keine Funktion. Ziele auf gelöschte Seiten fallen weg (der Link bleibt ohne Wirkung).
/// </summary>
internal static class PdfLinkWriter
{
    public static byte[] Apply(byte[] pdf, int pageCount)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            var pageRefs = PdfOutlineWriter.PageRefs(file, pageCount, Fail);
            var bodies = new Dictionary<int, string>();
            var key = "/" + PdfiumDocument.PendingDestKey;
            foreach (int num in file.Objects)
            {
                if (file.Body(num) is not { } body || !body.Contains(key, StringComparison.Ordinal) || !body.TrimStart().StartsWith("<<", StringComparison.Ordinal)) continue;
                if (body.Contains("endstream", StringComparison.Ordinal)) continue;
                var dict = PdfSyntax.ParseDict(body);
                var pending = dict.FirstOrDefault(e => e.Key == PdfiumDocument.PendingDestKey).Value;
                if (pending is null) continue;
                if (PdfSyntax.DecodeString(pending).Length == 0)
                {
                    // Vormerkung aufgehoben: nur den Hilfseintrag entfernen
                    bodies[num] = PdfSyntax.BuildDict(dict.Where(e => e.Key != PdfiumDocument.PendingDestKey));
                    continue;
                }
                var entries = dict.Where(e => e.Key is not (PdfiumDocument.PendingDestKey or "Dest" or "A")).ToList();
                if (PdfiumDocument.TryParsePending(PdfSyntax.DecodeString(pending), out int page, out double? y) && page >= 0 && page < pageRefs.Count)
                    entries.Add(("Dest", y is { } v
                        ? $"[{pageRefs[page]} /XYZ null {Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture)} null]"
                        : $"[{pageRefs[page]} /Fit]"));
                bodies[num] = PdfSyntax.BuildDict(entries);
            }
            return bodies.Count == 0 ? pdf : file.Write(bodies);
        }
        catch (FormatException) { throw Fail(); }
    }

    private static PdfSaveException Fail() => new(Strings.Link_WriteFailed);
}
