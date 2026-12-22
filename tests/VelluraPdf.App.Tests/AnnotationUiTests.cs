using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Controls;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Anmerkungen über echte Maus- und Tastatureingaben (Headless).</summary>
public sealed class AnnotationUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public AnnotationUiTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = _dialogs;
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

    private IReadOnlyList<Annotation> Annotations(int page = 0)
    {
        var task = _session.GetAnnotationsAsync(page, page);
        WaitUntil(() => task.IsCompleted);
        return task.Result?.Select(r => r.Annotation).ToList() ?? [];
    }

    private void Open(int pages = 2)
    {
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("a.pdf"), pages));
        WaitUntil(() => _vm.HasDocument);
        _vm.SetZoomPercentCommand.Execute("100");
        _vm.FirstPageCommand.Execute(null);
        Pump(300);
    }

    private PageCanvas Canvas => _window.GetVisualDescendants().OfType<PageCanvas>().Single();

    /// <summary>Punkt auf Seite 1 (Anzeige-Koordinaten in Punkten) → Fensterkoordinaten.</summary>
    private Point At(double x, double y)
    {
        var r = Canvas.PageRect(0);
        var p = new Point(r.X + x * Canvas.Scale, r.Y + y * Canvas.Scale);
        return Canvas.TranslatePoint(p, _window)!.Value;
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

    private void Key(Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        _window.KeyPress(key, mods, PhysicalKey.None, null);
        Pump(50);
    }

    [AvaloniaFact]
    public void Rectangle_tool_draws_and_undo_removes()
    {
        Open();
        Key(Avalonia.Input.Key.R);
        Assert.Equal(AnnotationTool.Rectangle, _vm.Tool);
        Drag(At(100, 300), At(250, 400));
        WaitUntil(() => _vm.CanUndo);
        var rect = Assert.Single(Annotations());
        Assert.Equal(AnnotationKind.Rectangle, rect.Kind);
        Assert.InRange(rect.Bounds.X0, 97, 103);
        Assert.InRange(rect.Bounds.Y1, 397, 403);
        Assert.True(_vm.IsDirty);

        Key(Avalonia.Input.Key.Z, RawInputModifiers.Control);
        WaitUntil(() => !_vm.CanUndo);
        Assert.Empty(Annotations());
    }

    [AvaloniaFact]
    public void Highlight_tool_marks_text_under_the_drag()
    {
        Open();
        _vm.SetToolCommand.Execute(AnnotationTool.Highlight);
        Drag(At(74, 95), At(200, 95));
        WaitUntil(() => _vm.CanUndo);
        var hl = Assert.Single(Annotations());
        Assert.Equal(AnnotationKind.Highlight, hl.Kind);
        Assert.Equal("#FFD600", hl.Color.ToHex());
        Assert.InRange(hl.Quads![0].Y0, 85, 95);
    }

    [AvaloniaFact]
    public void Note_click_asks_for_text_and_appears_in_sidebar()
    {
        Open();
        _vm.SetToolCommand.Execute(AnnotationTool.Note);
        _dialogs.Texts.Enqueue("Bitte prüfen");
        Drag(At(400, 200), At(400, 200));
        WaitUntil(() => _vm.CanUndo);
        Assert.Equal("Bitte prüfen", Assert.Single(Annotations()).Contents);

        _vm.SidebarTab = MainViewModel.AnnotationsTab;
        WaitUntil(() => _vm.AnnotationList.Count == 1);
        Assert.Equal("Notiz · Seite 1", _vm.AnnotationList[0].Title);
        Assert.Equal("Bitte prüfen", _vm.AnnotationList[0].Text);
    }

    [AvaloniaFact]
    public void Select_move_recolor_and_delete()
    {
        Open();
        _ = _vm.AddAnnotation(0, new Annotation("a", AnnotationKind.Ellipse, new PdfRect(100, 300, 200, 360), new PdfColor(229, 57, 53)));
        WaitUntil(() => _vm.CanUndo);
        Pump(300);

        Key(Avalonia.Input.Key.V);
        Drag(At(150, 330), At(190, 380)); // anfassen und verschieben
        WaitUntil(() => Annotations().SingleOrDefault()?.Bounds.X0 > 130);
        var moved = Annotations().Single();
        Assert.InRange(moved.Bounds.Y0, 345, 355);
        Assert.Equal(("a", 0), (_vm.SelectedAnnotation?.Id, _vm.SelectedAnnotation?.Page));

        _vm.SetColorCommand.Execute("#1E88E5");
        WaitUntil(() => Annotations().SingleOrDefault()?.Color.ToHex() == "#1E88E5");

        Key(Avalonia.Input.Key.Delete);
        WaitUntil(() => Annotations().Count == 0);
        Assert.Null(_vm.SelectedAnnotation);
        Key(Avalonia.Input.Key.Z, RawInputModifiers.Control);
        WaitUntil(() => Annotations().Count == 1);
    }

    [AvaloniaFact]
    public void Freetext_and_ink_are_saved()
    {
        Open();
        _vm.SetToolCommand.Execute(AnnotationTool.FreeText);
        _dialogs.Texts.Enqueue("Freigegeben");
        Drag(At(300, 350), At(300, 350));
        WaitUntil(() => Annotations().Count == 1);

        _vm.SetToolCommand.Execute(AnnotationTool.Ink);
        Drag(At(100, 420), At(250, 450));
        WaitUntil(() => Annotations().Count == 2);

        // Nicht darstellbare Zeichen werden abgelehnt
        _vm.SetToolCommand.Execute(AnnotationTool.FreeText);
        _dialogs.Texts.Enqueue("日本");
        Drag(At(300, 250), At(300, 250));
        Assert.Contains(_dialogs.Errors, e => e.Contains("nicht darstellen"));

        var target = _tmp.File("b.pdf");
        _dialogs.SavePaths.Enqueue(target);
        _vm.SaveAsCommand.Execute(null);
        WaitUntil(() => !_vm.IsDirty && !_session.IsSaving);
        using var doc = new PdfiumEngine().Open(target).Document;
        var kinds = doc.GetAnnotations(0).Select(a => a.Kind).Order().ToArray();
        Assert.Equal([AnnotationKind.Ink, AnnotationKind.FreeText], kinds);
        Assert.Equal("Freigegeben", doc.GetAnnotations(0).Single(a => a.Kind == AnnotationKind.FreeText).Contents);

        var dir = Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR");
        if (!string.IsNullOrEmpty(dir))
        {
            _vm.SetToolCommand.Execute(AnnotationTool.Highlight);
            Drag(At(74, 95), At(200, 95));
            _vm.SidebarTab = MainViewModel.AnnotationsTab;
            Pump(800);
            _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "07-anmerkungen.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
    }

    private string RedPng()
    {
        var path = _tmp.File("rot.png");
        using var wb = new WriteableBitmap(new PixelSize(40, 20), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Unpremul);
        using (var fb = wb.Lock())
        {
            var px = new byte[fb.RowBytes * 20];
            for (int i = 0; i < px.Length; i += 4) { px[i] = 0; px[i + 1] = 0; px[i + 2] = 255; px[i + 3] = 255; }
            System.Runtime.InteropServices.Marshal.Copy(px, 0, fb.Address, px.Length);
        }
        wb.Save(path, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        return path;
    }

    [AvaloniaFact]
    public void Image_and_text_tools_insert_page_content()
    {
        Open();
        _dialogs.ImagePaths.Enqueue(RedPng());
        Key(Avalonia.Input.Key.B);
        Assert.Equal(AnnotationTool.Image, _vm.Tool);
        Drag(At(100, 200), At(300, 400)); // Bild seitenverhältnistreu (2:1) in den Bereich
        WaitUntil(() => _vm.CanUndo);

        using (var doc = new PdfiumEngine().Open(_tmp.File("a.pdf")).Document) { } // Quelle unverändert lesbar
        var img = _session.Document!.Render(0, 1);
        int Red(int x, int y) { int i = y * img.Stride + x * 4; return img.Pixels[i + 2] > 200 && img.Pixels[i + 1] < 60 ? 1 : 0; }
        Assert.Equal(1, Red(150, 230));   // innerhalb: 200×100 ab (100,200)
        Assert.Equal(0, Red(150, 330));   // unterhalb des Bildes

        Key(Avalonia.Input.Key.F);
        _dialogs.Texts.Enqueue("Geprüft am 1.12.");
        Drag(At(100, 450), At(100, 450));
        WaitUntil(() => _session.Document!.Search(0, "Geprüft am").Count == 1);

        Key(Avalonia.Input.Key.Z, RawInputModifiers.Control);
        WaitUntil(() => _session.Document!.Search(0, "Geprüft am").Count == 0);
        Key(Avalonia.Input.Key.Z, RawInputModifiers.Control);
        WaitUntil(() => !_vm.CanUndo);
        img = _session.Document!.Render(0, 1);
        Assert.Equal(0, Red(150, 230));
    }

    [AvaloniaFact]
    public void High_zoom_renders_sharp_tiles()
    {
        Open();
        _vm.SetZoomPercentCommand.Execute("800");
        Pump(200);
        WaitUntil(() => _session.Render.CachedTileCount >= 4);
        Assert.True(RenderService<Bitmap>.ShouldTile(595, 842, Canvas.Scale * Canvas.RenderScaling));
        var dir = Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR");
        // Zum Text oben links scrollen: Dort müssen Kacheln mit Inhalt erscheinen.
        var scroller = _window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "Scroller");
        var r = Canvas.PageRect(0);
        scroller.Offset = new Vector(r.X + 60 * Canvas.Scale, r.Y + 70 * Canvas.Scale);
        Pump(200);
        WaitUntil(() => _session.Render.CachedTileCount >= 8);
        if (!string.IsNullOrEmpty(dir))
        {
            Pump(500);
            _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "08-zoom.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
    }

    [AvaloniaFact]
    public void Editing_keeps_the_scroll_position()
    {
        Open(5);
        var scroller = _window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "Scroller");
        var r = Canvas.PageRect(2);
        scroller.Offset = new Vector(scroller.Offset.X, r.Y + r.Height * 0.45); // mitten in Seite 3
        Pump(200);
        var before = scroller.Offset;
        int revision = _session.Revision;
        _ = _vm.AddAnnotation(2, new Annotation("a", AnnotationKind.Ellipse, new PdfRect(100, 300, 200, 360), new PdfColor(229, 57, 53)));
        WaitUntil(() => _session.Revision > revision);
        Pump(200);
        Assert.Equal(before, scroller.Offset);

        _ = _session.Undo();
        WaitUntil(() => _session.Revision > revision + 1);
        Pump(200);
        Assert.Equal(before, scroller.Offset);
    }

    [AvaloniaFact]
    public void Finished_shape_stays_visible_until_the_page_is_rerendered()
    {
        Open();
        Key(Avalonia.Input.Key.R);
        _window.MouseMove(At(100, 300));
        _window.MouseDown(At(100, 300), MouseButton.Left);
        _window.MouseMove(At(180, 350));
        Pump(20);
        _window.MouseMove(At(250, 400));
        Pump(20);
        Assert.NotNull(Canvas.Preview);
        int revision = _session.Revision;
        _window.MouseUp(At(250, 400), MouseButton.Left);
        // Sofort nach dem Loslassen bleibt die Form sichtbar – oder die Bearbeitung ist (headless) schon fertig.
        Assert.True(Canvas.Pending is not null || _session.Revision > revision);
        WaitUntil(() => _vm.CanUndo && Canvas.Pending is null);
        Assert.NotNull(_session.Render.GetBestAvailable(0));

        // Markieren ohne Text: nichts geändert, Vorschau verschwindet gleich.
        Key(Avalonia.Input.Key.H);
        Drag(At(300, 600), At(450, 650));
        WaitUntil(() => Canvas.Pending is null);
    }

    [AvaloniaFact]
    public void Line_and_arrow_tools_draw_snap_and_select_on_the_stroke()
    {
        Open();
        Key(Avalonia.Input.Key.A);
        Assert.Equal(AnnotationTool.Arrow, _vm.Tool);
        Drag(At(100, 300), At(300, 400));
        WaitUntil(() => Annotations().Count == 1);
        var arrow = Assert.Single(Annotations());
        Assert.Equal(AnnotationKind.Arrow, arrow.Kind);
        var (s, e) = LineShape.Ends(arrow)!.Value;
        Assert.InRange(s.X, 98, 102);
        Assert.InRange(e.Y, 398, 402);

        // Linie mit Umschalt: rastet waagerecht ein
        Key(Avalonia.Input.Key.I);
        Assert.Equal(AnnotationTool.Line, _vm.Tool);
        var from = At(100, 550);
        var to = At(300, 560);
        _window.MouseMove(from);
        _window.MouseDown(from, MouseButton.Left);
        for (int i = 1; i <= 5; i++) { _window.MouseMove(from + (to - from) * (i / 5.0), RawInputModifiers.Shift); Pump(20); }
        _window.MouseUp(to, MouseButton.Left, RawInputModifiers.Shift);
        Pump(200);
        WaitUntil(() => Annotations().Count == 2);
        var line = Annotations().Single(a => a.Kind == AnnotationKind.Line);
        var (ls, le) = LineShape.Ends(line)!.Value;
        Assert.InRange(le.Y - ls.Y, -0.6, 0.6);

        // Auswahl nur am Strich: die Ecke des umgebenden Rechtecks trifft nichts
        Key(Avalonia.Input.Key.V);
        Drag(At(290, 310), At(290, 310));
        Assert.Null(_vm.SelectedAnnotation);
        Drag(At(200, 350), At(200, 350));
        Assert.Equal(arrow.Id, _vm.SelectedAnnotation?.Id);
    }

    /// <summary>Unterste Zeile mit gezeichnetem Text im Bereich (Punkte).</summary>
    private double LastInkRow(PdfRect area)
    {
        var img = _session.Document!.Render(0, 1);
        for (int y = Math.Min((int)area.Y1 + 40, img.Height - 1); y >= (int)area.Y0; y--)
            for (int x = (int)area.X0; x < (int)area.X1; x++)
                if (img.Pixels[y * img.Stride + x * 4 + 1] < 128) return y;
        return -1;
    }

    [AvaloniaFact]
    public void Edited_free_text_keeps_its_width_and_stays_on_the_page()
    {
        Open();
        var width = _session.Pages[0].Width;
        const string paragraph = "Dies ist ein laengerer Absatz der in einem schmalen Rahmen ueber viele Zeilen umbrochen wird und dort auch nach dem Aendern bleiben soll";
        void Wait(Task task) { WaitUntil(() => task.IsCompleted); task.GetAwaiter().GetResult(); }

        _dialogs.Texts.Enqueue(paragraph);
        Wait(_vm.CreateFreeTextAsync(0, new PdfRect(72, 100, 272, 130), sized: true, width));
        var framed = Annotations().Single();
        Assert.True(framed.Bounds.Height > 5 * framed.FontSize, $"Hoehe {framed.Bounds.Height}"); // Platz fuer den Umbruch
        _dialogs.Texts.Enqueue(paragraph + " und noch etwas mehr Text");
        Wait(_vm.EditAnnotationTextAsync(0, framed));
        var edited = Annotations().Single();
        Assert.Equal(framed.Bounds.Width, edited.Bounds.Width, 0.5);
        Assert.True(edited.Bounds.Height >= framed.Bounds.Height);
        // Der ganze Text ist im Rahmen zu sehen: bis zur letzten Zeile, aber nicht darueber hinaus
        var last = LastInkRow(edited.Bounds);
        Assert.InRange(last, edited.Bounds.Y0 + edited.Bounds.Height * 0.5, edited.Bounds.Y1 - 1);
        Wait(_session.Undo());
        Wait(_session.Undo());

        // Nur geklickt: Der Rahmen waechst mit dem Text, aber nicht ueber den Rand
        _dialogs.Texts.Enqueue("kurz");
        Wait(_vm.CreateFreeTextAsync(0, new PdfRect(72, 100, 72, 100), sized: false, width));
        var small = Annotations().Single();
        _dialogs.Texts.Enqueue("ein etwas laengerer Text");
        Wait(_vm.EditAnnotationTextAsync(0, small));
        var grown = Annotations().Single();
        Assert.True(grown.Bounds.Width > small.Bounds.Width + 20);
        _dialogs.Texts.Enqueue(paragraph);
        Wait(_vm.EditAnnotationTextAsync(0, grown));
        var capped = Annotations().Single();
        Assert.True(capped.Bounds.X1 <= width + 0.5, $"{capped.Bounds.X1} > {width}");
        Assert.True(capped.Bounds.Height > grown.Bounds.Height);
    }
}
