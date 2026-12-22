using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Lesezeichen in der Seitenleiste anlegen und bearbeiten (Headless, echte Klicks und Tasten).</summary>
public sealed class BookmarkUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public BookmarkUiTests()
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

    private static void Run(Task task)
    {
        var end = DateTime.UtcNow.AddSeconds(15);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            Pump(10);
        }
        task.GetAwaiter().GetResult();
        Pump(50);
    }

    private string Open(bool outline = true, string? password = null)
    {
        var path = TestPdf.Create(_tmp.File("buch.pdf"), pages: 5, outline: outline, password: password);
        if (password is not null) _dialogs.Passwords.Enqueue(password);
        _ = _vm.OpenFileAsync(path);
        WaitUntil(() => _vm.HasDocument);
        _vm.SetZoomPercentCommand.Execute("100");
        Pump(300);
        return path;
    }

    /// <summary>Kurzform zum Vergleichen: „Titel@Seite“, Unterpunkte in Klammern.</summary>
    private static string Shape(IEnumerable<OutlineItem> items) =>
        string.Join(", ", items.Select(i => $"{i.Title}@{i.PageIndex}" + (i.Children.Count > 0 ? $"({Shape(i.Children)})" : "")));

    private TreeView Tree => _window.FindControl<TreeView>("OutlineTree")!;
    private Button ButtonNamed(string name) => _window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

    private void Click(Control control)
    {
        var p = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), _window)!.Value;
        _window.MouseMove(p);
        _window.MouseDown(p, MouseButton.Left);
        _window.MouseUp(p, MouseButton.Left);
        Pump(100);
    }

    private TreeViewItem Item(string title) =>
        Tree.GetVisualDescendants().OfType<TreeViewItem>().Single(i => i.DataContext is OutlineNode n && n.Title == title);

    private void Key(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        _window.KeyPress(key, modifiers, PhysicalKey.None, null);
        _window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Pump(100);
    }

    [AvaloniaFact]
    public void Bookmark_actions_appear_only_for_a_selected_bookmark_and_do_not_move_the_tree()
    {
        Open();
        var actions = _window.FindControl<StackPanel>("BookmarkActions")!;
        Assert.False(actions.IsVisible);
        Assert.True(ButtonNamed("AddBookmarkButton").IsEffectivelyVisible);
        double top = Item("Kapitel 2").TranslatePoint(default, _window)!.Value.Y;

        Click(Item("Kapitel 2"));
        Assert.True(actions.IsVisible);
        Assert.Equal(top, Item("Kapitel 2").TranslatePoint(default, _window)!.Value.Y);

        _vm.SelectedOutline = null;
        Pump(50);
        Assert.False(actions.IsVisible);
    }

    [AvaloniaFact]
    public void Adding_renaming_moving_and_deleting_bookmarks_is_saved_into_the_pdf()
    {
        var path = Open();
        Assert.Equal(1, _vm.SidebarTab);                                   // Dokument mit Gliederung: Tab „Inhalt“
        Assert.Equal("Kapitel 1@0(Abschnitt@1), Kapitel 2@2", Shape(_vm.Outline.Select(n => n.ToItem())));

        // Stelle auf Seite 4 ansehen, Strg+B: Lesezeichen in Dokumentreihenfolge oben einsortiert
        _vm.Viewport!.GoToPosition(3, 200);
        Pump(100);
        _dialogs.Texts.Enqueue("Anhang\nTabellen");                          // Zeilenumbruch wird zum Leerzeichen
        Key(Avalonia.Input.Key.B, RawInputModifiers.Control);
        WaitUntil(() => _session.Outline.Count == 3);
        Assert.Equal("Kapitel 1@0(Abschnitt@1), Kapitel 2@2, Anhang Tabellen@3", Shape(_session.Outline));
        Assert.Equal(200, _session.Outline[2].Top!.Value, 0);
        Assert.Equal("Lesezeichen hinzufügen", _session.History.UndoLabel);
        Assert.True(_vm.IsDirty);
        Assert.Equal("Anhang Tabellen", _vm.SelectedOutline?.Title);       // neues Lesezeichen ist ausgewählt
        Assert.Contains("hinzugefügt", _vm.StatusText);

        // Klick auf „Kapitel 1“ springt hin, Klick auf das neue zurück an seine Stelle
        Pump(200);
        Click(Item("Kapitel 1"));
        Assert.Equal(0, _vm.CurrentPage);
        Click(Item("Anhang Tabellen"));
        Assert.Equal(3, _vm.CurrentPage);
        Assert.Equal(200, _vm.Viewport.CurrentPosition.Top, 0.5);           // Merken und Anspringen passen zusammen

        // Umbenennen per F2 im Baum (Fokus liegt nach dem Klick auf dem Lesezeichen)
        _dialogs.Texts.Enqueue("Anhang");
        Key(Avalonia.Input.Key.F2);
        WaitUntil(() => _session.Outline[2].Title == "Anhang");
        Assert.Equal("Lesezeichen umbenennen", _session.History.UndoLabel);

        // Nach oben, einrücken (unter „Kapitel 1“), wieder ausrücken – per Knopf
        Click(ButtonNamed("BookmarkUpButton"));
        WaitUntil(() => Shape(_session.Outline) == "Kapitel 1@0(Abschnitt@1), Anhang@3, Kapitel 2@2");
        Pump(100);
        Assert.Equal("Anhang", _vm.SelectedOutline?.Title);                 // Auswahl bleibt beim Verschieben
        Assert.Equal("Anhang", (Tree.SelectedItem as OutlineNode)?.Title);
        Click(ButtonNamed("IndentBookmarkButton"));
        WaitUntil(() => Shape(_session.Outline) == "Kapitel 1@0(Abschnitt@1, Anhang@3), Kapitel 2@2");
        Assert.True(_vm.Outline[0].IsExpanded);                             // Ziel-Zweig klappt auf
        Click(ButtonNamed("OutdentBookmarkButton"));
        WaitUntil(() => Shape(_session.Outline) == "Kapitel 1@0(Abschnitt@1), Anhang@3, Kapitel 2@2");

        // Löschen per Entf, Rückgängig holt es samt aufgeklappten Zweigen zurück
        Click(Item("Anhang"));
        Key(Avalonia.Input.Key.Delete);
        WaitUntil(() => _session.Outline.Count == 2);
        Assert.Equal("Kapitel 2", _vm.SelectedOutline?.Title);              // Auswahl rückt nach
        Run(_vm.UndoCommand.ExecuteAsync(null));
        Assert.Equal("Kapitel 1@0(Abschnitt@1), Anhang@3, Kapitel 2@2", Shape(_vm.Outline.Select(n => n.ToItem())));
        Assert.True(_vm.Outline[0].IsExpanded);

        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
        {
            Pump(300);
            _window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "40-lesezeichen.png"), new PngBitmapEncoderOptions());
        }

        // Speichern: normale Gliederung in der Datei, beim nächsten Öffnen wieder da
        Run(_vm.SaveCommand.ExecuteAsync(null));
        Assert.False(_vm.IsDirty);
        using var reopened = new PdfiumEngine().Open(path).Document;
        Assert.Equal("Kapitel 1@0(Abschnitt@1), Anhang@3, Kapitel 2@2", Shape(reopened.GetOutline()));
    }

    [AvaloniaFact]
    public void Document_without_outline_shows_the_hint_and_target_can_be_moved()
    {
        Open(outline: false);
        Assert.False(_vm.HasOutline);
        Assert.Contains("Strg+B", _window.FindControl<TextBlock>("OutlineHintText")!.Text);
        _vm.SidebarTab = 1;
        Pump(100);

        _dialogs.Texts.Enqueue("Start");
        Click(ButtonNamed("AddBookmarkButton"));
        WaitUntil(() => _session.Outline.Count == 1);
        Assert.Equal("Start@0", Shape(_session.Outline));
        Assert.True(_vm.HasOutline);

        // Ziel auf die jetzt sichtbare Stelle setzen
        _vm.Viewport!.GoToPosition(2, 120);
        Pump(100);
        Run(_vm.SetBookmarkTargetCommand.ExecuteAsync(null));
        Assert.Equal("Start@2", Shape(_session.Outline));
        Assert.Equal(120, _session.Outline[0].Top!.Value, 0);
        Assert.Equal("3", _vm.Outline[0].PageLabel);

        // Abbrechen im Namensdialog legt nichts an
        _dialogs.Texts.Enqueue(null);
        Run(_vm.AddBookmarkCommand.ExecuteAsync(null));
        Assert.Single(_session.Outline);

        // Seite davor löschen: Lesezeichen wandert mit
        Run(_session.Execute(new DeletePagesCommand([0])));
        WaitUntil(() => _vm.Outline[0].PageIndex == 1);
        Assert.Equal("2", _vm.Outline[0].PageLabel);
    }

    [AvaloniaFact]
    public void Encrypted_documents_show_bookmarks_read_only()
    {
        Open(password: "pw");
        _vm.SidebarTab = 1;
        Pump(100);
        Assert.False(_vm.CanEditBookmarks);
        Assert.False(_window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AddBookmarkButton").IsEffectivelyVisible);
        Assert.Contains("verschlüsselten", _vm.OutlineHint);
        _dialogs.Texts.Enqueue("X");
        Key(Avalonia.Input.Key.B, RawInputModifiers.Control);
        Assert.Empty(_session.Outline);
        Assert.Single(_dialogs.Texts);                                      // gar nicht erst gefragt
    }
}
