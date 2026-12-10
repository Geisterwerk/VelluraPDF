using System.Text.RegularExpressions;
using VelluraPdf.Engine;

namespace VelluraPdf.Core;

/// <summary>Einstellungen der Überschriften-Erkennung.</summary>
/// <param name="MaxLevels">Wie viele Gliederungsebenen (1–4) übernommen werden.</param>
/// <param name="IncludeBold">Auch fett gesetzte Zeilen in Textgröße als (unterste) Überschriften werten.</param>
public sealed record HeadingOptions(int MaxLevels = 3, bool IncludeBold = true);

/// <summary>Eine erkannte Überschrift: Ebene (0 = oberste), Text, Seite und Oberkante (Anzeige-Koordinaten).</summary>
public sealed record Heading(int Level, string Title, int PageIndex, double Top);

/// <summary>
/// Erkennt Überschriften an der Schrift. Aufeinanderfolgende Zeilen gleicher Schrift bilden Blöcke; Kandidaten sind Schriften,
/// die deutlich größer als der Fließtext sind, und (auf Wunsch) fette Schriften ab drei Vierteln der Textgröße – auch kleinere
/// wie „Übung 1.2:“. Eine Schrift zählt nur, wenn ihre Blöcke überwiegend wie Überschriften aussehen (kurz, groß beginnend,
/// keine Sätze); so fallen fett oder größer gesetzte Absätze heraus. Kopf- und Fußzeilen (gleicher Text an gleicher Stelle
/// auf vielen Seiten) werden übergangen. Jede verbleibende Schrift ist eine Ebene, die größte die oberste.
/// </summary>
public static partial class HeadingPlanner
{
    public const int MaxTitleLength = 150;
    private const double LargerFactor = 1.15;   // ab hier „größer als der Fließtext“
    private const double SmallBoldFactor = 0.75; // fette Schrift ab diesem Anteil der Textgröße
    private const double MinHeadingShare = 0.7;  // so viele Blöcke einer Schrift müssen wie Überschriften aussehen
    private const int MaxWords = 20, MaxLines = 3;

    public static IReadOnlyList<Heading> Detect(IReadOnlyList<IReadOnlyList<TextLine>> pages, HeadingOptions options)
    {
        double body = BodySize(pages);
        if (body <= 0) return [];
        var repeated = Repeated(pages);

        // 1. Blöcke: aufeinanderfolgende Zeilen gleicher Schrift mit normalem Zeilenabstand
        var blocks = new List<Block>();
        for (int p = 0; p < pages.Count; p++)
        {
            Block? open = null;
            if (pages[p].Count == 0) continue;
            double top = pages[p].Min(l => l.Bounds.Y0), bottom = pages[p].Max(l => l.Bounds.Y1);
            foreach (var line in pages[p])
            {
                if (IsRepeated(repeated, line, top, bottom) || !line.Text.Any(char.IsLetter)) { open = null; continue; } // Kopfzeile, Seitenzahl
                var style = new Style(Math.Round(line.FontSize * 2) / 2, line.Bold);
                if (open is not null && open.Style == style && line.Bounds.Y0 >= open.Last.Bounds.Y0
                    && line.Bounds.Y0 - open.Last.Bounds.Y1 < line.FontSize * 0.8)
                {
                    open.Text = JoinLines(open.Text, line.Text);
                    open.Last = line;
                    open.Lines++;
                    continue;
                }
                open = new Block(style, p, line.Bounds.Y0, line.Text, line);
                blocks.Add(open);
            }
        }

        // 2. Schriften, die als Überschriften taugen
        bool Candidate(Style s) => s.Size >= body * LargerFactor || (options.IncludeBold && s.Bold && s.Size >= body * SmallBoldFactor);
        var styles = blocks.Where(b => Candidate(b.Style)).GroupBy(b => b.Style)
            .Where(g => g.Count(LooksLikeHeading) >= g.Count() * MinHeadingShare)
            .Select(g => g.Key)
            .OrderByDescending(s => s.Size).ThenByDescending(s => s.Bold)
            .Take(Math.Clamp(options.MaxLevels, 1, 4))
            .Select((s, i) => (s, i)).ToDictionary(x => x.s, x => x.i);

        return blocks.Where(b => styles.ContainsKey(b.Style) && LooksLikeHeading(b))
                     .Select(b => new Heading(styles[b.Style], CleanTitle(b.Text), b.Page, b.Top)).ToList();
    }
    /// <summary>Gliederung aus Überschriften; Ebenen ohne übergeordnete Überschrift rücken nach oben.</summary>
    public static IReadOnlyList<OutlineItem> BuildOutline(IReadOnlyList<Heading> headings)
    {
        var root = new List<OutlineItem>();
        var stack = new List<(int Level, List<OutlineItem> Children)>();
        foreach (var h in headings)
        {
            while (stack.Count > 0 && stack[^1].Level >= h.Level) stack.RemoveAt(stack.Count - 1);
            var children = new List<OutlineItem>();
            var item = new OutlineItem(h.Title, h.PageIndex, children, Math.Max(0, h.Top - 6));
            (stack.Count > 0 ? stack[^1].Children : root).Add(item);
            stack.Add((h.Level, children));
        }
        return root;
    }

    /// <summary>Häufigste Schriftgröße, gewichtet nach Zeichen – die des Fließtexts.</summary>
    public static double BodySize(IReadOnlyList<IReadOnlyList<TextLine>> pages) =>
        pages.SelectMany(p => p).GroupBy(l => Math.Round(l.FontSize * 2) / 2)
             .Select(g => (Size: g.Key, Chars: g.Sum(l => l.Text.Length)))
             .OrderByDescending(x => x.Chars).ThenBy(x => x.Size).Select(x => x.Size).FirstOrDefault();

    /// <summary>Kurz, beginnt groß oder mit einer Ziffer, kein Satz und keine Aufzählung mitten im Absatz.</summary>
    private static bool LooksLikeHeading(Block block)
    {
        var text = block.Text;
        if (block.Lines > MaxLines || text.Length < 2 || text.Length > MaxTitleLength) return false;
        if (NumberOnly().IsMatch(text)) return false;                            // „Seite 3“, „- 12 -“
        int words = text.Split(' ').Length;
        if (words > MaxWords) return false;
        if (text.FirstOrDefault(char.IsLetterOrDigit) is var first && char.IsLower(first)) return false; // Fortsetzung eines Absatzes
        if (text[^1] is ',' or ';') return false;                                // Anrede, Aufzählung
        return !(text[^1] == '.' && words > 4 && !text.EndsWith("..."));         // ganzer Satz
    }

    /// <summary>
    /// Kopf- und Fußzeilen: gleicher Text an gleicher Stelle auf mindestens drei Seiten und einem Viertel aller Seiten. In der
    /// obersten und untersten Zeile einer Seite dürfen sich dabei Zahlen unterscheiden („Kapitel 1 – Seite 7“); weiter innen
    /// nicht, sonst fielen gleich gebaute Überschriften wie „Übung 1.2“ an gleicher Stelle heraus.
    /// </summary>
    private static HashSet<(string, int)> Repeated(IReadOnlyList<IReadOnlyList<TextLine>> pages)
    {
        int min = Math.Max(3, pages.Count / 4);
        return pages.SelectMany(KeysOf).GroupBy(k => k).Where(g => g.Count() >= min).Select(g => g.Key).ToHashSet();

        static IEnumerable<(string, int)> KeysOf(IReadOnlyList<TextLine> lines)
        {
            if (lines.Count == 0) return [];
            double top = lines.Min(l => l.Bounds.Y0), bottom = lines.Max(l => l.Bounds.Y1);
            return lines.SelectMany(l => Edge(l, top, bottom) ? [ExactKey(l), Key(l)] : new[] { ExactKey(l) }).Distinct();
        }
    }

    private static bool Edge(TextLine line, double top, double bottom) => line.Bounds.Y0 - top < 3 || bottom - line.Bounds.Y1 < 3;

    private static (string, int) ExactKey(TextLine line) => (line.Text.ToLowerInvariant(), (int)Math.Round(line.Bounds.Y0 / 12));
    private static (string, int) Key(TextLine line) => ("#" + Digits().Replace(line.Text, "#").ToLowerInvariant(), (int)Math.Round(line.Bounds.Y0 / 12));

    private static bool IsRepeated(HashSet<(string, int)> repeated, TextLine line, double top, double bottom) =>
        repeated.Contains(ExactKey(line)) || (Edge(line, top, bottom) && repeated.Contains(Key(line)));

    private static string CleanTitle(string text) => text.TrimEnd(':', ' ').Trim();

    private static string JoinLines(string a, string b) =>
        a.EndsWith('-') && b.Length > 0 && char.IsLower(b[0]) ? a[..^1] + b : a + " " + b;

    private readonly record struct Style(double Size, bool Bold);

    private sealed class Block(Style style, int page, double top, string text, TextLine last)
    {
        public Style Style { get; } = style;
        public int Page { get; } = page;
        public double Top { get; } = top;
        public string Text { get; set; } = text;
        public TextLine Last { get; set; } = last;
        public int Lines { get; set; } = 1;
    }

    [GeneratedRegex(@"^(?i:seite|page|s\.)?\s*[-–]?\s*\d+\s*[-–]?$")]
    private static partial Regex NumberOnly();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();
}
