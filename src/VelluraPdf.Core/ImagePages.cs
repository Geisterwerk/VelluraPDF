using VelluraPdf.Engine;

namespace VelluraPdf.Core;

/// <summary>
/// Bilddateien als neue PDF-Seiten: Seitengröße (passend zu A4, Ausrichtung wie das Bild) und Vorbereitung für die Engine.
/// JPEG-Dateien werden unverändert eingebettet (klein, keine Qualitätsverluste); ihre EXIF-Ausrichtung (Handyfotos)
/// wird beachtet. Andere Formate werden über <c>decode</c> in Pixel umgewandelt.
/// </summary>
public static class ImagePages
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];

    /// <summary>A4 in Punkten.</summary>
    public const double A4Short = 595.28, A4Long = 841.89;

    public static bool IsImage(string path) =>
        Extensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Seitengröße für ein (aufrecht angezeigtes) Bild: so groß wie möglich innerhalb von A4 in passender Ausrichtung, ohne Ränder.</summary>
    public static (double Width, double Height) PageSize(int width, int height)
    {
        double s = Math.Min(A4Short / Math.Min(width, height), A4Long / Math.Max(width, height));
        return (width * s, height * s);
    }

    /// <summary>Bilddatei für eine neue Seite vorbereiten. Wirft <see cref="PdfEditException"/> mit verständlicher Meldung.</summary>
    public static ImagePage Load(string path, Func<string, RasterImage> decode)
    {
        var name = System.IO.Path.GetFileName(path);
        byte[] data;
        try
        {
            data = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new PdfEditException(string.Format(Strings.Image_CannotRead, name, e.Message), e);
        }

        byte[]? jpeg = null;
        RasterImage? bitmap = null;
        int width, height, orientation = 1;
        if (ReadJpeg(data) is { Components: 1 or 3 } info)
        {
            jpeg = data;
            (width, height, orientation) = (info.Width, info.Height, info.Orientation);
        }
        else
        {
            try
            {
                bitmap = decode(path);
            }
            catch (Exception e)
            {
                throw new PdfEditException(e is InvalidDataException ? e.Message : string.Format(Strings.Image_NotAnImage, name, e.Message), e);
            }
            (width, height) = (bitmap.Width, bitmap.Height);
        }
        if (width <= 0 || height <= 0) throw new PdfEditException(string.Format(Strings.Image_Empty, name));
        var (w, h) = ImagePage.SwapsSides(orientation) ? (height, width) : (width, height);
        var (pw, ph) = PageSize(w, h);
        return new ImagePage(name, jpeg, bitmap, width, height, orientation, pw, ph);
    }

    /// <summary>Beschriftung für den Verlauf („„foto.jpg“ einfügen“ bzw. „3 Bilder einfügen“).</summary>
    public static string Label(IReadOnlyList<string> paths) =>
        paths.Count == 1 ? string.Format(Strings.Commands_InsertFile, System.IO.Path.GetFileName(paths[0])) : string.Format(Strings.Image_InsertMany, paths.Count);

    public readonly record struct JpegInfo(int Width, int Height, int Components, int Orientation);

    /// <summary>Größe, Farbkanäle und EXIF-Ausrichtung eines JPEG (Baseline, erweitert oder progressiv); sonst null.</summary>
    public static JpegInfo? ReadJpeg(ReadOnlySpan<byte> d)
    {
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) return null;
        int pos = 2, orientation = 1;
        while (pos + 4 <= d.Length)
        {
            if (d[pos] != 0xFF) return null;
            byte marker = d[pos + 1];
            if (marker == 0xFF) { pos++; continue; }                                         // Füllbytes
            if (marker is 0x01 or 0xD8 or (>= 0xD0 and <= 0xD7)) { pos += 2; continue; }      // ohne Länge
            if (marker is 0xD9 or 0xDA) return null;                                         // Bilddaten vor dem Kopf
            int len = (d[pos + 2] << 8) | d[pos + 3];
            if (len < 2 || pos + 2 + len > d.Length) return null;
            var seg = d.Slice(pos + 4, len - 2);
            if (marker == 0xE1 && seg.Length > 6 && seg[..6].SequenceEqual("Exif\0\0"u8))
                orientation = ExifOrientation(seg[6..]);
            if (marker is 0xC0 or 0xC1 or 0xC2)
            {
                if (seg.Length < 6) return null;
                int h = (seg[1] << 8) | seg[2], w = (seg[3] << 8) | seg[4];
                return h == 0 || w == 0 ? null : new JpegInfo(w, h, seg[5], orientation);
            }
            if (marker is (>= 0xC3 and <= 0xCF) and not 0xC4 and not 0xC8 and not 0xCC) return null; // verlustfrei/arithmetisch
            pos += 2 + len;
        }
        return null;
    }

    /// <summary>Tag 0x0112 (Orientation) aus IFD0 eines TIFF-Blocks; 1, wenn nicht vorhanden oder ungültig.</summary>
    private static int ExifOrientation(ReadOnlySpan<byte> t)
    {
        if (t.Length < 8) return 1;
        bool le = t[0] == (byte)'I' && t[1] == (byte)'I';
        if (!le && !(t[0] == (byte)'M' && t[1] == (byte)'M')) return 1;
        if (U16(t, le, 2) != 42) return 1;
        long ifd = U32(t, le, 4);
        if (ifd < 8 || ifd + 2 > t.Length) return 1;
        int count = U16(t, le, (int)ifd);
        for (int i = 0; i < count; i++)
        {
            int e = (int)ifd + 2 + i * 12;
            if (e + 12 > t.Length) break;
            if (U16(t, le, e) == 0x0112 && U16(t, le, e + 2) == 3)
            {
                int v = U16(t, le, e + 8);
                return v is >= 1 and <= 8 ? v : 1;
            }
        }
        return 1;
    }

    private static int U16(ReadOnlySpan<byte> t, bool le, int o) =>
        o + 2 > t.Length ? -1 : le ? t[o] | (t[o + 1] << 8) : (t[o] << 8) | t[o + 1];

    private static long U32(ReadOnlySpan<byte> t, bool le, int o) => o + 4 > t.Length ? -1 : le
        ? (long)(t[o] | ((uint)t[o + 1] << 8) | ((uint)t[o + 2] << 16) | ((uint)t[o + 3] << 24))
        : (long)(((uint)t[o] << 24) | ((uint)t[o + 1] << 16) | ((uint)t[o + 2] << 8) | t[o + 3]);
}
