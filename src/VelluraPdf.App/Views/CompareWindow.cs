using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Views;

/// <summary>
/// Ergebnis eines PDF-Vergleichs: links das geöffnete Dokument, rechts das andere. Entfernte Wörter sind links rot,
/// hinzugefügte rechts grün markiert. Links die Liste aller Seitenpaare, oben Sprünge zur nächsten Änderung.
/// </summary>
public sealed class CompareWindow : Window
{
    private static readonly Color RemovedColor = Color.FromRgb(229, 57, 53), AddedColor = Color.FromRgb(67, 160, 71);

    private readonly ComparisonSession _cmp;
    private readonly ListBox _list;
    private readonly ComparePane _left, _right;
    private readonly Button _prev, _next;
    private readonly TextBlock _position;

    public CompareWindow(ComparisonSession comparison)
    {
        _cmp = comparison;
        Title = string.Format(Strings.Compare_WindowTitle, comparison.LeftName, comparison.RightName);
        Width = 1280;
        Height = 860;
        MinWidth = 760;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Bind(BackgroundProperty, this.GetResourceObservable("CanvasBrush"));

        // ---------------------------------------------------------------- Kopfzeile
        var title = new TextBlock { Text = $"{comparison.LeftName}  ↔  {comparison.RightName}", FontSize = 16, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var summary = new TextBlock { Text = comparison.Result.Summary, FontSize = 13 };
        summary.Bind(TextBlock.ForegroundProperty, summary.GetResourceObservable("SubtleTextBrush"));
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(0, 4, 0, 0) };
        legend.Children.Add(Legend(RemovedColor, string.Format(Strings.Compare_LegendLeft, comparison.LeftName)));
        legend.Children.Add(Legend(AddedColor, string.Format(Strings.Compare_LegendRight, comparison.RightName)));
        var info = new StackPanel { Spacing = 2 };
        info.Children.Add(title);
        info.Children.Add(summary);
        info.Children.Add(legend);

        _prev = new Button { Content = Strings.Compare_PrevChange, Name = "PrevChange" };
        _next = new Button { Content = Strings.Compare_NextChange, Name = "NextChange" };
        _prev.Click += (_, _) => Previous();
        _next.Click += (_, _) => Next();
        ToolTip.SetTip(_prev, Strings.Compare_PrevChangeTip);
        ToolTip.SetTip(_next, "F3");
        var close = new Button { Content = Strings.Common_Close, IsCancel = true };
        close.Click += (_, _) => Close();
        _position = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Margin = new Thickness(0, 0, 6, 0) };
        _position.Bind(TextBlock.ForegroundProperty, _position.GetResourceObservable("SubtleTextBrush"));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(_position);
        actions.Children.Add(_prev);
        actions.Children.Add(_next);
        actions.Children.Add(close);

        var headerDock = new DockPanel();
        DockPanel.SetDock(actions, Dock.Right);
        headerDock.Children.Add(actions);
        headerDock.Children.Add(info);
        var header = new Border { Child = headerDock, Padding = new Thickness(18, 12) };
        header.Bind(Border.BackgroundProperty, header.GetResourceObservable("CardBrush"));

        // ---------------------------------------------------------------- Seitenliste
        _list = new ListBox
        {
            Name = "PairList",
            Width = 250,
            ItemsSource = comparison.Result.Pages,
            ItemTemplate = new FuncDataTemplate<PageComparison>((p, _) => Row(p)),
            Margin = new Thickness(10, 10, 0, 10),
            CornerRadius = new CornerRadius(10),
        };
        _list.Bind(ListBox.BackgroundProperty, _list.GetResourceObservable("CardBrush"));
        _list.SelectionChanged += (_, _) => ShowSelected();

        // ---------------------------------------------------------------- Seiten
        _left = new ComparePane(comparison.Left, comparison.LeftName, RemovedColor);
        _right = new ComparePane(comparison.Right, comparison.RightName, AddedColor);
        var panes = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(10) };
        Grid.SetColumn(_right, 1);
        panes.Children.Add(_left);
        panes.Children.Add(_right);

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_list, Dock.Left);
        root.Children.Add(header);
        root.Children.Add(_list);
        root.Children.Add(panes);
        Content = root;

        var pages = comparison.Result.Pages;
        int first = pages.ToList().FindIndex(p => p.IsDifferent);
        _list.SelectedIndex = pages.Count == 0 ? -1 : Math.Max(first, 0);
        ShowSelected();
        Opened += (_, _) => _list.Focus();
        Closed += (_, _) => { _left.Release(); _right.Release(); };
    }

    /// <summary>Gerade gezeigtes Seitenpaar.</summary>
    public PageComparison? Selected => _list.SelectedItem as PageComparison;
    public string SummaryText => _cmp.Result.Summary;

    /// <summary>Gerenderte Seitenbilder (links, rechts) im Speicher – begrenzt auf <see cref="MaxCachedPagesPerSide"/> je Hälfte.</summary>
    public (int Left, int Right) CachedPageImages => (_left.CachedPages, _right.CachedPages);
    public const int MaxCachedPagesPerSide = ComparePane.MaxCachedPages;

    public void Next() => Jump(+1);
    public void Previous() => Jump(-1);

    private void Jump(int dir)
    {
        var pages = _cmp.Result.Pages;
        for (int i = _list.SelectedIndex + dir; i >= 0 && i < pages.Count; i += dir)
            if (pages[i].IsDifferent)
            {
                _list.SelectedIndex = i;
                _list.ScrollIntoView(i);
                return;
            }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.F3) { if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Previous(); else Next(); e.Handled = true; }
        else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
    }

    private void ShowSelected()
    {
        var p = Selected;
        _left.Show(p?.PageA, p?.RemovedInA ?? []);
        _right.Show(p?.PageB, p?.AddedInB ?? []);
        var pages = _cmp.Result.Pages;
        int idx = _list.SelectedIndex;
        _prev.IsEnabled = pages.Take(Math.Max(idx, 0)).Any(x => x.IsDifferent);
        _next.IsEnabled = pages.Skip(idx + 1).Any(x => x.IsDifferent);
        int diffNo = pages.Take(idx + 1).Count(x => x.IsDifferent);
        _position.Text = p is { IsDifferent: true } ? string.Format(Strings.Compare_Position, diffNo, _cmp.Result.DifferentCount) : "";
    }

    private static Control Legend(Color color, string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(color, 0.35), BorderBrush = new SolidColorBrush(color), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private static Control Row(PageComparison p)
    {
        static string N(int? page) => page is { } x ? (x + 1).ToString() : "–";
        var (text, color) = p.Change switch
        {
            PageChange.Same => (Strings.Compare_Same, (Color?)null),
            PageChange.Removed => (Strings.Compare_OnlyLeft, RemovedColor),
            PageChange.Added => (Strings.Compare_OnlyRight, AddedColor),
            _ when p.Visual => (Strings.Compare_ImageDiffers, Color.FromRgb(251, 140, 0)),
            _ => (string.Format(Strings.Compare_Changed, p.RemovedWords, p.AddedWords), Color.FromRgb(251, 140, 0)),
        };
        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        if (color is { } c) dot.Background = new SolidColorBrush(c);
        var label = new TextBlock { Text = string.Format(Strings.Compare_PagePair, N(p.PageA), N(p.PageB)), FontWeight = p.IsDifferent ? FontWeight.SemiBold : FontWeight.Normal };
        var detail = new TextBlock { Text = text, FontSize = 11.5 };
        detail.Bind(TextBlock.ForegroundProperty, detail.GetResourceObservable("SubtleTextBrush"));
        var texts = new StackPanel();
        texts.Children.Add(label);
        texts.Children.Add(detail);
        var row = new DockPanel();
        DockPanel.SetDock(dot, Dock.Left);
        row.Children.Add(dot);
        row.Children.Add(texts);
        return row;
    }

    /// <summary>Eine Seite eines Dokuments, eingepasst, mit markierten Bereichen.</summary>
    private sealed class ComparePane : Control
    {
        private const double HeaderHeight = 28;
        private readonly IPdfDocument _doc;
        private readonly string _name;
        private readonly IReadOnlyList<PageInfo> _infos;
        private readonly IBrush _fill;
        private readonly IPen _pen;
        /// <summary>So viele gerenderte Seiten bleiben je Hälfte im Speicher (zuletzt gezeigte zuerst).</summary>
        public const int MaxCachedPages = 6;
        private readonly Dictionary<int, (double Scale, Bitmap Image)> _cache = [];
        private readonly List<int> _recent = []; // zuletzt gezeigte Seite am Ende
        private readonly HashSet<(int, double)> _loading = [];
        private int? _page;
        private IReadOnlyList<PdfRect> _marks = [];
        private bool _released;

        public ComparePane(IPdfDocument doc, string name, Color color)
        {
            _doc = doc;
            _name = name;
            _infos = doc.GetPageInfos();
            _fill = new SolidColorBrush(color, 0.28);
            _pen = new Pen(new SolidColorBrush(color), 1.2);
            ClipToBounds = true;
        }

        public void Show(int? page, IReadOnlyList<PdfRect> marks)
        {
            _page = page;
            _marks = marks;
            InvalidateVisual();
        }

        public void Release()
        {
            _released = true;
            foreach (var (_, img) in _cache.Values) img.Dispose();
            _cache.Clear();
            _recent.Clear();
        }

        public int CachedPages => _cache.Count;

        /// <summary>Seite als zuletzt benutzt vermerken und die ältesten Bilder über der Grenze freigeben.</summary>
        private void Touch(int page)
        {
            _recent.Remove(page);
            _recent.Add(page);
            while (_recent.Count > MaxCachedPages)
            {
                int oldest = _recent[0];
                _recent.RemoveAt(0);
                if (_cache.Remove(oldest, out var entry)) entry.Image.Dispose();
            }
        }

        public override void Render(DrawingContext ctx)
        {
            var text = (TopLevel.GetTopLevel(this) as Window)?.Foreground ?? Brushes.Gray;
            var subtle = this.FindResource(ActualThemeVariant, "SubtleTextBrush") as IBrush ?? Brushes.Gray;
            var caption = _page is { } pg ? string.Format(Strings.Compare_PaneCaption, _name, pg + 1, _infos.Count) : string.Format(Strings.Compare_PaneNoPage, _name);
            var ft = new FormattedText(caption, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 13, text)
            { MaxTextWidth = Math.Max(10, Bounds.Width - 12), Trimming = TextTrimming.CharacterEllipsis, MaxLineCount = 1 };
            ctx.DrawText(ft, new Point(6, 5));

            var area = new Rect(6, HeaderHeight, Math.Max(0, Bounds.Width - 12), Math.Max(0, Bounds.Height - HeaderHeight - 4));
            if (area.Width < 10 || area.Height < 10) return;
            if (_page is not { } page || page >= _infos.Count)
            {
                ctx.DrawRectangle(null, new Pen(subtle, 1, new DashStyle([5, 4], 0)), new RoundedRect(area.Deflate(20), 10));
                var none = new FormattedText(Strings.Compare_PageMissing, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 13, subtle);
                ctx.DrawText(none, area.Center - new Point(none.Width / 2, none.Height / 2));
                return;
            }

            var info = _infos[page];
            double s = Math.Min(area.Width / info.Width, area.Height / info.Height);
            var pageRect = new Rect(area.X + (area.Width - info.Width * s) / 2, area.Y, info.Width * s, info.Height * s);
            ctx.DrawRectangle(Brushes.White, null, pageRect, 0, 0, new BoxShadows(new BoxShadow { Blur = 12, Color = Color.FromArgb(40, 0, 0, 0), OffsetY = 2 }));

            double wanted = s * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
            Touch(page);
            if (_cache.TryGetValue(page, out var c))
            {
                using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                    ctx.DrawImage(c.Image, new Rect(0, 0, c.Image.PixelSize.Width, c.Image.PixelSize.Height), pageRect);
            }
            if (!_cache.TryGetValue(page, out c) || c.Scale < wanted * 0.9) Request(page, wanted);

            foreach (var m in _marks)
            {
                var r = new Rect(pageRect.X + m.X0 * s - 1, pageRect.Y + m.Y0 * s - 1, m.Width * s + 2, m.Height * s + 2);
                ctx.DrawRectangle(_fill, _pen, new RoundedRect(r, 2));
            }
        }

        private void Request(int page, double scale)
        {
            scale = Math.Round(scale, 2);
            if (_released || !_loading.Add((page, scale))) return;
            _ = Task.Run(() =>
            {
                try { return App.ToBitmap(_doc.Render(page, scale)); }
                catch (Exception) { return null; }
            }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                _loading.Remove((page, scale));
                if (t.Result is not { } bmp) return;
                if (_released) { bmp.Dispose(); return; }
                if (_cache.TryGetValue(page, out var old))
                {
                    if (old.Scale >= scale) { bmp.Dispose(); return; }
                    old.Image.Dispose();
                }
                _cache[page] = (scale, bmp);
                if (!_recent.Contains(page)) { bmp.Dispose(); _cache.Remove(page); return; } // inzwischen verdrängt
                InvalidateVisual();
            }), TaskScheduler.Default);
        }
    }
}
