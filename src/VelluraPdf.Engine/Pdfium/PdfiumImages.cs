using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>Eingebettete Bilder auslesen: JPEGs unverändert, alles andere dekodiert (ohne Transparenzmaske).</summary>
internal sealed unsafe partial class PdfiumDocument
{
    /// <summary>Größte Bildfläche, die dekodiert wird (Pixel); größere Bilder werden übersprungen.</summary>
    private const long MaxImagePixels = 200_000_000;

    public IReadOnlyList<EmbeddedImage> GetEmbeddedImages(int pageIndex, int minSide = 16)
    {
        lock (Pdfium.Sync)
        {
            var page = LoadPage(pageIndex);
            try
            {
                var result = new List<EmbeddedImage>();
                int count = Native.FPDFPage_CountObjects(page);
                for (int k = 0; k < count; k++) CollectEmbedded(page, pageIndex, Native.FPDFPage_GetObject(page, k), minSide, result, 0);
                return result;
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }
    }

    private static void CollectEmbedded(nint page, int pageIndex, nint obj, int minSide, List<EmbeddedImage> result, int depth)
    {
        if (obj == 0 || depth > 16) return;
        switch (Native.FPDFPageObj_GetType(obj))
        {
            case Native.FPDF_PAGEOBJ_IMAGE:
                if (ReadImage(page, pageIndex, obj, minSide) is { } image) result.Add(image);
                break;
            case Native.FPDF_PAGEOBJ_FORM:
            {
                int count = Native.FPDFFormObj_CountObjects(obj);
                for (int k = 0; k < count; k++) CollectEmbedded(page, pageIndex, Native.FPDFFormObj_GetObject(obj, new CULong((nuint)k)), minSide, result, depth + 1);
                break;
            }
        }
    }

    private static EmbeddedImage? ReadImage(nint page, int pageIndex, nint obj, int minSide)
    {
        uint pw, ph;
        if (Native.FPDFImageObj_GetImagePixelSize(obj, &pw, &ph) == 0 || pw < minSide || ph < minSide) return null;
        if ((long)pw * ph > MaxImagePixels) return null;

        var raw = RawData(obj);
        if (raw is null) return null;
        var key = Convert.ToHexString(SHA256.HashData(raw));

        // Reines JPEG in RGB oder Graustufen: Originaldaten ohne Qualitätsverlust übernehmen.
        if (IsPlainJpeg(page, obj)) return new EmbeddedImage(pageIndex, (int)pw, (int)ph, key, raw, null);

        var bitmap = Native.FPDFImageObj_GetBitmap(obj);
        if (bitmap == 0) return null;
        try
        {
            return ToRaster(bitmap) is { } pixels ? new EmbeddedImage(pageIndex, pixels.Width, pixels.Height, key, null, pixels) : null;
        }
        finally
        {
            Native.FPDFBitmap_Destroy(bitmap);
        }
    }

    private static byte[]? RawData(nint obj)
    {
        var len = (long)Native.FPDFImageObj_GetImageDataRaw(obj, null, new CULong(0)).Value;
        if (len <= 0 || len > int.MaxValue) return null;
        var raw = new byte[len];
        fixed (byte* p = raw) Native.FPDFImageObj_GetImageDataRaw(obj, p, new CULong((nuint)len));
        return raw;
    }

    private static bool IsPlainJpeg(nint page, nint obj)
    {
        if (Native.FPDFImageObj_GetImageFilterCount(obj) != 1) return false;
        var buffer = stackalloc byte[32];
        var len = (int)Native.FPDFImageObj_GetImageFilter(obj, 0, buffer, new CULong(32)).Value;
        if (len <= 1 || len > 32 || Marshal.PtrToStringAnsi((nint)buffer) != "DCTDecode") return false;
        FPDF_IMAGEOBJ_METADATA meta;
        if (Native.FPDFImageObj_GetImageMetadata(obj, page, &meta) == 0) return false;
        return meta.BitsPerPixel is 8 or 24 && meta.Colorspace is Native.FPDF_COLORSPACE_DEVICEGRAY or Native.FPDF_COLORSPACE_DEVICERGB
            or Native.FPDF_COLORSPACE_CALGRAY or Native.FPDF_COLORSPACE_CALRGB or Native.FPDF_COLORSPACE_ICCBASED;
    }

    /// <summary>PDFium-Bitmap (Grau, BGR, BGRx, BGRA) als undurchsichtiges BGRA.</summary>
    private static RasterImage? ToRaster(nint bitmap)
    {
        int w = Native.FPDFBitmap_GetWidth(bitmap), h = Native.FPDFBitmap_GetHeight(bitmap), stride = Native.FPDFBitmap_GetStride(bitmap);
        int format = Native.FPDFBitmap_GetFormat(bitmap);
        var src = (byte*)Native.FPDFBitmap_GetBuffer(bitmap);
        if (w <= 0 || h <= 0 || src == null) return null;
        int bpp = format switch { Native.FPDFBitmap_Gray => 1, Native.FPDFBitmap_BGR => 3, Native.FPDFBitmap_BGRx or Native.FPDFBitmap_BGRA => 4, _ => 0 };
        if (bpp == 0) return null;
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            var row = src + (long)y * stride;
            int o = y * w * 4;
            for (int x = 0; x < w; x++, o += 4)
            {
                if (bpp == 1) pixels[o] = pixels[o + 1] = pixels[o + 2] = row[x];
                else
                {
                    var p = row + x * bpp;
                    pixels[o] = p[0]; pixels[o + 1] = p[1]; pixels[o + 2] = p[2];
                }
                pixels[o + 3] = 255;
            }
        }
        return new RasterImage(w, h, w * 4, pixels, 1);
    }
}
