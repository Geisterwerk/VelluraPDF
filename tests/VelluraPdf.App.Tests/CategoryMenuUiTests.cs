using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Menüleiste in der Titelleiste (Ansicht, Kommentieren, Bearbeiten, Seiten, Werkzeuge).</summary>
public sealed class CategoryMenuUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;

    public CategoryMenuUiTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = new FakeDialogs();
    }

    public void Dispose()
    {
        _window.Close();
        _session.Dispose();
        _tmp.Dispose();
    }

    private static void Pump(int ms = 150)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        } while (DateTime.UtcNow < end);
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 10_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("Bedingung nicht erfüllt");
            Pump(10);
        }
    }

    private void Open()
    {
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("akte.pdf"), 2));
        WaitUntil(() => _vm.HasDocument);
        Pump(300);
    }

    /// <summary>Menü der Menüleiste öffnen (Einträge bekommen ihren DataContext erst beim Öffnen).</summary>
    private MenuItem OpenCategory(string name)
    {
        var top = _window.FindControl<MenuItem>(name)!;
        top.Open();
        Pump(100);
        return top;
    }

    private static MenuItem Item(MenuItem menu, string header) =>
        menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, header));

    private static void Choose(MenuItem menu, MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();                                        // in der App schließt der Klick das Menü
        Pump(100);
    }

    private void ClickAt(Control control)
    {
        var p = Center(control);
        _window.MouseMove(p);
        _window.MouseDown(p, MouseButton.Left);
        _window.MouseUp(p, MouseButton.Left);
        Pump(100);
    }

    private Point Center(Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), _window)!.Value;

    private void Snapshot(string name)
    {
        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is not { Length: > 0 } dir) return;
        Pump(300);
        _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, name), new PngBitmapEncoderOptions());
    }

    [AvaloniaFact]
    public void Every_category_opens_a_menu_with_its_tools()
    {
        Open();
        var menu = _window.FindControl<Menu>("CategoryMenu")!;
        Assert.Equal(5, menu.Items.Count);
        foreach (var top in menu.Items.OfType<MenuItem>())
        {
            Assert.True(top.Items.OfType<MenuItem>().Count() >= 4, top.Name);
            Assert.Contains("_", (string)top.Header!);                              // Alt+Buchstabe
        }
        // Die senkrechte Werkzeugleiste ist weiterhin da
        Assert.True(_window.GetVisualDescendants().OfType<DocumentView>().Single()
            .GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SignatureButton").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void Menu_bar_behaves_like_a_menu_bar()
    {
        Open();
        var view = _window.FindControl<MenuItem>("CategoryViewMenu")!;
        var comment = _window.FindControl<MenuItem>("CategoryCommentMenu")!;
        ClickAt(view);
        Assert.True(view.IsSubMenuOpen);
        // Ist ein Menü offen, wechselt schon das Überfahren zum Nachbarn
        _window.MouseMove(Center(comment));
        Pump(150);
        Assert.True(comment.IsSubMenuOpen);
        Assert.False(view.IsSubMenuOpen);
        Snapshot("50-menue-kommentieren.png");
        comment.Close();
        Pump(100);
    }

    [AvaloniaFact]
    public void Tools_and_functions_run_from_their_category()
    {
        Open();
        var comment = OpenCategory("CategoryCommentMenu");
        Choose(comment, Item(comment, Strings.Tool_Highlight));
        Assert.Equal(AnnotationTool.Highlight, _vm.Tool);
        Assert.Contains(comment.Items.OfType<MenuItem>(), m => Equals(m.Header, Strings.DocView_NewSignature)); // Signieren gehört dazu

        var tools = OpenCategory("CategoryToolsMenu");
        Choose(tools, Item(tools, Strings.Tool_Redact));
        Assert.Equal(AnnotationTool.Redact, _vm.Tool);
        tools = OpenCategory("CategoryToolsMenu");
        foreach (var header in new[] { Strings.Main_Compare, Strings.Main_Protect, Strings.Props_Menu, Strings.Attach_Menu,
                                       Strings.Main_Compress, Strings.Main_Export, Strings.Batch_Menu })
            Assert.Contains(tools.Items.OfType<MenuItem>(), m => Equals(m.Header, header));
        tools.Close();

        var edit = OpenCategory("CategoryEditMenu");
        Assert.Contains(edit.Items.OfType<MenuItem>(), m => Equals(m.Header, Strings.Main_Watermark));
        Assert.Contains(edit.Items.OfType<MenuItem>(), m => Equals(m.Header, Strings.Tool_FormField));
        Assert.DoesNotContain(edit.Items.OfType<MenuItem>(), m => Equals(m.Header, Strings.Labels_Menu));   // Seitennummern: unter „Seiten“
        edit.Close();

        // „Ansicht“: Zoom, Seitenanordnung, Navigation – nichts, was schon als Knopf oben in der Leiste steht
        var view = OpenCategory("CategoryViewMenu");
        Assert.DoesNotContain(view.Items.OfType<MenuItem>(), m => m.Command == _vm.FindCommand || m.Command == _vm.PresentCommand);
        Choose(view, Item(view, Strings.DocView_TwoPagesCover));
        Assert.Equal(PageLayout.TwoPageCover, _vm.PageLayout);
        view = OpenCategory("CategoryViewMenu");
        Assert.True(Item(view, Strings.DocView_TwoPagesCover).Classes.Contains("current"));   // gewählte Anordnung hervorgehoben
        Assert.False(Item(view, Strings.DocView_SinglePages).Classes.Contains("current"));
        Assert.All(view.Items.OfType<MenuItem>(), m => Assert.NotNull(m.Icon));                  // alle bündig mit Symbol
        Snapshot("52-menue-ansicht.png");
        view.Close();
        Pump(100);
        var bookmarkEdit = OpenCategory("CategoryEditMenu");
        Assert.Contains(bookmarkEdit.Items.OfType<MenuItem>(), m => Equals(m.Header, Strings.Main_AddBookmark));
        bookmarkEdit.Close();

        var pages = OpenCategory("CategoryPagesMenu");
        Snapshot("51-menue-seiten.png");
        Assert.False(_vm.CanUndo);
        Choose(pages, Item(pages, Strings.Main_RotateRight));
        WaitUntil(() => _vm.CanUndo);
    }

    [AvaloniaFact]
    public void Title_bar_fits_at_1280_pixels()
    {
        Open();
        Pump(200);
        var menu = _window.FindControl<Menu>("CategoryMenu")!;
        var find = _window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PresentButton");
        double menuRight = menu.TranslatePoint(new Point(menu.Bounds.Width, 0), _window)!.Value.X;
        double buttonsLeft = find.TranslatePoint(new Point(0, 0), _window)!.Value.X - 40;   // Suchen steht davor
        // Ohne Sprachausgabe (Testrechner) fehlt der Vorlesen-Knopf – mit ihm rücken die Knöpfe weiter nach links
        var read = _window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ReadAloudButton");
        if (!read.IsVisible) buttonsLeft -= 38;
        Assert.True(menuRight <= buttonsLeft, $"Menüleiste endet bei {menuRight:0}, Knöpfe beginnen bei {buttonsLeft:0}");
    }

    [AvaloniaFact]
    public void More_menu_only_holds_settings_and_about()
    {
        var more = _window.FindControl<Button>("MoreButton")!;
        var items = ((MenuFlyout)more.Flyout!).Items.OfType<MenuItem>().Select(m => m.Name).ToList();
        Assert.Equal(["SettingsMenuItem", "AboutMenuItem"], items);   // alles andere steht in der Menüleiste
        Assert.NotNull(_window.FindControl<MenuItem>("BatchMenuItem"));   // Stapelverarbeitung: Menü „Werkzeuge“
    }

    [AvaloniaFact]
    public void Stamp_submenu_lists_the_presets_and_starts_placing()
    {
        Open();
        var comment = OpenCategory("CategoryCommentMenu");
        var stamps = _window.FindControl<MenuItem>("StampMenuItem")!;
        stamps.IsSubMenuOpen = true;
        Pump(150);
        var entries = stamps.GetLogicalChildren().OfType<MenuItem>().ToList();
        Assert.Equal(MainViewModel.StampPresets.Count, entries.Count);
        Choose(comment, entries[0]);
        Assert.Equal(AnnotationTool.Stamp, _vm.Tool);
    }
}
