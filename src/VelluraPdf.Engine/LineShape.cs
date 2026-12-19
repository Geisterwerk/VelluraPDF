namespace VelluraPdf.Engine;

/// <summary>
/// Geometrie von Linie und Pfeil (Anzeige-Koordinaten). Eine solche Anmerkung trägt in <see cref="Annotation.Strokes"/>
/// genau einen Strich aus Anfangs- und Endpunkt; die Pfeilspitze wird daraus berechnet – in der Engine (PDF) und in der
/// Vorschau gleich.
/// </summary>
public static class LineShape
{
    /// <summary>Öffnungswinkel der Pfeilspitze je Seite (30°).</summary>
    private const double HeadAngle = Math.PI / 6;

    /// <summary>Kürzeste Linie, die als Linie angelegt wird (kürzer = Klick ohne Ziehen).</summary>
    public const double MinLength = 3;

    public static bool IsLine(AnnotationKind kind) => kind is AnnotationKind.Line or AnnotationKind.Arrow;

    /// <summary>Neue Linie bzw. neuer Pfeil von <paramref name="start"/> nach <paramref name="end"/> (Spitze am Ende).</summary>
    public static Annotation Create(string id, AnnotationKind kind, PdfPoint start, PdfPoint end, PdfColor color, double lineWidth)
    {
        var a = new Annotation(id, kind, default, color, LineWidth: lineWidth, Strokes: [[start, end]]);
        return a with { Bounds = Bounds(a) };
    }

    /// <summary>Anfangs- und Endpunkt; null, wenn die Anmerkung keinen Strich hat.</summary>
    public static (PdfPoint Start, PdfPoint End)? Ends(Annotation a) =>
        a.Strokes is [{ Count: > 0 } s, ..] ? (s[0], s[^1]) : null;

    /// <summary>Alle zu zeichnenden Striche: die Linie und beim Pfeil die offene Spitze (ein Winkel um den Endpunkt).</summary>
    public static IReadOnlyList<IReadOnlyList<PdfPoint>> Strokes(Annotation a)
    {
        if (Ends(a) is not { } ends) return [];
        var (start, end) = ends;
        if (a.Kind != AnnotationKind.Arrow || Length(start, end) < 0.01) return [[start, end]];
        var (left, right) = Head(start, end, a.LineWidth);
        return [[start, end], [left, end, right]];
    }

    /// <summary>Schenkel der Pfeilspitze; ihre Länge wächst mit der Strichstärke, ist aber höchstens halb so lang wie die Linie.</summary>
    public static (PdfPoint Left, PdfPoint Right) Head(PdfPoint start, PdfPoint end, double lineWidth)
    {
        double len = Length(start, end);
        double size = Math.Min(Math.Max(8, lineWidth * 4), len / 2);
        double angle = Math.Atan2(end.Y - start.Y, end.X - start.X) + Math.PI;
        PdfPoint Leg(double a) => new(end.X + size * Math.Cos(a), end.Y + size * Math.Sin(a));
        return (Leg(angle - HeadAngle), Leg(angle + HeadAngle));
    }

    /// <summary>Umgebendes Rechteck aller Striche, um die halbe Strichstärke (plus 1) erweitert.</summary>
    public static PdfRect Bounds(Annotation a)
    {
        var all = Strokes(a).SelectMany(s => s).ToArray();
        if (all.Length == 0) return a.Bounds;
        double pad = a.LineWidth / 2 + 1;
        return new PdfRect(all.Min(p => p.X) - pad, all.Min(p => p.Y) - pad, all.Max(p => p.X) + pad, all.Max(p => p.Y) + pad);
    }

    /// <summary>Abstand eines Punkts von der Linie (Strecke); für die Auswahl per Klick.</summary>
    public static double Distance(Annotation a, PdfPoint p)
    {
        if (Ends(a) is not { } ends) return double.PositiveInfinity;
        var (s, e) = ends;
        double dx = e.X - s.X, dy = e.Y - s.Y, len2 = dx * dx + dy * dy;
        double t = len2 < 1e-9 ? 0 : Math.Clamp(((p.X - s.X) * dx + (p.Y - s.Y) * dy) / len2, 0, 1);
        return Length(p, new PdfPoint(s.X + t * dx, s.Y + t * dy));
    }

    /// <summary>Endpunkt auf den nächsten 15°-Winkel einrasten (gleiche Länge) – waagerecht, senkrecht, 45° usw.</summary>
    public static PdfPoint Snap(PdfPoint start, PdfPoint end)
    {
        double len = Length(start, end);
        if (len < 1e-9) return end;
        const double step = Math.PI / 12;
        double angle = Math.Round(Math.Atan2(end.Y - start.Y, end.X - start.X) / step) * step;
        // Rundungsrauschen bei 0°/90° vermeiden, damit waagerechte Linien exakt waagerecht bleiben
        double cos = Math.Round(Math.Cos(angle), 12), sin = Math.Round(Math.Sin(angle), 12);
        return new PdfPoint(start.X + len * cos, start.Y + len * sin);
    }

    public static double Length(PdfPoint a, PdfPoint b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
