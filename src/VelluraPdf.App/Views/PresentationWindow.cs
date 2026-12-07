using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Views;

/// <summary>
/// Präsentationsmodus: eine Seite bildschirmfüllend auf Schwarz, blättern mit Pfeiltasten, Leertaste oder Klick,
/// Esc beendet. Die Seiten kommen aus dem Render-Cache des Dokuments (in Bildschirmauflösung angefordert).
/// </summary>
public sealed class PresentationWindow : Window
{
    private readonly RenderService<Bitmap> _renderer;
    private readonly IReadOnlyList<PageInfo> _pages;
    private readonly Slide _slide;
    private readonly Border _badge;
    private readonly TextBlock _badgeText;
    private readonly DispatcherTimer _hideTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _started;

    public PresentationWindow(RenderService<Bitmap> renderer, IReadOnlyList<PageInfo> pages, int startPage)
    {
        _renderer = renderer;
        _pages = pages;
        Page = Math.Clamp(startPage, 0, Math.Max(0, pages.Count - 1));
        Title = Strings.Present_Title;
        Background = Brushes.Black;
        WindowState = WindowState.FullScreen;
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        Focusable = true;

        _slide = new Slide(this);
        _badgeText = new TextBlock { Foreground = Brushes.White, FontSize = 14 };
        _badge = new Border
        {
            Child = _badgeText,
            Background = new SolidColorBrush(Color.FromArgb(170, 30, 30, 34)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 6),
            Margin = new Thickness(0, 0, 0, 28),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
        };
        Content = new Grid { Children = { _slide, _badge } };

        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            _badge.IsVisible = false;
            Cursor = new Cursor(StandardCursorType.None);
        };
        _renderer.Rendered += OnRendered;
        Opened += (_, _) => { Focus(); ShowBadge(); };
    }

    /// <summary>Aktuell gezeigte Seite (0-basiert).</summary>
    public int Page { get; private set; }

    /// <summary>Text der Einblendung unten (Seitenzahl, beim Start mit Hinweis auf Esc).</summary>
    public string BadgeText => _badgeText.Text ?? "";

    public void Next() => Show(Page + 1);
    public void Previous() => Show(Page - 1);

    public void Show(int page)
    {
        page = Math.Clamp(page, 0, _pages.Count - 1);
        if (page == Page) return;
        Page = page;
        _started = true;
        _slide.InvalidateVisual();
        ShowBadge();
    }

    private void ShowBadge()
    {
        _badgeText.Text = _started ? $"{Page + 1} / {_pages.Count}" : string.Format(Strings.Present_BadgeHint, Page + 1, _pages.Count);
        _badge.IsVisible = true;
        Cursor = Cursor.Default;
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void OnRendered(RenderChannel channel, int page, int revision)
    {
        if (channel == RenderChannel.View && Math.Abs(page - Page) <= 1) _slide.InvalidateVisual();
    }

    protected override void OnClosed(EventArgs e)
    {
        _renderer.Rendered -= OnRendered;
        _hideTimer.Stop();
        base.OnClosed(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Right or Key.Down or Key.PageDown or Key.Space or Key.Enter or Key.N: Next(); break;
            case Key.Left or Key.Up or Key.PageUp or Key.Back or Key.P: Previous(); break;
            case Key.Home: Show(0); break;
            case Key.End: Show(_pages.Count - 1); break;
            case Key.Escape or Key.F5: Close(); break;
            default: return;
        }
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsLeftButtonPressed) Next();
        else if (props.IsRightButtonPressed) Previous();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        // Mauszeiger nach kurzer Ruhe ausblenden, bei Bewegung wieder zeigen
        if (Cursor != Cursor.Default) Cursor = Cursor.Default;
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Delta.Y < 0) Next();
        else if (e.Delta.Y > 0) Previous();
        e.Handled = true;
    }

    /// <summary>Zeichnet die aktuelle Seite eingepasst und zentriert; fordert die Nachbarseiten vorab an.</summary>
    private sealed class Slide(PresentationWindow owner) : Control
    {
        public override void Render(DrawingContext ctx)
        {
            var pages = owner._pages;
            if (pages.Count == 0) return;
            int page = owner.Page;
            var target = Fit(pages[page], Bounds.Size);
            double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            double scale = target.Width / pages[page].Width * scaling; // Pixel je Punkt

            owner._renderer.SetVisible(RenderChannel.View, new[] { page, page + 1, page - 1 }.Where(p => p >= 0 && p < pages.Count));
            var image = owner._renderer.GetCached(page, scale) ?? owner._renderer.Request(page, scale, RenderChannel.View) ?? owner._renderer.GetBestAvailable(page);
            ctx.DrawRectangle(Brushes.White, null, target);
            if (image is not null)
            {
                using var _ = ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality });
                ctx.DrawImage(image, new Rect(0, 0, image.PixelSize.Width, image.PixelSize.Height), target);
            }
            foreach (int n in new[] { page + 1, page - 1 })
                if (n >= 0 && n < pages.Count)
                    owner._renderer.Request(n, Fit(pages[n], Bounds.Size).Width / pages[n].Width * scaling, RenderChannel.View);
        }

        private static Rect Fit(PageInfo p, Size area)
        {
            double s = Math.Min(area.Width / p.Width, area.Height / p.Height);
            double w = p.Width * s, h = p.Height * s;
            return new Rect(Math.Round((area.Width - w) / 2), Math.Round((area.Height - h) / 2), Math.Round(w), Math.Round(h));
        }
    }
}
