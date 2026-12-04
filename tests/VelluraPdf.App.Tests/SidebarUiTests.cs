using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.App.Tests;

/// <summary>Seitenleiste ein- und ausblenden (F9): Die Dokumentfläche nutzt dann die ganze Breite.</summary>
public sealed class SidebarUiTests : IDisposable
{
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;

    public SidebarUiTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        Pump();
    }

    public void Dispose()
    {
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

    /// <summary>Linker Rand der Dokumentfläche (Spalte 2 des Inhaltsbereichs).</summary>
    private double DocumentLeft =>
        _window.FindControl<Grid>("ContentGrid")!.Children.OfType<Border>().Single(b => Grid.GetColumn(b) == 2).TranslatePoint(default, _window)!.Value.X;
    private ColumnDefinition SidebarColumn => _window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[0];

    [AvaloniaFact]
    public void Hiding_the_sidebar_gives_its_space_to_the_document_and_showing_restores_the_width()
    {
        _vm.IsSidebarOpen = true;
        Pump();
        Assert.InRange(DocumentLeft, 260, 290);

        _vm.ToggleSidebarCommand.Execute(null);
        Pump();
        Assert.False(_window.FindControl<Border>("Sidebar")!.IsVisible);
        Assert.InRange(DocumentLeft, 0, 5);                       // kein leerer Streifen links

        _vm.ToggleSidebarCommand.Execute(null);
        Pump();
        Assert.InRange(DocumentLeft, 260, 290);

        // Mit dem Trenner verbreitert: Die Breite bleibt über Aus- und Einblenden erhalten.
        SidebarColumn.Width = new GridLength(360);
        Pump();
        _vm.IsSidebarOpen = false;
        Pump();
        Assert.InRange(DocumentLeft, 0, 5);
        _vm.IsSidebarOpen = true;
        Pump();
        Assert.InRange(DocumentLeft, 350, 380);
    }

    [AvaloniaFact]
    public void Each_tab_keeps_its_own_sidebar_state()
    {
        _vm.IsSidebarOpen = false;
        Pump();
        var second = new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { IsSidebarOpen = true };
        _window.Tabs.Add(second);
        _window.Tabs.Current = second;
        Pump();
        Assert.InRange(DocumentLeft, 260, 290);

        _window.Tabs.Current = _vm;
        Pump();
        Assert.InRange(DocumentLeft, 0, 5);
    }
}
