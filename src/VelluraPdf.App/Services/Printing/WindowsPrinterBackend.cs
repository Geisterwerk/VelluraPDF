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

    /// <summary>Für Tests: in diese Datei drucken (z. B. mit „Microsoft Print to PDF“, ohne Speichern-Dialog).</summary>
    public string? PrintToFile { get; set; }

    public bool HasPrinterSettings => true;

    public Task<PrinterList> GetPrintersAsync() => Task.Run(() => new PrinterList(EnumPrinters(), DefaultPrinter()));

    public Task<PrinterCapabilities> GetCapabilitiesAsync(string printer) => Task.Run(() =>
    {
        var dm = StoredDevMode(printer);
        uint fields = BitConverter.ToUInt32(dm, OffsetFields);
        string? defaultPaper = (fields & DM_PAPERSIZE) != 0 ? BitConverter.ToInt16(dm, OffsetPaperSize).ToString() : null;
        bool defaultMono = (fields & DM_COLOR) != 0 && BitConverter.ToInt16(dm, OffsetColor) == DMCOLOR_MONOCHROME;
        bool color = Capability(printer, DC_COLORDEVICE) == 1;
        bool duplex = Capability(printer, DC_DUPLEX) == 1;
        return new PrinterCapabilities(Papers(printer), defaultPaper, color, defaultMono || !color, duplex);
    });

    public Task<PaperMetrics> GetPaperAsync(PrinterSettings settings) => Task.Run(() =>
    {
        var dc = CreateDc(settings.Printer, DevModeFor(settings), infoOnly: true);
        try { return Metrics(dc); }
        finally { DeleteDC(dc); }
    });

    public async Task<PrinterSettings?> ShowPrinterSettingsAsync(Window owner, PrinterSettings settings)
    {
        var current = await Task.Run(() => DevModeFor(settings));
        var hwnd = owner.TryGetPlatformHandle()?.Handle ?? 0;
        if (!OpenPrinterW(settings.Printer, out var handle, 0)) throw new PrintException($"Der Drucker „{settings.Printer}“ ist nicht erreichbar.");
        try
        {
            var result = new byte[Math.Max(current.Length, DocumentPropertiesSize(handle, settings.Printer))];
            int answer;
            unsafe
            {
                fixed (byte* input = current)
                fixed (byte* output = result)
                    answer = DocumentPropertiesW(hwnd, handle, settings.Printer, output, input, DM_IN_BUFFER | DM_OUT_BUFFER | DM_IN_PROMPT);
            }
            if (answer != IDOK) return null;
            lock (_sync) _devModes[settings.Printer] = result;
            return ReadSettings(settings.Printer, result);
        }
        finally
        {
            ClosePrinter(handle);
        }
    }

    public async Task<PrintOutcome> PrintAsync(PrintJob job, IPrintDocument copy, string title, IProgress<string> status)
    {
        var s = job.Settings;
        var devMode = await Task.Run(() => DevModeFor(s));
        var dc = CreateDc(s.Printer, devMode, infoOnly: false);
        try
        {
            var docInfo = new DOCINFOW { Size = Marshal.SizeOf<DOCINFOW>(), DocName = title, Output = PrintToFile };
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
                var sheets = PrintLayout.Sheets(job.Pages, job.Layout.PagesPerSheet);
                var order = PrintLayout.SideOrder(sheets.Count, job.Copies, job.Collate, s.Duplex != DuplexMode.Off);
                await Task.Run(() =>
                {
                    for (int n = 0; n < order.Count; n++)
                    {
                        status.Report($"Drucke Blatt {n + 1} von {order.Count} …");
                        if (StartPage(dc) <= 0) throw new PrintException("Der Drucker hat die Seite abgelehnt.");
                        if (order[n] is { } side)
                        {
                            var pages = sheets[side];
                            var places = PrintLayout.PlaceSheet(pages.Select(copy.PageSize).ToArray(), paper, job.Layout);
                            for (int i = 0; i < places.Count; i++)
                            {
                                var p = places[i];
                                copy.RenderToDeviceContext(pages[i], dc, p.X, p.Y, p.Width, p.Height, p.Rotate, s.Monochrome);
                            }
                        }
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

    // ------------------------------------------------------------------ DEVMODE
    private byte[] StoredDevMode(string printer)
    {
        lock (_sync)
            if (_devModes.TryGetValue(printer, out var stored)) return stored;
        var dm = DefaultDevMode(printer);
        lock (_sync) return _devModes.TryAdd(printer, dm) ? dm : _devModes[printer];
    }

    /// <summary>Einstellungen des Druckers (zwischengespeichert) mit den gewählten Werten und einer Kopie.</summary>
    private byte[] DevModeFor(PrinterSettings s)
    {
        var dm = (byte[])StoredDevMode(s.Printer).Clone();
        if (dm.Length < OffsetDuplex + 2) return dm;
        uint fields = BitConverter.ToUInt32(dm, OffsetFields) | DM_ORIENTATION | DM_COPIES | DM_COLOR | DM_DUPLEX;
        Write(dm, OffsetOrientation, s.Landscape ? DMORIENT_LANDSCAPE : DMORIENT_PORTRAIT);
        Write(dm, OffsetCopies, 1);
        Write(dm, OffsetColor, s.Monochrome ? DMCOLOR_MONOCHROME : DMCOLOR_COLOR);
        Write(dm, OffsetDuplex, s.Duplex switch { DuplexMode.LongEdge => DMDUP_VERTICAL, DuplexMode.ShortEdge => DMDUP_HORIZONTAL, _ => DMDUP_SIMPLEX });
        if (s.Paper is not null && short.TryParse(s.Paper, out short paper))
        {
            fields = (fields | DM_PAPERSIZE) & ~(DM_PAPERLENGTH | DM_PAPERWIDTH); // Format statt freier Maße
            Write(dm, OffsetPaperSize, paper);
        }
        BitConverter.TryWriteBytes(dm.AsSpan(OffsetFields), fields);
        return dm;
    }

    private static void Write(byte[] dm, int offset, short value) => BitConverter.TryWriteBytes(dm.AsSpan(offset), value);

    /// <summary>Einstellungen aus einem DEVMODE lesen (nach dem Treiber-Dialog).</summary>
    public static PrinterSettings ReadSettings(string printer, byte[] dm)
    {
        if (dm.Length < OffsetDuplex + 2) return new PrinterSettings(printer, false);
        uint fields = BitConverter.ToUInt32(dm, OffsetFields);
        short Read(int offset) => BitConverter.ToInt16(dm, offset);
        return new PrinterSettings(
            printer,
            Landscape: (fields & DM_ORIENTATION) != 0 && Read(OffsetOrientation) == DMORIENT_LANDSCAPE,
            Paper: (fields & DM_PAPERSIZE) != 0 ? Read(OffsetPaperSize).ToString() : null,
            Monochrome: (fields & DM_COLOR) != 0 && Read(OffsetColor) == DMCOLOR_MONOCHROME,
            Duplex: (fields & DM_DUPLEX) == 0 ? DuplexMode.Off : Read(OffsetDuplex) switch
            {
                DMDUP_VERTICAL => DuplexMode.LongEdge,
                DMDUP_HORIZONTAL => DuplexMode.ShortEdge,
                _ => DuplexMode.Off,
            });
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

    private static unsafe int Capability(string printer, ushort capability) => DeviceCapabilitiesW(printer, null, capability, null, null);

    /// <summary>Papierformate des Treibers (Nummer und Name), doppelte Namen nur einmal.</summary>
    private static unsafe IReadOnlyList<PaperInfo> Papers(string printer)
    {
        int count = DeviceCapabilitiesW(printer, null, DC_PAPERS, null, null);
        if (count <= 0) return [];
        var ids = new short[count];
        var names = new char[count * 64];
        fixed (short* pi = ids)
            if (DeviceCapabilitiesW(printer, null, DC_PAPERS, pi, null) != count) return [];
        fixed (char* pn = names)
            if (DeviceCapabilitiesW(printer, null, DC_PAPERNAMES, pn, null) != count) return [];
        var result = new List<PaperInfo>(count);
        var seen = new HashSet<string>();
        for (int i = 0; i < count; i++)
        {
            var name = new string(names, i * 64, 64).TrimEnd('\0').Trim();
            if (name.Length > 0 && seen.Add(name)) result.Add(new PaperInfo(ids[i].ToString(), name));
        }
        return result;
    }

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
    private const uint DM_OUT_BUFFER = 2, DM_IN_PROMPT = 4, DM_IN_BUFFER = 8,
        DM_ORIENTATION = 0x1, DM_PAPERSIZE = 0x2, DM_PAPERLENGTH = 0x4, DM_PAPERWIDTH = 0x8, DM_COPIES = 0x100,
        DM_COLOR = 0x800, DM_DUPLEX = 0x1000, PRINTER_ENUM_LOCAL = 2, PRINTER_ENUM_CONNECTIONS = 4;
    private const ushort DC_PAPERS = 2, DC_DUPLEX = 7, DC_PAPERNAMES = 16, DC_COLORDEVICE = 32;
    private const short DMORIENT_PORTRAIT = 1, DMORIENT_LANDSCAPE = 2, DMCOLOR_MONOCHROME = 1, DMCOLOR_COLOR = 2,
        DMDUP_SIMPLEX = 1, DMDUP_VERTICAL = 2, DMDUP_HORIZONTAL = 3;
    // DEVMODEW: dmDeviceName[32] (64 Bytes), 4 WORD, dmFields (DWORD) bei 72, dann dmOrientation, dmPaperSize …
    private const int OffsetFields = 72, OffsetOrientation = 76, OffsetPaperSize = 78, OffsetCopies = 86, OffsetColor = 92, OffsetDuplex = 94;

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
    [LibraryImport("winspool.drv", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int DeviceCapabilitiesW(string device, string? port, ushort capability, void* output, byte* devMode);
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
