using VelluraPdf.Engine;

namespace VelluraPdf.Core;

/// <summary>Blattgröße für „Seiten pro Blatt“; <see cref="Original"/> = Größe der ersten gewählten Seite.</summary>
public enum SheetSize { A4, A3, Letter, Original }

/// <summary>Reihenfolge der Seiten auf dem Blatt: zeilenweise (links nach rechts) oder spaltenweise (oben nach unten).</summary>
public enum SheetOrder { RowsFirst, ColumnsFirst }

/// <summary>
/// Einstellungen für „Seiten pro Blatt“. <see cref="Booklet"/>: Broschüre – je Blattseite zwei Seiten so angeordnet, dass die
/// beidseitig gedruckten Blätter in der Mitte gefaltet ein Heft ergeben (<see cref="PerSheet"/> und <see cref="Order"/> zählen dann nicht).
/// </summary>
public sealed record NUpSettings(int PerSheet = 4, SheetSize Size = SheetSize.A4, SheetOrder Order = SheetOrder.RowsFirst,
                                 double MarginMm = 5, bool Frames = false, bool Booklet = false);

/// <summary>Plant die Blätter für „Seiten pro Blatt“ und Broschüren: Raster, Ausrichtung des Blatts, Lage jeder Seite.</summary>
public static class SheetPlanner
{
    public static readonly int[] Choices = [2, 4, 6, 9, 16];
    public const double MaxMarginMm = 30;

    /// <summary>Spalten × Zeilen auf einem Hochformat-Blatt; quer werden sie getauscht.</summary>
    public static (int Cols, int Rows) Grid(int perSheet) => perSheet switch
    {
        2 => (1, 2),
        4 => (2, 2),
        6 => (2, 3),
        9 => (3, 3),
        16 => (4, 4),
        _ => throw new ArgumentOutOfRangeException(nameof(perSheet)),
    };

    /// <summary>Blattmaße in Punkt, hochkant.</summary>
    public static (double Width, double Height) PaperSize(SheetSize size, (double W, double H) firstPage) => size switch
    {
        SheetSize.A4 => (595.28, 841.89),
        SheetSize.A3 => (841.89, 1190.55),
        SheetSize.Letter => (612, 792),
        _ => (Math.Min(firstPage.W, firstPage.H), Math.Max(firstPage.W, firstPage.H)),
    };

    /// <summary>
    /// Blätter planen. <paramref name="sizes"/>: Größe jeder Seite des Dokuments (Punkte, Drehung berücksichtigt);
    /// <paramref name="pages"/>: gewählte Seiten (0-basiert) in Druckreihenfolge.
    /// </summary>
    public static SheetPlan Plan(IReadOnlyList<(double W, double H)> sizes, IReadOnlyList<int> pages, NUpSettings settings)
    {
        if (pages.Count == 0) throw new ArgumentException("Keine Seiten.", nameof(pages));
        var first = sizes[pages[0]];
        var (pw, ph) = PaperSize(settings.Size, first);
        double margin = CropPlanner.ToPoints(Math.Clamp(settings.MarginMm, 0, MaxMarginMm));
        var (cols, rows) = settings.Booklet ? (1, 2) : Grid(settings.PerSheet);

        // Ausrichtung: die, bei der die erste Seite größer erscheint (bei Gleichstand hochkant)
        bool landscape = Scale(first, pw, ph, cols, rows, margin, settings.Booklet) < Scale(first, ph, pw, rows, cols, margin, settings.Booklet) - 1e-6;
        if (landscape) (pw, ph, cols, rows) = (ph, pw, rows, cols);
        var (cw, ch) = Cell(pw, ph, cols, rows, margin, settings.Booklet);

        var slots = settings.Booklet ? BookletOrder(pages.Count).Select(i => i < 0 ? -1 : pages[i]).ToArray() : pages.ToArray();
        int perSheet = cols * rows;
        var sheets = new List<IReadOnlyList<PlacedPage>>();
        for (int start = 0; start < slots.Length; start += perSheet)
        {
            var sheet = new List<PlacedPage>();
            for (int k = 0; k < perSheet && start + k < slots.Length; k++)
            {
                int page = slots[start + k];
                if (page < 0) continue; // leere Seite der Broschüre
                var (col, row) = settings.Order == SheetOrder.ColumnsFirst && !settings.Booklet ? (k / rows, k % rows) : (k % cols, k / cols);
                double cellX = margin + col * (cw + (settings.Booklet ? 0 : margin));
                double cellTop = ph - margin - row * (ch + margin);
                var (w, h) = sizes[page];
                double scale = Math.Min(cw / w, ch / h);
                double sw = w * scale, sh = h * scale;
                // Broschüre: Seiten liegen am Falz an; sonst mittig in ihrer Zelle
                double x = !settings.Booklet ? cellX + (cw - sw) / 2 : col == 0 ? cellX + cw - sw : cellX;
                sheet.Add(new PlacedPage(page, x, cellTop - ch + (ch - sh) / 2, sw, sh));
            }
            sheets.Add(sheet);
        }
        return new SheetPlan(pw, ph, sheets, settings.Frames);
    }

    /// <summary>
    /// Reihenfolge für eine Broschüre aus <paramref name="count"/> Seiten, aufgefüllt auf ein Vielfaches von 4; je Blattseite
    /// links, rechts. Bogen i: Vorderseite (letzte−2i, 2i), Rückseite (2i+1, letzte−2i−1). −1 = leere Seite.
    /// </summary>
    public static int[] BookletOrder(int count)
    {
        int n = (count + 3) / 4 * 4;
        var order = new List<int>(n);
        for (int i = 0; i < n / 4; i++)
            order.AddRange([n - 1 - 2 * i, 2 * i, 2 * i + 1, n - 2 - 2 * i]);
        return order.Select(p => p < count ? p : -1).ToArray();
    }

    /// <summary>Anzahl Blattseiten (PDF-Seiten des Ergebnisses).</summary>
    public static int SheetCount(int pageCount, NUpSettings settings) =>
        settings.Booklet ? (pageCount + 3) / 4 * 2 : (pageCount + settings.PerSheet - 1) / settings.PerSheet;

    private static (double W, double H) Cell(double pw, double ph, int cols, int rows, double margin, bool booklet) =>
        ((pw - 2 * margin - (booklet ? 0 : (cols - 1) * margin)) / cols, (ph - (rows + 1) * margin) / rows);

    private static double Scale((double W, double H) page, double pw, double ph, int cols, int rows, double margin, bool booklet)
    {
        var (cw, ch) = Cell(pw, ph, cols, rows, margin, booklet);
        return cw <= 0 || ch <= 0 ? 0 : Math.Min(cw / page.W, ch / page.H);
    }
}
