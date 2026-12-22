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
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Seitenleiste ein- und ausblenden (F9): Die Dokumentfläche nutzt dann die ganze Breite.</summary>
public sealed class SidebarUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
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
        _tmp.Dispose();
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

    private void Open(MainViewModel vm, string name, int pages = 2)
    {
        _ = vm.OpenFileAsync(TestPdf.Create(_tmp.File(name), pages));
        var end = DateTime.UtcNow.AddSeconds(10);
        while (!vm.HasDocument && DateTime.UtcNow < end) Pump(10);
        Assert.True(vm.HasDocument);
        Pump();
    }

    [AvaloniaFact]
    public void Start_screen_has_no_sidebar_until_a_document_is_open()
    {
        Assert.True(_vm.IsSidebarOpen);
        Assert.False(_window.FindControl<Border>("Sidebar")!.IsVisible);
        Assert.InRange(DocumentLeft, 0, 5);
        _vm.ToggleSidebarCommand.Execute(null);                   // F9 ohne Dokument verstellt nichts
        Assert.True(_vm.IsSidebarOpen);

        Open(_vm, "a.pdf");
        Assert.True(_window.FindControl<Border>("Sidebar")!.IsVisible);
        Assert.InRange(DocumentLeft, 260, 290);
    }

    [AvaloniaFact]
    public void Status_bar_counts_a_single_page_in_the_singular()
    {
        Open(_vm, "a.pdf", pages: 1);
        Assert.Equal("1 Seite", _vm.PageCountStatus);
        Open(_vm, "b.pdf", pages: 3);
        for (int i = 0; i < 100 && _vm.PageCount != 3; i++) Pump(20);
        Assert.Equal("3 Seiten", _vm.PageCountStatus);
    }

    /// <summary>Linker Rand der Dokumentfläche (Spalte 2 des Inhaltsbereichs).</summary>
    private double DocumentLeft =>
        _window.FindControl<Grid>("ContentGrid")!.Children.OfType<Border>().Single(b => Grid.GetColumn(b) == 2).TranslatePoint(default, _window)!.Value.X;
    private ColumnDefinition SidebarColumn => _window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[0];

    [AvaloniaFact]
    public void Hiding_the_sidebar_gives_its_space_to_the_document_and_showing_restores_the_width()
    {
        Open(_vm, "a.pdf");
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
        Open(_vm, "a.pdf");
        _vm.IsSidebarOpen = false;
        Pump();
        var second = new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { IsSidebarOpen = true };
        _window.Tabs.Add(second);
        _window.Tabs.Current = second;
        Open(second, "b.pdf");
        Assert.InRange(DocumentLeft, 260, 290);

        _window.Tabs.Current = _vm;
        Pump();
        Assert.InRange(DocumentLeft, 0, 5);
    }
}
