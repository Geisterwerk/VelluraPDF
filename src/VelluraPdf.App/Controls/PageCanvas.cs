using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Controls;

/// <summary>
/// Zeichnet die Seiten des Dokuments untereinander. Es gibt keine Steuerelemente pro Seite: gezeichnet wird nur,
/// was im sichtbaren Bereich liegt – auch Dokumente mit Tausenden Seiten bleiben flüssig.
/// </summary>
public sealed class PageCanvas : Control
{
    public const double Gap = 18;
    public const double PtToDip = 96.0 / 72.0; // 100 % = physische Größe

    private static readonly BoxShadows PageShadow = new(new BoxShadow { OffsetY = 2, Blur = 10, Color = Color.FromArgb(46, 0, 0, 0) });
    private static readonly IBrush HitBrush = new SolidColorBrush(Color.FromArgb(90, 255, 196, 0));
    private static readonly IBrush ActiveHitBrush = new SolidColorBrush(Color.FromArgb(150, 255, 128, 0));
    private static readonly IBrush LoadingBrush = new SolidColorBrush(Color.FromRgb(244, 244, 246));

    private IReadOnlyList<PageInfo> _pages = [];
    private double[] _tops = [];
    private double _zoom = 1;
    private double _maxPageWidth;
    private double _contentHeight;
    private double _viewportWidth;

    public RenderService<Bitmap>? Renderer { get; set; }
    public Rect VisibleRect { get; set; }
    public double RenderScaling { get; set; } = 1;
    public IReadOnlyDictionary<int, IReadOnlyList<PdfRect>> Hits { get; set; } = new Dictionary<int, IReadOnlyList<PdfRect>>();
    public (int Page, int Index)? ActiveHit { get; set; }
    /// <summary>Entstehende bzw. verschobene Anmerkung (Anzeige-Koordinaten der Seite).</summary>
    public (int Page, Annotation Shape)? Preview { get; set; }
    /// <summary>Rahmen der ausgewählten Anmerkung.</summary>
    public (int Page, PdfRect Bounds)? Selection { get; set; }
    public IBrush SelectionBrush { get; set; } = Brushes.MediumSlateBlue;

    public IReadOnlyList<PageInfo> Pages => _pages;
    public double Zoom => _zoom;
    public double Scale => _zoom * PtToDip;
    public double ContentWidth => Math.Max(_maxPageWidth + 2 * Gap, _viewportWidth);

    public void SetPages(IReadOnlyList<PageInfo> pages) { _pages = pages; Relayout(); }
    public void SetZoom(double zoom) { _zoom = zoom; Relayout(); }

    public double ViewportWidth
    {
        get => _viewportWidth;
        set { if (Math.Abs(_viewportWidth - value) > 0.5) { _viewportWidth = value; InvalidateMeasure(); } }
    }

    private void Relayout()
    {
        double s = Scale, y = Gap, maxW = 0;
        _tops = new double[_pages.Count];
        for (int i = 0; i < _pages.Count; i++)
        {
            _tops[i] = y;
            y += _pages[i].Height * s + Gap;
            maxW = Math.Max(maxW, _pages[i].Width * s);
        }
        _maxPageWidth = maxW;
        _contentHeight = _pages.Count == 0 ? 0 : y;
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(_pages.Count == 0 ? 0 : ContentWidth, _contentHeight);

    public Rect PageRect(int i)
    {
        if (i < 0 || i >= _pages.Count) return default;
        double w = _pages[i].Width * Scale, h = _pages[i].Height * Scale;
        return new Rect(Math.Round((ContentWidth - w) / 2), _tops[i], w, h);
    }

    public int PageAtY(double y)
    {
        if (_tops.Length == 0) return 0;
        int idx = Array.BinarySearch(_tops, y);
        if (idx < 0) idx = ~idx - 1;
        return Math.Clamp(idx, 0, _tops.Length - 1);
    }

    public (int First, int Last) VisibleRange(int margin = 0)
    {
        if (_pages.Count == 0) return (0, -1);
        int first = PageAtY(VisibleRect.Top), last = PageAtY(VisibleRect.Bottom);
        return (Math.Max(0, first - margin), Math.Min(_pages.Count - 1, last + margin));
    }

    public override void Render(DrawingContext ctx)
    {
        if (_pages.Count == 0 || Renderer is null) return;
        double renderScale = Scale * RenderScaling;
        var (first, last) = VisibleRange();
        using var _ = ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality });
        for (int i = first; i <= last; i++)
        {
            var r = PageRect(i);
            var image = Renderer.GetCached(i, renderScale) ?? Renderer.Request(i, renderScale, RenderChannel.View) ?? Renderer.GetBestAvailable(i);
            ctx.DrawRectangle(image is null ? LoadingBrush : Brushes.White, null, new RoundedRect(r, 2), PageShadow);
            if (image is not null)
                ctx.DrawImage(image, new Rect(0, 0, image.PixelSize.Width, image.PixelSize.Height), r);

            if (Hits.TryGetValue(i, out var hits))
            {
                double s = Scale;
                for (int k = 0; k < hits.Count; k++)
                {
                    var h = hits[k];
                    var hr = new Rect(r.X + h.X0 * s - 1, r.Y + h.Y0 * s - 1, h.Width * s + 2, h.Height * s + 2);
                    ctx.DrawRectangle(ActiveHit == (i, k) ? ActiveHitBrush : HitBrush, null, new RoundedRect(hr, 2));
                }
            }

            if (Preview is { } pv && pv.Page == i) DrawShape(ctx, r, pv.Shape);
            if (Selection is { } sel && sel.Page == i)
            {
                double s = Scale;
                var b = sel.Bounds;
                var box = new Rect(r.X + b.X0 * s, r.Y + b.Y0 * s, Math.Max(b.Width * s, 1), Math.Max(b.Height * s, 1)).Inflate(4);
                ctx.DrawRectangle(null, new Pen(SelectionBrush, 1.5, new DashStyle([4, 3], 0)), new RoundedRect(box, 3));
            }
        }
    }

    /// <summary>Vektor-Vorschau einer Anmerkung, solange sie gezeichnet oder verschoben wird.</summary>
    private void DrawShape(DrawingContext ctx, Rect page, Annotation a)
    {
        double s = Scale;
        Point P(double x, double y) => new(page.X + x * s, page.Y + y * s);
        Rect R(PdfRect q) => new(P(q.X0, q.Y0), P(q.X1, q.Y1));
        var color = Color.FromRgb(a.Color.R, a.Color.G, a.Color.B);
        var pen = new Pen(new SolidColorBrush(color), Math.Max(1, a.LineWidth * s), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        switch (a.Kind)
        {
            case AnnotationKind.Highlight:
                var fill = new SolidColorBrush(color, 0.4);
                foreach (var q in a.Quads ?? []) ctx.DrawRectangle(fill, null, R(q));
                break;
            case AnnotationKind.Underline or AnnotationKind.StrikeOut:
                var thin = new Pen(new SolidColorBrush(color), Math.Max(1, s));
                foreach (var q in a.Quads ?? [])
                {
                    double y = a.Kind == AnnotationKind.Underline ? q.Y1 : (q.Y0 + q.Y1) / 2;
                    ctx.DrawLine(thin, P(q.X0, y), P(q.X1, y));
                }
                break;
            case AnnotationKind.Rectangle:
                ctx.DrawRectangle(null, pen, R(a.Bounds));
                break;
            case AnnotationKind.Ellipse:
                var e = R(a.Bounds);
                ctx.DrawEllipse(null, pen, e.Center, e.Width / 2, e.Height / 2);
                break;
            case AnnotationKind.Ink:
                foreach (var stroke in a.Strokes ?? [])
                {
                    if (stroke.Count == 0) continue;
                    var geo = new StreamGeometry();
                    using (var g = geo.Open())
                    {
                        g.BeginFigure(P(stroke[0].X, stroke[0].Y), false);
                        foreach (var p in stroke.Skip(1)) g.LineTo(P(p.X, p.Y));
                        g.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                }
                break;
            default:
                ctx.DrawRectangle(new SolidColorBrush(color, 0.08), new Pen(new SolidColorBrush(color), 1, new DashStyle([4, 3], 0)), R(a.Bounds));
                break;
        }
    }
}
