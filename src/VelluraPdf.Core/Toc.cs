using System.Globalization;
using System.Text;
using VelluraPdf.Engine;

namespace VelluraPdf.Core;

/// <summary>Einstellungen für die Inhaltsverzeichnis-Seite: Überschrift, Ebenen, Position (nach einem Deckblatt).</summary>
public sealed record TocSettings(string Title, int MaxLevels = 2, bool AfterFirstPage = false);

/// <summary>Eine Seite des Inhaltsverzeichnisses: Textzeilen und klickbare Einträge.</summary>
public sealed record TocPage(IReadOnlyList<TextStamp> Stamps, IReadOnlyList<PdfLink> Links);

/// <summary>Fertig gesetztes Inhaltsverzeichnis: ab Index <see cref="At"/> einzufügende Seiten der Größe Breite × Höhe.</summary>
public sealed record TocPlan(int At, double Width, double Height, IReadOnlyList<TocPage> Pages, int Entries);

/// <summary>
/// Setzt aus den Lesezeichen eine Inhaltsverzeichnis-Seite: Einträge eingerückt nach Ebene, Hauptkapitel fett, Punkte
/// bis zur rechtsbündigen Seitenzahl; jede Zeile ist ein Link. Die Seitenzahlen zählen die eingefügten Seiten mit.
/// </summary>
public static class TocPlanner
{
    private const double TitleSize = 20, MainSize = 12, SubSize = 11, Indent = 16;
    private static readonly PdfColor Ink = new(33, 33, 33), Leader = new(150, 150, 150);

    public sealed record Entry(string Title, int Level, int PageIndex, double? Top);

    /// <summary>Einträge bis zur gewünschten Tiefe; Lesezeichen ohne Ziel und ohne Text fallen weg.</summary>
    public static IReadOnlyList<Entry> Entries(IReadOnlyList<OutlineItem> outline, int maxLevels)
    {
        var result = new List<Entry>();
        void Walk(IReadOnlyList<OutlineItem> items, int level)
        {
            if (level >= maxLevels) return;
            foreach (var item in items)
            {
                var title = Clean(item.Title);
                if (item.PageIndex >= 0 && title.Length > 0) result.Add(new Entry(title, level, item.PageIndex, item.Top));
                Walk(item.Children, level + 1); // auch unter Lesezeichen ohne Ziel weitersuchen
            }
        }
        Walk(outline, 0);
        return result;
    }

    private static double Margin(double width, double height) => Math.Round(Math.Min(width, height) * 0.11);
    private static double Size(int level) => level == 0 ? MainSize : SubSize;
    private static double Advance(int level) => Size(level) * 1.75;
    private static double Before(int level, bool first) => level == 0 && !first ? MainSize * 0.6 : 0;

    /// <summary>Einträge auf Seiten verteilen (hängt nur von den Zeilenhöhen ab); liefert die Anzahl je Seite.</summary>
    public static IReadOnlyList<int> Paginate(IReadOnlyList<Entry> entries, double width, double height)
    {
        double margin = Margin(width, height), bottom = height - margin;
        var counts = new List<int>();
        double y = margin + TitleSize * 2.2; // erste Seite: Überschrift
        int count = 0;
        foreach (var e in entries)
        {
            double need = Before(e.Level, count == 0) + Advance(e.Level);
            if (y + need > bottom && count > 0)
            {
                counts.Add(count);
                count = 0;
                y = margin;
                need = Advance(e.Level);
            }
            y += need;
            count++;
        }
        counts.Add(count);
        return counts;
    }

    /// <summary>
    /// Inhaltsverzeichnis setzen. <paramref name="measure"/> liefert die Laufweite (Schriftgröße 1) in Helvetica bzw.
    /// Helvetica-Bold – <see cref="IPdfDocument.MeasureText"/>.
    /// </summary>
    /// <remarks>Mit <paramref name="labels"/> stehen die eigenen Seitennummern im Verzeichnis (nach dem Einfügen verschoben).</remarks>
    public static TocPlan Plan(IReadOnlyList<OutlineItem> outline, TocSettings settings, int pageCount, double width, double height,
                               Func<string, bool, double> measure, IReadOnlyList<PageLabelRange>? labels = null)
    {
        var entries = Entries(outline, settings.MaxLevels);
        int at = settings.AfterFirstPage && pageCount > 0 ? 1 : 0;
        var counts = Paginate(entries, width, height);
        int added = counts.Count;
        var shifted = labels is { Count: > 0 } ? PageLabels.Normalize(PageLabels.Shift(labels, at, added), pageCount + added) : null;
        double margin = Margin(width, height), right = width - margin;

        var pages = new List<TocPage>();
        int next = 0;
        for (int p = 0; p < counts.Count; p++)
        {
            var stamps = new List<TextStamp>();
            var links = new List<PdfLink>();
            double y = margin;
            if (p == 0)
            {
                var title = Clean(settings.Title);
                if (title.Length > 0)
                    stamps.Add(new TextStamp(Fit(title, right - margin, TitleSize, true, measure), new PdfPoint(margin, y + TitleSize), TitleSize, Ink, StampAlign.Left, Bold: true));
                y += TitleSize * 2.2;
            }
            for (int k = 0; k < counts[p]; k++, next++)
            {
                var e = entries[next];
                double size = Size(e.Level);
                bool bold = e.Level == 0;
                if (k > 0) y += Before(e.Level, false);
                double baseline = y + size * 1.2;
                double x = margin + Indent * e.Level;
                int shown = e.PageIndex + (e.PageIndex >= at ? added : 0);
                var number = shifted is null ? (shown + 1).ToString(CultureInfo.InvariantCulture) : PageLabels.Format(shifted, shown);
                double numberWidth = measure(number, bold) * size;
                double gap = size * 0.4;
                var text = Fit(e.Title, right - numberWidth - gap * 2 - x, size, bold, measure);
                stamps.Add(new TextStamp(text, new PdfPoint(x, baseline), size, Ink, StampAlign.Left, Bold: bold));
                // Nach Laufweite setzen (nicht nach dem Umriss): sonst stünde z. B. „31“ weiter rechts als „30“.
                stamps.Add(new TextStamp(number, new PdfPoint(right - numberWidth, baseline), size, Ink, StampAlign.Left, Bold: bold));

                // Punkte rechtsbündig vor der Zahl – so stehen sie in allen Zeilen untereinander.
                double from = x + measure(text, bold) * size + gap, to = right - numberWidth - gap;
                double dot = measure(". ", false) * size;
                int dots = dot > 0 ? (int)Math.Floor((to - from) / dot) : 0;
                if (dots >= 2)
                    stamps.Add(new TextStamp(string.Concat(Enumerable.Repeat(". ", dots)).TrimEnd(), new PdfPoint(to, baseline), size, Leader, StampAlign.Right));

                links.Add(new PdfLink(new PdfRect(x - 2, baseline - size * 1.05, right + 2, baseline + size * 0.4), shown, e.Top) { Id = Annotation.NewId() });
                y += Advance(e.Level);
            }
            pages.Add(new TocPage(stamps, links));
        }
        return new TocPlan(at, width, height, pages, entries.Count);
    }

    /// <summary>Auf die Breite kürzen (mit „…“).</summary>
    private static string Fit(string text, double available, double size, bool bold, Func<string, bool, double> measure)
    {
        if (measure(text, bold) * size <= available) return text;
        int lo = 0, hi = text.Length;
        while (lo < hi) // längster Anfang, der mit „…“ passt
        {
            int mid = (lo + hi + 1) / 2;
            if (measure(text[..mid].TrimEnd() + "…", bold) * size <= available) lo = mid; else hi = mid - 1;
        }
        return lo == 0 ? "…" : text[..lo].TrimEnd() + "…";
    }

    /// <summary>Eine Zeile; Zeichen, die die Standardschrift nicht kennt, werden zu „?“.</summary>
    internal static string Clean(string? s)
    {
        var one = string.Join(' ', (s ?? "").Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        var sb = new StringBuilder(one.Length);
        foreach (var c in one) sb.Append(StandardFontText.FirstUnsupported(c.ToString()) is null ? c : '?');
        return sb.ToString();
    }
}

/// <summary>Inhaltsverzeichnis-Seiten einfügen (ein Schritt für Rückgängig).</summary>
public sealed class InsertTocCommand(TocPlan plan) : IEditCommand
{
    private int _inserted;
    public TocPlan Plan => plan;
    public string Label => Strings.Commands_InsertToc;
    public bool KeepsPageOrder => false;

    public void Do(IPdfDocument doc)
    {
        _inserted = 0;
        try
        {
            // Erst alle Seiten, dann Inhalt und Links: Die Zielseiten im Plan zählen die eingefügten schon mit.
            for (int i = 0; i < plan.Pages.Count; i++)
            {
                doc.InsertBlankPage(plan.At + i, plan.Width, plan.Height);
                _inserted++;
            }
            for (int i = 0; i < plan.Pages.Count; i++)
            {
                var page = plan.Pages[i];
                if (page.Stamps.Count > 0) doc.InsertTextStamps(plan.At + i, page.Stamps);
                foreach (var link in page.Links) doc.AddLink(plan.At + i, link);
            }
        }
        catch
        {
            Undo(doc);
            throw;
        }
    }

    public void Undo(IPdfDocument doc)
    {
        if (_inserted > 0) doc.DeletePages(Enumerable.Range(plan.At, _inserted).ToList());
        _inserted = 0;
    }
}
