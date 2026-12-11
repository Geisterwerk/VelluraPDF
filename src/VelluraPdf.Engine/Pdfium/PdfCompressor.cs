using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Komprimieren: von PDFium mitgeschriebene verwaiste Objekte entfernen (<see cref="PdfObjectFile"/>), unkomprimierte
/// Streams mit Flate packen und Bilder verkleinern bzw. Fotos als JPEG neu kodieren. Bilder werden nur angefasst, wenn
/// ihr Aufbau sicher verstanden ist (8 Bit, RGB oder Graustufen, keine Decode-Arrays oder Farbschlüssel-Masken) und
/// ihre Größe auf der Seite bekannt ist – alles andere bleibt Byte für Byte erhalten.
/// </summary>
internal static class PdfCompressor
{
    /// <summary>Bilder unter dieser Pixelzahl lohnen das Neukodieren nicht (Symbole, Logos).</summary>
    private const int MinPixels = 64 * 64;

    /// <param name="usage">Größe auf der Seite (Punkte) je Bild, Schlüssel: SHA-256 der kodierten Bilddaten.</param>
    public static CompressionResult Compress(byte[] pdf, IReadOnlyDictionary<string, (double W, double H)> usage, CompressionOptions options, IImageCodec codec)
    {
        var file = PdfObjectFile.Parse(pdf, Fail);
        var streams = new List<(int Num, List<(string Key, string Value)> Dict, byte[] Data)>();
        var softMasks = new HashSet<int>();
        foreach (var num in file.Objects)
        {
            if (!file.TryGetStream(num, out var dictText, out var data)) continue;
            List<(string Key, string Value)> dict;
            try { dict = PdfSyntax.ParseDict(dictText); }
            catch (FormatException) { continue; }
            streams.Add((num, dict, data));
            if (PdfSyntax.TryReference(Get(dict, "SMask") ?? "", out int mask, out _)) softMasks.Add(mask);
        }

        var bodies = new Dictionary<int, string>();
        int images = 0, packed = 0;
        foreach (var (num, dict, data) in streams)
        {
            var type = Get(dict, "Type");
            // Soft-Masken (Transparenz) bleiben verlustfrei
            if (Get(dict, "Subtype") == "/Image" && !softMasks.Contains(num) && TryImage(file, dict, data, usage, options, codec) is { } image)
            {
                bodies[num] = PdfObjectFile.StreamBody(image.Dict, image.Data);
                images++;
            }
            else if (Get(dict, "Filter") is null && Get(dict, "DecodeParms") is null && type is not ("/Metadata" or "/XRef" or "/ObjStm") && data.Length > 64)
            {
                var deflated = Deflate(data);
                if (deflated.Length < data.Length * 0.9)
                {
                    bodies[num] = PdfObjectFile.StreamBody(With(dict, ("Filter", "/FlateDecode"), ("Length", Num(deflated.Length))), deflated);
                    packed++;
                }
            }
        }
        return new CompressionResult(file.Write(bodies), pdf.Length, images, packed);
    }

    private static string? Get(List<(string Key, string Value)> dict, string key) =>
        dict.FirstOrDefault(e => e.Key == key).Value?.Trim();

    /// <summary>Wörterbuch mit ersetzten bzw. ergänzten Einträgen (Reihenfolge der übrigen bleibt).</summary>
    private static List<(string Key, string Value)> With(List<(string Key, string Value)> dict, params (string Key, string Value)[] set)
    {
        var keys = set.Select(s => s.Key).ToHashSet();
        return [.. dict.Where(e => !keys.Contains(e.Key)), .. set];
    }

    private static string Num(long v) => v.ToString(CultureInfo.InvariantCulture);

    private static int? Int(PdfObjectFile file, string? value)
    {
        if (value is null) return null;
        if (PdfSyntax.TryReference(value, out int n, out _)) value = file.Body(n);
        return int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;
    }

    private sealed record NewImage(List<(string Key, string Value)> Dict, byte[] Data);

    private static NewImage? TryImage(PdfObjectFile file, List<(string Key, string Value)> dict, byte[] data,
        IReadOnlyDictionary<string, (double W, double H)> usage, CompressionOptions options, IImageCodec codec)
    {
        if (!usage.TryGetValue(Convert.ToHexString(SHA256.HashData(data)), out var shown) || shown.W <= 0 || shown.H <= 0) return null;
        if (Get(dict, "Decode") is not null || Get(dict, "Mask") is not null || Get(dict, "ImageMask") == "true") return null;
        if (Int(file, Get(dict, "Width")) is not { } w || Int(file, Get(dict, "Height")) is not { } h || w <= 0 || h <= 0 || (long)w * h < MinPixels) return null;
        if ((long)w * h > 100_000_000) return null;
        if (Components(file, Get(dict, "ColorSpace")) is not { } comps) return null;
        var filter = Get(dict, "Filter")?.Trim('[', ']', ' ');
        var parms = Get(dict, "DecodeParms");

        RasterImage? image;
        bool jpegSource = filter == "/DCTDecode";
        if (jpegSource)
        {
            if (parms is not null || JpegComponents(data) != comps) return null;   // z. B. CMYK oder eigene Farbumrechnung
            image = codec.DecodeJpeg(data);
            if (image is null || image.Width != w || image.Height != h) return null;
        }
        else if (filter is "/FlateDecode" or null)
        {
            if (Int(file, Get(dict, "BitsPerComponent")) != 8) return null;
            image = DecodeFlate(file, data, parms, w, h, comps, packed: filter is not null);
            if (image is null) return null;
        }
        else return null;

        // Auflösung auf der Seite; die kleinere Richtung zählt, damit keine Seite unter das Ziel fällt
        double dpi = Math.Min(w / (shown.W / 72), h / (shown.H / 72));
        double scale = options.Dpi / dpi;
        bool resize = scale < 0.8;
        int nw = resize ? Math.Max(1, (int)Math.Round(w * scale)) : w, nh = resize ? Math.Max(1, (int)Math.Round(h * scale)) : h;
        if (resize) image = codec.Resize(image, nw, nh);

        byte[] encoded;
        string newFilter;
        if (jpegSource || IsPhotoLike(image))
        {
            encoded = codec.EncodeJpeg(image, options.JpegQuality, grayscale: comps == 1);
            newFilter = "/DCTDecode";
        }
        else
        {
            // Grafik/Bildschirmfoto: kein JPEG (Artefakte an Kanten), nur verlustfrei verkleinern
            if (!resize) return null;
            encoded = Deflate(ToRaw(image, comps));
            newFilter = "/FlateDecode";
        }
        if (encoded.Length >= data.Length * 0.9) return null;

        var result = dict.Where(e => e.Key != "DecodeParms").ToList();
        return new NewImage(With(result, ("Width", Num(nw)), ("Height", Num(nh)), ("BitsPerComponent", "8"),
            ("Filter", newFilter), ("Length", Num(encoded.Length))), encoded);
    }

    /// <summary>Farbkomponenten: 1 (Grau) oder 3 (RGB), auch als ICC-Profil; sonst null (CMYK, Lab, indiziert …).</summary>
    private static int? Components(PdfObjectFile file, string? cs)
    {
        if (cs is null) return null;
        if (PdfSyntax.TryReference(cs, out int n, out _)) cs = file.Body(n)?.Trim();
        switch (cs)
        {
            case "/DeviceRGB": return 3;
            case "/DeviceGray": return 1;
        }
        if (cs is null || !cs.StartsWith('[') || !cs.Contains("/ICCBased", StringComparison.Ordinal)) return null;
        var refs = PdfObjectFile.ReferencesWithGen(cs).ToList();
        if (refs.Count != 1 || !file.TryGetStream(refs[0].Num, out var iccDict, out _)) return null;
        try
        {
            var comps = Int(file, Get(PdfSyntax.ParseDict(iccDict), "N"));
            return comps is 1 or 3 ? comps : null;
        }
        catch (FormatException) { return null; }
    }

    /// <summary>Anzahl Komponenten laut JPEG-Kopf (SOF-Marker); 0, wenn keiner gefunden wird.</summary>
    internal static int JpegComponents(byte[] jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) return 0;
        int i = 2;
        while (i + 4 < jpeg.Length)
        {
            if (jpeg[i] != 0xFF) { i++; continue; }
            byte marker = jpeg[i + 1];
            if (marker is 0xFF) { i++; continue; }
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { i += 2; continue; }
            int len = (jpeg[i + 2] << 8) | jpeg[i + 3];
            bool sof = marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC);
            if (sof) return i + 9 < jpeg.Length ? jpeg[i + 9] : 0;
            if (marker == 0xDA) return 0;   // Bilddaten ohne SOF davor
            i += 2 + len;
        }
        return 0;
    }

    private static RasterImage? DecodeFlate(PdfObjectFile file, byte[] data, string? parms, int w, int h, int comps, bool packed)
    {
        int predictor = 1, colors = 1, bpc = 8, columns = 1;
        if (!packed && parms is not null) return null;
        if (parms is not null)
        {
            if (PdfSyntax.TryReference(parms, out int n, out _)) parms = file.Body(n);
            if (parms is null) return null;
            List<(string Key, string Value)> p;
            try { p = PdfSyntax.ParseDict(parms); }
            catch (FormatException) { return null; }
            predictor = Int(file, Get(p, "Predictor")) ?? 1;
            colors = Int(file, Get(p, "Colors")) ?? 1;
            bpc = Int(file, Get(p, "BitsPerComponent")) ?? 8;
            columns = Int(file, Get(p, "Columns")) ?? 1;
            if (predictor >= 10 && (colors != comps || bpc != 8 || columns != w)) return null;
            if (predictor is not (1 or >= 10)) return null;   // TIFF-Prädiktor: selten, nicht unterstützt
        }
        int row = w * comps;
        long expected = (long)row * h + (predictor >= 10 ? h : 0);
        var raw = packed ? Inflate(data, expected) : data;
        if (raw is null || raw.Length < expected) return null;
        if (predictor >= 10) raw = UnPng(raw, row, h, comps);
        if (raw is null) return null;

        var pixels = new byte[w * h * 4];
        for (int i = 0, o = 0; i < w * h; i++, o += 4)
        {
            if (comps == 3) { pixels[o] = raw[i * 3 + 2]; pixels[o + 1] = raw[i * 3 + 1]; pixels[o + 2] = raw[i * 3]; }
            else pixels[o] = pixels[o + 1] = pixels[o + 2] = raw[i];
            pixels[o + 3] = 255;
        }
        return new RasterImage(w, h, w * 4, pixels, 1);
    }

    /// <summary>PNG-Zeilenfilter (Prädiktor 10–15) rückgängig machen.</summary>
    private static byte[]? UnPng(byte[] data, int row, int h, int bpp)
    {
        var result = new byte[row * h];
        for (int y = 0; y < h; y++)
        {
            int src = y * (row + 1), dst = y * row;
            byte type = data[src++];
            for (int x = 0; x < row; x++)
            {
                int left = x >= bpp ? result[dst + x - bpp] : 0;
                int up = y > 0 ? result[dst - row + x] : 0;
                int upLeft = y > 0 && x >= bpp ? result[dst - row + x - bpp] : 0;
                int v = data[src + x];
                result[dst + x] = (byte)(type switch
                {
                    0 => v,
                    1 => v + left,
                    2 => v + up,
                    3 => v + ((left + up) >> 1),
                    4 => v + Paeth(left, up, upLeft),
                    _ => -1,
                });
                if (type > 4) return null;
            }
        }
        return result;
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static byte[] ToRaw(RasterImage image, int comps)
    {
        var raw = new byte[image.Width * image.Height * comps];
        for (int y = 0, o = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
            {
                int i = y * image.Stride + x * 4;
                if (comps == 3) { raw[o++] = image.Pixels[i + 2]; raw[o++] = image.Pixels[i + 1]; raw[o++] = image.Pixels[i]; }
                else raw[o++] = image.Pixels[i];
            }
        return raw;
    }

    /// <summary>Viele verschiedene Farben = Foto (JPEG passt); wenige = Grafik oder Bildschirmfoto (verlustfrei bleiben).</summary>
    private static bool IsPhotoLike(RasterImage image)
    {
        var colors = new HashSet<int>();
        long total = (long)image.Width * image.Height;
        long step = Math.Max(1, total / 20_000);
        for (long k = 0; k < total; k += step)
        {
            int x = (int)(k % image.Width), y = (int)(k / image.Width);
            colors.Add(MemoryMarshal.Read<int>(image.Pixels.AsSpan(y * image.Stride + x * 4)) & 0xFFFFFF);
            if (colors.Count > 1024) return true;
        }
        return false;
    }

    internal static byte[] Deflate(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, leaveOpen: true)) z.Write(data);
        return ms.ToArray();
    }

    /// <summary>Entpacken, höchstens <paramref name="limit"/> Bytes (Schutz vor „Zip-Bomben“); null bei Fehlern.</summary>
    private static byte[]? Inflate(byte[] data, long limit)
    {
        try
        {
            using var z = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            int n;
            while ((n = z.Read(buffer)) > 0)
            {
                ms.Write(buffer, 0, n);
                if (ms.Length > limit) break;
            }
            return ms.ToArray();
        }
        catch (InvalidDataException) { return null; }
    }

    private static PdfSaveException Fail() =>
        new(Strings.Compress_Failed);
}

internal sealed unsafe partial class PdfiumDocument
{
    public CompressionResult CreateCompressedCopy(CompressionOptions options, IImageCodec codec)
    {
        byte[] bytes;
        Dictionary<string, (double W, double H)> usage;
        lock (Pdfium.Sync)
        {
            if (IsEncrypted) throw new PdfEditException(Strings.Compress_Encrypted);
            ReleaseFormPage(); // laufende Feldeingabe übernehmen
            usage = ImageUsage();
            using var ms = new MemoryStream();
            PdfStreamWriter.Save(Doc, ms);
            bytes = ms.ToArray();
            if (_outline is { } outline) bytes = PdfOutlineWriter.Apply(bytes, outline, Native.FPDF_GetPageCount(Doc));
            if (_info is { } info) bytes = PdfInfoWriter.Apply(bytes, info);
            if (_pageLabels is { } labels) bytes = PdfPageLabelWriter.Apply(bytes, labels);
        }
        // Bilder umrechnen braucht PDFium nicht mehr – andere Arbeit (Anzeige) läuft solange weiter.
        return PdfCompressor.Compress(bytes, usage, options, codec);
    }

    /// <summary>Größte Darstellungsgröße (Punkte) je Bild auf den Seiten, auch in Formular-XObjects.</summary>
    private Dictionary<string, (double W, double H)> ImageUsage()
    {
        var usage = new Dictionary<string, (double W, double H)>();
        int n = Native.FPDF_GetPageCount(Doc);
        for (int i = 0; i < n; i++)
        {
            var page = Native.FPDF_LoadPage(Doc, i);
            if (page == 0) continue;
            try
            {
                int count = Native.FPDFPage_CountObjects(page);
                for (int k = 0; k < count; k++) CollectImages(Native.FPDFPage_GetObject(page, k), (1, 0, 0, 1), usage, 0);
            }
            finally
            {
                Native.FPDF_ClosePage(page);
            }
        }
        return usage;
    }

    private static void CollectImages(nint obj, (double A, double B, double C, double D) parent, Dictionary<string, (double W, double H)> usage, int depth)
    {
        if (obj == 0 || depth > 16) return;
        FS_MATRIX m;
        if (Native.FPDFPageObj_GetMatrix(obj, &m) == 0) return;
        // Zeilenvektor-Konvention wie im PDF: Objekt-Matrix × Matrix des umgebenden Formulars
        var t = (A: m.A * parent.A + m.B * parent.C, B: m.A * parent.B + m.B * parent.D,
                 C: m.C * parent.A + m.D * parent.C, D: m.C * parent.B + m.D * parent.D);
        switch (Native.FPDFPageObj_GetType(obj))
        {
            case Native.FPDF_PAGEOBJ_IMAGE:
            {
                var len = (long)Native.FPDFImageObj_GetImageDataRaw(obj, null, new CULong(0)).Value;
                if (len <= 0 || len > int.MaxValue) return;
                var raw = new byte[len];
                fixed (byte* p = raw) Native.FPDFImageObj_GetImageDataRaw(obj, p, new CULong((nuint)len));
                var key = Convert.ToHexString(SHA256.HashData(raw));
                double w = Math.Sqrt(t.A * t.A + t.B * t.B), h = Math.Sqrt(t.C * t.C + t.D * t.D);
                usage[key] = usage.TryGetValue(key, out var old) ? (Math.Max(old.W, w), Math.Max(old.H, h)) : (w, h);
                break;
            }
            case Native.FPDF_PAGEOBJ_FORM:
            {
                int count = Native.FPDFFormObj_CountObjects(obj);
                for (int k = 0; k < count; k++) CollectImages(Native.FPDFFormObj_GetObject(obj, new CULong((nuint)k)), t, usage, depth + 1);
                break;
            }
        }
    }
}
