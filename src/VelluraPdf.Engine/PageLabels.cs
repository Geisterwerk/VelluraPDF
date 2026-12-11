using System.Globalization;
using System.Text;

namespace VelluraPdf.Engine;

/// <summary>Zahlenformat einer Seitenbeschriftung (PDF <c>/S</c>); <see cref="None"/> = nur das Präfix.</summary>
public enum PageNumberStyle { Decimal, LowerRoman, UpperRoman, LowerLetters, UpperLetters, None }

/// <summary>
/// Ein Bereich eigener Seitennummern ab <see cref="StartPage"/> (Index ab 0) bis zum nächsten Bereich:
/// Präfix + fortlaufende Zahl ab <see cref="Start"/> im gewählten Format – z. B. „i, ii, iii“ oder „A-1, A-2“.
/// </summary>
public sealed record PageLabelRange(int StartPage, PageNumberStyle Style, string Prefix = "", int Start = 1);

/// <summary>Seitenbeschriftungen berechnen und auflösen (rein, ohne PDFium).</summary>
public static class PageLabels
{
    /// <summary>Beschriftung der Seite; ohne Bereiche die Seitenzahl (ab 1).</summary>
    public static string Format(IReadOnlyList<PageLabelRange> ranges, int page)
    {
        PageLabelRange? range = null;
        foreach (var r in ranges)
            if (r.StartPage <= page && (range is null || r.StartPage >= range.StartPage)) range = r;
        if (range is null) return (page + 1).ToString(CultureInfo.InvariantCulture);
        int n = range.Start + page - range.StartPage;
        return range.Prefix + Number(range.Style, n);
    }

    /// <summary>Alle Beschriftungen; null, wenn keine Bereiche festgelegt sind.</summary>
    public static IReadOnlyList<string>? All(IReadOnlyList<PageLabelRange> ranges, int pageCount) =>
        ranges.Count == 0 ? null : Enumerable.Range(0, pageCount).Select(p => Format(ranges, p)).ToList();

    public static string Number(PageNumberStyle style, int n) => style switch
    {
        PageNumberStyle.Decimal => n.ToString(CultureInfo.InvariantCulture),
        PageNumberStyle.UpperRoman => Roman(n),
        PageNumberStyle.LowerRoman => Roman(n).ToLowerInvariant(),
        PageNumberStyle.UpperLetters => Letters(n),
        PageNumberStyle.LowerLetters => Letters(n).ToLowerInvariant(),
        _ => "",
    };

    /// <summary>Römische Zahl (1–3999; darüber Dezimal, wie die meisten Programme).</summary>
    public static string Roman(int n)
    {
        if (n <= 0 || n >= 4000) return n.ToString(CultureInfo.InvariantCulture);
        ReadOnlySpan<int> values = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
        string[] symbols = ["M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I"];
        var sb = new StringBuilder();
        for (int i = 0; i < values.Length; i++)
            while (n >= values[i]) { sb.Append(symbols[i]); n -= values[i]; }
        return sb.ToString();
    }

    /// <summary>Buchstaben nach PDF-Norm: A … Z, dann AA … ZZ, AAA … (Buchstabe wiederholt).</summary>
    public static string Letters(int n)
    {
        if (n <= 0) return n.ToString(CultureInfo.InvariantCulture);
        n = Math.Min(n, 26 * 100);
        return new string((char)('A' + (n - 1) % 26), (n - 1) / 26 + 1);
    }

    /// <summary>
    /// Seite zu einer Eingabe: zuerst eine passende Beschriftung (genau, dann ohne Groß-/Kleinschreibung),
    /// sonst die Seitenzahl 1 … <paramref name="pageCount"/>. null = nichts gefunden.
    /// </summary>
    public static int? Find(IReadOnlyList<string>? labels, int pageCount, string input)
    {
        input = input.Trim();
        if (input.Length == 0) return null;
        if (labels is not null)
        {
            for (int i = 0; i < labels.Count; i++) if (labels[i] == input) return i;
            for (int i = 0; i < labels.Count; i++) if (string.Equals(labels[i], input, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return int.TryParse(input, NumberStyles.Integer, CultureInfo.CurrentCulture, out int n) && n >= 1 && n <= pageCount ? n - 1 : null;
    }

    /// <summary>
    /// Bereiche aufräumen: sortiert, je Startseite nur der letzte, Startseiten 0 … pageCount-1, Startzahl ≥ 1.
    /// Fehlt ein Bereich ab Seite 0, beginnt das Dokument mit normalen Seitenzahlen (PDF verlangt Seite 0).
    /// </summary>
    public static IReadOnlyList<PageLabelRange> Normalize(IEnumerable<PageLabelRange> ranges, int pageCount)
    {
        var list = ranges
            .Where(r => r.StartPage >= 0 && r.StartPage < Math.Max(1, pageCount))
            .GroupBy(r => r.StartPage).Select(g => g.Last())
            .OrderBy(r => r.StartPage)
            .Select(r => r with { Start = Math.Max(1, r.Start), Prefix = r.Prefix ?? "" })
            .ToList();
        if (list.Count > 0 && list[0].StartPage != 0) list.Insert(0, new PageLabelRange(0, PageNumberStyle.Decimal));
        return list;
    }

    /// <summary>Nach Seitenoperationen: Startseiten über <paramref name="map"/> nachführen (-1 = gelöscht → nächste erhaltene Seite).</summary>
    public static IReadOnlyList<PageLabelRange> Remap(IReadOnlyList<PageLabelRange> ranges, Func<int, int> map, int oldPageCount, int newPageCount)
    {
        var result = new List<PageLabelRange>();
        foreach (var r in ranges)
        {
            int target = -1;
            for (int p = r.StartPage; p < oldPageCount && target < 0; p++) target = map(p);
            if (target >= 0) result.Add(r with { StartPage = r.StartPage == 0 ? 0 : target });
        }
        return Normalize(result, newPageCount);
    }

    /// <summary>Bereiche verschieben, als würden ab <paramref name="at"/> <paramref name="added"/> Seiten eingefügt.</summary>
    public static IReadOnlyList<PageLabelRange> Shift(IReadOnlyList<PageLabelRange> ranges, int at, int added) =>
        ranges.Select(r => r.StartPage >= at && r.StartPage > 0 ? r with { StartPage = r.StartPage + added } : r).ToList();
}
