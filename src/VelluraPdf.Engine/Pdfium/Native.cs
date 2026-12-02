using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace VelluraPdf.Engine.Pdfium;

// Minimale P/Invoke-Schicht für die PDFium-C-API (public/fpdfview.h, fpdf_edit.h, fpdf_text.h, fpdf_doc.h,
// fpdf_ppo.h, fpdf_save.h). C-"unsigned long" ist plattformabhängig (Windows 32 Bit) -> CULong.

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FPDF_FILEACCESS
{
    public CULong FileLen;
    public delegate* unmanaged[Cdecl]<nint, CULong, byte*, CULong, int> GetBlock;
    public nint Param;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FPDF_FILEWRITE
{
    public int Version;
    public delegate* unmanaged[Cdecl]<FPDF_FILEWRITE*, void*, CULong, int> WriteBlock;
}

/// <summary>FPDF_FILEWRITE plus Kontextzeiger direkt dahinter (PDFium übergibt nur pThis).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct FileWriteWithContext
{
    public FPDF_FILEWRITE Base;
    public nint Handle;
}

internal static unsafe partial class Native
{
    private const string Lib = "pdfium";

    public const int FPDF_ERR_SUCCESS = 0, FPDF_ERR_UNKNOWN = 1, FPDF_ERR_FILE = 2, FPDF_ERR_FORMAT = 3,
        FPDF_ERR_PASSWORD = 4, FPDF_ERR_SECURITY = 5, FPDF_ERR_PAGE = 6;
    public const int FPDFBitmap_BGRA = 4;
    public const int FPDF_ANNOT = 0x01;
    public const uint FPDF_NO_INCREMENTAL = 2;

    [LibraryImport(Lib)] public static partial void FPDF_InitLibrary();
    [LibraryImport(Lib)] public static partial CULong FPDF_GetLastError();

    [LibraryImport(Lib)] public static partial nint FPDF_LoadCustomDocument(FPDF_FILEACCESS* access, byte* password);
    [LibraryImport(Lib)] public static partial nint FPDF_LoadMemDocument64(void* data, nuint size, byte* password);
    [LibraryImport(Lib)] public static partial nint FPDF_CreateNewDocument();
    [LibraryImport(Lib)] public static partial void FPDF_CloseDocument(nint doc);
    [LibraryImport(Lib)] public static partial int FPDF_GetPageCount(nint doc);
    [LibraryImport(Lib)] public static partial int FPDF_GetSecurityHandlerRevision(nint doc);

    [LibraryImport(Lib)] public static partial nint FPDF_LoadPage(nint doc, int index);
    [LibraryImport(Lib)] public static partial void FPDF_ClosePage(nint page);
    [LibraryImport(Lib)] public static partial float FPDF_GetPageWidthF(nint page);
    [LibraryImport(Lib)] public static partial float FPDF_GetPageHeightF(nint page);
    [LibraryImport(Lib)] public static partial int FPDFPage_GetRotation(nint page);
    [LibraryImport(Lib)] public static partial void FPDFPage_SetRotation(nint page, int rotate);

    [LibraryImport(Lib)] public static partial nint FPDFBitmap_CreateEx(int width, int height, int format, void* firstScan, int stride);
    [LibraryImport(Lib)] public static partial void FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);
    [LibraryImport(Lib)] public static partial void FPDFBitmap_Destroy(nint bitmap);
    [LibraryImport(Lib)] public static partial void FPDF_RenderPageBitmap(nint bitmap, nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
    [LibraryImport(Lib)] public static partial int FPDF_PageToDevice(nint page, int startX, int startY, int sizeX, int sizeY, int rotate, double pageX, double pageY, int* deviceX, int* deviceY);

    [LibraryImport(Lib)] public static partial nint FPDFText_LoadPage(nint page);
    [LibraryImport(Lib)] public static partial void FPDFText_ClosePage(nint textPage);
    [LibraryImport(Lib)] public static partial nint FPDFText_FindStart(nint textPage, char* findWhat, CULong flags, int startIndex);
    [LibraryImport(Lib)] public static partial int FPDFText_FindNext(nint handle);
    [LibraryImport(Lib)] public static partial int FPDFText_GetSchResultIndex(nint handle);
    [LibraryImport(Lib)] public static partial int FPDFText_GetSchCount(nint handle);
    [LibraryImport(Lib)] public static partial void FPDFText_FindClose(nint handle);
    [LibraryImport(Lib)] public static partial int FPDFText_CountRects(nint textPage, int start, int count);
    [LibraryImport(Lib)] public static partial int FPDFText_GetRect(nint textPage, int index, double* left, double* top, double* right, double* bottom);

    [LibraryImport(Lib)] public static partial nint FPDFBookmark_GetFirstChild(nint doc, nint bookmark);
    [LibraryImport(Lib)] public static partial nint FPDFBookmark_GetNextSibling(nint doc, nint bookmark);
    [LibraryImport(Lib)] public static partial CULong FPDFBookmark_GetTitle(nint bookmark, void* buffer, CULong length);
    [LibraryImport(Lib)] public static partial nint FPDFBookmark_GetDest(nint doc, nint bookmark);
    [LibraryImport(Lib)] public static partial nint FPDFBookmark_GetAction(nint bookmark);
    [LibraryImport(Lib)] public static partial nint FPDFAction_GetDest(nint doc, nint action);
    [LibraryImport(Lib)] public static partial int FPDFDest_GetDestPageIndex(nint doc, nint dest);

    [LibraryImport(Lib)] public static partial void FPDFPage_Delete(nint doc, int index);
    [LibraryImport(Lib)] public static partial int FPDF_MovePages(nint doc, int* indices, CULong length, int destIndex);
    [LibraryImport(Lib)] public static partial int FPDF_ImportPagesByIndex(nint dest, nint src, int* indices, CULong length, int index);
    [LibraryImport(Lib)] public static partial int FPDF_SaveAsCopy(nint doc, FPDF_FILEWRITE* fileWrite, uint flags);
}

/// <summary>Globale Serialisierung: PDFium ist nicht threadsicher (auch nicht über Dokumente hinweg).</summary>
internal static class Pdfium
{
    public static readonly Lock Sync = new();
    private static bool _initialized;

    public static void EnsureInitialized()
    {
        lock (Sync)
        {
            if (_initialized) return;
            try
            {
                Native.FPDF_InitLibrary();
            }
            catch (DllNotFoundException e)
            {
                throw new PdfException("Die PDF-Bibliothek (pdfium) wurde nicht gefunden. Bitte die Anwendung neu installieren.", e);
            }
            _initialized = true;
        }
    }

    public static int LastError() => (int)Native.FPDF_GetLastError().Value;
}

/// <summary>Liest ein PDF über einen FileStream ein (kein Pfad-Encoding-Problem, Datei bleibt ersetzbar).</summary>
internal sealed unsafe class StreamSource : IDisposable
{
    private readonly FileStream _stream;
    private GCHandle _handle;
    public FPDF_FILEACCESS* Access { get; private set; }

    public StreamSource(FileStream stream)
    {
        _stream = stream;
        _handle = GCHandle.Alloc(stream);
        Access = (FPDF_FILEACCESS*)NativeMemory.AllocZeroed((nuint)sizeof(FPDF_FILEACCESS));
        Access->FileLen = new CULong((nuint)stream.Length);
        Access->GetBlock = &GetBlock;
        Access->Param = GCHandle.ToIntPtr(_handle);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int GetBlock(nint param, CULong position, byte* buffer, CULong size)
    {
        try
        {
            var fs = (FileStream)GCHandle.FromIntPtr(param).Target!;
            fs.Position = (long)position.Value;
            var span = new Span<byte>(buffer, checked((int)size.Value));
            fs.ReadExactly(span);
            return 1;
        }
        catch
        {
            return 0;
        }
    }

    public void Dispose()
    {
        if (Access != null)
        {
            NativeMemory.Free(Access);
            Access = null;
        }
        if (_handle.IsAllocated) _handle.Free();
        _stream.Dispose();
    }
}

/// <summary>Schreibt ein Dokument über FPDF_SaveAsCopy in einen beliebigen Stream.</summary>
internal static unsafe class PdfStreamWriter
{
    public static void Save(nint doc, Stream target, uint flags = Native.FPDF_NO_INCREMENTAL)
    {
        var handle = GCHandle.Alloc(target);
        var fw = (FileWriteWithContext*)NativeMemory.AllocZeroed((nuint)sizeof(FileWriteWithContext));
        try
        {
            fw->Base.Version = 1;
            fw->Base.WriteBlock = &WriteBlock;
            fw->Handle = GCHandle.ToIntPtr(handle);
            if (Native.FPDF_SaveAsCopy(doc, &fw->Base, flags) == 0)
                throw new PdfSaveException("PDFium konnte das Dokument nicht serialisieren.");
        }
        finally
        {
            NativeMemory.Free(fw);
            handle.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int WriteBlock(FPDF_FILEWRITE* self, void* data, CULong size)
    {
        try
        {
            var ctx = (FileWriteWithContext*)self;
            var stream = (Stream)GCHandle.FromIntPtr(ctx->Handle).Target!;
            stream.Write(new ReadOnlySpan<byte>(data, checked((int)size.Value)));
            return 1;
        }
        catch
        {
            return 0;
        }
    }
}
