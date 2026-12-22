using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Lesezeichen (Gliederung). PDFium kann sie nur lesen – geänderte Lesezeichen hält das Dokument deshalb selbst
/// (Seitenindex + Zielpunkt im Seitenraum) und schreibt sie beim Speichern mit <see cref="PdfOutlineWriter"/> als
/// normale /Outlines in die Datei, die jedes PDF-Programm anzeigt.
/// </summary>
internal sealed unsafe partial class PdfiumDocument
{
    /// <summary>Geänderte Lesezeichen; null = die der Datei (PDFium) gelten.</summary>
    private List<PdfOutlineWriter.Item>? _outline;

    /// <summary>Zählt das Neuöffnen nach dem Speichern: danach enthält die Datei andere Lesezeichen als vorher.</summary>
    private int _fileVersion;

    /// <summary>
    /// Stand vor <see cref="SetOutline"/>: geänderte Lesezeichen, oder „die der Datei“ – samt Kopie, falls die Datei
    /// inzwischen (durch Speichern) andere enthält.
    /// </summary>
    private sealed record OutlineState(List<PdfOutlineWriter.Item>? Changed, int FileVersion, List<PdfOutlineWriter.Item> Copy);

    public IReadOnlyList<OutlineItem> GetOutline()
    {
        lock (Pdfium.Sync)
        {
            var geometry = new Dictionary<int, nint>();
            try
            {
                if (_outline is not null) return _outline.Select(i => ToOutlineItem(i, geometry)).ToList();
                var visited = new HashSet<nint>();
                int budget = 100_000;
                return ReadOutline(0, 0, visited, ref budget, geometry);
            }
            finally
            {
                foreach (var page in geometry.Values) if (page != 0) Native.FPDF_ClosePage(page);
            }
        }
    }

    public object SetOutline(IReadOnlyList<OutlineItem> outline)
    {
        lock (Pdfium.Sync)
        {
            if (IsEncrypted) throw new PdfEditException(Strings.Outline_Encrypted);
            var previous = _outline is { } changed
                ? new OutlineState(changed, _fileVersion, changed)
                : new OutlineState(null, _fileVersion, ToWriterItems(GetOutline()));
            _outline = ToWriterItems(outline);
            return previous;
        }
    }

    public void RestoreOutline(object state)
    {
        if (state is not OutlineState s) throw new ArgumentException("Fremder Stand", nameof(state));
        lock (Pdfium.Sync) _outline = s.Changed ?? (s.FileVersion == _fileVersion ? null : s.Copy);
    }

    private List<PdfOutlineWriter.Item> ToWriterItems(IReadOnlyList<OutlineItem> outline)
    {
        var pages = new Dictionary<int, nint>();
        try
        {
            int count = Native.FPDF_GetPageCount(Doc);
            return outline.Select(i => ToWriterItem(i, count, pages, 0)).ToList();
        }
        finally
        {
            foreach (var page in pages.Values) if (page != 0) Native.FPDF_ClosePage(page);
        }
    }

    /// <summary>Seitenindizes der geänderten Lesezeichen nach Seitenoperationen nachführen (-1 = Seite gelöscht).</summary>
    /// <remarks>Links auf den gerade eingefügten Seiten bleiben aus, siehe <see cref="PlaceInsertedLinks"/>.</remarks>
    private void RemapOutline(Func<int, int> map, int inserted = 0, int insertedCount = 0)
    {
        RemapLinks(map, inserted, insertedCount);
        RemapPageLabels(map);
        if (_outline is null) return;
        static PdfOutlineWriter.Item Remap(PdfOutlineWriter.Item item, Func<int, int> map) =>
            item with { Page = item.Page < 0 ? -1 : map(item.Page), Children = item.Children.Select(c => Remap(c, map)).ToList() };
        _outline = _outline.Select(i => Remap(i, map)).ToList();
    }

    private nint GeometryPage(int index, Dictionary<int, nint> pages)
    {
        if (!pages.TryGetValue(index, out var page))
        {
            page = Native.FPDF_LoadPage(Doc, index);
            pages[index] = page;
        }
        return page;
    }

    private PdfOutlineWriter.Item ToWriterItem(OutlineItem item, int pageCount, Dictionary<int, nint> pages, int depth)
    {
        if (depth > 32) throw new PdfEditException(Strings.Outline_TooDeep);
        int page = item.PageIndex >= 0 && item.PageIndex < pageCount ? item.PageIndex : -1;
        double? x = null, y = null;
        if (page >= 0 && item.Top is { } top && GeometryPage(page, pages) is var p and not 0)
        {
            var (px, py) = new Geometry(p).ToPage(new PdfPoint(0, top));
            (x, y) = (px, py);
        }
        var title = string.Join(' ', (item.Title ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return new PdfOutlineWriter.Item(title, page, x, y, item.Children.Select(c => ToWriterItem(c, pageCount, pages, depth + 1)).ToList());
    }

    private OutlineItem ToOutlineItem(PdfOutlineWriter.Item item, Dictionary<int, nint> pages)
    {
        double? top = null;
        if (item.Page >= 0 && item.Y is { } y && GeometryPage(item.Page, pages) is var p and not 0)
            top = new Geometry(p).ToDisplay(item.X ?? 0, y).Y;
        return new OutlineItem(item.Title, item.Page, item.Children.Select(c => ToOutlineItem(c, pages)).ToList(), top);
    }

    private List<OutlineItem> ReadOutline(nint parent, int depth, HashSet<nint> visited, ref int budget, Dictionary<int, nint> pages)
    {
        var items = new List<OutlineItem>();
        if (depth > 32) return items; // Schutz vor zyklischen/defekten Gliederungen
        for (var bm = Native.FPDFBookmark_GetFirstChild(Doc, parent); bm != 0 && budget-- > 0; bm = Native.FPDFBookmark_GetNextSibling(Doc, bm))
        {
            if (!visited.Add(bm)) break;
            var dest = Native.FPDFBookmark_GetDest(Doc, bm);
            if (dest == 0 && Native.FPDFBookmark_GetAction(bm) is var action and not 0)
                dest = Native.FPDFAction_GetDest(Doc, action);
            int page = dest != 0 ? Native.FPDFDest_GetDestPageIndex(Doc, dest) : -1;
            double? top = null;
            if (page >= 0)
            {
                int hasX, hasY, hasZoom;
                float x, y, zoom;
                if (Native.FPDFDest_GetLocationInPage(dest, &hasX, &hasY, &hasZoom, &x, &y, &zoom) != 0 && hasY != 0
                    && GeometryPage(page, pages) is var p and not 0)
                    top = Math.Max(0, new Geometry(p).ToDisplay(hasX != 0 ? x : 0, y).Y);
            }
            items.Add(new OutlineItem(ReadTitle(bm), page, ReadOutline(bm, depth + 1, visited, ref budget, pages), top));
        }
        return items;
    }

    private static string ReadTitle(nint bookmark)
    {
        var len = (int)Native.FPDFBookmark_GetTitle(bookmark, null, new CULong(0)).Value;
        if (len <= 2) return "";
        var buf = new byte[len];
        fixed (byte* p = buf) Native.FPDFBookmark_GetTitle(bookmark, p, new CULong((nuint)len));
        return Encoding.Unicode.GetString(buf, 0, len - 2);
    }
}

/// <summary>
/// Schreibt Lesezeichen als /Outlines in eine von PDFium geschriebene Datei: neuer Gliederungsbaum, Katalog verweist
/// darauf, alte (nicht mehr erreichbare) Gliederungsobjekte fallen weg – auch die Titel gelöschter Lesezeichen.
/// </summary>
internal static class PdfOutlineWriter
{
    /// <summary>Lesezeichen mit Ziel im Seitenraum (PDF-Koordinaten); X/Y null = Seitenanfang.</summary>
    internal sealed record Item(string Title, int Page, double? X, double? Y, IReadOnlyList<Item> Children);

    public static byte[] Apply(byte[] pdf, IReadOnlyList<Item> items, int pageCount)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            var trailer = PdfSyntax.ParseDict(file.Trailer);
            if (trailer.Any(e => e.Key == "Encrypt")) throw Fail();
            if (!PdfSyntax.TryReference(trailer.FirstOrDefault(e => e.Key == "Root").Value ?? "", out int root, out _)) throw Fail();
            var catalog = PdfSyntax.ParseDict(file.Body(root) ?? throw Fail());
            if (!PdfSyntax.TryReference(catalog.FirstOrDefault(e => e.Key == "Pages").Value ?? "", out int pagesRoot, out int pagesGen)) throw Fail();
            var pageRefs = new List<string>();
            CollectPages(file, pagesRoot, pagesGen, pageRefs, [], 0);
            if (pageRefs.Count != pageCount) throw Fail();

            var bodies = new Dictionary<int, string>();
            int next = file.Size;
            var entries = catalog.Where(e => e.Key != "Outlines").ToList();
            if (items.Count > 0)
            {
                int outlines = next++;
                var (first, last) = WriteLevel(items, outlines, pageRefs, bodies, ref next);
                bodies[outlines] = $"<< /Type /Outlines /First {first} 0 R /Last {last} 0 R /Count {items.Count} >>";
                entries.Add(("Outlines", $"{outlines} 0 R"));
            }
            bodies[root] = PdfSyntax.BuildDict(entries);
            return file.Write(bodies);
        }
        catch (FormatException) { throw Fail(); }
    }

    /// <summary>Geschwister einer Ebene schreiben; liefert erste und letzte Objektnummer.</summary>
    private static (int First, int Last) WriteLevel(IReadOnlyList<Item> items, int parent, List<string> pageRefs, Dictionary<int, string> bodies, ref int next)
    {
        var nums = new int[items.Count];
        for (int i = 0; i < items.Count; i++) nums[i] = next++;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var sb = new StringBuilder("<< /Title ").Append(Utf16Hex(item.Title)).Append(" /Parent ").Append(parent).Append(" 0 R");
            if (i > 0) sb.Append(" /Prev ").Append(nums[i - 1]).Append(" 0 R");
            if (i + 1 < items.Count) sb.Append(" /Next ").Append(nums[i + 1]).Append(" 0 R");
            if (item.Children.Count > 0)
            {
                var (first, last) = WriteLevel(item.Children, nums[i], pageRefs, bodies, ref next);
                // Negative Anzahl: Unterpunkte zugeklappt (wie die meisten PDF-Programme es beim Öffnen erwarten)
                sb.Append(" /First ").Append(first).Append(" 0 R /Last ").Append(last).Append(" 0 R /Count -").Append(item.Children.Count);
            }
            if (item.Page >= 0 && item.Page < pageRefs.Count)
            {
                sb.Append(" /Dest [").Append(pageRefs[item.Page]);
                if (item.Y is { } y) sb.Append(" /XYZ ").Append(Num(item.X ?? 0)).Append(' ').Append(Num(y)).Append(" null]");
                else sb.Append(" /Fit]");
            }
            bodies[nums[i]] = sb.Append(" >>").ToString();
        }
        return (nums[0], nums[^1]);
    }

    /// <summary>Verweise („n g R“) aller Seiten in Seitenreihenfolge; die Anzahl muss stimmen.</summary>
    internal static List<string> PageRefs(PdfObjectFile file, int pageCount, Func<Exception> fail)
    {
        var trailer = PdfSyntax.ParseDict(file.Trailer);
        if (trailer.Any(e => e.Key == "Encrypt")) throw fail();
        if (!PdfSyntax.TryReference(trailer.FirstOrDefault(e => e.Key == "Root").Value ?? "", out int root, out _)) throw fail();
        var catalog = PdfSyntax.ParseDict(file.Body(root) ?? throw fail());
        if (!PdfSyntax.TryReference(catalog.FirstOrDefault(e => e.Key == "Pages").Value ?? "", out int pagesRoot, out int pagesGen)) throw fail();
        var pageRefs = new List<string>();
        try { CollectPages(file, pagesRoot, pagesGen, pageRefs, [], 0); }
        catch (PdfSaveException) { throw fail(); }
        if (pageRefs.Count != pageCount) throw fail();
        return pageRefs;
    }

    private static void CollectPages(PdfObjectFile file, int num, int gen, List<string> pages, HashSet<int> visited, int depth)
    {
        if (depth > 64 || !visited.Add(num)) throw Fail();
        var dict = PdfSyntax.ParseDict(file.Body(num) ?? throw Fail());
        var kids = dict.FirstOrDefault(e => e.Key == "Kids").Value;
        if (kids is null)
        {
            pages.Add($"{num} {gen} R");
            return;
        }
        if (PdfSyntax.TryReference(kids, out int arrayNum, out _)) kids = file.Body(arrayNum) ?? throw Fail();
        foreach (var (kid, kidGen) in PdfObjectFile.ReferencesWithGen(kids)) CollectPages(file, kid, kidGen, pages, visited, depth + 1);
    }

    internal static string Utf16Hex(string s)
    {
        var sb = new StringBuilder("<FEFF");
        foreach (var b in Encoding.BigEndianUnicode.GetBytes(s)) sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
        return sb.Append('>').ToString();
    }

    private static string Num(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

    private static PdfSaveException Fail() =>
        new(Strings.Outline_WriteFailed);
}
