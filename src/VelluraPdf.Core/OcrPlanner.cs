using VelluraPdf.Engine;

namespace VelluraPdf.Core;

/// <summary>
/// Welche Seiten die Texterkennung braucht und welche erkannten Wörter schon als Text vorhanden sind.
/// Eine Seite gilt als Scan, wenn sie keinen Text hat oder Bilder einen großen Teil bedecken, auf denen kaum Text
/// liegt – z. B. ein eingescannter Brief mit digital ergänzter Kopfzeile, Seitenzahl oder Stempel.
/// </summary>
public static class OcrPlanner
{
    /// <summary>Ab diesem Anteil der Seitenfläche zählen die Bilder als „Scan“.</summary>
    public const double MinImageCoverage = 0.3;
    /// <summary>Liegt Text auf mehr als diesem Anteil der Bildfläche, ist die Seite schon erkannt (oder digital).</summary>
    public const double MaxTextOnImages = 0.05;

    public static bool NeedsRecognition(PageInfo page, IReadOnlyList<PdfRect> images, IReadOnlyList<TextWord> words)
    {
        if (words.All(w => string.IsNullOrWhiteSpace(w.Text))) return true;
        if (images.Count == 0 || page.Width <= 0 || page.Height <= 0) return false;

        // Bildfläche (überlappende Bilder nur einmal) über ein grobes Raster
        const int n = 80;
        double cw = page.Width / n, ch = page.Height / n;
        int covered = 0;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                double px = (x + 0.5) * cw, py = (y + 0.5) * ch;
                if (images.Any(r => Contains(r, px, py))) covered++;
            }
        double imageArea = covered * cw * ch;
        if (imageArea < MinImageCoverage * page.Width * page.Height) return false;

        double textOnImages = words
            .Where(w => images.Any(r => Contains(r, (w.Bounds.X0 + w.Bounds.X1) / 2, (w.Bounds.Y0 + w.Bounds.Y1) / 2)))
            .Sum(w => Math.Max(0, w.Bounds.Width) * Math.Max(0, w.Bounds.Height));
        return textOnImages < MaxTextOnImages * imageArea;
    }

    /// <summary>Erkannte Wörter ohne die, die schon als Text an derselben Stelle stehen (keine doppelten Treffer).</summary>
    public static IReadOnlyList<RecognizedWord> WithoutExisting(IReadOnlyList<RecognizedWord> found, IReadOnlyList<TextWord> existing)
    {
        if (existing.Count == 0) return found;
        return found.Where(f =>
        {
            double area = f.Box.Width * f.Box.Height;
            return area <= 0 || !existing.Any(e =>
            {
                double overlap = Overlap(f.Box, e.Bounds);
                double other = e.Bounds.Width * e.Bounds.Height;
                return overlap > 0.4 * area || (other > 0 && overlap > 0.4 * other);
            });
        }).ToList();
    }

    private static bool Contains(PdfRect r, double x, double y) => x >= r.X0 && x <= r.X1 && y >= r.Y0 && y <= r.Y1;

    private static double Overlap(PdfRect a, PdfRect b)
    {
        double w = Math.Min(a.X1, b.X1) - Math.Max(a.X0, b.X0), h = Math.Min(a.Y1, b.Y1) - Math.Max(a.Y0, b.Y0);
        return w > 0 && h > 0 ? w * h : 0;
    }
}
