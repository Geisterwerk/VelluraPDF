using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>
/// Dialog „Seiten zuschneiden“: Vorschau der aktuellen Seite, in der sich der Bereich aufziehen lässt, Ränder in mm,
/// weiße Ränder erkennen, Seitenauswahl; optional „Zuschnitt aufheben“.
/// </summary>
public sealed class CropDialog
{
    private const double PreviewMaxWidth = 300, PreviewMaxHeight = 380;

    private readonly CropDialogOptions _options;
    private readonly Window _window;
    private readonly NumericUpDown _top, _right, _bottom, _left;
    private readonly TextBox _ranges;
    private readonly TextBlock _summary;
    private readonly Button _ok;
    private readonly Canvas _overlay;
    private readonly Rectangle _frame;
    private readonly Rectangle[] _shades;
    private readonly double _scale;   // Vorschau-Pixel je Punkt
    private Point? _dragStart;
    private bool _updating;
    private CropRequest? _result;

    public CropDialog(CropDialogOptions options)
    {
        _options = options;
        _window = DialogService.CreateDialogWindow(Strings.Crop_Title, 680);
        _scale = Math.Min(PreviewMaxWidth / options.PageWidth, PreviewMaxHeight / options.PageHeight);
        double pw = options.PageWidth * _scale, ph = options.PageHeight * _scale;

        // ---------------- Vorschau mit aufziehbarem Rahmen
        var image = new Image { Source = App.ToBitmap(options.Preview), Width = pw, Height = ph, Stretch = Stretch.Fill };
        _overlay = new Canvas { Name = "CropOverlay", Width = pw, Height = ph, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Cross) };
        _shades = Enumerable.Range(0, 4).Select(_ => new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(0x80, 0x20, 0x20, 0x20)), IsHitTestVisible = false }).ToArray();
        foreach (var s in _shades) _overlay.Children.Add(s);
        _frame = new Rectangle { Stroke = new SolidColorBrush(Color.Parse("#0A84FF")), StrokeThickness = 1.5, StrokeDashArray = [4, 3], IsHitTestVisible = false };
        _overlay.Children.Add(_frame);
        _overlay.PointerPressed += OnPreviewPressed;
        _overlay.PointerMoved += OnPreviewMoved;
        _overlay.PointerReleased += (_, e) => { _dragStart = null; e.Pointer.Capture(null); };
        var preview = new Border
        {
            Width = pw, Height = ph, Background = Brushes.White, BoxShadow = BoxShadows.Parse("0 1 6 0 #2A000000"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Child = new Panel { Children = { image, _overlay } },
        };
        ToolTip.SetTip(preview, Strings.Crop_DragTip);
        var previewColumn = new StackPanel
        {
            Spacing = 6, Width = PreviewMaxWidth,
            Children =
            {
                new Border { Height = PreviewMaxHeight, Child = preview },
                new TextBlock { Text = string.Format(Strings.Crop_PreviewOf, options.CurrentPage + 1), FontSize = 12, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center },
            },
        };

        // ---------------- Ränder
        double maxW = CropPlanner.ToMm(options.PageWidth), maxH = CropPlanner.ToMm(options.PageHeight);
        _top = MarginBox("MarginTop", maxH);
        _bottom = MarginBox("MarginBottom", maxH);
        _left = MarginBox("MarginLeft", maxW);
        _right = MarginBox("MarginRight", maxW);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"), RowSpacing = 6, ColumnSpacing = 12 };
        AddRow(grid, 0, Strings.Crop_Top, _top);
        AddRow(grid, 1, Strings.Crop_Bottom, _bottom);
        AddRow(grid, 2, Strings.Crop_Left, _left);
        AddRow(grid, 3, Strings.Crop_Right, _right);

        var detect = new Button { Name = "DetectButton", Content = Strings.Crop_Detect, Padding = new Thickness(12, 5), CornerRadius = new CornerRadius(6) };
        ToolTip.SetTip(detect, Strings.Crop_DetectTip);
        detect.Click += (_, _) => DetectMargins();
        var reset = new Button { Content = Strings.Crop_ResetMargins, Padding = new Thickness(12, 5), CornerRadius = new CornerRadius(6) };
        reset.Click += (_, _) => SetMargins(PageMargins.None);

        _ranges = new TextBox { Name = "RangesBox", Text = options.Ranges, PlaceholderText = Strings.Split_RangesPlaceholder, FontSize = 13.5 };
        _ranges.TextChanged += (_, _) => Update();
        var all = new Button { Name = "AllPagesButton", Content = Strings.Crop_AllPages, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6) };
        all.Click += (_, _) => _ranges.Text = options.PageCount == 1 ? "1" : $"1-{options.PageCount}";
        var rangeRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(all, Dock.Right);
        all.Margin = new Thickness(8, 0, 0, 0);
        rangeRow.Children.Add(all);
        rangeRow.Children.Add(_ranges);

        _summary = new TextBlock { Name = "CropSummary", TextWrapping = TextWrapping.Wrap, FontSize = 12.5, LineHeight = 18 };
        var summaryBox = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10), Child = _summary };
        summaryBox.Bind(Border.BackgroundProperty, _window.GetResourceObservable("HoverBrush"));

        var settings = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new StackPanel { Spacing = 6, Children = { Label(Strings.Crop_Margins), grid } },
                new WrapPanel { Children = { detect, new Border { Width = 8 }, reset } },
                new StackPanel { Spacing = 6, Children = { Label(Strings.Split_Pages), rangeRow } },
                summaryBox,
                new TextBlock { Text = Strings.Crop_ContentKept, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75, LineHeight = 17 },
            },
        };

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 24 };
        columns.Children.Add(previewColumn);
        Grid.SetColumn(settings, 1);
        columns.Children.Add(settings);

        // ---------------- Knöpfe
        _ok = new Button
        {
            Name = "CropButton", Content = Strings.Crop_Button, MinWidth = 110, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { _result = BuildRequest(); _window.Close(); };
        var uncrop = new Button
        {
            Name = "UncropButton", Content = Strings.Crop_Uncrop, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsVisible = options.AnyCropped,
        };
        ToolTip.SetTip(uncrop, Strings.Crop_UncropTip);
        uncrop.Click += (_, _) => { _result = new CropRequest(null, _ranges.Text ?? ""); _window.Close(); };
        var cancel = new Button
        {
            Content = Strings.Common_Cancel, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        cancel.Click += (_, _) => _window.Close();
        var buttons = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(uncrop, Dock.Left);
        buttons.Children.Add(uncrop);
        buttons.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _ok, cancel } });

        _window.Content = new StackPanel
        {
            Margin = new Thickness(24, 22, 24, 20), Spacing = 14,
            Children = { new TextBlock { Text = Strings.Crop_Title, FontSize = 17, FontWeight = FontWeight.SemiBold }, columns, buttons },
        };
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        Update();
    }

    /// <summary>Für Tests: das Fenster des Dialogs.</summary>
    public Window Window => _window;

    public async Task<CropRequest?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }

    /// <summary>Aktuelle Ränder in Punkten.</summary>
    public PageMargins Margins => new(Pt(_top), Pt(_right), Pt(_bottom), Pt(_left));

    /// <summary>Was „Zuschneiden“ liefern würde.</summary>
    public CropRequest BuildRequest() => new(Margins, _ranges.Text ?? "");

    /// <summary>Weiße Ränder der Vorschauseite erkennen und eintragen.</summary>
    public void DetectMargins()
    {
        if (CropPlanner.DetectMargins(_options.Preview) is { } m) SetMargins(m);
        else _summary.Text = Strings.Crop_NothingDetected;
    }

    public void SetMargins(PageMargins m)
    {
        _updating = true;
        _top.Value = Mm(m.Top);
        _right.Value = Mm(m.Right);
        _bottom.Value = Mm(m.Bottom);
        _left.Value = Mm(m.Left);
        _updating = false;
        Update();
    }

    // Abrunden: Der Zuschnitt wird dadurch nie kleiner als der erkannte bzw. aufgezogene Bereich.
    private static decimal Mm(double points) => Math.Floor((decimal)CropPlanner.ToMm(points) * 10) / 10;
    private static double Pt(NumericUpDown box) => CropPlanner.ToPoints((double)(box.Value ?? 0));

    private NumericUpDown MarginBox(string name, double maxMm)
    {
        var box = new NumericUpDown
        {
            Name = name, Minimum = 0, Maximum = (decimal)Math.Floor(maxMm), Increment = 1, Value = 0, FormatString = "0.#",
            Width = 130, FontSize = 13.5, HorizontalAlignment = HorizontalAlignment.Left,
        };
        box.ValueChanged += (_, _) => { if (!_updating) Update(); };
        return box;
    }

    private static void AddRow(Grid grid, int row, string label, Control box)
    {
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        var unit = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { box, new TextBlock { Text = "mm", VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Opacity = 0.7 } } };
        Grid.SetRow(text, row);
        Grid.SetRow(unit, row);
        Grid.SetColumn(unit, 1);
        grid.Children.Add(text);
        grid.Children.Add(unit);
    }

    // ---------------- Aufziehen in der Vorschau
    private void OnPreviewPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_overlay).Properties.IsLeftButtonPressed) return;
        _dragStart = Clamp(e.GetPosition(_overlay));
        e.Pointer.Capture(_overlay);
        e.Handled = true;
    }

    private void OnPreviewMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } a) return;
        var b = Clamp(e.GetPosition(_overlay));
        if (Math.Abs(b.X - a.X) < 3 || Math.Abs(b.Y - a.Y) < 3) return;
        SelectArea(new Rect(a, b).Normalize());
    }

    /// <summary>Bereich in Vorschau-Koordinaten als neuen Zuschnitt übernehmen (öffentlich für Tests).</summary>
    public void SelectArea(Rect r)
    {
        double pw = _overlay.Width, ph = _overlay.Height;
        SetMargins(new PageMargins(r.Top / _scale, (pw - r.Right) / _scale, (ph - r.Bottom) / _scale, r.Left / _scale));
    }

    private Point Clamp(Point p) => new(Math.Clamp(p.X, 0, _overlay.Width), Math.Clamp(p.Y, 0, _overlay.Height));

    // ---------------- Anzeige
    private void Update()
    {
        var m = Margins;
        double pw = _overlay.Width, ph = _overlay.Height;
        double l = Math.Min(m.Left * _scale, pw), t = Math.Min(m.Top * _scale, ph);
        double r = Math.Max(l, pw - m.Right * _scale), b = Math.Max(t, ph - m.Bottom * _scale);
        Place(_shades[0], 0, 0, pw, t);
        Place(_shades[1], 0, b, pw, ph - b);
        Place(_shades[2], 0, t, l, b - t);
        Place(_shades[3], r, t, pw - r, b - t);
        Place(_frame, l, t, r - l, b - t);
        _frame.IsVisible = !m.IsEmpty;

        string? error = null;
        int count = 0;
        try { count = PageRanges.ParseFlat(_ranges.Text, _options.PageCount).Count(); }
        catch (FormatException e) { error = e.Message; }
        if (error is null && !CropPlanner.Fits(m, _options.PageWidth, _options.PageHeight)) error = Strings.Crop_MarginsTooLarge;

        if (error is null)
        {
            double w = CropPlanner.ToMm(_options.PageWidth - m.Left - m.Right), h = CropPlanner.ToMm(_options.PageHeight - m.Top - m.Bottom);
            var size = string.Format(CultureInfo.CurrentCulture, "{0:0} × {1:0} mm", w, h);
            _summary.Text = string.Format(count == 1 ? Strings.Crop_SummaryOne : Strings.Crop_SummaryMany, count, size);
            _summary.ClearValue(TextBlock.ForegroundProperty);
        }
        else
        {
            _summary.Text = error;
            _summary.Foreground = new SolidColorBrush(Color.Parse("#D13438"));
        }
        _ok.IsEnabled = error is null && !m.IsEmpty;
    }

    private static void Place(Control c, double x, double y, double w, double h)
    {
        Canvas.SetLeft(c, x);
        Canvas.SetTop(c, y);
        c.Width = Math.Max(0, w);
        c.Height = Math.Max(0, h);
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12.5, FontWeight = FontWeight.SemiBold };
}
