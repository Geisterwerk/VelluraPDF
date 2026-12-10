using System.Runtime.InteropServices;
using SkiaSharp;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>JPEG lesen/schreiben und Bilder verkleinern mit SkiaSharp (kommt mit Avalonia ohnehin mit).</summary>
public sealed class SkiaImageCodec : IImageCodec
{
    public static readonly SkiaImageCodec Instance = new();

    public RasterImage? DecodeJpeg(byte[] jpeg)
    {
        using var data = SKData.CreateCopy(jpeg);
        using var codec = SKCodec.Create(data);
        if (codec is null) return null;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var pixels = new byte[info.BytesSize];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            var result = codec.GetPixels(info, handle.AddrOfPinnedObject());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;
        }
        finally { handle.Free(); }
        return new RasterImage(info.Width, info.Height, info.RowBytes, pixels, 1);
    }

    public RasterImage Resize(RasterImage image, int width, int height)
    {
        using var source = ToBitmap(image);
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var scaled = source.Resize(info, new SKSamplingOptions(SKCubicResampler.Mitchell))
            ?? throw new InvalidOperationException(Strings.Image_ResizeFailed);
        return new RasterImage(width, height, scaled.RowBytes, scaled.Bytes, image.Scale);
    }

    public byte[] EncodeJpeg(RasterImage image, int quality, bool grayscale)
    {
        using var bitmap = ToBitmap(image);
        if (!grayscale)
        {
            using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, quality);
            return data.ToArray();
        }
        // Graustufen als 1-Kanal-JPEG: passt zum /DeviceGray-Farbraum des Bildes
        var grayInfo = new SKImageInfo(image.Width, image.Height, SKColorType.Gray8, SKAlphaType.Opaque);
        using var gray = new SKBitmap(grayInfo);
        var g = new byte[grayInfo.BytesSize];
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                g[y * grayInfo.RowBytes + x] = image.Pixels[y * image.Stride + x * 4];
        Marshal.Copy(g, 0, gray.GetPixels(), g.Length);
        using var grayData = gray.Encode(SKEncodedImageFormat.Jpeg, quality);
        return grayData.ToArray();
    }

    /// <summary>Als PNG kodieren (verlustfrei, für den Seitenexport).</summary>
    public byte[] EncodePng(RasterImage image)
    {
        using var bitmap = ToBitmap(image);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static SKBitmap ToBitmap(RasterImage image)
    {
        var info = new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var bitmap = new SKBitmap(info);
        var dst = bitmap.GetPixels();
        for (int y = 0; y < image.Height; y++)
            Marshal.Copy(image.Pixels, y * image.Stride, dst + y * info.RowBytes, image.Width * 4);
        return bitmap;
    }
}
