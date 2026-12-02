using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using VelluraPdf.Core;

namespace VelluraPdf.App.Services.Printing;

/// <summary>
/// Drucken unter Windows: Systemdialog <c>PrintDlgEx</c> (Drucker, Seiten, Kopien, Eigenschaften), dann zeichnet
/// PDFium jede Seite vektoriell in den Drucker-Gerätekontext. Den Auftrag beginnt und beendet der UI-Thread
/// (z. B. „Microsoft Print to PDF“ fragt dabei nach dem Dateinamen), die Seiten zeichnet der Dokument-Worker.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsPrintService(Window owner) : IPrintService
{
    public async Task<PrintOutcome> PrintAsync(PrintRequest request)
    {
        var choice = ShowDialog(request);
        if (choice is null) return PrintOutcome.Cancelled;
        var (dc, pages, copies, collate) = choice.Value;
        try
        {
            var docInfo = new DOCINFOW { Size = Marshal.SizeOf<DOCINFOW>(), DocName = request.Title };
            if (StartDocW(dc, ref docInfo) <= 0)
            {
                int err = Marshal.GetLastPInvokeError();
                if (err == ErrorCancelled) return PrintOutcome.Cancelled;
                throw new PrintException($"Der Druckauftrag konnte nicht gestartet werden (Fehler {err}).");
            }
            bool ok = false;
            try
            {
                var paper = Metrics(dc);
                var order = Order(pages.Count, copies, collate);
                int done = 0;
                await request.WithPrintCopy(pages, copy =>
                {
                    foreach (int k in order)
                    {
                        request.Status.Report($"Drucke Seite {++done} von {order.Count} …");
                        if (StartPage(dc) <= 0) throw new PrintException("Der Drucker hat die Seite abgelehnt.");
                        var (w, h) = copy.PageSize(k);
                        var p = PrintLayout.Place(w, h, paper);
                        copy.RenderToDeviceContext(k, dc, p.X, p.Y, p.Width, p.Height, p.Rotate);
                        if (EndPage(dc) <= 0) throw new PrintException("Der Drucker hat die Seite abgelehnt.");
                    }
                });
                ok = EndDoc(dc) > 0;
                if (!ok) throw new PrintException("Der Druckauftrag konnte nicht abgeschlossen werden.");
                return PrintOutcome.Printed;
            }
            finally
            {
                if (!ok) AbortDoc(dc);
            }
        }
        catch (Exception e) when (e is not PrintException)
        {
            throw new PrintException($"Drucken fehlgeschlagen:\n{e.Message}", e);
        }
        finally
        {
            DeleteDC(dc);
        }
    }

    /// <summary>
    /// Reihenfolge der Seiten der Druckfassung (Index in der Kopie). Kopien, die der Treiber nicht selbst
    /// erzeugt, werden hier wiederholt – sortiert (1,2,3,1,2,3) oder nicht (1,1,2,2,3,3).
    /// </summary>
    public static IReadOnlyList<int> Order(int pageCount, int copies, bool collate)
    {
        var order = new List<int>(pageCount * copies);
        if (collate)
            for (int c = 0; c < copies; c++) order.AddRange(Enumerable.Range(0, pageCount));
        else
            for (int i = 0; i < pageCount; i++) order.AddRange(Enumerable.Repeat(i, copies));
        return order;
    }

    private static PaperMetrics Metrics(nint dc) => new(
        GetDeviceCaps(dc, PHYSICALWIDTH), GetDeviceCaps(dc, PHYSICALHEIGHT),
        GetDeviceCaps(dc, PHYSICALOFFSETX), GetDeviceCaps(dc, PHYSICALOFFSETY),
        GetDeviceCaps(dc, HORZRES), GetDeviceCaps(dc, VERTRES),
        GetDeviceCaps(dc, LOGPIXELSX), GetDeviceCaps(dc, LOGPIXELSY));

    /// <summary>Druckdialog; null = abgebrochen. Seiten 0-basiert und aufsteigend.</summary>
    private unsafe (nint Dc, IReadOnlyList<int> Pages, int Copies, bool Collate)? ShowDialog(PrintRequest request)
    {
        const int MaxRanges = 32;
        var ranges = (PRINTPAGERANGE*)NativeMemory.AllocZeroed(MaxRanges, (nuint)sizeof(PRINTPAGERANGE));
        var pd = new PRINTDLGEX
        {
            StructSize = (uint)sizeof(PRINTDLGEX),
            Owner = owner.TryGetPlatformHandle()?.Handle ?? 0,
            Flags = PD_RETURNDC | PD_USEDEVMODECOPIESANDCOLLATE | PD_NOSELECTION,
            MaxPageRanges = MaxRanges,
            PageRanges = ranges,
            MinPage = 1,
            MaxPage = (uint)request.PageCount,
            Copies = 1,
            StartPage = START_PAGE_GENERAL,
        };
        try
        {
            int hr = PrintDlgExW(&pd);
            if (hr != 0) throw new PrintException($"Der Druckdialog konnte nicht geöffnet werden (0x{hr:X8}).");
            if (pd.ResultAction != PD_RESULT_PRINT)
            {
                if (pd.Dc != 0) DeleteDC(pd.Dc);
                return null;
            }
            if (pd.Dc == 0) throw new PrintException("Für den gewählten Drucker wurde kein Gerätekontext geliefert.");

            IEnumerable<int> pages;
            if ((pd.Flags & PD_CURRENTPAGE) != 0) pages = [request.CurrentPage];
            else if ((pd.Flags & PD_PAGENUMS) != 0)
                pages = Enumerable.Range(0, (int)pd.PageRangeCount).SelectMany(i =>
                {
                    int a = (int)Math.Min(ranges[i].From, ranges[i].To), b = (int)Math.Max(ranges[i].From, ranges[i].To);
                    return Enumerable.Range(a - 1, b - a + 1);
                });
            else pages = Enumerable.Range(0, request.PageCount);
            var list = pages.Where(p => p >= 0 && p < request.PageCount).Distinct().Order().ToArray();
            if (list.Length == 0)
            {
                DeleteDC(pd.Dc);
                return null;
            }
            return (pd.Dc, list, (int)Math.Max(1, pd.Copies), (pd.Flags & PD_COLLATE) != 0);
        }
        finally
        {
            if (pd.DevMode != 0) GlobalFree(pd.DevMode);
            if (pd.DevNames != 0) GlobalFree(pd.DevNames);
            NativeMemory.Free(ranges);
        }
    }

    // ------------------------------------------------------------------ Win32
    private const uint PD_NOSELECTION = 0x4, PD_PAGENUMS = 0x2, PD_COLLATE = 0x10, PD_RETURNDC = 0x100,
        PD_USEDEVMODECOPIESANDCOLLATE = 0x40000, PD_CURRENTPAGE = 0x400000, START_PAGE_GENERAL = 0xFFFFFFFF, PD_RESULT_PRINT = 1;
    private const int HORZRES = 8, VERTRES = 10, LOGPIXELSX = 88, LOGPIXELSY = 90, PHYSICALWIDTH = 110, PHYSICALHEIGHT = 111,
        PHYSICALOFFSETX = 112, PHYSICALOFFSETY = 113, ErrorCancelled = 1223;

    [StructLayout(LayoutKind.Sequential)]
    private struct PRINTPAGERANGE { public uint From, To; }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct PRINTDLGEX
    {
        public uint StructSize;
        public nint Owner, DevMode, DevNames, Dc;
        public uint Flags, Flags2, ExclusionFlags, PageRangeCount, MaxPageRanges;
        public PRINTPAGERANGE* PageRanges;
        public uint MinPage, MaxPage, Copies;
        public nint Instance, PrintTemplateName, Callback;
        public uint PropertyPageCount;
        public nint PropertyPages;
        public uint StartPage, ResultAction;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DOCINFOW
    {
        public int Size;
        public string DocName;
        public string? Output, Datatype;
        public uint Type;
    }

    [LibraryImport("comdlg32.dll")] private static unsafe partial int PrintDlgExW(PRINTDLGEX* pd);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int StartDocW(nint dc, ref DOCINFOW info);
    [LibraryImport("gdi32.dll")] private static partial int StartPage(nint dc);
    [LibraryImport("gdi32.dll")] private static partial int EndPage(nint dc);
    [LibraryImport("gdi32.dll")] private static partial int EndDoc(nint dc);
    [LibraryImport("gdi32.dll")] private static partial int AbortDoc(nint dc);
    [LibraryImport("gdi32.dll")] private static partial int GetDeviceCaps(nint dc, int index);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalFree(nint mem);
}
