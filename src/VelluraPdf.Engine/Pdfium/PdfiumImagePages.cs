using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>Neue Seiten aus Bildern (z. B. Scans vom Handy) – als Seiten-Kopie, die wie ein eingefügtes PDF behandelt wird.</summary>
public sealed partial class PdfiumEngine
{
    public IPageSnapshot CreateImagePages(IReadOnlyList<ImagePage> pages)
    {
        if (pages.Count == 0) throw new PdfEditException(Strings.Image_NoImages);
        Pdfium.EnsureInitialized();
        lock (Pdfium.Sync)
        {
            var doc = Native.FPDF_CreateNewDocument();
            if (doc == 0) throw new PdfEditException(Strings.Image_NewDocOutOfMemory);
            try
            {
                for (int i = 0; i < pages.Count; i++) AddImagePage(doc, i, pages[i]);
                using var ms = new MemoryStream();
                PdfStreamWriter.Save(doc, ms);
                return new PdfiumSnapshot(ms.ToArray(), pages.Count);
            }
            finally
            {
                Native.FPDF_CloseDocument(doc);
            }
        }
    }

    public void WriteSnapshot(IPageSnapshot snapshot, string path)
    {
        if (snapshot is not PdfiumSnapshot snap) throw new ArgumentException("Fremder Snapshot", nameof(snapshot));
        var data = snap.Data;
        if (data.AsSpan().IndexOf("/VelluraDest"u8) >= 0) data = PdfLinkWriter.Apply(data, snap.PageCount);
        if (snap.HasFields) data = PdfFormAdopter.Adopt(data, snap.PageCount, null); // Schriften bringt die Kopie mit
        using var file = PrivateTemp.Create(path);
        file.Write(data);
    }

    private static unsafe void AddImagePage(nint doc, int index, ImagePage source)
    {
        if (source.PageWidth <= 0 || source.PageHeight <= 0 || source.PixelWidth <= 0 || source.PixelHeight <= 0)
            throw new PdfEditException(string.Format(Strings.Image_Empty, source.Name));
        var page = Native.FPDFPage_New(doc, index, source.PageWidth, source.PageHeight);
        if (page == 0) throw new PdfEditException(Strings.Image_PageCreateFailed);
        try
        {
            var obj = Native.FPDFPageObj_NewImageObj(doc);
            if (obj == 0) throw new PdfEditException(string.Format(Strings.Image_ImportFailed, source.Name));
            bool inserted = false;
            try
            {
                bool ok = source.Jpeg is { } jpeg ? LoadJpeg(page, obj, jpeg) : false;
                if (!ok)
                {
                    if (source.Bitmap is not { } bmpData)
                        throw new PdfEditException(string.Format(Strings.Image_ImportFailed, source.Name));
                    fixed (byte* px = bmpData.Pixels)
                    {
                        var bmp = Native.FPDFBitmap_CreateEx(bmpData.Width, bmpData.Height, Native.FPDFBitmap_BGRA, px, bmpData.Stride);
                        if (bmp == 0) throw new PdfEditException(Strings.Content_ImageOutOfMemory);
                        try
                        {
                            if (Native.FPDFImageObj_SetBitmap(&page, 1, obj, bmp) == 0)
                                throw new PdfEditException(string.Format(Strings.Image_ImportFailed, source.Name));
                        }
                        finally
                        {
                            Native.FPDFBitmap_Destroy(bmp);
                        }
                    }
                }
                var (a, b, c, d, e, f) = ImagePage.Matrix(source.Orientation, source.PageWidth, source.PageHeight);
                Native.FPDFImageObj_SetMatrix(obj, a, b, c, d, e, f);
                Native.FPDFPage_InsertObject(page, obj);
                inserted = true;
            }
            finally
            {
                if (!inserted) Native.FPDFPageObj_Destroy(obj);
            }
            if (Native.FPDFPage_GenerateContent(page) == 0)
                throw new PdfEditException(Strings.Image_PageContentFailed);
        }
        finally
        {
            Native.FPDF_ClosePage(page);
        }
    }

    /// <summary>JPEG-Daten unverändert (DCT) einbetten – kleiner und verlustfrei gegenüber Neu-Kodieren.</summary>
    private static unsafe bool LoadJpeg(nint page, nint obj, byte[] jpeg)
    {
        var handle = GCHandle.Alloc(jpeg, GCHandleType.Pinned);
        try
        {
            var access = new FPDF_FILEACCESS
            {
                FileLen = new CULong((nuint)jpeg.Length),
                GetBlock = &GetJpegBlock,
                Param = GCHandle.ToIntPtr(handle),
            };
            return Native.FPDFImageObj_LoadJpegFileInline(&page, 1, obj, &access) != 0;
        }
        finally
        {
            handle.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int GetJpegBlock(nint param, CULong position, byte* buffer, CULong size)
    {
        try
        {
            var data = (byte[])GCHandle.FromIntPtr(param).Target!;
            long pos = (long)position.Value, len = (long)size.Value;
            if (pos < 0 || len < 0 || pos + len > data.Length) return 0;
            data.AsSpan((int)pos, (int)len).CopyTo(new Span<byte>(buffer, (int)len));
            return 1;
        }
        catch
        {
            return 0;
        }
    }
}
