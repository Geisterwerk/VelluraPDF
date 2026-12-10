using System.Globalization;
using System.Text;

namespace VelluraPdf.Core;

/// <summary>Ausgabeformat beim Exportieren von Seiten.</summary>
public enum ExportFormat
{
    /// <summary>Je Seite ein PNG (verlustfrei).</summary>
    Png,
    /// <summary>Je Seite ein JPEG (kleiner, für Fotos/Scans).</summary>
    Jpeg,
    /// <summary>Text aller gewählten Seiten in einer .txt-Datei.</summary>
    Text,
}

public static class ExportPlanner
{
    /// <summary>Auflösungen zur Auswahl (dpi); Bildschirm, Standard, Druck.</summary>
    public static readonly int[] Resolutions = [96, 150, 300];
    public const int DefaultDpi = 150;

    /// <summary>
    /// Plant die Ausgabedateien: bei Bildern je Seite „{baseName}_SeiteNNN.png/.jpg“, bei Text eine Datei
    /// „{baseName}.txt“ mit allen Seiten. Wirft <see cref="FormatException"/> bei ungültigen Angaben.
    /// </summary>
    public static IReadOnlyList<SplitPart> Plan(ExportFormat format, int pageCount, string? ranges, string folder, string baseName)
    {
        if (pageCount <= 0) throw new FormatException(Strings.Split_NoPages);
        var pages = PageRanges.ParseFlat(ranges, pageCount);
        baseName = SplitPlanner.SanitizeFileName(baseName);
        if (baseName.Length == 0) baseName = Strings.Split_DefaultBaseName;
        if (format == ExportFormat.Text)
            return [new SplitPart(Path.Combine(folder, baseName + ".txt"), pages)];
        var ext = format == ExportFormat.Png ? "png" : "jpg";
        var width = Math.Max(3, pageCount.ToString(CultureInfo.InvariantCulture).Length);
        return pages.Distinct()
            .Select(i => new SplitPart(
                Path.Combine(folder, string.Format(Strings.Export_PageFileName, baseName, (i + 1).ToString(new string('0', width)), ext)),
                new[] { i }))
            .ToArray();
    }

    /// <summary>Pixelmaß einer Seite (Punkte) bei <paramref name="dpi"/>.</summary>
    public static (int Width, int Height) PixelSize(double widthPt, double heightPt, int dpi) =>
        ((int)Math.Max(1, Math.Round(widthPt * dpi / 72)), (int)Math.Max(1, Math.Round(heightPt * dpi / 72)));

    /// <summary>Text mehrerer Seiten für die .txt-Datei: je Seite eine Überschrift, Zeilenenden des Systems.</summary>
    public static string JoinText(IEnumerable<(int Page, string Text)> pages)
    {
        var sb = new StringBuilder();
        foreach (var (page, text) in pages)
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendLine(string.Format(Strings.Export_TextPageHeader, page + 1));
            sb.AppendLine();
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd().Split('\n');
            foreach (var line in lines) sb.AppendLine(line.TrimEnd());
        }
        return sb.ToString();
    }
}
