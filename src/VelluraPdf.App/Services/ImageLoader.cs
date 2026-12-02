using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>Lädt Bilddateien (PNG, JPEG, BMP, GIF, WebP) als BGRA-Pixel ohne Vormultiplikation für die Engine.</summary>
public static class ImageLoader
{
    public const int MaxSide = 4000;
    public static readonly string[] Extensions = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp"];

    /// <summary>Wirft <see cref="InvalidDataException"/> mit verständlicher Meldung, wenn die Datei kein lesbares Bild ist.</summary>
    public static RasterImage Load(string path)
    {
        Bitmap source;
        try
        {
            source = new Bitmap(path);
        }
        catch (Exception e)
        {
            throw new InvalidDataException($"„{Path.GetFileName(path)}“ ist kein unterstütztes Bild (PNG, JPEG, BMP, GIF, WebP).", e);
        }

        using (source)
        {
            var bmp = source;
            var size = source.PixelSize;
            double f = Math.Min(1, (double)MaxSide / Math.Max(size.Width, size.Height));
            if (f < 1)
            {
                size = new PixelSize(Math.Max(1, (int)(size.Width * f)), Math.Max(1, (int)(size.Height * f)));
                bmp = source.CreateScaledBitmap(size, BitmapInterpolationMode.HighQuality);
            }
            try
            {
                using var target = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
                using (var fb = target.Lock())
                {
                    bmp.CopyPixels(fb); // wandelt in das Unpremul-Format des Ziels um
                    var pixels = new byte[fb.RowBytes * size.Height];
                    System.Runtime.InteropServices.Marshal.Copy(fb.Address, pixels, 0, pixels.Length);
                    return new RasterImage(size.Width, size.Height, fb.RowBytes, pixels, 1);
                }
            }
            finally
            {
                if (!ReferenceEquals(bmp, source)) bmp.Dispose();
            }
        }
    }
}
