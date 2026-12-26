using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using VelluraPdf.App.Controls;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Views;

/// <summary>Scroll-/Zoomlogik der Dokumentfläche. Kennt das ViewModel, aber keine PDF-Details.</summary>
public partial class DocumentView : UserControl, IViewport
{
    private const double MinZoom = 0.1, MaxZoom = 16;
    private MainViewModel? _vm;

    public DocumentView()
    {
        InitializeComponent();
        Scroller.ScrollChanged += (_, _) => OnScrolled();
        Scroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ViewportProperty) OnViewportChanged();
        };
        Scroller.AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        Scroller.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        PageBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { _vm?.CommitPageInputCommand.Execute(null); Scroller.Focus(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Scroller.Focus(); e.Handled = true; }
        };
        PageBox.LostFocus += (_, _) => _vm?.CommitPageInputCommand.Execute(null);
        InitAnnotationInput();
        InitNavBar();
        ToolbarCard.SizeChanged += (_, _) => UpdateLeftSpace();
        ToolbarCard.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) UpdateLeftSpace(); };
        // Menü schließen, sobald eine Unterschrift gewählt oder neu gezeichnet wird (Löschen lässt es offen).
        // Erst nach dem Klick: Avalonia führt den Befehl nach dem Click-Ereignis aus – ein sofort geschlossenes Menü
        // löst den Knopf aus dem Baum, seine Befehlsbindung wäre dann leer und es passierte nichts.
        SignaturePanel.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button b && !b.Classes.Contains("delete"))
                Avalonia.Threading.Dispatcher.UIThread.Post(() => SignatureButton.Flyout?.Hide());
        });
        // Stempelmenü ebenso – nur der Datums-Schalter lässt es offen.
        StampPanel.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button b && b is not CheckBox)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => StampButton.Flyout?.Hide());
        });
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as MainViewModel;
        if (_vm is null) return;
        _vm.Viewport = this;
        Canvas.Renderer = _vm.Session.Render;
        _vm.Session.Render.Rendered += (channel, page, revision) =>
        {
            if (channel == RenderChannel.View && revision == _vm.Session.Revision) Canvas.InvalidateVisual();
        };
        _vm.AnnotationsChanged += OnAnnotationsChanged;
        _vm.FormRepainted += Canvas.InvalidateVisual;
        _vm.TextSelectionChanged += OnTextSelectionChanged;
        _vm.RedactionsChanged += () => { Canvas.Redactions = _vm.RedactionMarks; Canvas.InvalidateVisual(); };
        Canvas.Redactions = _vm.RedactionMarks;
        _vm.LinksLoaded += Canvas.InvalidateVisual;
        _vm.FieldsLoaded += Canvas.InvalidateVisual;
        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.Tool)) { CancelGesture(); UpdateCursor(); }
            if (args.PropertyName is nameof(MainViewModel.Tool) or nameof(MainViewModel.HasDocument))
            {
                // nur Link-Anmerkungen – als Text erkannte Adressen lassen sich nicht bearbeiten
                Canvas.LinkFrames = _vm.ShowLinkFrames ? p => _vm.LinksOf(p).Where(l => l.Id is not null).ToList() : null;
                Canvas.FieldFrames = _vm.ShowFieldFrames ? p => _vm.FormFieldsOf(p).Select(f => f.Bounds).ToList() : null;
                Canvas.InvalidateVisual();
            }
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Canvas.RenderScaling = RenderScaling;
    }

    /// <summary>Tastaturfokus in die Dokumentfläche (nach dem Tabwechsel).</summary>
    public void FocusDocument() => Scroller.Focus();

    public double RenderScaling => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    // ================================================================== IViewport
    public void ResetDocument()
    {
        Canvas.Hits = new Dictionary<int, IReadOnlyList<PdfRect>>();
        Canvas.ActiveHit = null;
        _pendingHit = null;
        Canvas.Pending = null;
        Canvas.RenderScaling = RenderScaling;
        Canvas.SetPages(_vm?.Session.Pages ?? []);
        Scroller.Offset = default;
        OnScrolled();
        if (_vm?.HasDocument == true || _vm?.Session.HasDocument == true)
        {
            Scroller.Focus();
            ShowNavBar(); // nach dem Öffnen kurz zeigen, dass es die Leiste gibt
        }
    }

    public void UpdatePages(int? keepPage)
    {
        int page = keepPage ?? _vm?.CurrentPage ?? 0;
        var pages = _vm?.Session.Pages ?? [];
        if ((keepPage is null || keepPage == _vm?.CurrentPage) && SameGeometry(Canvas.Pages, pages))
        {
            // Inhalt geändert (Anmerkung, Bild, Text, Formular), Seitenanordnung gleich: Ansicht bleibt, wo sie ist.
            var offset = Scroller.Offset;
            Canvas.SetPages(pages);
            Scroller.Offset = offset;
            OnScrolled();
            Canvas.InvalidateVisual();
            return;
        }
        Canvas.SetPages(pages);
        if (_vm is { FitMode: not FitMode.None }) ApplyZoom(FitZoom(_vm.FitMode), null);
        UpdateLayout();
        GoToPage(Math.Clamp(page, 0, Math.Max(0, Canvas.Pages.Count - 1)));
        Canvas.InvalidateVisual();
    }

    private static bool SameGeometry(IReadOnlyList<PageInfo> a, IReadOnlyList<PageInfo> b) =>
        a.Count > 0 && a.Count == b.Count &&
        a.Zip(b).All(p => p.First.Width == p.Second.Width && p.First.Height == p.Second.Height && p.First.Rotation == p.Second.Rotation);

    public void GoToPage(int index)
    {
        if (index < 0 || index >= Canvas.Pages.Count) return;
        UpdateLayout(); // direkt nach dem Öffnen ist der Scrollbereich sonst noch leer
        var r = Canvas.PageRect(index);
        Scroller.Offset = new Vector(Scroller.Offset.X, Math.Max(0, r.Y - PageCanvas.Gap / 2));
        OnScrolled();
        if (_vm is not null) _vm.CurrentPage = index; // auch bei begrenztem Scrollweg am Dokumentende
    }

    public void GoToPosition(int page, double top)
    {
        if (page < 0 || page >= Canvas.Pages.Count) return;
        UpdateLayout();
        var r = Canvas.PageRect(page);
        // etwas Luft über der Zielstelle (wie bei „Seite anspringen“); CurrentPosition rechnet sie wieder heraus
        Scroller.Offset = new Vector(Scroller.Offset.X, Math.Max(0, r.Y + top * Canvas.Scale - PageCanvas.Gap / 2));
        OnScrolled();
        if (_vm is not null) _vm.CurrentPage = page;
    }

    public (int Page, double Top) CurrentPosition
    {
        get
        {
            if (Canvas.Pages.Count == 0) return (0, 0);
            int page = Math.Clamp(_vm?.CurrentPage ?? 0, 0, Canvas.Pages.Count - 1);
            var r = Canvas.PageRect(page);
            return (page, Math.Max(0, (Scroller.Offset.Y + PageCanvas.Gap / 2 - r.Y) / Canvas.Scale));
        }
    }

    public void SetZoom(double zoom)
    {
        if (_vm is not null) _vm.FitMode = FitMode.None;
        ApplyZoom(zoom, null);
        ShowNavBar(); // neue Zoomstufe sichtbar machen
    }

    public void SetFit(FitMode fit)
    {
        if (_vm is null) return;
        int page = _vm.CurrentPage;
        _vm.FitMode = fit;
        ApplyZoom(FitZoom(fit), null);
        GoToPage(page);
        ShowNavBar();
    }

    public void SetLayout(PageLayout layout)
    {
        if (_vm is null || Canvas.Layout == layout) return;
        int page = _vm.CurrentPage;
        Canvas.SetLayout(layout);
        if (_vm.FitMode != FitMode.None) ApplyZoom(FitZoom(_vm.FitMode), null);
        UpdateLayout();
        GoToPage(page);
    }

    public void SetHits(IReadOnlyDictionary<int, IReadOnlyList<PdfRect>> hits)
    {
        Canvas.Hits = hits;
        Canvas.InvalidateVisual();
    }

    private (int Page, int Index)? _pendingHit; // Treffer, der vor dem ersten Layout gezeigt werden sollte

    public void ShowHit(int page, int index)
    {
        Canvas.ActiveHit = (page, index);
        // Eine eben erst sichtbar gewordene Ansicht (Tabwechsel) ist oft noch nicht gelayoutet: Scrollbereich leer,
        // der Offset würde auf 0 geklemmt und das spätere Einpassen bliebe auf Seite 1. Darum erst layouten –
        // geht das noch nicht (Ansicht verborgen), den Treffer nach dem ersten Layout zeigen.
        _pendingHit = null;
        UpdateLayout();
        if (Scroller.Viewport.Height <= 0) { _pendingHit = (page, index); return; }
        if (Canvas.Hits.TryGetValue(page, out var rects) && index < rects.Count)
        {
            var pr = Canvas.PageRect(page);
            var h = rects[index];
            double s = Canvas.Scale;
            var hit = new Rect(pr.X + h.X0 * s, pr.Y + h.Y0 * s, h.Width * s, h.Height * s);
            var view = new Rect(Scroller.Offset.X, Scroller.Offset.Y, Scroller.Viewport.Width, Scroller.Viewport.Height);
            if (!view.Contains(hit))
            {
                double x = hit.X < view.X || hit.Right > view.Right ? Math.Max(0, hit.X - 60) : view.X;
                double y = hit.Y < view.Y || hit.Bottom > view.Bottom ? Math.Max(0, hit.Y - view.Height / 3) : view.Y;
                Scroller.Offset = new Vector(x, y);
            }
        }
        OnScrolled();
    }

    // ================================================================== Zoom & Layout
    private double FitZoom(FitMode fit)
    {
        var pages = Canvas.Pages;
        if (pages.Count == 0 || Scroller.Viewport.Width <= 0) return _vm?.Zoom ?? 1;
        bool two = Spreads.IsTwoPage(Canvas.Layout);
        // In der Buchansicht liegt zwischen den beiden Seiten eine Fuge.
        double vw = Math.Max(Scroller.Viewport.Width - Canvas.LeftSpace - 2 * PageCanvas.Gap - (two ? PageCanvas.Gap : 0), 50);
        double vh = Math.Max(Scroller.Viewport.Height - 2 * PageCanvas.Gap, 50);
        var (rowW, rowH) = Canvas.RowSize(_vm?.CurrentPage ?? 0);
        return fit switch
        {
            FitMode.Width => vw / ((two ? 2 : 1) * pages.Max(p => p.Width) * PageCanvas.PtToDip),
            FitMode.Page => Math.Min(vw / (rowW * PageCanvas.PtToDip), vh / (rowH * PageCanvas.PtToDip)),
            _ => _vm?.Zoom ?? 1,
        };
    }

    /// <summary>Zoom setzen; der Punkt unter <paramref name="anchor"/> (Viewport-Koordinaten) bleibt stehen.</summary>
    private void ApplyZoom(double zoom, Point? anchor)
    {
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        var a = anchor ?? new Point(Scroller.Viewport.Width / 2, Scroller.Viewport.Height / 2);
        double cx = Scroller.Offset.X + a.X, cy = Scroller.Offset.Y + a.Y;
        int page = Canvas.PageAtY(cy);
        var r = Canvas.PageRect(page);
        double fx = r.Width > 0 ? (cx - r.X) / r.Width : 0.5, fy = r.Height > 0 ? (cy - r.Y) / r.Height : 0;

        Canvas.SetZoom(zoom);
        UpdateLayout(); // Scrollbereich sofort aktualisieren, sonst wird der neue Offset abgeschnitten
        var nr = Canvas.PageRect(page);
        if (Canvas.Pages.Count > 0)
            Scroller.Offset = new Vector(Math.Max(0, nr.X + fx * nr.Width - a.X), Math.Max(0, nr.Y + fy * nr.Height - a.Y));
        if (_vm is not null) _vm.Zoom = zoom;
        OnScrolled();
    }

    private bool _inViewportChange;

    /// <summary>
    /// Platz der Werkzeugleiste (ein- oder zweispaltig) links freihalten, damit sie keine Seite verdeckt; bei
    /// eingepasstem Zoom neu einpassen.
    /// </summary>
    private void UpdateLeftSpace()
    {
        double space = ToolbarCard.IsVisible ? ToolbarCard.Margin.Left + ToolbarCard.Bounds.Width : 0;
        if (Math.Abs(Canvas.LeftSpace - space) <= 0.5) return;
        Canvas.LeftSpace = space;
        // Navigationsleiste über der Seitenfläche zentrieren, nicht über der ganzen Breite
        NavBar.Margin = new Thickness(space, NavBar.Margin.Top, NavBar.Margin.Right, NavBar.Margin.Bottom);
        if (_inViewportChange) Avalonia.Threading.Dispatcher.UIThread.Post(OnViewportChanged);
        else OnViewportChanged();
    }

    private void OnViewportChanged()
    {
        if (_inViewportChange) return; // Ein-/Ausblenden von Scrollleisten darf keine Schleife auslösen
        _inViewportChange = true;
        try
        {
            Canvas.ViewportWidth = Scroller.Viewport.Width;
            if (_vm is { FitMode: not FitMode.None } && Canvas.Pages.Count > 0)
            {
                int page = _vm.CurrentPage;
                ApplyZoom(FitZoom(_vm.FitMode), null);
                GoToPage(page);
            }
            OnScrolled();
        }
        finally
        {
            _inViewportChange = false;
        }
        if (_pendingHit is var (hitPage, hitIndex) && Scroller.Viewport.Height > 0) ShowHit(hitPage, hitIndex);
    }

    private void OnScrolled()
    {
        Canvas.VisibleRect = new Rect(Scroller.Offset.X, Scroller.Offset.Y, Scroller.Viewport.Width, Scroller.Viewport.Height);
        var renderer = _vm?.Session.Render;
        if (renderer is null || Canvas.Pages.Count == 0)
        {
            Canvas.InvalidateVisual();
            return;
        }
        // Sichtbare Seiten zuerst, dann je eine davor/danach vorab rendern.
        var (first, last) = Canvas.VisibleRange();
        var (pf, pl) = Canvas.VisibleRange(margin: 1);
        renderer.SetVisible(RenderChannel.View, Enumerable.Range(pf, pl - pf + 1));
        for (int i = first; i <= last; i++) Canvas.Prefetch(i);
        if (pf < first) Canvas.Prefetch(pf);
        if (pl > last) Canvas.Prefetch(pl);
        if (_vm is not null)
            for (int i = first; i <= last; i++) { _vm.AnnotationsOf(i); _vm.FormFieldsOf(i); _vm.LinksOf(i); } // für Auswahl/Trefferprüfung vorladen

        if (_vm is not null)
        {
            double maxY = Scroller.Extent.Height - Scroller.Viewport.Height;
            _vm.CurrentPage = Scroller.Offset.Y <= 0 ? 0
                : Scroller.Offset.Y >= maxY - 1 ? last
                : Canvas.PageAtY(Scroller.Offset.Y + Scroller.Viewport.Height * 0.4);
        }
        Canvas.InvalidateVisual();
    }

    // ================================================================== Eingabe
    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_vm is null) return;
        if (!Shortcuts.Normalize(e.KeyModifiers).HasFlag(KeyModifiers.Control)) { HideNavBarForReading(); return; }
        _vm.FitMode = FitMode.None;
        ApplyZoom(_vm.Zoom * Math.Pow(1.15, e.Delta.Y), e.GetPosition(Scroller));
        ShowNavBar();
        e.Handled = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (HandleFormKey(e)) return;
        if (_vm is not null && Shortcuts.Normalize(e.KeyModifiers) == KeyModifiers.Control && e.Source is not TextBox && HandleTextKey(e.Key)) { e.Handled = true; return; }
        if (_vm is null || e.KeyModifiers != KeyModifiers.None || e.Source is TextBox) return;
        if (HandleAnnotationKey(e.Key)) { e.Handled = true; return; }
        double vh = Scroller.Viewport.Height;
        switch (e.Key)
        {
            case Key.PageDown when _vm.FitMode == FitMode.Page: _vm.NextPageCommand.Execute(null); break;
            case Key.PageUp when _vm.FitMode == FitMode.Page: _vm.PreviousPageCommand.Execute(null); break;
            case Key.PageDown: Scroller.Offset += new Vector(0, vh * 0.9); break;
            case Key.PageUp: Scroller.Offset -= new Vector(0, Math.Min(vh * 0.9, Scroller.Offset.Y)); break;
            case Key.Home: GoToPage(0); break;
            case Key.End: GoToPage(Canvas.Pages.Count - 1); break;
            case Key.Right when Scroller.Extent.Width <= Scroller.Viewport.Width + 1: _vm.NextPageCommand.Execute(null); break;
            case Key.Left when Scroller.Extent.Width <= Scroller.Viewport.Width + 1: _vm.PreviousPageCommand.Execute(null); break;
            default: return;
        }
        HideNavBarForReading();
        e.Handled = true;
    }
}
