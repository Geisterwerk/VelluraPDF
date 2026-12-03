using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var session = new DocumentSession<Bitmap>(new PdfiumEngine(), ToBitmap);
            var vm = new MainViewModel(session) { Recent = new RecentFiles(RecentFiles.DefaultPath), Colors = new RecentColors(RecentColors.DefaultPath), Signatures = new SignatureStore(SignatureStore.DefaultPath) };
            var window = new MainWindow { DataContext = vm };
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => window.Tabs.DisposeAll();
            var args = desktop.Args ?? [];
            if (args.Contains("--dark")) RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            if (args.Contains("--light")) RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
            var files = args.Where(a => !a.StartsWith("--")).ToList();
            if (files.Count > 0) window.Opened += async (_, _) => await window.Tabs.OpenEachAsync(files); // je Datei ein Tab
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Läuft im Worker-Thread: Rasterbild der Engine -> Avalonia-Bitmap (kopiert die Pixel).</summary>
    public static Bitmap ToBitmap(RasterImage r)
    {
        var handle = GCHandle.Alloc(r.Pixels, GCHandleType.Pinned);
        try
        {
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, handle.AddrOfPinnedObject(),
                new PixelSize(r.Width, r.Height), new Vector(96, 96), r.Stride);
        }
        finally
        {
            handle.Free();
        }
    }
}
