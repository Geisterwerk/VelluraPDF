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
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Links mit der Maus folgen: Sprünge im Dokument, Web-Adressen, gesperrte Adressen (Headless).</summary>
public sealed class LinkUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly Action<string> _openUrl = MainViewModel.Updates.OpenUrl;
    private readonly List<string> _opened = [];

    public LinkUiTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = new FakeDialogs();
        MainViewModel.Updates.OpenUrl = _opened.Add;
    }

    public void Dispose()
    {
        MainViewModel.Updates.OpenUrl = _openUrl;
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

    private PageCanvas Canvas => _window.GetVisualDescendants().OfType<PageCanvas>().Single();

    private void Open()
    {
        _ = _vm.OpenFileAsync(TestPdf.CreateLinks(_tmp.File("links.pdf")));
        WaitUntil(() => _vm.HasDocument);
        _vm.SetZoomPercentCommand.Execute("100");
        ToFirstPage();
        WaitUntil(() => _vm.LinksOf(0).Count == 5);
    }

    private void ToFirstPage()
    {
        _vm.FirstPageCommand.Execute(null);
        Pump(150);
        Assert.Equal(0, _vm.CurrentPage);
    }

    private Point At((double X, double Y) p)
    {
        var r = Canvas.PageRect(0);
        return Canvas.TranslatePoint(new Point(r.X + p.X * Canvas.Scale, r.Y + p.Y * Canvas.Scale), _window)!.Value;
    }

    private void Click((double X, double Y) p)
    {
        var pt = At(p);
        _window.MouseMove(pt);
        _window.MouseDown(pt, MouseButton.Left);
        _window.MouseUp(pt, MouseButton.Left);
        Pump(150);
    }

    [AvaloniaFact]
    public void Click_on_internal_link_jumps_to_target_page()
    {
        Open();
        Click(TestPdf.LinkLayout.ToPage3);
        Assert.Equal(2, _vm.CurrentPage);
        // Zielposition (200 pt unter der Seitenoberkante) steht oben in der Ansicht.
        var (page, top) = _vm.Viewport!.CurrentPosition;
        Assert.Equal(2, page);
        Assert.InRange(top, 195, 205);

        ToFirstPage();
        Click(TestPdf.LinkLayout.ToPage2);
        Assert.Equal(1, _vm.CurrentPage);
        Assert.Empty(_opened);
    }

    private void AltKey(Key key)
    {
        _window.KeyPress(key, RawInputModifiers.Alt, PhysicalKey.None, null);
        Pump(150);
    }

    private (int Page, double Top) Position => _vm.Viewport!.CurrentPosition;

    [AvaloniaFact]
    public void Back_and_forward_return_to_the_spot_before_and_after_a_jump()
    {
        Open();
        Assert.False(_vm.HasHistory);
        var back = _window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "BackButton");
        Assert.False(back.IsVisible);

        Click(TestPdf.LinkLayout.ToPage3);
        Assert.Equal(2, _vm.CurrentPage);
        Assert.True(_vm.CanGoBack);
        Assert.True(back.IsVisible);

        AltKey(Key.Left); // zurück
        Assert.Equal(0, Position.Page);
        Assert.InRange(Position.Top, 0, 2);
        Assert.True(_vm.CanGoForward);

        AltKey(Key.Right); // wieder vor
        Assert.Equal(2, Position.Page);
        Assert.InRange(Position.Top, 195, 205);
        Assert.False(_vm.CanGoForward);

        // Maustaste „Zurück“ wirkt ebenso.
        var pt = Canvas.TranslatePoint(new Point(Canvas.Bounds.Width / 2, Canvas.VisibleRect.Y + 300), _window)!.Value;
        _window.MouseDown(pt, MouseButton.XButton1);
        _window.MouseUp(pt, MouseButton.XButton1);
        Pump(150);
        Assert.Equal(0, Position.Page);

        // Ein neuer Sprung verwirft den Vor-Verlauf; Zurück führt zur Stelle direkt davor.
        Click(TestPdf.LinkLayout.ToPage2);
        Assert.Equal(1, _vm.CurrentPage);
        Assert.False(_vm.CanGoForward);
        _vm.LastPageCommand.Execute(null);
        Pump(150);
        Assert.Equal(2, _vm.CurrentPage);
        AltKey(Key.Left);
        Assert.Equal(1, _vm.CurrentPage);
        AltKey(Key.Left);
        Assert.Equal(0, _vm.CurrentPage);
    }

    [AvaloniaFact]
    public void Rebuilding_pages_clears_the_history()
    {
        Open();
        Click(TestPdf.LinkLayout.ToPage3);
        Assert.True(_vm.CanGoBack);
        _vm.RotateRightCommand.Execute(null);
        WaitUntil(() => !_vm.HasHistory);
        Assert.False(_vm.GoBackCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public void Web_addresses_open_in_browser_but_other_schemes_and_actions_do_not()
    {
        Open();
        Click(TestPdf.LinkLayout.Web);
        Click(TestPdf.LinkLayout.TextUrl);
        Assert.Equal(["https://example.org/a", "http://www.example.com"], _opened);

        Click(TestPdf.LinkLayout.Script);
        Assert.Contains("javascript:alert(1)", _vm.StatusText);
        Click(TestPdf.LinkLayout.Launch);
        Assert.Equal(2, _opened.Count);
        Assert.Equal(0, _vm.CurrentPage);
    }

    [AvaloniaFact]
    public void Hovering_a_link_shows_its_target_and_dragging_selects_text_instead()
    {
        Open();
        _window.MouseMove(At(TestPdf.LinkLayout.Web));
        Pump(50);
        Assert.Equal("https://example.org/a", ToolTip.GetTip(Canvas));
        var linkCursor = Canvas.Cursor;
        _window.MouseMove(At((90, 842 - 446))); // „Mehr unter“: Text ohne Link → Textcursor
        Pump(50);
        Assert.Null(ToolTip.GetTip(Canvas));
        Assert.NotSame(linkCursor, Canvas.Cursor);
        Assert.NotSame(Cursor.Default, linkCursor);

        _window.MouseMove(At(TestPdf.LinkLayout.ToPage3));
        Pump(50);
        Assert.Equal(MainViewModel.LinkTip(_vm.LinksOf(0)[0]), ToolTip.GetTip(Canvas));

        _window.MouseMove(At((400, 700)));
        Pump(50);
        Assert.Null(ToolTip.GetTip(Canvas));

        // Über den Text des Web-Links ziehen: markiert Text, öffnet nichts.
        var from = At((74, 842 - 660));
        var to = At((250, 842 - 660));
        _window.MouseMove(from);
        _window.MouseDown(from, MouseButton.Left);
        _window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        _window.MouseUp(to, MouseButton.Left);
        WaitUntil(() => _vm.HasTextSelection);
        Assert.Empty(_opened);
    }
}

/// <summary>Welche Adressen aus einem PDF heraus geöffnet werden dürfen.</summary>
public sealed class LinkSafetyTests
{
    [Theory]
    [InlineData("https://example.org/x?y=1", true)]
    [InlineData("http://www.example.com", true)]
    [InlineData("mailto:info@example.org", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("\\\\server\\share\\x.exe", false)]
    [InlineData("ms-settings:privacy", false)]
    [InlineData("https://", false)]
    [InlineData("seite2.html", false)]
    public void Only_web_and_mail_addresses_count_as_safe(string uri, bool safe) =>
        Assert.Equal(safe, MainViewModel.IsSafeUri(uri));
}
