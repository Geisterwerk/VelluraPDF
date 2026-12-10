using VelluraPdf.Engine;

namespace VelluraPdf.Core;

/// <summary>Hilfen zum Zuschneiden: Umrechnung Millimeter/Punkte und Erkennen weißer Ränder.</summary>
public static class CropPlanner
{
    public const double PointsPerMm = 72 / 25.4;

    /// <summary>Abstand, der beim automatischen Erkennen um den Inhalt bleibt (Punkte, ≈ 3 mm).</summary>
    public const double AutoPadding = 8.5;

    /// <summary>Kleinste Kantenlänge nach dem Zuschneiden (Punkte, ≈ 1 cm; wie in der Engine).</summary>
    public const double MinSize = 28;

    public static double ToPoints(double mm) => mm * PointsPerMm;
    public static double ToMm(double points) => points / PointsPerMm;

    /// <summary>
    /// Ränder (Punkte) bis zum Inhalt einer gerenderten Seite: alles außer fast weißen bzw. durchsichtigen Pixeln zählt als Inhalt.
    /// Um den Inhalt bleibt <paramref name="padding"/> Punkte Abstand. null, wenn die Seite leer ist.
    /// </summary>
    public static PageMargins? DetectMargins(RasterImage image, double padding = AutoPadding, int threshold = 235)
    {
        int w = image.Width, h = image.Height;
        int top = -1, bottom = -1, left = w, right = -1;
        var px = image.Pixels;
        for (int y = 0; y < h; y++)
        {
            int row = y * image.Stride;
            int first = -1, last = -1;
            for (int x = 0; x < w; x++)
            {
                int i = row + x * 4; // BGRA
                if (px[i + 3] > 16 && (px[i] < threshold || px[i + 1] < threshold || px[i + 2] < threshold))
                {
                    if (first < 0) first = x;
                    last = x;
                }
            }
            if (first < 0) continue;
            if (top < 0) top = y;
            bottom = y;
            left = Math.Min(left, first);
            right = Math.Max(right, last);
        }
        if (top < 0) return null;

        double s = image.Scale;
        var (t, r, b, l) = (
            Math.Max(0, top / s - padding),
            Math.Max(0, (w - 1 - right) / s - padding),
            Math.Max(0, (h - 1 - bottom) / s - padding),
            Math.Max(0, left / s - padding));
        // Sehr schmaler Inhalt (z. B. eine einzelne Zeile): mindestens MinSize stehen lassen, gleichmäßig um den Inhalt.
        (l, r) = KeepAtLeast(l, r, w / s, MinSize + 1);
        (t, b) = KeepAtLeast(t, b, h / s, MinSize + 1);
        return new PageMargins(t, r, b, l);
    }

    private static (double A, double B) KeepAtLeast(double a, double b, double length, double min)
    {
        double missing = min - (length - a - b);
        if (missing <= 0) return (a, b);
        double na = Math.Max(0, a - missing / 2), nb = Math.Max(0, b - missing / 2);
        // Reicht eine Seite nicht, den Rest von der anderen nehmen
        double still = min - (length - na - nb);
        if (still > 0) { if (na > 0) na = Math.Max(0, na - still); else nb = Math.Max(0, nb - still); }
        return (na, nb);
    }

    /// <summary>Ränder so begrenzen, dass von einer Seite (Punkte) mindestens <paramref name="minSize"/> übrig bleibt.</summary>
    public static bool Fits(PageMargins m, double width, double height, double minSize = MinSize) =>
        width - m.Left - m.Right >= minSize && height - m.Top - m.Bottom >= minSize;
}
