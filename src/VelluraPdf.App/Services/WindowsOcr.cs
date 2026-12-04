using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>
/// Texterkennung mit der in Windows 10/11 eingebauten OCR (Windows.Media.Ocr) in den Sprachen des Benutzerprofils.
/// Angesprochen wird sie direkt über die WinRT-Schnittstellen (COM) – ohne zusätzliches Paket und ohne Netz.
/// Die Methodenreihenfolgen und IIDs stammen aus den Windows-SDK-Headern (windows.media.ocr.h,
/// windows.graphics.imaging.h, windows.security.cryptography.h, windows.foundation.h).
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe partial class WindowsOcr : ITextRecognizer
{
    private static readonly Guid IID_IOcrEngineStatics = new("5bffa85a-3384-3540-9940-699120d428a8");
    private static readonly Guid IID_ISoftwareBitmapStatics = new("df0385db-672f-4a9d-806e-c2442f343e86");
    private static readonly Guid IID_ICryptographicBufferStatics = new("320b7e22-3cb0-4cdf-8663-1d28910065eb");
    private static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");

    private const int BitmapPixelFormatBgra8 = 87;
    private const int AsyncStarted = 0, AsyncCompleted = 1;

    public string LanguageName { get; }
    public int MaxImageDimension { get; }

    private WindowsOcr(string language, int maxDimension)
    {
        LanguageName = language;
        MaxImageDimension = maxDimension;
    }

    /// <summary>Texterkennung, wenn Windows eine Erkennungssprache für das Benutzerprofil hat; sonst null.</summary>
    public static WindowsOcr? TryCreate()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240)) return null;
        try
        {
            // Im eigenen MTA-Thread, damit die Abfrage nicht vom Apartment des Aufrufers (UI-Thread) abhängt
            return Task.Run(() =>
            {
                EnsureInitialized();
                using var statics = Factory("Windows.Media.Ocr.OcrEngine", IID_IOcrEngineStatics);
                uint max;
                Check(Get(statics, 6, &max));
                using var engine = CreateEngine(statics);
                if (engine is null) return null;
                nint language;
                Check(Get(engine, 7, &language));
                using var lang = new ComPtr(language);
                nint name;
                Check(Get(lang, 7, &name));   // ILanguage.DisplayName
                return new WindowsOcr(TakeString(name), (int)max);
            }).GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            // Marshal.ThrowExceptionForHR liefert je nach HRESULT ganz verschiedene Typen (z. B. UnauthorizedAccess,
            // InvalidCast, Argument) – jede Ausnahme heißt hier: keine Texterkennung verfügbar.
            if (e is not (COMException or DllNotFoundException or EntryPointNotFoundException or TypeLoadException))
                ErrorReporter.Log(e, "Texterkennung");
            return null;
        }
    }

    /// <summary>Wörter mit Rechteck in Pixeln des Bildes (BGRA). Läuft in einem Hintergrund-Thread (MTA).</summary>
    public IReadOnlyList<RecognizedWord> Recognize(RasterImage image)
    {
        if (image.Width > MaxImageDimension || image.Height > MaxImageDimension)
            throw new ArgumentException("Das Bild ist zu groß für die Texterkennung.", nameof(image));
        return Task.Run(() => RecognizeCore(image)).GetAwaiter().GetResult();
    }

    private static IReadOnlyList<RecognizedWord> RecognizeCore(RasterImage image)
    {
        EnsureInitialized();
        using var statics = Factory("Windows.Media.Ocr.OcrEngine", IID_IOcrEngineStatics);
        using var engine = CreateEngine(statics) ?? throw new InvalidOperationException("Keine Erkennungssprache verfügbar.");

        // Pixel lückenlos (Zeilenlänge = Breite × 4) als IBuffer → SoftwareBitmap
        var pixels = image.Pixels;
        int row = image.Width * 4;
        if (image.Stride != row)
        {
            pixels = new byte[row * image.Height];
            for (int y = 0; y < image.Height; y++) Array.Copy(image.Pixels, y * image.Stride, pixels, y * row, row);
        }
        using var buffers = Factory("Windows.Security.Cryptography.CryptographicBuffer", IID_ICryptographicBufferStatics);
        nint buffer;
        fixed (byte* p = pixels)
            Check(((delegate* unmanaged[Stdcall]<nint, uint, byte*, nint*, int>)Slot(buffers, 9))(buffers.Ptr, (uint)pixels.Length, p, &buffer));
        using var buf = new ComPtr(buffer);
        using var bitmaps = Factory("Windows.Graphics.Imaging.SoftwareBitmap", IID_ISoftwareBitmapStatics);
        nint bitmap;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, int, int, int, nint*, int>)Slot(bitmaps, 9))(
            bitmaps.Ptr, buf.Ptr, BitmapPixelFormatBgra8, image.Width, image.Height, &bitmap));
        using var bmp = new ComPtr(bitmap);

        // RecognizeAsync → auf das Ende warten (Status abfragen statt Rückruf-Delegat)
        nint op;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(engine, 6))(engine.Ptr, bmp.Ptr, &op));
        using var operation = new ComPtr(op);
        using (var info = operation.Query(IID_IAsyncInfo))
        {
            var end = DateTime.UtcNow.AddMinutes(2);
            int status;
            while (true)
            {
                Check(Get(info, 7, &status));
                if (status != AsyncStarted) break;
                if (DateTime.UtcNow > end)
                {
                    // Erkennung abbrechen, statt sie im Hintergrund weiterlaufen zu lassen (IAsyncInfo.Cancel)
                    _ = ((delegate* unmanaged[Stdcall]<nint, int>)Slot(info, 9))(info.Ptr);
                    throw new TimeoutException("Die Texterkennung antwortet nicht.");
                }
                Thread.Sleep(5);
            }
            if (status != AsyncCompleted)
            {
                int error;
                Check(Get(info, 8, &error));
                Marshal.ThrowExceptionForHR(error != 0 ? error : unchecked((int)0x80004004));
            }
        }
        nint res;
        Check(Get(operation, 8, &res));   // IAsyncOperation<OcrResult>.GetResults
        using var result = new ComPtr(res);

        var words = new List<RecognizedWord>();
        nint linesPtr;
        Check(Get(result, 6, &linesPtr));
        using var lines = new ComPtr(linesPtr);
        using var lineList = Items(lines);
        foreach (var line in lineList)
        {
            nint wordsPtr;
            Check(Get(line, 6, &wordsPtr));
            using var lineWords = new ComPtr(wordsPtr);
            using var list = Items(lineWords);
            for (int i = 0; i < list.Count; i++)
            {
                var word = list[i];
                Rect r;
                Check(Get(word, 6, &r));
                nint text;
                Check(Get(word, 7, &text));
                words.Add(new RecognizedWord(TakeString(text), new PdfRect(r.X, r.Y, r.X + r.Width, r.Y + r.Height), i == list.Count - 1));
            }
        }
        return words;
    }

    /// <summary>Elemente eines IVectorView (GetAt = 6, Size = 7); werden gemeinsam freigegeben, auch bei Fehlern.</summary>
    private static ComList Items(ComPtr vector)
    {
        uint size;
        Check(Get(vector, 7, &size));
        var items = new ComList();
        try
        {
            for (uint i = 0; i < size; i++)
            {
                nint item;
                Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(vector, 6))(vector.Ptr, i, &item));
                items.Add(new ComPtr(item));
            }
            return items;
        }
        catch
        {
            items.Dispose();
            throw;
        }
    }

    /// <summary>Mehrere COM-Verweise, die zusammen freigegeben werden.</summary>
    private sealed class ComList : List<ComPtr>, IDisposable
    {
        public void Dispose()
        {
            foreach (var item in this) item.Dispose();
            Clear();
        }
    }

    /// <summary>OcrEngine.TryCreateFromUserProfileLanguages (Slot 10); null, wenn keine Sprache passt.</summary>
    private static ComPtr? CreateEngine(ComPtr statics)
    {
        nint engine;
        Check(Get(statics, 10, &engine));
        return engine == 0 ? null : new ComPtr(engine);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public float X, Y, Width, Height; }

    // ------------------------------------------------------------------ WinRT-Grundlagen
    private static void* Slot(ComPtr obj, int index) => (*(void***)obj.Ptr)[index];

    /// <summary>Methode mit genau einem Ausgabeparameter (Eigenschaft lesen).</summary>
    private static int Get<T>(ComPtr obj, int index, T* value) where T : unmanaged =>
        ((delegate* unmanaged[Stdcall]<nint, T*, int>)Slot(obj, index))(obj.Ptr, value);

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    private static void EnsureInitialized()
    {
        // MTA; S_FALSE (schon initialisiert) und RPC_E_CHANGED_MODE (anderes Apartment) sind in Ordnung
        _ = RoInitialize(1);
    }

    private static ComPtr Factory(string className, Guid iid)
    {
        nint hstring = 0, factory;
        fixed (char* p = className) Check(WindowsCreateString(p, (uint)className.Length, &hstring));
        try
        {
            Check(RoGetActivationFactory(hstring, &iid, &factory));
            return new ComPtr(factory);
        }
        finally { WindowsDeleteString(hstring); }
    }

    private static string TakeString(nint hstring)
    {
        if (hstring == 0) return "";
        try
        {
            uint length;
            char* p = WindowsGetStringRawBuffer(hstring, &length);
            return new string(p, 0, (int)length);
        }
        finally { WindowsDeleteString(hstring); }
    }

    /// <summary>Verweis auf ein COM-Objekt; Dispose gibt ihn frei.</summary>
    private sealed class ComPtr(nint ptr) : IDisposable
    {
        public nint Ptr { get; private set; } = ptr;

        public ComPtr Query(Guid iid)
        {
            nint result;
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(void***)Ptr)[0])(Ptr, &iid, &result));
            return new ComPtr(result);
        }

        public void Dispose()
        {
            if (Ptr == 0) return;
            ((delegate* unmanaged[Stdcall]<nint, uint>)(*(void***)Ptr)[2])(Ptr);
            Ptr = 0;
        }
    }

    [LibraryImport("combase.dll")] private static partial int RoInitialize(int initType);
    [LibraryImport("combase.dll")] private static partial int RoGetActivationFactory(nint activatableClassId, Guid* iid, nint* factory);
    [LibraryImport("combase.dll")] private static partial int WindowsCreateString(char* sourceString, uint length, nint* hstring);
    [LibraryImport("combase.dll")] private static partial int WindowsDeleteString(nint hstring);
    [LibraryImport("combase.dll")] private static partial char* WindowsGetStringRawBuffer(nint hstring, uint* length);
}
