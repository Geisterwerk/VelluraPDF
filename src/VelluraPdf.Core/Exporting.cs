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
    /// <summary>Eingebettete Bilder der Seiten in Originalauflösung (JPEG unverändert, sonst PNG).</summary>
    Images,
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
        // Wie viele Bilder es gibt, zeigt sich erst beim Auslesen: ein Teil mit allen Seiten, Pfad = Ordner.
        if (format == ExportFormat.Images)
            return [new SplitPart(folder, pages)];
        var ext = format == ExportFormat.Png ? "png" : "jpg";
        var width = Math.Max(3, pageCount.ToString(CultureInfo.InvariantCulture).Length);
        return pages.Distinct()
            .Select(i => new SplitPart(
                Path.Combine(folder, string.Format(Strings.Export_PageFileName, baseName, (i + 1).ToString(new string('0', width)), ext)),
                new[] { i }))
            .ToArray();
    }

    /// <summary>Dateiname eines eingebetteten Bildes: „{baseName}_SeiteNNN_BildK.jpg/.png“.</summary>
    public static string ImageFileName(string baseName, int pageCount, int page, int index, string extension)
    {
        baseName = SplitPlanner.SanitizeFileName(baseName);
        if (baseName.Length == 0) baseName = Strings.Split_DefaultBaseName;
        var width = Math.Max(3, pageCount.ToString(CultureInfo.InvariantCulture).Length);
        return string.Format(Strings.Export_ImageFileName, baseName, (page + 1).ToString(new string('0', width)), index, extension);
    }

    /// <summary>Vorhandene Dateien im Ordner, die ein Bild-Export mit diesem Basisnamen überschreiben könnte.</summary>
    public static IReadOnlyList<string> ExistingImageFiles(string folder, string baseName)
    {
        if (!Directory.Exists(folder)) return [];
        var sample = ImageFileName(baseName, 1, 0, 1, "png");
        // Aus dem Beispielnamen ein Muster machen: Ziffernfolgen und Endung variabel
        var pattern = "^" + System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Escape(sample[..^4]), @"\d+", @"\d+") + @"\.(jpg|png)$";
        var regex = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return Directory.EnumerateFiles(folder).Select(Path.GetFileName).Where(n => n is not null && regex.IsMatch(n)).Order().ToArray()!;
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
