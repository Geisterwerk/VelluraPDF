using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services.Printing;

/// <summary>
/// Drucken unter Windows: Drucker aus dem Spooler, Einstellungen als DEVMODE je Drucker (änderbar über den
/// Dialog des Treibers), dann zeichnet PDFium jede Seite vektoriell in den Drucker-Gerätekontext. Den Auftrag
/// beginnt und beendet der UI-Thread (z. B. „Microsoft Print to PDF“ fragt dabei nach dem Dateinamen).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsPrinterBackend : IPrinterBackend
{
    private readonly Dictionary<string, byte[]> _devModes = [];
    private readonly Lock _sync = new();

    public bool HasPrinterSettings => true;

    public Task<PrinterList> GetPrintersAsync() => Task.Run(() => new PrinterList(EnumPrinters(), DefaultPrinter()));

    public Task<PaperMetrics> GetPaperAsync(string printer, bool landscape) => Task.Run(() =>
    {
        var devMode = DevModeFor(printer, landscape);
        var dc = CreateDc(printer, devMode, infoOnly: true);
        try { return Metrics(dc); }
        finally { DeleteDC(dc); }
    });

    public async Task<bool?> ShowPrinterSettingsAsync(Window owner, string printer, bool landscape)
    {
        var current = await Task.Run(() => DevModeFor(printer, landscape));
        var hwnd = owner.TryGetPlatformHandle()?.Handle ?? 0;
        if (!OpenPrinterW(printer, out var handle, 0)) throw new PrintException($"Der Drucker „{printer}“ ist nicht erreichbar.");
        try
        {
            var result = new byte[Math.Max(current.Length, DocumentPropertiesSize(handle, printer))];
            int answer;
            unsafe
            {
                fixed (byte* input = current)
                fixed (byte* output = result)
                    answer = DocumentPropertiesW(hwnd, handle, printer, output, input, DM_IN_BUFFER | DM_OUT_BUFFER | DM_IN_PROMPT);
            }
            if (answer != IDOK) return null;
            lock (_sync) _devModes[printer] = result;
            return BitConverter.ToInt16(result, OffsetOrientation) == DMORIENT_LANDSCAPE;
        }
        finally
        {
            ClosePrinter(handle);
        }
    }

    public async Task<PrintOutcome> PrintAsync(PrintJob job, IPrintDocument copy, string title, IProgress<string> status)
    {
        var devMode = await Task.Run(() => DevModeFor(job.Printer, job.Landscape));
        var dc = CreateDc(job.Printer, devMode, infoOnly: false);
        try
        {
            var docInfo = new DOCINFOW { Size = Marshal.SizeOf<DOCINFOW>(), DocName = title };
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
                var order = Order(job.Pages.Count, job.Copies, job.Collate);
                await Task.Run(() =>
                {
                    for (int n = 0; n < order.Count; n++)
                    {
                        status.Report($"Drucke Seite {n + 1} von {order.Count} …");
                        int k = job.Pages[order[n]];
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
        finally
        {
            DeleteDC(dc);
        }
    }

    /// <summary>
    /// Reihenfolge der Druckseiten als Index in die Seitenauswahl. Kopien werden hier wiederholt (der Treiber
    /// druckt jede Seite einmal) – sortiert (1,2,3,1,2,3) oder nicht (1,1,2,2,3,3).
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

    // ------------------------------------------------------------------ DEVMODE
    /// <summary>Einstellungen des Druckers (zwischengespeichert) mit gewünschter Ausrichtung und einer Kopie.</summary>
    private byte[] DevModeFor(string printer, bool landscape)
    {
        byte[]? stored;
        lock (_sync) _devModes.TryGetValue(printer, out stored);
        if (stored is null)
        {
            stored = DefaultDevMode(printer);
            lock (_sync) _devModes.TryAdd(printer, stored);
        }
        var dm = (byte[])stored.Clone();
        if (dm.Length >= OffsetCopies + 2)
        {
            uint fields = BitConverter.ToUInt32(dm, OffsetFields) | DM_ORIENTATION | DM_COPIES;
            BitConverter.TryWriteBytes(dm.AsSpan(OffsetFields), fields);
            BitConverter.TryWriteBytes(dm.AsSpan(OffsetOrientation), landscape ? DMORIENT_LANDSCAPE : DMORIENT_PORTRAIT);
            BitConverter.TryWriteBytes(dm.AsSpan(OffsetCopies), (short)1);
        }
        return dm;
    }

    private static byte[] DefaultDevMode(string printer)
    {
        if (!OpenPrinterW(printer, out var handle, 0)) throw new PrintException($"Der Drucker „{printer}“ ist nicht erreichbar.");
        try
        {
            int size = DocumentPropertiesSize(handle, printer);
            var dm = new byte[size];
            unsafe
            {
                fixed (byte* output = dm)
                    if (DocumentPropertiesW(0, handle, printer, output, null, DM_OUT_BUFFER) != IDOK)
                        throw new PrintException($"Die Einstellungen des Druckers „{printer}“ konnten nicht gelesen werden.");
            }
            return dm;
        }
        finally
        {
            ClosePrinter(handle);
        }
    }

    private static unsafe int DocumentPropertiesSize(nint handle, string printer)
    {
        int size = DocumentPropertiesW(0, handle, printer, null, null, 0);
        return size > 0 ? size : throw new PrintException($"Der Treiber des Druckers „{printer}“ antwortet nicht.");
    }

    private static unsafe nint CreateDc(string printer, byte[] devMode, bool infoOnly)
    {
        nint dc;
        fixed (byte* dm = devMode)
            dc = infoOnly ? CreateICW(null, printer, null, dm) : CreateDCW(null, printer, null, dm);
        return dc != 0 ? dc : throw new PrintException($"Der Drucker „{printer}“ ist nicht erreichbar.");
    }

    private static PaperMetrics Metrics(nint dc) => new(
        GetDeviceCaps(dc, PHYSICALWIDTH), GetDeviceCaps(dc, PHYSICALHEIGHT),
        GetDeviceCaps(dc, PHYSICALOFFSETX), GetDeviceCaps(dc, PHYSICALOFFSETY),
        GetDeviceCaps(dc, HORZRES), GetDeviceCaps(dc, VERTRES),
        GetDeviceCaps(dc, LOGPIXELSX), GetDeviceCaps(dc, LOGPIXELSY));

    // ------------------------------------------------------------------ Druckerliste
    private static unsafe IReadOnlyList<string> EnumPrinters()
    {
        const uint Flags = PRINTER_ENUM_LOCAL | PRINTER_ENUM_CONNECTIONS;
        EnumPrintersW(Flags, null, 4, null, 0, out uint needed, out _);
        if (needed == 0) return [];
        var buffer = new byte[needed];
        fixed (byte* p = buffer)
        {
            if (!EnumPrintersW(Flags, null, 4, p, needed, out _, out uint count)) return [];
            var infos = (PRINTER_INFO_4*)p;
            var names = new List<string>((int)count);
            for (int i = 0; i < count; i++)
                if (Marshal.PtrToStringUni(infos[i].PrinterName) is { Length: > 0 } name) names.Add(name);
            return names.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
    }

    private static unsafe string? DefaultPrinter()
    {
        uint size = 0;
        GetDefaultPrinterW(null, ref size);
        if (size == 0) return null;
        var buffer = new char[size];
        fixed (char* p = buffer)
            return GetDefaultPrinterW(p, ref size) ? new string(p) : null;
    }

    // ------------------------------------------------------------------ Win32
    private const int HORZRES = 8, VERTRES = 10, LOGPIXELSX = 88, LOGPIXELSY = 90, PHYSICALWIDTH = 110, PHYSICALHEIGHT = 111,
        PHYSICALOFFSETX = 112, PHYSICALOFFSETY = 113, ErrorCancelled = 1223, IDOK = 1;
    private const uint DM_OUT_BUFFER = 2, DM_IN_PROMPT = 4, DM_IN_BUFFER = 8, DM_ORIENTATION = 0x1, DM_COPIES = 0x100,
        PRINTER_ENUM_LOCAL = 2, PRINTER_ENUM_CONNECTIONS = 4;
    private const short DMORIENT_PORTRAIT = 1, DMORIENT_LANDSCAPE = 2;
    // DEVMODEW: dmDeviceName[32] (64 Bytes), 4 WORD, dmFields (DWORD) bei 72, dann dmOrientation … dmCopies.
    private const int OffsetFields = 72, OffsetOrientation = 76, OffsetCopies = 86;

    [StructLayout(LayoutKind.Sequential)]
    private struct PRINTER_INFO_4 { public nint PrinterName, ServerName; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DOCINFOW
    {
        public int Size;
        public string DocName;
        public string? Output, Datatype;
        public uint Type;
    }

    [LibraryImport("winspool.drv", EntryPoint = "EnumPrintersW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumPrintersW(uint flags, string? name, uint level, byte* buffer, uint size, out uint needed, out uint returned);
    [LibraryImport("winspool.drv")] [return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool GetDefaultPrinterW(char* buffer, ref uint size);
    [LibraryImport("winspool.drv", StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenPrinterW(string name, out nint handle, nint defaults);
    [LibraryImport("winspool.drv")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ClosePrinter(nint handle);
    [LibraryImport("winspool.drv", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int DocumentPropertiesW(nint hwnd, nint printer, string name, byte* output, byte* input, uint mode);
    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)] private static unsafe partial nint CreateDCW(string? driver, string device, string? port, byte* devMode);
    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)] private static unsafe partial nint CreateICW(string? driver, string device, string? port, byte* devMode);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int StartDocW(nint dc, ref DOCINFOW info);
    [LibraryImport("gdi32.dll")] private static partial int StartPage(nint dc);
    [LibraryImport("gdi32.dll")] private static partial int EndPage(nint dc);
    [LibraryImport("gdi32.dll")] private static partial int EndDoc(nint dc);
    [LibraryImport("gdi32.dll")] private static partial int AbortDoc(nint dc);
    [LibraryImport("gdi32.dll")] private static partial int GetDeviceCaps(nint dc, int index);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
}
