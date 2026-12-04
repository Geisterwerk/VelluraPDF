using System.Runtime.InteropServices;
using SkiaSharp;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>
/// Lädt Bilddateien (PNG, JPEG, BMP, GIF, WebP) als BGRA-Pixel ohne Vormultiplikation für die Engine – höchstens
/// <see cref="MaxSide"/> Pixel je Seite. Große Bilder werden schon beim Dekodieren verkleinert (JPEG direkt, sonst
/// zeilenweise), damit z. B. ein 20 000 × 15 000-PNG nicht erst mit über 1 GB im Speicher landet.
/// </summary>
public static class ImageLoader
{
    public const int MaxSide = 4000;

    /// <summary>Größtes Bild, das notfalls vollständig dekodiert wird (≈ 256 MB), wenn zeilenweises Lesen nicht geht.</summary>
    public const long MaxFullDecodePixels = 64_000_000;

    public static readonly string[] Extensions = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp"];

    /// <summary>Wirft <see cref="InvalidDataException"/> mit verständlicher Meldung, wenn die Datei kein lesbares Bild ist.</summary>
    public static RasterImage Load(string path)
    {
        SKCodec? codec;
        try
        {
            codec = SKCodec.Create(path);
        }
        catch (Exception e)
        {
            throw Unsupported(path, e);
        }
        if (codec is null) throw Unsupported(path);

        using (codec)
        {
            int w = codec.Info.Width, h = codec.Info.Height;
            if (w <= 0 || h <= 0) throw Unsupported(path);
            double f = Math.Min(1, (double)MaxSide / Math.Max(w, h));
            int tw = Math.Max(1, (int)(w * f)), th = Math.Max(1, (int)(h * f));
            if (f < 1)
            {
                // JPEG kann direkt in 1/2, 1/4 oder 1/8 der Größe dekodieren.
                var scaled = codec.GetScaledDimensions((float)f);
                if (scaled.Width < w && scaled.Width >= tw && scaled.Height >= th) (w, h) = (scaled.Width, scaled.Height);
                else if (DecodeRowsScaled(codec, tw, th) is { } streamed) return streamed;
            }
            if ((long)w * h > MaxFullDecodePixels)
                throw new InvalidDataException(
                    $"„{Path.GetFileName(path)}“ ist mit {codec.Info.Width} × {codec.Info.Height} Pixeln zu groß für dieses Bildformat. Bitte vorher verkleinern oder als PNG/JPEG speichern.");
            var full = Decode(codec, w, h) ?? throw Unsupported(path);
            return (w, h) == (tw, th) ? full : SkiaImageCodec.Instance.Resize(full, tw, th);
        }
    }

    private static InvalidDataException Unsupported(string path, Exception? inner = null) =>
        new($"„{Path.GetFileName(path)}“ ist kein unterstütztes Bild (PNG, JPEG, BMP, GIF, WebP).", inner);

    private static RasterImage? Decode(SKCodec codec, int w, int h)
    {
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var pixels = new byte[info.BytesSize];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            var result = codec.GetPixels(info, handle.AddrOfPinnedObject());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;
        }
        finally { handle.Free(); }
        return new RasterImage(w, h, info.RowBytes, pixels, 1);
    }

    /// <summary>
    /// Zeile für Zeile dekodieren und dabei flächengemittelt auf <paramref name="tw"/> × <paramref name="th"/> verkleinern;
    /// im Speicher liegt nur eine Quellzeile. null, wenn das Format kein zeilenweises Lesen von oben nach unten kann.
    /// </summary>
    private static RasterImage? DecodeRowsScaled(SKCodec codec, int tw, int th)
    {
        int w = codec.Info.Width, h = codec.Info.Height;
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul); // vormultipliziert mitteln
        if (codec.StartScanlineDecode(info) != SKCodecResult.Success || codec.ScanlineOrder != SKCodecScanlineOrder.TopDown)
            return null;

        var columnOf = new int[w];
        var perColumn = new int[tw];
        for (int x = 0; x < w; x++) perColumn[columnOf[x] = (int)((long)x * tw / w)]++;

        var row = new byte[w * 4];
        var sums = new long[tw * 4];
        var output = new byte[tw * th * 4];
        int band = 0, rowsInBand = 0;

        void Flush()
        {
            if (rowsInBand == 0) return;
            int o = band * tw * 4;
            for (int tx = 0; tx < tw; tx++)
            {
                long n = (long)perColumn[tx] * rowsInBand;
                int i = tx * 4;
                int a = (int)((sums[i + 3] + n / 2) / n);
                for (int c = 0; c < 3; c++)
                {
                    long avg = (sums[i + c] + n / 2) / n;
                    output[o + i + c] = a == 0 ? (byte)0 : (byte)Math.Min(255, (avg * 255 + a / 2) / a); // zurück zu ohne Vormultiplikation
                }
                output[o + i + 3] = (byte)a;
            }
            Array.Clear(sums);
            rowsInBand = 0;
        }

        var handle = GCHandle.Alloc(row, GCHandleType.Pinned);
        try
        {
            for (int y = 0; y < h; y++)
            {
                if (codec.GetScanlines(handle.AddrOfPinnedObject(), 1, row.Length) != 1) break; // unvollständige Datei
                int ty = (int)((long)y * th / h);
                if (ty != band) { Flush(); band = ty; }
                for (int x = 0; x < w; x++)
                {
                    int s = x * 4, t = columnOf[x] * 4;
                    sums[t] += row[s];
                    sums[t + 1] += row[s + 1];
                    sums[t + 2] += row[s + 2];
                    sums[t + 3] += row[s + 3];
                }
                rowsInBand++;
            }
            Flush();
        }
        finally { handle.Free(); }
        return new RasterImage(tw, th, tw * 4, output, 1);
    }
}
