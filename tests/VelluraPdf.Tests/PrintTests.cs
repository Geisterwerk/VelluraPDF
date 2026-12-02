using System.Runtime.InteropServices;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Druckausgabe (GDI) – geprüft über einen Speicher-Gerätekontext statt eines echten Druckers.</summary>
public sealed partial class PrintTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>Seite in einen 32-Bit-DIB zeichnen und die BGRA-Pixel zurückgeben.</summary>
    private static unsafe byte[] PrintToBitmap(IPrintDocument doc, int page, int width, int height)
    {
        var dc = CreateCompatibleDC(0);
        var info = new BITMAPINFOHEADER { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        void* bits;
        var bmp = CreateDIBSection(dc, &info, 0, &bits, 0, 0);
        var old = SelectObject(dc, bmp);
        try
        {
            new Span<byte>(bits, width * height * 4).Fill(0xFF);
            doc.RenderToDeviceContext(page, dc, 0, 0, width, height);
            GdiFlush();
            return new Span<byte>(bits, width * height * 4).ToArray();
        }
        finally
        {
            SelectObject(dc, old);
            DeleteObject(bmp);
            DeleteDC(dc);
        }
    }

    private static int Dark(byte[] px, int width, PdfRect area, double scale)
    {
        int n = 0;
        for (int y = (int)(area.Y0 * scale); y < (int)(area.Y1 * scale); y++)
            for (int x = (int)(area.X0 * scale); x < (int)(area.X1 * scale); x++)
            {
                int i = (y * width + x) * 4;
                if (px[i] < 128 && px[i + 1] < 128 && px[i + 2] < 128) n++;
            }
        return n;
    }

    [Fact]
    public void Page_content_is_printed()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), 2)).Document;
        using var print = doc.CreatePrintCopy([0, 1]);
        Assert.Equal(2, print.PageCount);
        Assert.Equal((595, 842), print.PageSize(0));
        var px = PrintToBitmap(print, 0, 1190, 1684); // Maßstab 2
        Assert.True(Dark(px, 1190, new PdfRect(72, 85, 300, 105), 2) > 200, "Text der Seite fehlt");
        Assert.Equal(0, Dark(px, 1190, new PdfRect(72, 300, 500, 700), 2));
    }

    [Fact]
    public void Filled_form_values_are_printed_without_highlight()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var doc = _engine.Open(TestPdf.CreateForm(_tmp.File("f.pdf"))).Document;
        var fields = doc.GetFormFields(0);
        PdfRect Inner(string name) { var b = fields.Single(f => f.Name == name).Bounds; return new PdfRect(b.X0 + 3, b.Y0 + 3, b.X1 - 3, b.Y1 - 3); }
        void Click((double X, double Y) p)
        {
            doc.FormMouse(0, FormMouseAction.Down, new PdfPoint(p.X, p.Y), FormModifiers.None);
            doc.FormMouse(0, FormMouseAction.Up, new PdfPoint(p.X, p.Y), FormModifiers.None);
        }
        Click(TestPdf.FormLayout.Zustimmung);
        Click(TestPdf.FormLayout.Name);
        doc.FormText("Gedruckt"); // noch im Feld – die Druckfassung übernimmt die Eingabe

        using var print = doc.CreatePrintCopy([0]);
        var px = PrintToBitmap(print, 0, 1190, 1684);
        Assert.True(Dark(px, 1190, Inner("Name"), 2) > 100, "Feldwert fehlt im Druck");
        Assert.True(Dark(px, 1190, Inner("Zustimmung"), 2) > 30, "Häkchen fehlt im Druck");
        Assert.True(Dark(px, 1190, Inner("Land"), 2) > 100, "Vorbelegter Wert ohne Erscheinungsbild fehlt im Druck");
        // Keine Feld-Hervorhebung: rechts im leeren Teil des Namensfelds bleibt es weiß.
        var name = fields.Single(f => f.Name == "Name").Bounds;
        int i = ((int)(name.Y0 + name.Y1) * 1190 + (int)((name.X1 - 20) * 2)) * 4;
        Assert.True(px[i] > 240 && px[i + 1] > 240 && px[i + 2] > 240, $"Hintergrund nicht weiß: {px[i]},{px[i + 1]},{px[i + 2]}");
        // Das Original bleibt ein bedienbares Formular.
        Assert.Equal("Gedruckt", doc.GetFormFields(0).Single(f => f.Name == "Name").Value);
    }

    [Fact]
    public void Print_copy_contains_only_selected_pages_and_is_unencrypted()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("geheim.pdf"), 5, password: "pw"), "pw").Document;
        using var print = doc.CreatePrintCopy([1, 3]);
        Assert.Equal(2, print.PageCount);
        var path = _tmp.File("druck.pdf");
        print.SaveAs(path);
        using var saved = _engine.Open(path).Document; // ohne Passwort lesbar
        Assert.Equal(2, saved.PageCount);
        Assert.NotEmpty(saved.Search(0, "SuchwortX")); // Seite 2 (ungerade Marker)
        Assert.Equal(5, doc.PageCount);
    }

    [Fact]
    public void Preview_shows_form_values_and_can_be_rotated()
    {
        using var doc = _engine.Open(TestPdf.CreateForm(_tmp.File("f.pdf"))).Document;
        var name = doc.GetFormFields(0).Single(f => f.Name == "Name").Bounds;
        var at = new PdfPoint(TestPdf.FormLayout.Name.X, TestPdf.FormLayout.Name.Y);
        doc.FormMouse(0, FormMouseAction.Down, at, FormModifiers.None);
        doc.FormMouse(0, FormMouseAction.Up, at, FormModifiers.None);
        doc.FormText("Vorschau");

        using var print = doc.CreatePrintCopy([0]);
        var img = print.Render(0, 2);
        Assert.Equal((1190, 1684), (img.Width, img.Height));
        Assert.True(Dark(img.Pixels, img.Width, new PdfRect(name.X0 + 3, name.Y0 + 3, name.X1 - 3, name.Y1 - 3), 2) > 100, "Feldwert fehlt in der Vorschau");
        var rotated = print.Render(0, 1, rotate: true);
        Assert.Equal((842, 595), (rotated.Width, rotated.Height));
    }

    [Fact]
    public void Print_copy_saves_a_page_subset_flattened()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), 5)).Document;
        using var print = doc.CreatePrintCopy([0, 1, 2, 3, 4]);
        var path = _tmp.File("teil.pdf");
        print.SaveAs(path, [1, 3]);
        using var saved = _engine.Open(path).Document;
        Assert.Equal(2, saved.PageCount);
        Assert.NotEmpty(saved.Search(0, "SuchwortX"));
        Assert.Equal(5, print.PageCount);

        using var form = _engine.Open(TestPdf.CreateForm(_tmp.File("f.pdf"))).Document;
        using var formPrint = form.CreatePrintCopy([0]);
        var flat = _tmp.File("flach.pdf");
        formPrint.SaveAs(flat, [0]);
        using var flatDoc = _engine.Open(flat).Document;
        Assert.Empty(flatDoc.GetFormFields(0));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static unsafe partial nint CreateDIBSection(nint dc, BITMAPINFOHEADER* info, uint usage, void** bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GdiFlush();
}

public sealed class PrintLayoutTests
{
    // A4 bei 600 dpi: 4960 × 7016, bedruckbar mit 100 px Rand
    private static readonly PaperMetrics A4 = new(4960, 7016, 100, 100, 4760, 6816, 600, 600);

    [Fact]
    public void A4_page_shrinks_slightly_into_printable_area_and_stays_centered()
    {
        var p = PrintLayout.Place(595.28, 841.89, A4);
        Assert.False(p.Rotate);
        Assert.InRange(p.Width, 4755, 4760); // durch die Breite begrenzt
        Assert.InRange(p.Height, 6725, 6740);
        Assert.Equal(0, p.X);
        Assert.InRange(p.Y + 100 + p.Height / 2, 3505, 3511); // senkrecht mittig auf dem Blatt
    }

    [Fact]
    public void Small_page_keeps_size_and_is_centered_on_paper()
    {
        var p = PrintLayout.Place(297.64, 419.53, A4); // A6
        Assert.False(p.Rotate);
        Assert.InRange(p.Width, 2475, 2485);
        Assert.InRange(p.X + 100 + p.Width / 2, 2475, 2485); // Mitte des Blatts
    }

    [Fact]
    public void Landscape_page_is_rotated_on_portrait_paper()
    {
        var p = PrintLayout.Place(841.89, 595.28, A4);
        Assert.True(p.Rotate);
        Assert.True(p.Height > p.Width);
    }

    [Fact]
    public void Oversized_page_is_shrunk_to_printable_area()
    {
        var p = PrintLayout.Place(1190.55, 1683.78, A4); // A2
        Assert.True(p.Width <= 4760 && p.Height <= 6816);
        Assert.InRange(p.Width, 4755, 4760);
    }
}
