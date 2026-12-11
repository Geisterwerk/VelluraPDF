using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Eigene Seitennummern (<c>/PageLabels</c>). PDFium liest sie nur seitenweise und schreibt sie nicht – die Bereiche
/// werden deshalb aus der Datei gelesen, geänderte im Dokument gehalten und beim Speichern mit
/// <see cref="PdfPageLabelWriter"/> geschrieben. Seitenoperationen führen die Startseiten nach.
/// </summary>
internal sealed unsafe partial class PdfiumDocument
{
    /// <summary>Geänderte Bereiche; null = die der Datei gelten.</summary>
    private IReadOnlyList<PageLabelRange>? _pageLabels;
    private (int Version, IReadOnlyList<PageLabelRange> Ranges)? _fileLabels;

    public IReadOnlyList<PageLabelRange> GetPageLabelRanges()
    {
        lock (Pdfium.Sync) return _pageLabels ?? FileLabels();
    }

    public IReadOnlyList<string>? GetPageLabels()
    {
        lock (Pdfium.Sync)
        {
            int count = Native.FPDF_GetPageCount(Doc);
            if (_pageLabels is not null || !IsEncrypted) return PageLabels.All(_pageLabels ?? FileLabels(), count);
            // verschlüsselt: Bereiche lassen sich nicht aus den Bytes lesen – PDFium liefert die Texte je Seite
            var labels = new string?[count];
            for (int i = 0; i < count; i++) labels[i] = NativeLabel(i);
            return labels.All(l => l is null) ? null : labels.Select((l, i) => l ?? (i + 1).ToString(CultureInfo.InvariantCulture)).ToList();
        }
    }

    public void SetPageLabelRanges(IReadOnlyList<PageLabelRange> ranges)
    {
        lock (Pdfium.Sync)
        {
            if (IsEncrypted) throw new PdfEditException(Strings.Labels_Encrypted);
            _pageLabels = PageLabels.Normalize(ranges, Native.FPDF_GetPageCount(Doc));
        }
    }

    /// <summary>Nach Seitenoperationen (aus <see cref="RemapOutline"/>): auch Bereiche der Datei werden dabei übernommen.</summary>
    private void RemapPageLabels(Func<int, int> map)
    {
        if (_pageLabels is null && (IsEncrypted || FileLabels().Count == 0)) return;
        _pageLabels = PageLabels.Remap(_pageLabels ?? FileLabels(), map, int.MaxValue, Native.FPDF_GetPageCount(Doc));
    }

    private IReadOnlyList<PageLabelRange> FileLabels()
    {
        if (IsEncrypted) return [];
        if (_fileLabels is { } cached && cached.Version == _fileVersion) return cached.Ranges;
        IReadOnlyList<PageLabelRange> ranges;
        try
        {
            ReleaseFormPage();
            using var ms = new MemoryStream();
            PdfStreamWriter.Save(Doc, ms, Native.FPDF_NO_INCREMENTAL);
            ranges = PdfPageLabelWriter.Read(ms.ToArray());
        }
        catch (Exception e) when (e is PdfException or FormatException) { ranges = []; }
        _fileLabels = (_fileVersion, ranges);
        return ranges;
    }

    private string? NativeLabel(int index)
    {
        var size = (int)Native.FPDF_GetPageLabel(Doc, index, null, new CULong(0)).Value;
        if (size <= 2) return null;
        var buffer = new byte[size];
        fixed (byte* p = buffer) Native.FPDF_GetPageLabel(Doc, index, p, new CULong((nuint)size));
        return Encoding.Unicode.GetString(buffer, 0, size - 2);
    }
}

/// <summary>Liest und schreibt den Zahlenbaum <c>/PageLabels</c> im Katalog.</summary>
internal static class PdfPageLabelWriter
{
    private static PdfSaveException Fail() => new(Strings.Labels_Failed);

    public static byte[] Apply(byte[] pdf, IReadOnlyList<PageLabelRange> ranges)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            var (root, catalog) = Catalog(file);
            var entries = catalog.Where(e => e.Key != "PageLabels").ToList();
            if (ranges.Count > 0)
            {
                var nums = new StringBuilder("<< /Nums [");
                foreach (var r in ranges)
                {
                    nums.Append(' ').Append(r.StartPage.ToString(CultureInfo.InvariantCulture)).Append(" <<");
                    if (Style(r.Style) is { } s) nums.Append(" /S /").Append(s);
                    if (r.Prefix.Length > 0) nums.Append(" /P ").Append(PdfOutlineWriter.Utf16Hex(r.Prefix));
                    if (r.Start != 1) nums.Append(" /St ").Append(r.Start.ToString(CultureInfo.InvariantCulture));
                    nums.Append(" >>");
                }
                entries.Add(("PageLabels", nums.Append(" ] >>").ToString()));
            }
            return file.Write(new Dictionary<int, string> { [root] = PdfSyntax.BuildDict(entries) });
        }
        catch (FormatException) { throw Fail(); }
    }

    /// <summary>Bereiche aus der Datei (leer, wenn keine); wirft bei kaputter Struktur <see cref="FormatException"/>.</summary>
    public static IReadOnlyList<PageLabelRange> Read(byte[] pdf)
    {
        var file = PdfObjectFile.Parse(pdf, Fail);
        var (_, catalog) = Catalog(file);
        if (catalog.FirstOrDefault(e => e.Key == "PageLabels").Value is not { } tree) return [];
        var result = new List<PageLabelRange>();
        int budget = 10_000;
        Walk(file, tree, result, 0, ref budget);
        return result.OrderBy(r => r.StartPage).ToList();
    }

    private static void Walk(PdfObjectFile file, string value, List<PageLabelRange> result, int depth, ref int budget)
    {
        if (depth > 32 || --budget < 0) return;
        var node = PdfSyntax.ParseDict(Resolve(file, value));
        if (node.FirstOrDefault(e => e.Key == "Nums").Value is { } numsValue)
        {
            var items = PdfSyntax.ArrayItems(Resolve(file, numsValue));
            for (int i = 0; i + 1 < items.Count; i += 2)
            {
                if (!int.TryParse(items[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int start) || start < 0) continue;
                var dict = PdfSyntax.ParseDict(Resolve(file, items[i + 1]));
                string Get(string key) => dict.FirstOrDefault(e => e.Key == key).Value ?? "";
                var style = Get("S").Trim() switch
                {
                    "/D" => PageNumberStyle.Decimal,
                    "/R" => PageNumberStyle.UpperRoman,
                    "/r" => PageNumberStyle.LowerRoman,
                    "/A" => PageNumberStyle.UpperLetters,
                    "/a" => PageNumberStyle.LowerLetters,
                    _ => PageNumberStyle.None,
                };
                var prefix = Get("P") is { Length: > 0 } p ? PdfSyntax.DecodeString(Resolve(file, p)) : "";
                int st = int.TryParse(Resolve(file, Get("St")).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 1 ? n : 1;
                result.Add(new PageLabelRange(start, style, prefix, st));
            }
        }
        if (node.FirstOrDefault(e => e.Key == "Kids").Value is { } kids)
            foreach (var kid in PdfSyntax.ArrayItems(Resolve(file, kids))) Walk(file, kid, result, depth + 1, ref budget);
    }

    private static string Resolve(PdfObjectFile file, string value) =>
        PdfSyntax.TryReference(value, out int num, out _) ? file.Body(num) ?? "" : value;

    private static (int Root, List<(string Key, string Value)> Catalog) Catalog(PdfObjectFile file)
    {
        var trailer = PdfSyntax.ParseDict(file.Trailer);
        if (trailer.Any(e => e.Key == "Encrypt")) throw Fail();
        if (!PdfSyntax.TryReference(trailer.FirstOrDefault(e => e.Key == "Root").Value ?? "", out int root, out _)) throw Fail();
        return (root, PdfSyntax.ParseDict(file.Body(root) ?? throw Fail()));
    }

    private static string? Style(PageNumberStyle style) => style switch
    {
        PageNumberStyle.Decimal => "D",
        PageNumberStyle.UpperRoman => "R",
        PageNumberStyle.LowerRoman => "r",
        PageNumberStyle.UpperLetters => "A",
        PageNumberStyle.LowerLetters => "a",
        _ => null,
    };
}

internal static partial class PdfSyntax
{
    /// <summary>Elemente eines Arrays „[ … ]“ als Rohtext; Verweise „n g R“ bleiben ein Element.</summary>
    public static List<string> ArrayItems(string s)
    {
        var items = new List<string>();
        int i = SkipWhite(s, 0);
        if (i >= s.Length || s[i] != '[') throw new FormatException("Array erwartet");
        i++;
        while (true)
        {
            i = SkipWhite(s, i);
            if (i >= s.Length) throw new FormatException("Array nicht beendet");
            if (s[i] == ']') return items;
            int end = SkipValue(s, i);
            // „12 0 R“: drei Werte, die zusammen einen Verweis bilden
            int j = SkipWhite(s, end);
            if (j < s.Length && char.IsDigit(s[i]) && char.IsDigit(s[j]))
            {
                int k = SkipWhite(s, SkipValue(s, j));
                if (k < s.Length && s[k] == 'R' && (k + 1 >= s.Length || !char.IsLetterOrDigit(s[k + 1]))) end = k + 1;
            }
            items.Add(s[i..end].Trim());
            i = end;
        }
    }
}
