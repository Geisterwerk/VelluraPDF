using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Dialog „Über VelluraPDF“ (Menü ⋮; Headless, echte Mausklicks im Dialogfenster).</summary>
public sealed class AboutUiTests : IDisposable
{
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();
    private readonly Action<string> _openUrl = MainViewModel.Updates.OpenUrl;
    private readonly List<string> _opened = [];

    public AboutUiTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = _dialogs;
        MainViewModel.Updates.OpenUrl = _opened.Add;
    }

    public void Dispose()
    {
        MainViewModel.Updates.OpenUrl = _openUrl;
        MainViewModel.Updates.Available = null;
        _window.Close();
        _session.Dispose();
    }

    private static void Pump(int ms = 100)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        } while (DateTime.UtcNow < end);
    }

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var p = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseMove(p);
        top.MouseDown(p, MouseButton.Left);
        top.MouseUp(p, MouseButton.Left);
        Pump(80);
    }

    /// <summary>Wie in der App: Menü ⋮ öffnen, „Über VelluraPDF …“ wählen, den echten Dialog zeigen.</summary>
    private AboutDialog OpenDialog()
    {
        var more = _window.FindControl<Button>("MoreButton")!;
        more.Flyout!.ShowAt(more);                           // Menüeinträge bekommen ihren DataContext erst beim Öffnen
        Pump(50);
        var item = _window.FindControl<MenuItem>("AboutMenuItem")!;
        Assert.Equal("Über VelluraPDF …", item.Header);
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Pump(50);
        var dialog = new AboutDialog(Assert.Single(_dialogs.AboutShown));
        dialog.Window.Show(_window);
        Pump(150);
        return dialog;
    }

    [AvaloniaFact]
    public void Shows_the_version_of_this_build()
    {
        var d = OpenDialog();
        var expected = UpdateCheck.Format(typeof(MainViewModel).Assembly.GetName().Version!);
        Assert.Equal(expected, UpdateCheck.Format(UpdateCheck.Current));       // App und Core tragen dieselbe Version
        Assert.Equal($"Version {expected}", d.Window.Named<SelectableTextBlock>("VersionText")!.Text);
        var platform = d.Window.Named<TextBlock>("PlatformText")!.Text!;
        Assert.StartsWith($".NET {Environment.Version.Major}.", platform);
        Assert.Contains("Avalonia 12.", platform);
        Assert.DoesNotContain("+", platform);                                   // keine Build-Kennung
        var texts = string.Join("\n", d.Window.GetLogicalDescendantsText());
        Assert.Contains("© 2026 Geisterwerk", texts);
        Assert.Contains("MIT-Lizenz", texts);
        Assert.Null(d.Window.Named<TextBlock>("AboutUpdateText"));             // keine neuere Version bekannt

        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
            d.Window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "40-ueber.png"), new PngBitmapEncoderOptions());

        Click(d.Window.Named<Button>("CloseButton")!);
        Assert.False(d.Window.IsVisible);
    }

    [AvaloniaFact]
    public void Buttons_open_project_page_and_license_folder_and_copy_the_details()
    {
        var d = OpenDialog();
        Click(d.Window.Named<Button>("ProjectButton")!);
        Click(d.Window.Named<Button>("LicensesButton")!);
        Assert.Equal(["https://github.com/Geisterwerk/VelluraPDF", AppContext.BaseDirectory], _opened);
        Assert.True(File.Exists(Path.Combine(_opened[1], "THIRD-PARTY-NOTICES.md")));
        Assert.True(File.Exists(Path.Combine(_opened[1], "LICENSE")));
        Assert.True(Directory.Exists(Path.Combine(_opened[1], "licenses")));

        var copy = d.Window.Named<Button>("CopyButton")!;
        Click(copy);
        var details = Assert.Single(_dialogs.Clipboard);
        Assert.StartsWith($"VelluraPDF {UpdateCheck.Format(UpdateCheck.Current)}\n.NET ", details);
        Assert.Equal(3, details.Split('\n').Length);                           // Version, Laufzeit, Betriebssystem
        Assert.Equal("Kopiert", copy.Content);
        d.Window.Close();
    }

    [AvaloniaFact]
    public void A_newer_version_found_by_the_update_check_is_mentioned()
    {
        MainViewModel.Updates.Available = new UpdateInfo(new Version(9, 9, 0), "https://github.com/Geisterwerk/VelluraPDF/releases/tag/v9.9.0");
        var d = OpenDialog();
        Assert.Equal("VelluraPDF 9.9.0 ist verfügbar", d.Window.Named<TextBlock>("AboutUpdateText")!.Text);
        d.Window.Close();
    }
}
