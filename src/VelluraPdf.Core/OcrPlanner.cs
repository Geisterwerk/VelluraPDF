using VelluraPdf.Engine;

namespace VelluraPdf.Core;

/// <summary>Erkannte Wörter mit dem vorhandenen Text einer Seite abgleichen (keine doppelten Treffer).</summary>
public static class OcrPlanner
{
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

    private static double Overlap(PdfRect a, PdfRect b)
    {
        double w = Math.Min(a.X1, b.X1) - Math.Max(a.X0, b.X0), h = Math.Min(a.Y1, b.Y1) - Math.Max(a.Y0, b.Y0);
        return w > 0 && h > 0 ? w * h : 0;
    }
}
