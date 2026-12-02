namespace VelluraPdf.Core;

/// <summary>Lage einer PDF-Seite auf dem Papier in Gerätepixeln (relativ zum bedruckbaren Bereich).</summary>
public readonly record struct PrintPlacement(int X, int Y, int Width, int Height, bool Rotate);

/// <summary>Maße des Druckers in Gerätepixeln (wie GetDeviceCaps).</summary>
public readonly record struct PaperMetrics(int PaperWidth, int PaperHeight, int PrintableX, int PrintableY,
    int PrintableWidth, int PrintableHeight, double DpiX, double DpiY);

public static class PrintLayout
{
    /// <summary>
    /// Seite (Punkte, gedreht) auf dem Papier platzieren: Querformat auf Hochformatpapier (und umgekehrt) wird gedreht,
    /// passt die Seite in Originalgröße in den bedruckbaren Bereich, bleibt sie 1:1, sonst wird sie verkleinert.
    /// Zentriert auf dem physischen Blatt, aber nie über den bedruckbaren Bereich hinaus.
    /// </summary>
    public static PrintPlacement Place(double pageWidth, double pageHeight, PaperMetrics paper)
    {
        bool rotate = pageWidth > pageHeight != paper.PaperWidth > paper.PaperHeight && Math.Abs(pageWidth - pageHeight) > 1;
        double w = rotate ? pageHeight : pageWidth, h = rotate ? pageWidth : pageHeight;
        // Originalgröße in Gerätepixeln
        double dw = w / 72.0 * paper.DpiX, dh = h / 72.0 * paper.DpiY;
        double scale = Math.Min(1, Math.Min(paper.PrintableWidth / dw, paper.PrintableHeight / dh));
        dw *= scale;
        dh *= scale;
        double x = (paper.PaperWidth - dw) / 2 - paper.PrintableX, y = (paper.PaperHeight - dh) / 2 - paper.PrintableY;
        x = Math.Clamp(x, 0, Math.Max(0, paper.PrintableWidth - dw));
        y = Math.Clamp(y, 0, Math.Max(0, paper.PrintableHeight - dh));
        return new PrintPlacement((int)Math.Round(x), (int)Math.Round(y), Math.Max(1, (int)Math.Round(dw)), Math.Max(1, (int)Math.Round(dh)), rotate);
    }
}

/// <summary>Was gedruckt werden soll; die Auswahl trifft der Druckdialog.</summary>
public sealed record PrintRequest(
    string Title,
    int PageCount,
    int CurrentPage,
    /// <summary>Druckfassung der Seiten (0-basiert, aufsteigend) im Worker erzeugen und darauf arbeiten.</summary>
    Func<IReadOnlyList<int>, Action<VelluraPdf.Engine.IPrintDocument>, Task> WithPrintCopy,
    IProgress<string> Status);
