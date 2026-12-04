using SkiaSharp;
using VelluraPdf.App.Services;
using VelluraPdf.Engine;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Große Bilder werden beim Dekodieren verkleinert, statt erst vollständig im Speicher zu landen.</summary>
public sealed class ImageLoaderTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    /// <summary>Bild: linke Hälfte rot, rechte halbtransparent blau.</summary>
    private string Write(string name, int w, int h, SKEncodedImageFormat format)
    {
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawRect(0, 0, w / 2f, h, new SKPaint { Color = new SKColor(255, 0, 0) });
            canvas.DrawRect(w / 2f, 0, w / 2f, h, new SKPaint { Color = new SKColor(0, 0, 255, 128), BlendMode = SKBlendMode.Src });
        }
        var path = _tmp.File(name);
        using var data = bmp.Encode(format, 90);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static (byte B, byte G, byte R, byte A) At(RasterImage img, double fx, double fy)
    {
        int i = (int)(img.Height * fy) * img.Stride + (int)(img.Width * fx) * 4;
        return (img.Pixels[i], img.Pixels[i + 1], img.Pixels[i + 2], img.Pixels[i + 3]);
    }

    [Theory]
    [InlineData("gross.png", SKEncodedImageFormat.Png)]   // zeilenweise verkleinert
    [InlineData("gross.jpg", SKEncodedImageFormat.Jpeg)]  // direkt verkleinert dekodiert
    public void Large_images_are_scaled_down_to_the_maximum_side(string name, SKEncodedImageFormat format)
    {
        var img = ImageLoader.Load(Write(name, 9000, 3000, format));
        Assert.Equal((ImageLoader.MaxSide, 1333), (img.Width, img.Height));
        var left = At(img, 0.25, 0.5);
        Assert.True(left.R > 240 && left.B < 15 && left.A == 255, $"links rot: {left}");
        var right = At(img, 0.75, 0.5);
        if (format == SKEncodedImageFormat.Png)
            Assert.True(right.B > 240 && right.R < 15 && Math.Abs(right.A - 128) <= 2, $"rechts halbtransparent blau: {right}");
        else
            Assert.True(right.B > 100 && right.R < 40, $"rechts blau: {right}");
    }

    [Fact]
    public void Small_images_keep_their_size_and_bad_files_get_a_clear_message()
    {
        var img = ImageLoader.Load(Write("klein.png", 300, 200, SKEncodedImageFormat.Png));
        Assert.Equal((300, 200), (img.Width, img.Height));
        Assert.Equal(128, At(img, 0.75, 0.5).A);                                // ohne Vormultiplikation

        var bad = _tmp.File("kaputt.png");
        File.WriteAllText(bad, "kein Bild");
        var e = Assert.Throws<InvalidDataException>(() => ImageLoader.Load(bad));
        Assert.Contains("kaputt.png", e.Message);
    }
}
