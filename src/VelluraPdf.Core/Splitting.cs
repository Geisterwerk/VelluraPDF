using System.Globalization;
using System.Text;

namespace VelluraPdf.Core;

/// <summary>Zusammenhängender Seitenbereich (0-basiert, inklusiv). Start &gt; End bedeutet absteigende Reihenfolge.</summary>
public readonly record struct PageSpan(int Start, int End)
{
    public IEnumerable<int> Pages()
    {
        int step = End >= Start ? 1 : -1;
        for (int i = Start; ; i += step)
        {
            yield return i;
            if (i == End) yield break;
        }
    }

    public int Count => Math.Abs(End - Start) + 1;
}

/// <summary>Parser für Seitenangaben wie „1-3, 5, 8-“ (1-basiert, wie in der Oberfläche angezeigt).</summary>
public static class PageRanges
{
    /// <summary>
    /// Zerlegt die Angabe in Bereiche. Erlaubt: „5“, „1-3“, „8-“ (bis Ende), „-3“ (ab Anfang), „5-3“ (rückwärts),
    /// getrennt durch Komma oder Semikolon. Wirft <see cref="FormatException"/> mit einer Meldung für Nutzer.
    /// </summary>
    public static IReadOnlyList<PageSpan> Parse(string? text, int pageCount)
    {
        if (pageCount <= 0) throw new FormatException(Strings.Split_NoPages);
        if (string.IsNullOrWhiteSpace(text)) throw new FormatException(Strings.Split_EnterPages);

        var spans = new List<PageSpan>();
        foreach (var raw in text.Split([',', ';'], StringSplitOptions.TrimEntries))
        {
            if (raw.Length == 0) continue;
            var part = raw.Replace('–', '-').Replace('—', '-').Replace(" ", "");
            int dash = part.IndexOf('-');
            int start, end;
            if (dash < 0)
            {
                start = end = Number(part, raw, pageCount);
            }
            else
            {
                if (part.IndexOf('-', dash + 1) >= 0) throw new FormatException(string.Format(Strings.Split_InvalidRange, raw));
                var left = part[..dash];
                var right = part[(dash + 1)..];
                if (left.Length == 0 && right.Length == 0) throw new FormatException(string.Format(Strings.Split_InvalidRange, raw));
                start = left.Length == 0 ? 1 : Number(left, raw, pageCount);
                end = right.Length == 0 ? pageCount : Number(right, raw, pageCount);
            }
            spans.Add(new PageSpan(start - 1, end - 1));
        }
        if (spans.Count == 0) throw new FormatException(Strings.Split_EnterPages);
        return spans;
    }

    /// <summary>Alle Seiten der Angabe in Reihenfolge (0-basiert).</summary>
    public static int[] ParseFlat(string? text, int pageCount) => Parse(text, pageCount).SelectMany(s => s.Pages()).ToArray();

    private static int Number(string s, string raw, int pageCount)
    {
        if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n))
            throw new FormatException(string.Format(Strings.Split_InvalidPage, raw));
        if (n < 1 || n > pageCount)
            throw new FormatException(string.Format(Strings.Split_PageNotFound, n, pageCount));
        return n;
    }

    /// <summary>0-basierte Seiten kompakt als 1-basierte Angabe formatieren, z. B. „1-3, 5“.</summary>
    public static string Format(IEnumerable<int> pages)
    {
        var sb = new StringBuilder();
        int? start = null, prev = null;
        void Flush()
        {
            if (start is null) return;
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(start + 1);
            if (prev != start) sb.Append('-').Append(prev + 1);
        }
        foreach (var p in pages)
        {
            if (prev is { } q && p == q + 1) { prev = p; continue; }
            Flush();
            start = prev = p;
        }
        Flush();
        return sb.ToString();
    }
}

public enum SplitMode
{
    /// <summary>Gewählte Seiten in eine Datei.</summary>
    Extract,
    /// <summary>Alle N Seiten eine neue Datei.</summary>
    EveryN,
    /// <summary>Jeder Bereich (durch Komma getrennt) wird eine Datei.</summary>
    Ranges,
    /// <summary>Jede Seite eine Datei.</summary>
    SinglePages,
}

/// <summary>Eine zu schreibende Datei: Zielpfad und Seiten (0-basiert, in dieser Reihenfolge).</summary>
public sealed record SplitPart(string Path, IReadOnlyList<int> Pages);

public static class SplitPlanner
{
    /// <summary>
    /// Plant die Ausgabedateien. Für <see cref="SplitMode.Extract"/> ist <paramref name="extractPath"/> der vollständige Zielpfad;
    /// sonst entstehen Dateien „{baseName}_TeilNN.pdf“ bzw. „{baseName}_SeiteNNN.pdf“ in <paramref name="folder"/>.
    /// Wirft <see cref="FormatException"/> bei ungültigen Angaben.
    /// </summary>
    public static IReadOnlyList<SplitPart> Plan(SplitMode mode, int pageCount, string? ranges, int everyN,
                                                string folder, string baseName, string? extractPath = null)
    {
        if (pageCount <= 0) throw new FormatException(Strings.Split_NoPages);
        baseName = SanitizeFileName(baseName);
        if (baseName.Length == 0) baseName = Strings.Split_DefaultBaseName;

        switch (mode)
        {
            case SplitMode.Extract:
            {
                var pages = PageRanges.ParseFlat(ranges, pageCount);
                var path = extractPath ?? System.IO.Path.Combine(folder, string.Format(Strings.Split_ExtractFileName, baseName));
                return [new SplitPart(path, pages)];
            }
            case SplitMode.EveryN:
            {
                if (everyN < 1) throw new FormatException(Strings.Split_MinPagesPerFile);
                int parts = (pageCount + everyN - 1) / everyN;
                var width = Math.Max(2, Digits(parts));
                return Enumerable.Range(0, parts)
                    .Select(k => new SplitPart(
                        System.IO.Path.Combine(folder, string.Format(Strings.Split_PartFileName, baseName, (k + 1).ToString(new string('0', width)))),
                        Enumerable.Range(k * everyN, Math.Min(everyN, pageCount - k * everyN)).ToArray()))
                    .ToArray();
            }
            case SplitMode.Ranges:
            {
                var spans = PageRanges.Parse(ranges, pageCount);
                var width = Math.Max(2, Digits(spans.Count));
                return spans
                    .Select((s, k) => new SplitPart(
                        System.IO.Path.Combine(folder, string.Format(Strings.Split_PartFileName, baseName, (k + 1).ToString(new string('0', width)))),
                        s.Pages().ToArray()))
                    .ToArray();
            }
            case SplitMode.SinglePages:
            {
                var width = Math.Max(3, Digits(pageCount));
                return Enumerable.Range(0, pageCount)
                    .Select(i => new SplitPart(
                        System.IO.Path.Combine(folder, string.Format(Strings.Split_PageFileName, baseName, (i + 1).ToString(new string('0', width)))),
                        new[] { i }))
                    .ToArray();
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    private static int Digits(int n) => n.ToString(CultureInfo.InvariantCulture).Length;

    /// <summary>Entfernt Zeichen, die in Dateinamen auf irgendeiner Plattform ungültig sind.</summary>
    public static string SanitizeFileName(string name)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var sb = new StringBuilder(name.Length);
        foreach (var c in name.Trim()) sb.Append(invalid.Contains(c) || char.IsControl(c) ? '_' : c);
        return sb.ToString().TrimEnd('.', ' ');
    }
}
