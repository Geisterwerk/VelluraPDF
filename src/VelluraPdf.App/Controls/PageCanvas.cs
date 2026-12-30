using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using VelluraPdf.App.ViewModels;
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

    private static readonly BoxShadows PageShadow = new(
        new BoxShadow { OffsetY = 1, Blur = 3, Color = Color.FromArgb(36, 0, 0, 0) },
        [new BoxShadow { OffsetY = 6, Blur = 22, Color = Color.FromArgb(28, 0, 0, 0) }]);
    private static readonly IBrush HitBrush = new SolidColorBrush(Color.FromArgb(90, 255, 196, 0));
    private static readonly IBrush ActiveHitBrush = new SolidColorBrush(Color.FromArgb(150, 255, 128, 0));
    private static readonly IBrush LoadingBrush = new SolidColorBrush(Color.FromRgb(244, 244, 246));

    private IReadOnlyList<PageInfo> _pages = [];
    private double[] _tops = [];
    private double[] _rowTops = [];
    private int[] _rowStarts = [];
    private PageLayout _layout = PageLayout.Single;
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
    /// <summary>Gerade abgeschlossene Form: wird gezeichnet, bis ein Seitenbild einer neueren Revision vorliegt.</summary>
    public (int Page, Annotation Shape, int Revision)? Pending { get; set; }
    /// <summary>Rahmen der ausgewählten Anmerkung.</summary>
    public (int Page, PdfRect Bounds)? Selection { get; set; }
    public IBrush SelectionBrush { get; set; } = Brushes.Teal;
    /// <summary>Ausgewählter Text (Zeilenrechtecke, Anzeige-Koordinaten).</summary>
    public (int Page, IReadOnlyList<PdfRect> Rects)? TextSelection { get; set; }
    public IBrush TextSelectionBrush { get; set; } = new SolidColorBrush(Color.FromArgb(90, 0, 125, 125));
    /// <summary>Zum Schwärzen vorgemerkte Bereiche je Seite.</summary>
    public IReadOnlyDictionary<int, List<PdfRect>>? Redactions { get; set; }
    /// <summary>Links je Seite als Rahmen zeigen (Link-Werkzeug); null = keine.</summary>
    public Func<int, IReadOnlyList<PdfLink>>? LinkFrames { get; set; }
    /// <summary>Formularfelder je Seite als Rahmen zeigen (Formularfeld-Werkzeug); null = keine.</summary>
    public Func<int, IReadOnlyList<PdfRect>>? FieldFrames { get; set; }
    private static readonly IBrush FieldFill = new SolidColorBrush(Color.FromArgb(36, 230, 126, 34));
    private static readonly IPen FieldPen = new Pen(new SolidColorBrush(Color.FromRgb(230, 126, 34)), 1.2, new DashStyle([4, 3], 0));
    private static readonly IBrush LinkFill = new SolidColorBrush(Color.FromArgb(40, 10, 132, 255));
    private static readonly IPen LinkPen = new Pen(new SolidColorBrush(Color.FromRgb(10, 132, 255)), 1.2, new DashStyle([4, 3], 0));
    private static readonly IBrush RedactionFill = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0));
    private static readonly IPen RedactionPen = new Pen(new SolidColorBrush(Color.FromRgb(229, 57, 53)), 1.5);

    public IReadOnlyList<PageInfo> Pages => _pages;
    public double Zoom => _zoom;
    public double Scale => _zoom * PtToDip;
    public double ContentWidth
    {
        get
        {
            double needed = _leftSpace + _maxPageWidth + 2 * Gap;
            // Eingepasste Breite: Rundungsreste (1005,0000001 bei 1005) dürfen keine waagerechte Bildlaufleiste erzeugen
            return needed <= _viewportWidth + 0.5 ? _viewportWidth : needed;
        }
    }

    private double _bottomSpace, _leftSpace;

    /// <summary>Freiraum links für die schwebende Werkzeugleiste: Seiten werden rechts davon angeordnet und zentriert,
    /// damit die Leiste sie nicht verdeckt (solange nicht waagerecht gescrollt wird).</summary>
    public double LeftSpace
    {
        get => _leftSpace;
        set { if (Math.Abs(_leftSpace - value) > 0.5) { _leftSpace = Math.Max(0, value); InvalidateMeasure(); InvalidateVisual(); } }
    }

    /// <summary>Zusätzlicher Freiraum unter der letzten Seite, damit sich ihr unterer Rand unter der
    /// schwebenden Navigationsleiste hervorscrollen lässt.</summary>
    public double BottomSpace
    {
        get => _bottomSpace;
        set { if (Math.Abs(_bottomSpace - value) > 0.5) { _bottomSpace = Math.Max(0, value); InvalidateMeasure(); } }
    }

    public void SetPages(IReadOnlyList<PageInfo> pages) { _pages = pages; Relayout(); }
    public void SetZoom(double zoom) { _zoom = zoom; Relayout(); }
    public PageLayout Layout => _layout;
    public void SetLayout(PageLayout layout) { _layout = layout; Relayout(); }

    public double ViewportWidth
    {
        get => _viewportWidth;
        set { if (Math.Abs(_viewportWidth - value) > 0.5) { _viewportWidth = value; InvalidateMeasure(); } }
    }

    /// <summary>Zeilen anlegen: je Zeile eine Seite bzw. eine Doppelseite; Seiten einer Zeile teilen die Oberkante.</summary>
    private void Relayout()
    {
        double s = Scale, y = Gap, maxW = 0;
        int n = _pages.Count;
        _tops = new double[n];
        var rowTops = new List<double>();
        var rowStarts = new List<int>();
        for (int i = 0; i < n;)
        {
            int count = Spreads.RowCount(i, n, _layout);
            double h = 0;
            for (int k = i; k < i + count; k++)
            {
                _tops[k] = y;
                h = Math.Max(h, _pages[k].Height * s);
                maxW = Math.Max(maxW, _pages[k].Width * s);
            }
            rowTops.Add(y);
            rowStarts.Add(i);
            y += h + Gap;
            i += count;
        }
        _rowTops = [.. rowTops];
        _rowStarts = [.. rowStarts];
        // Doppelseiten: zwei Seitenbreiten plus Fuge, auch wenn eine Zeile nur eine Seite hat (Titelseite, letzte Seite)
        _maxPageWidth = Spreads.IsTwoPage(_layout) && n > 0 ? 2 * maxW + Gap : maxW;
        _contentHeight = n == 0 ? 0 : y;
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        _pages.Count == 0 ? default : new(ContentWidth, _contentHeight + _bottomSpace);

    public Rect PageRect(int i)
    {
        if (i < 0 || i >= _pages.Count) return default;
        double w = _pages[i].Width * Scale, h = _pages[i].Height * Scale;
        // Seiten in der Fläche rechts vom Freiraum der Werkzeugleiste zentrieren
        if (!Spreads.IsTwoPage(_layout)) return new Rect(Math.Round(_leftSpace + (ContentWidth - _leftSpace - w) / 2), _tops[i], w, h);
        // Buchansicht: links an die Fuge rechtsbündig, rechts linksbündig
        double center = Math.Round(_leftSpace + (ContentWidth - _leftSpace) / 2);
        double x = Spreads.IsRight(i, _layout) ? center + Gap / 2 : center - Gap / 2 - w;
        return new Rect(Math.Round(x), _tops[i], w, h);
    }

    private int RowAtY(double y)
    {
        if (_rowTops.Length == 0) return 0;
        int idx = Array.BinarySearch(_rowTops, y);
        if (idx < 0) idx = ~idx - 1;
        return Math.Clamp(idx, 0, _rowTops.Length - 1);
    }

    /// <summary>Erste Seite der Zeile an der Höhe <paramref name="y"/>.</summary>
    public int PageAtY(double y) => _rowStarts.Length == 0 ? 0 : _rowStarts[RowAtY(y)];

    /// <summary>Seite unter dem Punkt (Canvas-Koordinaten); null neben den Seiten.</summary>
    public int? PageAt(Point p)
    {
        if (_pages.Count == 0) return null;
        int start = PageAtY(p.Y), count = Spreads.RowCount(start, _pages.Count, _layout);
        for (int i = start; i < start + count; i++)
            if (PageRect(i).Contains(p)) return i;
        return null;
    }

    /// <summary>Breite und Höhe (Punkte) der Zeile, in der die Seite steht – für „ganze Seite“ in der Buchansicht.</summary>
    public (double Width, double Height) RowSize(int page)
    {
        int start = Spreads.RowStart(Math.Clamp(page, 0, _pages.Count - 1), _layout), count = Spreads.RowCount(start, _pages.Count, _layout);
        double w = 0, h = 0;
        for (int i = start; i < start + count; i++) { w = Math.Max(w, _pages[i].Width); h = Math.Max(h, _pages[i].Height); }
        return (Spreads.IsTwoPage(_layout) ? 2 * w : w, h);
    }

    public (int First, int Last) VisibleRange(int margin = 0)
    {
        if (_pages.Count == 0) return (0, -1);
        int first = PageAtY(VisibleRect.Top);
        int lastStart = PageAtY(VisibleRect.Bottom);
        int last = lastStart + Spreads.RowCount(lastStart, _pages.Count, _layout) - 1;
        return (Math.Max(0, first - margin), Math.Min(_pages.Count - 1, last + margin));
    }

    private bool IsTiled(int page, double renderScale) => RenderService<Bitmap>.ShouldTile(_pages[page].Width, _pages[page].Height, renderScale);

    /// <summary>Sichtbare Kacheln einer Seite (Ziel-Ursprung in Canvas-Koordinaten).</summary>
    private void CollectTiles(int page, double renderScale, List<(TileId, Rect)> into)
    {
        var r = PageRect(page);
        var vis = r.Intersect(VisibleRect);
        if (vis.Width <= 0 || vis.Height <= 0) return;
        double rs = RenderScaling, t = RenderService<Bitmap>.TileSize;
        int maxX = (int)Math.Ceiling(_pages[page].Width * renderScale / t) - 1, maxY = (int)Math.Ceiling(_pages[page].Height * renderScale / t) - 1;
        int x0 = Math.Max(0, (int)((vis.X - r.X) * rs / t)), x1 = Math.Min(maxX, (int)((vis.Right - r.X) * rs / t));
        int y0 = Math.Max(0, (int)((vis.Y - r.Y) * rs / t)), y1 = Math.Min(maxY, (int)((vis.Bottom - r.Y) * rs / t));
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                into.Add((new TileId(page, x, y), new Rect(r.X + x * t / rs, r.Y + y * t / rs, t / rs, t / rs)));
    }

    /// <summary>Seite vorab anfordern: normal in voller Auflösung, gekachelt nur das Hintergrundbild.</summary>
    public void Prefetch(int page)
    {
        if (Renderer is null || page < 0 || page >= _pages.Count) return;
        double renderScale = Scale * RenderScaling;
        Renderer.Request(page, IsTiled(page, renderScale) ? RenderService<Bitmap>.BackgroundScale(_pages[page].Width, _pages[page].Height) : renderScale, RenderChannel.View);
    }

    /// <summary>Lage des Ursprungs dieser Fläche im Fenster in Bildschirmpixeln (Bildlauf kann Bruchteile ergeben).</summary>
    private Point DeviceOrigin() =>
        TopLevel.GetTopLevel(this) is { } top && this.TranslatePoint(default, top) is { } p ? p * RenderScaling : default;

    /// <summary>Punkt (DIP, lokal) so verschieben, dass er auf einer ganzen Bildschirmpixel-Grenze liegt.</summary>
    private Point SnapToDevicePixels(Point local, Point deviceOrigin)
    {
        double rs = RenderScaling;
        return new Point(
            (Math.Round(local.X * rs + deviceOrigin.X) - deviceOrigin.X) / rs,
            (Math.Round(local.Y * rs + deviceOrigin.Y) - deviceOrigin.Y) / rs);
    }

    public override void Render(DrawingContext ctx)
    {
        if (_pages.Count == 0 || Renderer is null) return;
        double renderScale = Scale * RenderScaling;
        var (first, last) = VisibleRange();
        using var _ = ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality });
        // Kacheln: erst die sichtbaren bestimmen und melden, dann anfordern (sonst verwirft der Worker sie evtl.).
        var tiles = new List<(TileId Id, Rect Dest)>();
        for (int i = first; i <= last; i++)
            if (IsTiled(i, renderScale)) CollectTiles(i, renderScale, tiles);
        Renderer.SetVisibleTiles(tiles.Select(t => t.Id), renderScale);
        var deviceOrigin = DeviceOrigin();

        for (int i = first; i <= last; i++)
        {
            var r = PageRect(i);
            var snapped = SnapToDevicePixels(r.TopLeft, deviceOrigin);
            bool tiled = IsTiled(i, renderScale);
            double baseScale = tiled ? RenderService<Bitmap>.BackgroundScale(_pages[i].Width, _pages[i].Height) : renderScale;
            var image = Renderer.GetCached(i, baseScale) ?? Renderer.Request(i, baseScale, RenderChannel.View) ?? Renderer.GetBestAvailable(i);
            ctx.DrawRectangle(image is null ? LoadingBrush : Brushes.White, null, new RoundedRect(r, 2), PageShadow);
            if (image is not null)
            {
                // Passt das Bild zum aktuellen Zoom, wird es 1:1 auf ganze Bildschirmpixel gesetzt – sonst würde es um
                // Bruchteile eines Pixels verschoben bzw. gestreckt und interpoliert, und Text wirkt verwaschen.
                // Platzhalter anderer Auflösung (beim Zoomen) werden weiter auf die Seitenfläche gestreckt.
                var size = new Size(image.PixelSize.Width / RenderScaling, image.PixelSize.Height / RenderScaling);
                bool exact = Math.Abs(size.Width - r.Width) * RenderScaling < 1.5 && Math.Abs(size.Height - r.Height) * RenderScaling < 1.5;
                // Pixelgenau ohne Interpolation: Der hochwertige Filter (bikubisch) zeichnet selbst bei 1:1 weich.
                using (exact ? ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }) : default(IDisposable))
                    ctx.DrawImage(image, new Rect(0, 0, image.PixelSize.Width, image.PixelSize.Height), exact ? new Rect(snapped, size) : r);
            }
            if (tiled)
            {
                using (ctx.PushClip(r))
                using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
                    foreach (var (id, dest) in tiles)
                        if (id.Page == i && (Renderer.RequestTile(id, renderScale) ?? Renderer.GetStaleTile(id, renderScale)) is { } tile)
                            ctx.DrawImage(tile, new Rect(0, 0, tile.PixelSize.Width, tile.PixelSize.Height),
                                new Rect(snapped.X + (dest.X - r.X), snapped.Y + (dest.Y - r.Y), tile.PixelSize.Width / RenderScaling, tile.PixelSize.Height / RenderScaling));
            }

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

            if (Redactions is { } red && red.TryGetValue(i, out var marks))
            {
                double s = Scale;
                foreach (var m in marks)
                    ctx.DrawRectangle(RedactionFill, RedactionPen, new Rect(r.X + m.X0 * s, r.Y + m.Y0 * s, Math.Max(m.Width * s, 1), Math.Max(m.Height * s, 1)));
            }

            if (LinkFrames is { } frames)
            {
                double s = Scale;
                foreach (var l in frames(i))
                    ctx.DrawRectangle(LinkFill, LinkPen, new Rect(r.X + l.Bounds.X0 * s, r.Y + l.Bounds.Y0 * s, Math.Max(l.Bounds.Width * s, 1), Math.Max(l.Bounds.Height * s, 1)));
            }

            if (FieldFrames is { } fieldFrames)
            {
                double s = Scale;
                foreach (var b in fieldFrames(i))
                    ctx.DrawRectangle(FieldFill, FieldPen, new Rect(r.X + b.X0 * s, r.Y + b.Y0 * s, Math.Max(b.Width * s, 1), Math.Max(b.Height * s, 1)));
            }

            if (TextSelection is { } ts && ts.Page == i)
            {
                double s = Scale;
                foreach (var t in ts.Rects)
                    ctx.DrawRectangle(TextSelectionBrush, null, new Rect(r.X + t.X0 * s, r.Y + t.Y0 * s - 1, t.Width * s, t.Height * s + 2));
            }

            if (Pending is { } pd && pd.Page == i)
            {
                if (Renderer.Revision > pd.Revision && Renderer.GetCached(i, baseScale) is not null) Pending = null;
                else DrawShape(ctx, r, pd.Shape);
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
        double alpha = a.HasOpacity ? Math.Clamp(a.Opacity, 0.05, 1) : 1;
        var pen = new Pen(new SolidColorBrush(color, alpha), Math.Max(1, a.LineWidth * s), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        IBrush? inner = a.CanFill && a.Fill is { } f ? new SolidColorBrush(Color.FromRgb(f.R, f.G, f.B), alpha) : null;
        switch (a.Kind)
        {
            case AnnotationKind.Highlight:
                var fill = new SolidColorBrush(color, 0.4 * alpha);
                foreach (var q in a.Quads ?? []) ctx.DrawRectangle(fill, null, R(q));
                break;
            case AnnotationKind.Underline or AnnotationKind.StrikeOut:
                var thin = new Pen(new SolidColorBrush(color, alpha), Math.Max(1, s));
                foreach (var q in a.Quads ?? [])
                {
                    double y = a.Kind == AnnotationKind.Underline ? q.Y1 : (q.Y0 + q.Y1) / 2;
                    ctx.DrawLine(thin, P(q.X0, y), P(q.X1, y));
                }
                break;
            case AnnotationKind.Rectangle:
                ctx.DrawRectangle(inner, pen, R(a.Bounds));
                break;
            case AnnotationKind.Ellipse:
                var e = R(a.Bounds);
                ctx.DrawEllipse(inner, pen, e.Center, e.Width / 2, e.Height / 2);
                break;
            case AnnotationKind.Ink or AnnotationKind.Line or AnnotationKind.Arrow:
                foreach (var stroke in a.Kind == AnnotationKind.Ink ? a.Strokes ?? [] : LineShape.Strokes(a))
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
            case AnnotationKind.Stamp:
                DrawStamp(ctx, R(a.Bounds), a, new SolidColorBrush(color, alpha));
                break;
            default:
                ctx.DrawRectangle(new SolidColorBrush(color, 0.08), new Pen(new SolidColorBrush(color), 1, new DashStyle([4, 3], 0)), R(a.Bounds));
                break;
        }
    }

    private static readonly Typeface StampFace = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);

    /// <summary>Stempel wie in der Engine (<see cref="StampLayout"/>): Rahmen und zentrierte Zeilen.</summary>
    private void DrawStamp(DrawingContext ctx, Rect box, Annotation a, IBrush brush)
    {
        double s = Scale;
        var layout = StampLayout.Layout(a.Contents, a.Bounds.Width, a.Bounds.Height);
        double half = layout.Border * s / 2;
        ctx.DrawRectangle(null, new Pen(brush, layout.Border * s), new RoundedRect(box.Deflate(half), Math.Max(0, layout.Radius * s - half)));
        foreach (var line in layout.Lines)
        {
            var ft = new FormattedText(line.Text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, StampFace, line.Size * s, brush);
            // Breite wie Helvetica-Bold (Layout), Grundlinie an derselben Stelle
            double x = box.X + (box.Width - ft.Width) / 2;
            ctx.DrawText(ft, new Point(x, box.Y + line.Baseline * s - ft.Baseline));
        }
    }
}
