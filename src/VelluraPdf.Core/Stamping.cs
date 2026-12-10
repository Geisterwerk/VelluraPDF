using System.Globalization;
using System.Text.RegularExpressions;
using VelluraPdf.Engine;

namespace VelluraPdf.Core;

public enum WatermarkSize { Small, Medium, Large }

public enum HeaderPosition { TopLeft, TopCenter, TopRight, BottomLeft, BottomCenter, BottomRight }

/// <summary>Wasserzeichen: Text quer über die Seite (diagonal oder waagerecht), halbtransparent.</summary>
public sealed record WatermarkSettings(string Text, WatermarkSize Size, bool Diagonal, PdfColor Color, double Opacity);

/// <summary>Kopf- oder Fußzeile: eine Zeile mit Platzhaltern, Abstand zum Rand in Punkten.</summary>
public sealed record HeaderFooterSettings(string Text, HeaderPosition Position, double FontSize, double Margin, int StartNumber, PdfColor Color);

/// <summary>Plant Wasserzeichen und Kopf-/Fußzeilen je Seite (Anzeige-Koordinaten, Punkte).</summary>
public static partial class StampPlanner
{
    /// <summary>Anteil der Diagonale bzw. Breite, den das Wasserzeichen einnimmt.</summary>
    public static double SizeFactor(WatermarkSize size) => size switch
    {
        WatermarkSize.Small => 0.4,
        WatermarkSize.Large => 0.85,
        _ => 0.62,
    };

    public static TextStamp Watermark(WatermarkSettings s, double width, double height)
    {
        double angle = s.Diagonal ? Math.Atan2(height, width) * 180 / Math.PI : 0;
        double length = s.Diagonal ? Math.Sqrt(width * width + height * height) : width;
        return new TextStamp(s.Text.Trim(), new PdfPoint(width / 2, height / 2), 72, s.Color,
            StampAlign.Center, CenterVertically: true, Angle: angle, Opacity: s.Opacity, Bold: true,
            FitWidth: length * SizeFactor(s.Size));
    }

    public static TextStamp HeaderFooter(HeaderFooterSettings s, double width, double height, string text)
    {
        var (align, x) = s.Position switch
        {
            HeaderPosition.TopLeft or HeaderPosition.BottomLeft => (StampAlign.Left, s.Margin),
            HeaderPosition.TopRight or HeaderPosition.BottomRight => (StampAlign.Right, width - s.Margin),
            _ => (StampAlign.Center, width / 2),
        };
        // Oben: Oberkante der Schrift (≈ 0,75 × Größe über der Grundlinie) am Rand; unten: Grundlinie am Rand.
        double y = IsTop(s.Position) ? s.Margin + s.FontSize * 0.75 : height - s.Margin;
        return new TextStamp(text, new PdfPoint(x, y), s.FontSize, s.Color, align);
    }

    public static bool IsTop(HeaderPosition p) => p is HeaderPosition.TopLeft or HeaderPosition.TopCenter or HeaderPosition.TopRight;

    /// <summary>Zeilen je Seite: Wasserzeichen überall gleich, Kopf-/Fußzeile mit fortlaufender Nummer ab StartNumber.</summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<TextStamp>> Plan(
        IReadOnlyList<int> pages, IReadOnlyList<PageInfo> sizes,
        WatermarkSettings? watermark, HeaderFooterSettings? header, DateTime date, string fileName)
    {
        var result = new SortedDictionary<int, IReadOnlyList<TextStamp>>();
        var ordered = pages.Distinct().Order().ToArray();
        int total = header is null ? 0 : header.StartNumber + ordered.Length - 1;
        for (int k = 0; k < ordered.Length; k++)
        {
            int p = ordered[k];
            var (w, h) = (sizes[p].Width, sizes[p].Height);
            var list = new List<TextStamp>(2);
            if (watermark is not null && !string.IsNullOrWhiteSpace(watermark.Text)) list.Add(Watermark(watermark, w, h));
            if (header is not null)
            {
                var text = Expand(header.Text, header.StartNumber + k, total, date, fileName).Trim();
                if (text.Length > 0) list.Add(HeaderFooter(header, w, h, text));
            }
            if (list.Count > 0) result[p] = list;
        }
        return result;
    }

    [GeneratedRegex(@"\{(seite|page|seiten|pages|datum|date|datei|file)\}", RegexOptions.IgnoreCase)]
    private static partial Regex Placeholder();

    /// <summary>Platzhalter ersetzen: {seite}/{page}, {seiten}/{pages}, {datum}/{date}, {datei}/{file}.</summary>
    public static string Expand(string text, int number, int total, DateTime date, string fileName) =>
        Placeholder().Replace(text, m => m.Groups[1].Value.ToLowerInvariant() switch
        {
            "seite" or "page" => number.ToString(CultureInfo.CurrentCulture),
            "seiten" or "pages" => total.ToString(CultureInfo.CurrentCulture),
            "datum" or "date" => date.ToString("d", CultureInfo.CurrentCulture),
            _ => fileName,
        });

    /// <summary>Erstes Zeichen, das die Standardschrift nicht darstellen kann; null = alles darstellbar.</summary>
    public static char? FirstUnsupported(string text) => StandardFontText.FirstUnsupported(text);
}
