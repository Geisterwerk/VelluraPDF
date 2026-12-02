namespace VelluraPdf.Core;

/// <summary>Lage einer PDF-Seite auf dem Papier in Gerätepixeln (relativ zum bedruckbaren Bereich).</summary>
public readonly record struct PrintPlacement(int X, int Y, int Width, int Height, bool Rotate);

/// <summary>Maße des Druckers in Gerätepixeln (wie GetDeviceCaps).</summary>
public readonly record struct PaperMetrics(int PaperWidth, int PaperHeight, int PrintableX, int PrintableY,
    int PrintableWidth, int PrintableHeight, double DpiX, double DpiY);

/// <summary>Größe der Seiten auf dem Papier.</summary>
public enum PrintScaling
{
    /// <summary>Originalgröße, nur zu große Seiten werden verkleinert.</summary>
    ShrinkOnly,
    /// <summary>An den bedruckbaren Bereich anpassen (auch vergrößern).</summary>
    Fit,
    /// <summary>Fester Prozentwert, mittig; was übersteht, wird abgeschnitten.</summary>
    Custom,
}

public enum DuplexMode { Off, LongEdge, ShortEdge }

/// <summary>Anordnung auf dem Blatt: Seiten pro Blatt (1, 2, 4, 6, 9, 16) und Skalierung (nur bei einer Seite pro Blatt).</summary>
public sealed record SheetLayout(int PagesPerSheet = 1, PrintScaling Scaling = PrintScaling.ShrinkOnly, int CustomPercent = 100)
{
    public static readonly int[] PagesPerSheetChoices = [1, 2, 4, 6, 9, 16];
}

public static class PrintLayout
{
    /// <summary>Wie <see cref="Place(double, double, PaperMetrics, PrintScaling, int)"/> mit „nur verkleinern“.</summary>
    public static PrintPlacement Place(double pageWidth, double pageHeight, PaperMetrics paper) =>
        Place(pageWidth, pageHeight, paper, PrintScaling.ShrinkOnly, 100);

    /// <summary>
    /// Eine Seite (Punkte, gedreht) auf dem Blatt platzieren: Querformat auf Hochformatpapier (und umgekehrt) wird
    /// gedreht, dann skaliert. Zentriert auf dem physischen Blatt; passt die Seite in den bedruckbaren Bereich,
    /// ragt sie nie darüber hinaus.
    /// </summary>
    public static PrintPlacement Place(double pageWidth, double pageHeight, PaperMetrics paper, PrintScaling scaling, int customPercent)
    {
        bool rotate = NeedsRotation(pageWidth, pageHeight, paper.PaperWidth, paper.PaperHeight);
        double w = rotate ? pageHeight : pageWidth, h = rotate ? pageWidth : pageHeight;
        // Originalgröße in Gerätepixeln
        double dw = w / 72.0 * paper.DpiX, dh = h / 72.0 * paper.DpiY;
        double fit = Math.Min(paper.PrintableWidth / dw, paper.PrintableHeight / dh);
        double scale = scaling switch
        {
            PrintScaling.Fit => fit,
            PrintScaling.Custom => Math.Clamp(customPercent, 10, 400) / 100.0,
            _ => Math.Min(1, fit),
        };
        dw *= scale;
        dh *= scale;
        double x = Center(paper.PaperWidth, paper.PrintableX, paper.PrintableWidth, dw);
        double y = Center(paper.PaperHeight, paper.PrintableY, paper.PrintableHeight, dh);
        return new PrintPlacement((int)Math.Round(x), (int)Math.Round(y), Math.Max(1, (int)Math.Round(dw)), Math.Max(1, (int)Math.Round(dh)), rotate);
    }

    /// <summary>Mittig auf dem Blatt; passt es in den bedruckbaren Bereich, wird es dort hineingeschoben, sonst dort zentriert.</summary>
    private static double Center(int paper, int printableOffset, int printable, double size)
    {
        if (size > printable) return (printable - size) / 2;
        return Math.Clamp((paper - size) / 2 - printableOffset, 0, printable - size);
    }

    private static bool NeedsRotation(double w, double h, double areaW, double areaH) =>
        w > h != areaW > areaH && Math.Abs(w - h) > 1 && Math.Abs(areaW - areaH) > 1;

    /// <summary>
    /// Raster für mehrere Seiten pro Blatt: die Aufteilung (Spalten × Zeilen), deren Zellen am besten zur Seite passen
    /// (gedreht oder nicht). Zwei Hochformatseiten auf Hochformatpapier liegen also gedreht untereinander.
    /// </summary>
    public static (int Columns, int Rows) Grid(int pagesPerSheet, double pageWidth, double pageHeight, PaperMetrics paper)
    {
        if (pagesPerSheet <= 1) return (1, 1);
        double page = Math.Log(Math.Max(pageWidth, 1) / Math.Max(pageHeight, 1));
        (int, int) best = (pagesPerSheet, 1);
        double bestScore = double.MaxValue;
        for (int c = 1; c <= pagesPerSheet; c++)
        {
            if (pagesPerSheet % c != 0) continue;
            int r = pagesPerSheet / c;
            double cell = Math.Log(paper.PrintableWidth / (double)c / (paper.PrintableHeight / (double)r));
            double score = Math.Min(Math.Abs(cell - page), Math.Abs(cell + page)); // gerade oder gedreht
            // Bei Gleichstand das „quadratischere“ Raster (2×2 statt 4×1).
            score += Math.Abs(c - r) * 1e-6;
            if (score < bestScore) { bestScore = score; best = (c, r); }
        }
        return best;
    }

    /// <summary>Seiten eines Blatts platzieren (Gerätepixel relativ zum bedruckbaren Bereich), zeilenweise von links oben.</summary>
    public static IReadOnlyList<PrintPlacement> PlaceSheet(IReadOnlyList<(double Width, double Height)> pages, PaperMetrics paper, SheetLayout layout)
    {
        if (pages.Count == 0) return [];
        if (layout.PagesPerSheet <= 1) return [Place(pages[0].Width, pages[0].Height, paper, layout.Scaling, layout.CustomPercent)];

        var (cols, rows) = Grid(layout.PagesPerSheet, pages[0].Width, pages[0].Height, paper);
        double gap = 4 / 25.4 * Math.Min(paper.DpiX, paper.DpiY); // 4 mm Abstand
        double cw = (paper.PrintableWidth - gap * (cols - 1)) / cols, ch = (paper.PrintableHeight - gap * (rows - 1)) / rows;
        var result = new List<PrintPlacement>(pages.Count);
        for (int i = 0; i < pages.Count && i < cols * rows; i++)
        {
            var (w, h) = pages[i];
            bool rotate = NeedsRotation(w, h, cw, ch);
            if (rotate) (w, h) = (h, w);
            double dw = w / 72.0 * paper.DpiX, dh = h / 72.0 * paper.DpiY;
            double scale = Math.Min(cw / dw, ch / dh);
            dw *= scale;
            dh *= scale;
            double x = (i % cols) * (cw + gap) + (cw - dw) / 2, y = (i / cols) * (ch + gap) + (ch - dh) / 2;
            result.Add(new PrintPlacement((int)Math.Round(x), (int)Math.Round(y), Math.Max(1, (int)Math.Round(dw)), Math.Max(1, (int)Math.Round(dh)), rotate));
        }
        return result;
    }

    /// <summary>Gewählte Seiten in Blätter (Blattseiten) aufteilen.</summary>
    public static IReadOnlyList<IReadOnlyList<int>> Sheets(IReadOnlyList<int> pages, int pagesPerSheet) =>
        pages.Chunk(Math.Max(1, pagesPerSheet)).Select(c => (IReadOnlyList<int>)c).ToArray();

    /// <summary>
    /// Druckreihenfolge der Blattseiten für alle Kopien; null = leere Rückseite. Kopien wiederholt VelluraPDF selbst:
    /// sortiert (1,2,3,1,2,3) oder nicht (1,1,2,2,3,3). Beidseitig wird immer sortiert, und jede Kopie beginnt auf
    /// einem neuen Blatt.
    /// </summary>
    public static IReadOnlyList<int?> SideOrder(int sides, int copies, bool collate, bool duplex)
    {
        copies = Math.Max(1, copies);
        var order = new List<int?>(sides * copies + copies);
        if (collate || duplex)
            for (int c = 0; c < copies; c++)
            {
                for (int i = 0; i < sides; i++) order.Add(i);
                if (duplex && sides % 2 == 1 && c < copies - 1) order.Add(null);
            }
        else
            for (int i = 0; i < sides; i++)
                for (int c = 0; c < copies; c++) order.Add(i);
        return order;
    }

    /// <summary>Anzahl Blatt Papier.</summary>
    public static int SheetCount(int pages, SheetLayout layout, int copies, bool duplex)
    {
        int sides = (pages + Math.Max(1, layout.PagesPerSheet) - 1) / Math.Max(1, layout.PagesPerSheet);
        return (duplex ? (sides + 1) / 2 : sides) * Math.Max(1, copies);
    }
}

/// <summary>Was gedruckt werden soll; die Auswahl trifft der Druckdialog.</summary>
public sealed record PrintRequest(
    string Title,
    int PageCount,
    int CurrentPage,
    /// <summary>Druckfassung aller Seiten erzeugen (gehört danach dem Aufrufer, der sie freigibt).</summary>
    Func<Task<VelluraPdf.Engine.IPrintDocument>> CreateCopy,
    IProgress<string> Status);
