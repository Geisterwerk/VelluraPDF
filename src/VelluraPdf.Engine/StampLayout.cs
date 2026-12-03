namespace VelluraPdf.Engine;

/// <summary>
/// Aufteilung eines Stempels (Rahmen, eine Hauptzeile, optional eine kleinere zweite Zeile wie das Datum) in einem
/// Rechteck. Gerechnet wird mit den Laufweiten von Helvetica-Bold (PDF-Standardschrift), damit Engine und Vorschau
/// übereinstimmen.
/// </summary>
public static class StampLayout
{
    /// <summary>Größe der zweiten Zeile relativ zur ersten.</summary>
    public const double SecondLine = 0.55;
    private const double CapHeight = 0.72, Gap = 0.32, PadX = 0.5, PadY = 0.38;

    public sealed record Line(string Text, double Size, double X, double Baseline);

    /// <summary>Linien des Stempels relativ zur linken oberen Ecke (Anzeige-Koordinaten, y nach unten), Rahmenstärke und Eckradius.</summary>
    public sealed record Result(IReadOnlyList<Line> Lines, double Border, double Radius);

    public static string[] Lines(string contents) =>
        contents.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(2).ToArray();

    /// <summary>Laufweite in Geviert (Schriftgröße 1).</summary>
    public static double TextWidth(string text) => text.Sum(c => CharWidth(c)) / 1000.0;

    private static double TextHeight(int lines) => lines < 2 ? CapHeight : CapHeight + Gap + CapHeight * SecondLine;

    private static double WidestLine(string[] lines) =>
        lines.Select((l, i) => TextWidth(l) * (i == 0 ? 1 : SecondLine)).DefaultIfEmpty(0).Max();

    private static double BorderFor(double mainSize) => Math.Clamp(mainSize * 0.09, 1, 4);

    /// <summary>Standardgröße bei Hauptschriftgröße <paramref name="mainSize"/> (Klick ohne aufgezogenen Rahmen).</summary>
    public static (double Width, double Height) DefaultSize(string contents, double mainSize = 20)
    {
        var lines = Lines(contents);
        double border = BorderFor(mainSize);
        return ((WidestLine(lines) + 2 * PadX) * mainSize + 2 * border, (TextHeight(lines.Length) + 2 * PadY) * mainSize + 2 * border);
    }

    public static Result Layout(string contents, double width, double height)
    {
        var lines = Lines(contents);
        if (lines.Length == 0 || width <= 0 || height <= 0) return new Result([], 1, 0);
        // Hauptschriftgröße so wählen, dass Text samt Innenabstand und Rahmen in Breite und Höhe passt. Die
        // Rahmenstärke hängt von der Schriftgröße ab – wenige Schritte genügen, damit beides zusammenpasst
        // (so ergibt DefaultSize genau wieder die Ausgangsgröße).
        double border = 1, f = 1;
        for (int i = 0; i < 4; i++)
        {
            f = Math.Max(1, Math.Min((width - 2 * border) / (WidestLine(lines) + 2 * PadX),
                                     (height - 2 * border) / (TextHeight(lines.Length) + 2 * PadY)));
            border = Math.Min(BorderFor(f), Math.Min(width, height) / 6);
        }
        double top = (height - TextHeight(lines.Length) * f) / 2;
        var result = new List<Line>();
        double baseline = top + CapHeight * f;
        for (int i = 0; i < lines.Length; i++)
        {
            double size = i == 0 ? f : f * SecondLine;
            if (i == 1) baseline += (Gap + CapHeight * SecondLine) * f;
            result.Add(new Line(lines[i], size, (width - TextWidth(lines[i]) * size) / 2, baseline));
        }
        return new Result(result, border, Math.Min(height * 0.18, 8));
    }

    /// <summary>Laufweiten von Helvetica-Bold (AFM, 1/1000 Geviert); unbekannte Zeichen wie ein breiter Großbuchstabe.</summary>
    private static int CharWidth(char c) => c switch
    {
        ' ' => 278, '!' => 333, '"' => 474, '#' or '$' => 556, '%' => 889, '&' => 722, '\'' => 238, '(' or ')' => 333,
        '*' => 389, '+' => 584, ',' => 278, '-' => 333, '.' => 278, '/' => 278, >= '0' and <= '9' => 556,
        ':' or ';' => 333, '<' or '=' or '>' => 584, '?' => 611, '@' => 975,
        'A' or 'B' or 'C' or 'D' or 'H' or 'K' or 'N' or 'R' or 'U' or 'Ä' or 'Ü' => 722,
        'E' or 'P' or 'S' or 'V' or 'X' or 'Y' => 667, 'F' or 'L' or 'T' or 'Z' => 611, 'G' or 'O' or 'Q' or 'Ö' => 778,
        'I' => 278, 'J' => 556, 'M' => 833, 'W' => 944,
        '[' or ']' => 333, '\\' => 278, '^' => 584, '_' => 556, '`' => 333,
        'a' or 'c' or 'e' or 'k' or 's' or 'v' or 'x' or 'y' or 'ä' => 556,
        'b' or 'd' or 'g' or 'h' or 'n' or 'o' or 'p' or 'q' or 'u' or 'ö' or 'ü' or 'ß' => 611,
        'f' or 't' => 333, 'i' or 'j' or 'l' => 278, 'm' => 889, 'r' => 389, 'w' => 778, 'z' => 500,
        '{' or '}' => 389, '|' => 280, '~' => 584, '€' => 556, '§' => 556, '°' => 400,
        _ => 722,
    };
}
