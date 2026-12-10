using System.Globalization;
using System.Text;
using VelluraPdf.Engine;

namespace VelluraPdf.Core;

/// <summary>Ein Kommentar für die Zusammenfassung: Art, Farbe, Verfasser, Datum, markierter Text und Kommentartext.</summary>
public sealed record CommentEntry(int Page, AnnotationKind Kind, PdfColor Color, string Author, DateTimeOffset? Modified, string MarkedText, string Comment);

/// <summary>
/// Zusammenfassung aller Anmerkungen eines Dokuments – nach Seiten geordnet, mit dem markierten Text bei Markierungen –
/// als Text oder als PDF-Seiten (Standardschrift Helvetica).
/// </summary>
public static class CommentSummary
{
    private const double TitleSize = 16, PageSize = 12, BodySize = 10, Line = BodySize * 1.45;
    private static readonly PdfColor Ink = new(33, 33, 33), Gray = new(110, 110, 110);

    /// <summary>Alle Anmerkungen einsammeln (im Worker-Thread aufrufen); innerhalb einer Seite von oben nach unten.</summary>
    public static IReadOnlyList<CommentEntry> Collect(IPdfDocument doc)
    {
        var result = new List<CommentEntry>();
        for (int p = 0, n = doc.PageCount; p < n; p++)
        {
            var annotations = doc.GetAnnotations(p);
            if (annotations.Count == 0) continue;
            var info = doc.GetAnnotationInfo(p);
            var words = annotations.Any(a => a.IsTextMarkup) ? doc.GetWords(p) : [];
            foreach (var a in annotations.OrderBy(a => Math.Round(a.Bounds.Y0 / 4)).ThenBy(a => a.Bounds.X0))
            {
                var meta = info.TryGetValue(a.Id, out var i) ? i : new AnnotationInfo("", null);
                var marked = a.IsTextMarkup ? MarkedText(words, a.Quads is { Count: > 0 } q ? q : [a.Bounds]) : "";
                result.Add(new CommentEntry(p, a.Kind, a.Color, meta.Author, meta.Modified, marked, a.Contents.Trim()));
            }
        }
        return result;
    }

    /// <summary>Wörter, deren Mitte in einem der markierten Rechtecke liegt.</summary>
    public static string MarkedText(IReadOnlyList<TextWord> words, IReadOnlyList<PdfRect> areas) =>
        string.Join(' ', words.Where(w =>
        {
            double cx = (w.Bounds.X0 + w.Bounds.X1) / 2, cy = (w.Bounds.Y0 + w.Bounds.Y1) / 2;
            return areas.Any(r => cx >= r.X0 - 1 && cx <= r.X1 + 1 && cy >= r.Y0 - 2 && cy <= r.Y1 + 2);
        }).Select(w => w.Text));

    private static string Meta(CommentEntry e)
    {
        var parts = new List<string>();
        if (e.Author.Length > 0) parts.Add(e.Author);
        if (e.Modified is { } m) parts.Add(m.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
        return string.Join(", ", parts);
    }

    private static string Header(int count, DateTimeOffset created) =>
        count == 1 ? string.Format(Strings.Summary_CountOne, created.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))
            : string.Format(Strings.Summary_CountMany, count, created.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));

    public static string ToText(string fileName, IReadOnlyList<CommentEntry> entries, DateTimeOffset created)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Format(Strings.Summary_Title, fileName));
        sb.AppendLine(Header(entries.Count, created));
        foreach (var group in entries.GroupBy(e => e.Page))
        {
            sb.AppendLine().AppendLine(string.Format(Strings.Summary_Page, group.Key + 1));
            foreach (var e in group)
            {
                var meta = Meta(e);
                sb.Append("• ").Append(AnnotationLabels.Name(e.Kind));
                if (meta.Length > 0) sb.Append(" – ").Append(meta);
                sb.AppendLine();
                if (e.MarkedText.Length > 0) sb.Append("  „").Append(e.MarkedText).AppendLine("“");
                foreach (var line in e.Comment.ReplaceLineEndings("\n").Split('\n'))
                    if (line.Trim().Length > 0) sb.Append("  ").AppendLine(line.Trim());
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Als PDF-Seiten setzen (Breite × Höhe in Punkten). <paramref name="measure"/>: Laufweite bei Schriftgröße 1
    /// (<see cref="IPdfDocument.MeasureText"/>). Zeichen außerhalb der Standardschrift werden „?“.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<TextStamp>> ToPages(string fileName, IReadOnlyList<CommentEntry> entries, DateTimeOffset created,
                                                                  double width, double height, Func<string, bool, double> measure)
    {
        double margin = Math.Round(Math.Min(width, height) * 0.095), bottom = height - margin, right = width - margin;
        var pages = new List<List<TextStamp>>();
        var current = new List<TextStamp>();
        pages.Add(current);
        double y = margin;

        void NewPage()
        {
            current = [];
            pages.Add(current);
            y = margin;
        }
        // Platz für die nächste(n) Zeile(n); sonst neue Seite
        void Need(double space) { if (y + space > bottom && current.Count > 0) NewPage(); }
        void Add(string text, double x, double size, PdfColor color, bool bold) =>
            current.Add(new TextStamp(StandardFontText.Sanitize(text), new PdfPoint(x, y), size, color, StampAlign.Left, Bold: bold));

        y += TitleSize;
        Add(Fit(string.Format(Strings.Summary_Title, fileName), right - margin, TitleSize, true, measure), margin, TitleSize, Ink, true);
        y += BodySize * 1.9;
        Add(Header(entries.Count, created), margin, BodySize, Gray, false);
        y += BodySize;

        double indent = margin + 12;
        foreach (var group in entries.GroupBy(e => e.Page))
        {
            Need(PageSize * 2.2 + Line * 2); // Seitenüberschrift nicht allein unten stehen lassen
            y += PageSize * 2.2;
            Add(string.Format(Strings.Summary_Page, group.Key + 1), margin, PageSize, Ink, true);
            y += 4;
            foreach (var e in group)
            {
                Need(Line);
                y += Line;
                current.Add(new TextStamp("•", new PdfPoint(margin + 1, y), BodySize * 1.3, Readable(e.Color), StampAlign.Left));
                var kind = AnnotationLabels.Name(e.Kind);
                Add(kind, indent, BodySize, Ink, true);
                var meta = Meta(e);
                if (meta.Length > 0)
                {
                    double x = indent + measure(StandardFontText.Sanitize(kind), true) * BodySize + BodySize * 0.6;
                    Add(Fit(meta, right - x, BodySize, false, measure), x, BodySize, Gray, false);
                }
                if (e.MarkedText.Length > 0)
                    foreach (var line in Wrap("„" + e.MarkedText + "“", right - indent, BodySize, measure))
                    {
                        Need(Line);
                        y += Line;
                        Add(line, indent, BodySize, Gray, false);
                    }
                foreach (var line in Wrap(e.Comment, right - indent, BodySize, measure))
                {
                    Need(Line);
                    y += Line;
                    Add(line, indent, BodySize, Ink, false);
                }
                y += BodySize * 0.5;
            }
        }
        return pages;
    }

    /// <summary>Helle Farben (Gelb der Markierungen) für den Punkt auf weißem Papier abdunkeln.</summary>
    public static PdfColor Readable(PdfColor c)
    {
        double luminance = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        if (luminance <= 0.6) return c;
        double f = 0.6 / luminance;
        return new PdfColor((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));
    }

    /// <summary>Text in Zeilen umbrechen (an Leerzeichen, überlange Wörter zur Not mitten im Wort).</summary>
    public static IReadOnlyList<string> Wrap(string text, double width, double size, Func<string, bool, double> measure)
    {
        var lines = new List<string>();
        double W(string s) => measure(StandardFontText.Sanitize(s), false) * size;
        foreach (var paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var words = paragraph.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            var line = "";
            foreach (var word in words)
            {
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (W(candidate) <= width) { line = candidate; continue; }
                if (line.Length > 0) lines.Add(line);
                line = word;
                while (W(line) > width && line.Length > 1)
                {
                    int cut = line.Length - 1;
                    while (cut > 1 && W(line[..cut]) > width) cut--;
                    lines.Add(line[..cut]);
                    line = line[cut..];
                }
            }
            if (line.Length > 0) lines.Add(line);
        }
        return lines;
    }

    private static string Fit(string text, double available, double size, bool bold, Func<string, bool, double> measure)
    {
        double W(string s) => measure(StandardFontText.Sanitize(s), bold) * size;
        if (W(text) <= available) return text;
        int n = text.Length;
        while (n > 0 && W(text[..n].TrimEnd() + "…") > available) n--;
        return n == 0 ? "…" : text[..n].TrimEnd() + "…";
    }
}
