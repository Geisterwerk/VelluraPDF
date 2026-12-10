using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Mehrere Seiten pro Blatt und Broschüre: Planung (Core) und neues PDF aus der Druckfassung (Engine).</summary>
public sealed class SheetTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();
    public void Dispose() => _tmp.Dispose();

    private static readonly (double W, double H) A4 = (595, 842);
    private static (double, double)[] Sizes(int n) => Enumerable.Repeat(A4, n).ToArray();

    [Fact]
    public void Two_up_turns_the_sheet_four_up_keeps_it_upright()
    {
        var two = SheetPlanner.Plan(Sizes(5), [0, 1, 2, 3, 4], new NUpSettings(PerSheet: 2));
        Assert.True(two.Width > two.Height);
        Assert.Equal(3, two.Sheets.Count);
        Assert.Single(two.Sheets[2]);
        var (left, right) = (two.Sheets[0][0], two.Sheets[0][1]);
        Assert.Equal((0, 1), (left.PageIndex, right.PageIndex));
        Assert.True(left.X + left.Width <= right.X);
        Assert.InRange(left.Width / 595, 0.65, 0.71); // deutlich größer als 50 %

        var four = SheetPlanner.Plan(Sizes(4), [0, 1, 2, 3], new NUpSettings(PerSheet: 4, MarginMm: 0));
        Assert.True(four.Width < four.Height);
        var p = four.Sheets[0];
        Assert.True(p[0].Y > p[2].Y && p[0].X < p[1].X); // zeilenweise: 1 2 / 3 4
        Assert.InRange(p[0].Width, 297, 298); // halbe Breite, ohne Rand

        var cols = SheetPlanner.Plan(Sizes(4), [0, 1, 2, 3], new NUpSettings(PerSheet: 4, Order: SheetOrder.ColumnsFirst)).Sheets[0];
        Assert.True(cols[1].Y < cols[0].Y && cols[1].X == cols[0].X); // spaltenweise: 1 3 / 2 4
        Assert.True(cols[2].X > cols[0].X);
        Assert.Equal(2, SheetPlanner.SheetCount(5, new NUpSettings(PerSheet: 4)));
    }

    [Fact]
    public void Booklet_order_pads_to_four_and_pages_touch_the_fold()
    {
        Assert.Equal([7, 0, 1, 6, 5, 2, 3, 4], SheetPlanner.BookletOrder(8));
        Assert.Equal([-1, 0, 1, -1, -1, 2, 3, 4], SheetPlanner.BookletOrder(5));
        Assert.Equal([3, 0, 1, 2], SheetPlanner.BookletOrder(4));

        var plan = SheetPlanner.Plan(Sizes(5), [0, 1, 2, 3, 4], new NUpSettings(Booklet: true, PerSheet: 9));
        Assert.Equal(4, plan.Sheets.Count); // 2 Bögen, je Vorder- und Rückseite
        Assert.Equal(4, SheetPlanner.SheetCount(5, new NUpSettings(Booklet: true)));
        Assert.True(plan.Width > plan.Height);
        var front = Assert.Single(plan.Sheets[0]); // links leer (Seite 8), rechts Seite 1
        Assert.Equal(0, front.PageIndex);
        Assert.Equal(plan.Width / 2, front.X, 1);  // liegt am Falz an
        var back = Assert.Single(plan.Sheets[1]); // Seite 2 links am Falz, rechts leer (Seite 7)
        Assert.Equal(1, back.PageIndex);
        Assert.Equal(plan.Width / 2, back.X + back.Width, 1);
        Assert.Equal([2], plan.Sheets[2].Select(b => b.PageIndex));
        Assert.Equal([3, 4], plan.Sheets[3].Select(b => b.PageIndex));
    }

    [Fact]
    public void Sheets_pdf_keeps_text_and_shows_rotated_pages_upright()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 4, outline: false);
        using var doc = _engine.Open(path).Document;
        doc.RotatePages([1], 90);
        using var copy = doc.CreatePrintCopy([0, 1, 2, 3]);
        var sizes = Enumerable.Range(0, 4).Select(copy.PageSize).ToList();
        var plan = SheetPlanner.Plan(sizes, [0, 1, 2, 3], new NUpSettings(PerSheet: 4, Frames: true));
        var target = _tmp.File("4up.pdf");
        copy.SaveSheets(target, plan);

        using var result = _engine.Open(target).Document;
        Assert.Equal(1, result.PageCount);
        var size = result.GetPageInfos()[0];
        Assert.Equal((595, 842), ((int)Math.Round(size.Width), (int)Math.Round(size.Height)));
        var lines = result.GetTextLines(0);
        TextLine Find(string s) => lines.FirstOrDefault(l => l.Text.StartsWith(s))
            ?? throw new Xunit.Sdk.XunitException(string.Join("\n", lines.Select(l => $"{l.Text} {l.Bounds}")));
        var (one, three, four) = (Find("Seite 1 "), Find("Seite 3 "), Find("Seite 4 "));
        var two = Assert.Single(result.Search(0, "Seite 2"));
        Assert.True(one.Bounds.X0 < 297 && one.Bounds.Y0 < 421);   // oben links
        Assert.True(three.Bounds.X0 < 297 && three.Bounds.Y0 > 421); // unten links
        Assert.True(four.Bounds.X0 > 297 && four.Bounds.Y0 > 421);
        Assert.True(two.X0 > 297 && two.Y1 < 421);     // gedrehte Seite rechts oben …
        Assert.True(two.Height > two.Width);           // … mit senkrechtem Text
        Assert.InRange(one.FontSize, 6, 8);                          // 14 pt auf etwa die Hälfte verkleinert
    }
}
