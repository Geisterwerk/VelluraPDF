using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Controls;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Farbmenü: Palette, freie Farbwahl, eigene Farben.</summary>
public sealed class ColorUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public ColorUiTests()
    {
        _vm = new MainViewModel(_session) { Dialogs = _dialogs, Colors = new RecentColors(_tmp.File("store/colors.json")) };
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
    }

    public void Dispose()
    {
        _session.History.Clear();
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

    private void Run(Task task)
    {
        WaitUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
        Pump(50);
    }

    private void Open()
    {
        Run(_vm.OpenFileAsync(TestPdf.Create(_tmp.File("a.pdf"), 2)));
        _vm.SetZoomPercentCommand.Execute("100");
        Pump(200);
    }

    private List<Annotation> All()
    {
        var task = _session.GetAnnotationsAsync(0, 0);
        WaitUntil(() => task.IsCompleted);
        return task.Result!.Select(r => r.Annotation).ToList();
    }

    private Annotation Single() => Assert.Single(All());

    [AvaloniaFact]
    public void Palette_has_three_rows_of_distinct_colors()
    {
        Assert.Equal(18, MainViewModel.Palette.Count);
        Assert.Equal(18, MainViewModel.Palette.Select(c => c.Hex).Distinct().Count());
        Assert.All(MainViewModel.Palette, c => Assert.Equal(c.Hex, RecentColors.Normalize(c.Hex)));
        // bisherige Standardfarben bleiben erhalten
        Assert.Contains(MainViewModel.Palette, c => c.Hex == _vm.MarkupColor);
        Assert.Contains(MainViewModel.Palette, c => c.Hex == _vm.PenColor);
    }

    [AvaloniaFact]
    public void Custom_color_is_applied_remembered_and_recolors_the_selection()
    {
        Open();
        Run(_vm.AddAnnotation(0, new Annotation(Annotation.NewId(), AnnotationKind.Rectangle, new PdfRect(100, 100, 200, 160), PdfColor.FromHex("#E53935"))));
        var rect = Single();
        _vm.AnnotationsOf(0);
        WaitUntil(() => _vm.FindAnnotation(0, rect.Id) is not null);
        _vm.SelectAnnotation((0, rect.Id));

        // Abbrechen ändert nichts
        Run(_vm.PickCustomColorCommand.ExecuteAsync(null));
        Assert.Equal(["#E53935"], _dialogs.ColorRequests); // vorbelegt mit der aktuellen Farbe
        Assert.Empty(_vm.CustomColors);
        Assert.Equal("#E53935", _vm.PenColor);

        _dialogs.PickedColors.Enqueue("#ff8800");
        Run(_vm.PickCustomColorCommand.ExecuteAsync(null));
        Assert.Equal("#FF8800", _vm.PenColor);
        Assert.Equal(["#FF8800"], _vm.CustomColors.Select(c => c.Hex));
        WaitUntil(() => Single().Color.ToHex() == "#FF8800"); // ausgewählte Anmerkung umgefärbt
        Assert.True(_vm.CanUndo);

        // Eine Palettenfarbe aus dem Wähler landet nicht unter „Eigene Farben“.
        _dialogs.PickedColors.Enqueue("#1E88E5");
        Run(_vm.PickCustomColorCommand.ExecuteAsync(null));
        Assert.Equal("#1E88E5", _vm.PenColor);
        Assert.Single(_vm.CustomColors);

        // Gemerkt über einen Neustart hinweg
        Assert.Equal(["#FF8800"], new RecentColors(_tmp.File("store/colors.json")).Items);

        // Menü: 18 Palettenfelder, ein eigenes, Plus-Knopf; die aktuelle Farbe ist markiert.
        var view = _window.GetVisualDescendants().OfType<DocumentView>().Single();
        var flyoutButton = view.GetVisualDescendants().OfType<Button>().Single(b => ToolTip.GetTip(b) as string == "Farbe und Strichstärke");
        flyoutButton.Flyout!.ShowAt(flyoutButton);
        Pump(300);
        var swatches = AllSwatches(flyoutButton);
        Assert.Equal(18 + 1 + 1, swatches.Count);
        var current = Assert.Single(swatches, b => b.Classes.Contains("current"));
        Assert.Equal("Blau", ToolTip.GetTip(current));

        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
        {
            _dialogs.PickedColors.Enqueue("#00897B");
            Run(_vm.PickCustomColorCommand.ExecuteAsync(null));
            Pump(300);
            Snapshot(flyoutButton, Path.Combine(dir, "11-farben.png"));
        }
        flyoutButton.Flyout.Hide();
    }

    private static List<Button> AllSwatches(Button flyoutButton)
    {
        var flyout = (Flyout)flyoutButton.Flyout!;
        var content = (Control)flyout.Content!;
        return content.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("swatch")).ToList();
    }

    private void Snapshot(Button flyoutButton, string path)
    {
        var content = (Control)((Flyout)flyoutButton.Flyout!).Content!;
        if (TopLevel.GetTopLevel(content) is { } popupRoot && popupRoot != _window)
            popupRoot.CaptureRenderedFrame()?.Save(path, new PngBitmapEncoderOptions());
        else _window.CaptureRenderedFrame()?.Save(path, new PngBitmapEncoderOptions());
    }

    private PageCanvas Canvas => _window.GetVisualDescendants().OfType<PageCanvas>().Single();

    private Point At(double x, double y)
    {
        var r = Canvas.PageRect(0);
        return Canvas.TranslatePoint(new Point(r.X + x * Canvas.Scale, r.Y + y * Canvas.Scale), _window)!.Value;
    }

    private void Drag(Point from, Point to)
    {
        _window.MouseMove(from);
        _window.MouseDown(from, MouseButton.Left);
        for (int i = 1; i <= 5; i++)
        {
            _window.MouseMove(from + (to - from) * (i / 5.0));
            Pump(20);
        }
        _window.MouseUp(to, MouseButton.Left);
        Pump(200);
    }

    [AvaloniaFact]
    public void Shapes_get_fill_and_opacity_which_can_be_changed_later()
    {
        Open();
        _vm.FirstPageCommand.Execute(null);
        Pump(200);

        // Füllung wählen: die Palette markiert jetzt die Füllfarbe, die Randfarbe bleibt.
        Assert.True(_vm.HasNoFill);
        _vm.SetEditFillCommand.Execute(true);
        Run(_vm.SetColorCommand.ExecuteAsync("#81D4FA"));
        Assert.Equal(("#81D4FA", "#E53935", "#81D4FA"), (_vm.FillColor, _vm.PenColor, _vm.PaletteMark));
        Run(_vm.SetOpacityCommand.ExecuteAsync("50"));
        Assert.Equal("50 %", _vm.OpacityText);

        _vm.SetToolCommand.Execute(AnnotationTool.Rectangle);
        Drag(At(100, 100), At(250, 200));
        WaitUntil(() => _vm.CanUndo);
        var rect = Single();
        Assert.Equal((AnnotationKind.Rectangle, "#E53935", "#81D4FA", 0.5), (rect.Kind, rect.Color.ToHex(), rect.Fill?.ToHex(), rect.Opacity));

        // Ausgewählt: ohne Füllung, dann wieder deckend – beides rückgängig machbar.
        _vm.SetToolCommand.Execute(AnnotationTool.Select);
        _vm.AnnotationsOf(0);
        WaitUntil(() => _vm.FindAnnotation(0, rect.Id) is not null);
        _vm.SelectAnnotation((0, rect.Id));
        Run(_vm.NoFillCommand.ExecuteAsync(null));
        WaitUntil(() => Single().Fill is null);
        Assert.True(_vm.HasNoFill);
        WaitUntil(() => _vm.FindAnnotation(0, rect.Id) is { Fill: null });
        Run(_vm.SetOpacityCommand.ExecuteAsync("100"));
        WaitUntil(() => Single().Opacity == 1);
        Run(_vm.UndoCommand.ExecuteAsync(null));
        WaitUntil(() => Single().Opacity == 0.5);
        Run(_vm.UndoCommand.ExecuteAsync(null));
        WaitUntil(() => Single().Fill?.ToHex() == "#81D4FA");

        // Freihand übernimmt die Deckkraft, aber keine Füllung.
        Run(_vm.SetOpacityCommand.ExecuteAsync("25"));
        _vm.SetToolCommand.Execute(AnnotationTool.Ink);
        Drag(At(300, 300), At(400, 340));
        WaitUntil(() => All().Count == 2);
        var ink = All().Single(a => a.Kind == AnnotationKind.Ink);
        Assert.Equal((0.25, (PdfColor?)null), (ink.Opacity, ink.Fill));

        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
        {
            _vm.SetToolCommand.Execute(AnnotationTool.Ellipse);
            Run(_vm.SetOpacityCommand.ExecuteAsync("75"));
            Run(_vm.SetColorCommand.ExecuteAsync("#FFCC80"));
            _vm.SetEditFillCommand.Execute(false);
            Run(_vm.SetColorCommand.ExecuteAsync("#FB8C00"));
            Drag(At(300, 120), At(450, 220));
            _vm.SetEditFillCommand.Execute(true);
            var view = _window.GetVisualDescendants().OfType<DocumentView>().Single();
            var flyoutButton = view.GetVisualDescendants().OfType<Button>().Single(b => ToolTip.GetTip(b) as string == "Farbe und Strichstärke");
            flyoutButton.Flyout!.ShowAt(flyoutButton);
            Pump(800);
            Snapshot(flyoutButton, Path.Combine(dir, "13-fuellung.png"));
            flyoutButton.Flyout.Hide();
        }
    }

    [AvaloniaFact]
    public void Color_dialog_returns_the_chosen_color()
    {
        var dialogs = new DialogService(_window);
        var task = dialogs.PickColorAsync("#1E88E5");
        Pump(300);
        var dialog = Assert.Single(_window.OwnedWindows);
        var picker = dialog.GetVisualDescendants().OfType<ColorPickerPanel>().Single();
        Assert.Equal(Avalonia.Media.Color.Parse("#1E88E5"), picker.Color);
        Assert.Equal("#1E88E5", picker.HexBox.Text);
        picker.Color = Avalonia.Media.Color.Parse("#00897B");
        Pump(50);
        Assert.Equal("#00897B", picker.HexBox.Text); // Feld folgt dem Farbfeld …
        picker.HexBox.Text = "ff8800";
        Pump(100);
        Assert.Equal(Avalonia.Media.Color.Parse("#FF8800"), picker.Color); // … und umgekehrt
        // Schwarz und zurück: Farbton bleibt erhalten (HSV statt RGB abgleichen)
        var slider = dialog.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ColorSlider>().Single();
        var hsv = slider.HsvColor;
        slider.HsvColor = new Avalonia.Media.HsvColor(1, hsv.H, hsv.S, 0);
        Pump(50);
        Assert.Equal("#000000", picker.HexBox.Text);
        slider.HsvColor = hsv;
        Pump(50);
        Assert.Equal("#FF8800", picker.HexBox.Text);
        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
            dialog.CaptureRenderedFrame()?.Save(Path.Combine(dir, "12-farbwaehler.png"), new PngBitmapEncoderOptions());
        var ok = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Übernehmen");
        ok.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        WaitUntil(() => task.IsCompleted);
        Assert.Equal("#FF8800", task.Result);

        // Abbrechen
        task = dialogs.PickColorAsync("#1E88E5");
        Pump(300);
        dialog = Assert.Single(_window.OwnedWindows);
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Abbrechen")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        WaitUntil(() => task.IsCompleted);
        Assert.Null(task.Result);
    }
}
