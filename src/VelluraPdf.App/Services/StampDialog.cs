using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>
/// Dialog „Wasserzeichen / Kopf- und Fußzeile“: beide Teile einzeln zuschaltbar, Seitenauswahl und eine Vorschau
/// der aktuellen Seite (angenähert mit Arial statt Helvetica).
/// </summary>
public sealed class StampDialog
{
    private const double PreviewMaxWidth = 280, PreviewMaxHeight = 380;
    private const string PreviewFont = "Helvetica, Arial, Liberation Sans, sans-serif";

    /// <summary>Farben zur Auswahl (Name für die Anzeige, Wert).</summary>
    private static (string Name, PdfColor Color)[] Colors =>
    [
        (Strings.Stamp_ColorGray, new PdfColor(128, 128, 128)),
        (Strings.Stamp_ColorRed, new PdfColor(210, 35, 35)),
        (Strings.Stamp_ColorBlue, new PdfColor(25, 90, 200)),
        (Strings.Stamp_ColorBlack, new PdfColor(0, 0, 0)),
    ];

    private static string[] Positions =>
    [
        Strings.Stamp_TopLeft, Strings.Stamp_TopCenter, Strings.Stamp_TopRight,
        Strings.Stamp_BottomLeft, Strings.Stamp_BottomCenter, Strings.Stamp_BottomRight,
    ];

    private readonly StampDialogOptions _options;
    private readonly Window _window;
    private readonly double _scale;
    private readonly DateTime _now = DateTime.Now;

    private readonly CheckBox _useWatermark, _useHeader;
    private readonly TextBox _wmText, _hfText, _ranges;
    private readonly ComboBox _wmLayout, _wmSize, _wmColor, _hfPosition, _hfColor;
    private readonly Slider _wmOpacity;
    private readonly TextBlock _wmOpacityText;
    private readonly NumericUpDown _hfSize, _hfMargin, _hfStart;
    private readonly StackPanel _wmPanel, _hfPanel;
    private readonly Canvas _overlay;
    private readonly TextBlock _wmPreview, _hfPreview, _summary;
    private readonly Button _ok;
    private StampRequest? _result;

    public StampDialog(StampDialogOptions options)
    {
        _options = options;
        _window = DialogService.CreateDialogWindow(Strings.Stamp_Title, 760);
        _scale = Math.Min(PreviewMaxWidth / options.PageWidth, PreviewMaxHeight / options.PageHeight);
        double pw = options.PageWidth * _scale, ph = options.PageHeight * _scale;
        var last = options.Last;

        // ---------------- Vorschau
        _wmPreview = new TextBlock { FontFamily = new FontFamily(PreviewFont), FontWeight = FontWeight.Bold, RenderTransformOrigin = RelativePoint.Center, IsHitTestVisible = false };
        _hfPreview = new TextBlock { FontFamily = new FontFamily(PreviewFont), IsHitTestVisible = false };
        _overlay = new Canvas { Width = pw, Height = ph, ClipToBounds = true, Children = { _wmPreview, _hfPreview } };
        var preview = new Border
        {
            Width = pw, Height = ph, Background = Brushes.White, BoxShadow = BoxShadows.Parse("0 1 6 0 #2A000000"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Child = new Panel { Children = { new Image { Source = App.ToBitmap(options.Preview), Width = pw, Height = ph, Stretch = Stretch.Fill }, _overlay } },
        };
        var previewColumn = new StackPanel
        {
            Spacing = 6, Width = PreviewMaxWidth,
            Children =
            {
                new Border { Height = PreviewMaxHeight, Child = preview },
                new TextBlock { Text = string.Format(Strings.Crop_PreviewOf, options.CurrentPage + 1), FontSize = 12, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center },
            },
        };

        // ---------------- Wasserzeichen
        _useWatermark = new CheckBox { Name = "UseWatermark", Content = Strings.Stamp_Watermark, FontWeight = FontWeight.SemiBold, IsChecked = !options.StartWithHeader || last?.Watermark is not null };
        _wmText = new TextBox { Name = "WatermarkText", Text = last?.Watermark?.Text ?? Strings.Stamp_DefaultWatermark, FontSize = 13.5 };
        _wmLayout = Combo("WatermarkLayout", [Strings.Stamp_Diagonal, Strings.Stamp_Horizontal], last?.Watermark is { Diagonal: false } ? 1 : 0);
        _wmSize = Combo("WatermarkSize", [Strings.Stamp_Small, Strings.Stamp_Medium, Strings.Stamp_Large], (int)(last?.Watermark?.Size ?? WatermarkSize.Medium));
        _wmColor = Combo("WatermarkColor", Colors.Select(c => c.Name).ToArray(), ColorIndex(last?.Watermark?.Color, 0));
        _wmOpacity = new Slider { Name = "WatermarkOpacity", Minimum = 10, Maximum = 100, Value = Math.Round((last?.Watermark?.Opacity ?? 0.3) * 100), SmallChange = 5, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 5, MinWidth = 150 };
        _wmOpacityText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 13, MinWidth = 40 };
        _wmPanel = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(26, 4, 0, 0),
            Children =
            {
                _wmText,
                Row(Strings.Stamp_Layout, _wmLayout),
                Row(Strings.Stamp_Size, _wmSize),
                Row(Strings.Stamp_Color, _wmColor),
                Row(Strings.Stamp_Opacity, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _wmOpacity, _wmOpacityText } }),
            },
        };

        // ---------------- Kopf-/Fußzeile
        _useHeader = new CheckBox { Name = "UseHeader", Content = Strings.Stamp_HeaderFooter, FontWeight = FontWeight.SemiBold, IsChecked = options.StartWithHeader || last?.Header is not null };
        _hfText = new TextBox { Name = "HeaderText", Text = last?.Header?.Text ?? Strings.Stamp_DefaultHeader, FontSize = 13.5 };
        _hfPosition = Combo("HeaderPosition", Positions, (int)(last?.Header?.Position ?? HeaderPosition.BottomCenter));
        _hfSize = Number("HeaderSize", 6, 48, (decimal)(last?.Header?.FontSize ?? 10));
        _hfMargin = Number("HeaderMargin", 0, 100, Math.Round((decimal)CropPlanner.ToMm(last?.Header?.Margin ?? CropPlanner.ToPoints(10)), 0));
        _hfStart = Number("HeaderStart", 0, 99999, last?.Header?.StartNumber ?? 1);
        _hfColor = Combo("HeaderColor", Colors.Select(c => c.Name).ToArray(), ColorIndex(last?.Header?.Color, 3));
        _hfPanel = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(26, 4, 0, 0),
            Children =
            {
                _hfText,
                new TextBlock { Text = Strings.Stamp_Placeholders, FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap },
                Row(Strings.Stamp_Position, _hfPosition),
                Row(Strings.Stamp_FontSize, _hfSize),
                Row(Strings.Stamp_Margin, WithUnit(_hfMargin, "mm")),
                Row(Strings.Stamp_StartNumber, _hfStart),
                Row(Strings.Stamp_Color, _hfColor),
            },
        };

        // ---------------- Seiten und Zusammenfassung
        _ranges = new TextBox { Name = "RangesBox", Text = options.Ranges, PlaceholderText = Strings.Split_RangesPlaceholder, FontSize = 13.5 };
        var all = new Button { Content = Strings.Crop_AllPages, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6), Margin = new Thickness(8, 0, 0, 0) };
        all.Click += (_, _) => _ranges.Text = options.PageCount == 1 ? "1" : $"1-{options.PageCount}";
        var rangeRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(all, Dock.Right);
        rangeRow.Children.Add(all);
        rangeRow.Children.Add(_ranges);

        _summary = new TextBlock { Name = "StampSummary", TextWrapping = TextWrapping.Wrap, FontSize = 12.5, LineHeight = 18 };
        var summaryBox = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10), Child = _summary };
        summaryBox.Bind(Border.BackgroundProperty, _window.GetResourceObservable("HoverBrush"));

        var settings = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                _useWatermark, _wmPanel,
                new Separator { Margin = new Thickness(0, 4) },
                _useHeader, _hfPanel,
                new Separator { Margin = new Thickness(0, 4) },
                new StackPanel { Spacing = 6, Children = { Label(Strings.Split_Pages), rangeRow } },
                summaryBox,
            },
        };
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 24 };
        columns.Children.Add(previewColumn);
        Grid.SetColumn(settings, 1);
        columns.Children.Add(settings);

        // ---------------- Knöpfe
        _ok = new Button
        {
            Name = "AddStampButton", Content = Strings.Stamp_Button, MinWidth = 110, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { _result = BuildRequest(); _window.Close(); };
        var cancel = new Button
        {
            Content = Strings.Common_Cancel, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        cancel.Click += (_, _) => _window.Close();

        _window.Content = new ScrollViewer
        {
            MaxHeight = 820,
            Content = new StackPanel
            {
                Margin = new Thickness(24, 22, 24, 20), Spacing = 14,
                Children =
                {
                    new TextBlock { Text = Strings.Stamp_Title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                    columns,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0), Children = { _ok, cancel } },
                },
            },
        };
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };

        foreach (var box in new[] { _wmText, _hfText, _ranges }) box.TextChanged += (_, _) => Update();
        foreach (var combo in new[] { _wmLayout, _wmSize, _wmColor, _hfPosition, _hfColor }) combo.SelectionChanged += (_, _) => Update();
        foreach (var num in new[] { _hfSize, _hfMargin, _hfStart }) num.ValueChanged += (_, _) => Update();
        foreach (var check in new[] { _useWatermark, _useHeader }) check.IsCheckedChanged += (_, _) => Update();
        _wmOpacity.ValueChanged += (_, _) => Update();
        _window.Opened += (_, _) => (options.StartWithHeader ? _hfText : _wmText).Focus();
        Update();
    }

    /// <summary>Für Tests: das Fenster des Dialogs.</summary>
    public Window Window => _window;

    public async Task<StampRequest?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }

    public WatermarkSettings? Watermark => _useWatermark.IsChecked == true
        ? new WatermarkSettings(_wmText.Text ?? "", (WatermarkSize)Math.Max(0, _wmSize.SelectedIndex), _wmLayout.SelectedIndex != 1,
                                Colors[Math.Max(0, _wmColor.SelectedIndex)].Color, Math.Round(_wmOpacity.Value) / 100)
        : null;

    public HeaderFooterSettings? Header => _useHeader.IsChecked == true
        ? new HeaderFooterSettings(_hfText.Text ?? "", (HeaderPosition)Math.Max(0, _hfPosition.SelectedIndex), (double)(_hfSize.Value ?? 10),
                                   CropPlanner.ToPoints((double)(_hfMargin.Value ?? 10)), (int)(_hfStart.Value ?? 1), Colors[Math.Max(0, _hfColor.SelectedIndex)].Color)
        : null;

    /// <summary>Was „Hinzufügen“ liefern würde.</summary>
    public StampRequest BuildRequest() => new(Watermark, Header, _ranges.Text ?? "");

    private void Update()
    {
        _wmPanel.IsEnabled = _useWatermark.IsChecked == true;
        _hfPanel.IsEnabled = _useHeader.IsChecked == true;
        _wmOpacityText.Text = $"{Math.Round(_wmOpacity.Value):0} %";
        var wm = Watermark;
        var hf = Header;

        // Seitenauswahl und Text prüfen
        string? error = null;
        int count = 0;
        try { count = PageRanges.ParseFlat(_ranges.Text, _options.PageCount).Count(); }
        catch (FormatException e) { error = e.Message; }
        if (wm is null && hf is null) error ??= Strings.Stamp_NothingChosen;
        if (wm is not null && string.IsNullOrWhiteSpace(wm.Text)) error ??= Strings.Stamp_WatermarkEmpty;
        if (hf is not null && string.IsNullOrWhiteSpace(hf.Text)) error ??= Strings.Stamp_HeaderEmpty;
        foreach (var text in new[] { wm?.Text, hf?.Text, hf is null ? null : _options.FileName })
            if (text is not null && StampPlanner.FirstUnsupported(text) is { } c)
                error ??= string.Format(Strings.Stamp_UnsupportedChar, c);

        // Vorschau: Die Nummer der Vorschauseite ergibt sich aus ihrer Stellung in der Auswahl
        DrawWatermark(wm);
        int number = hf?.StartNumber ?? 1, total = number + Math.Max(count, 1) - 1;
        if (error is null && hf is not null)
        {
            var pages = PageRanges.ParseFlat(_ranges.Text, _options.PageCount).Distinct().Order().ToList();
            int k = pages.IndexOf(_options.CurrentPage);
            number += Math.Max(k, 0);
        }
        DrawHeader(hf, hf is null ? "" : StampPlanner.Expand(hf.Text, number, total, _now, _options.FileName));

        if (error is null)
        {
            _summary.Text = string.Format(count == 1 ? Strings.Stamp_SummaryOne : Strings.Stamp_SummaryMany, count)
                            + (hf is not null && !PageInRange() ? "\n" + Strings.Stamp_PreviewPageNotChosen : "");
            _summary.ClearValue(TextBlock.ForegroundProperty);
        }
        else
        {
            _summary.Text = error;
            _summary.Foreground = new SolidColorBrush(Color.Parse("#D13438"));
        }
        _ok.IsEnabled = error is null;
    }

    private bool PageInRange()
    {
        try { return PageRanges.ParseFlat(_ranges.Text, _options.PageCount).Contains(_options.CurrentPage); }
        catch (FormatException) { return false; }
    }

    private void DrawWatermark(WatermarkSettings? wm)
    {
        _wmPreview.IsVisible = wm is not null && !string.IsNullOrWhiteSpace(wm.Text);
        if (!_wmPreview.IsVisible) return;
        var stamp = StampPlanner.Watermark(wm!, _options.PageWidth, _options.PageHeight);
        _wmPreview.Text = stamp.Text;
        _wmPreview.FontSize = 100;
        _wmPreview.Measure(Size.Infinity);
        double natural = Math.Max(_wmPreview.DesiredSize.Width, 1);
        _wmPreview.FontSize = 100 * stamp.FitWidth * _scale / natural;
        _wmPreview.Foreground = new SolidColorBrush(Color.FromRgb(stamp.Color.R, stamp.Color.G, stamp.Color.B));
        _wmPreview.Opacity = stamp.Opacity;
        _wmPreview.Measure(Size.Infinity);
        var size = _wmPreview.DesiredSize;
        Canvas.SetLeft(_wmPreview, stamp.Anchor.X * _scale - size.Width / 2);
        Canvas.SetTop(_wmPreview, stamp.Anchor.Y * _scale - size.Height / 2);
        _wmPreview.RenderTransform = new RotateTransform(-stamp.Angle);
    }

    private void DrawHeader(HeaderFooterSettings? hf, string text)
    {
        _hfPreview.IsVisible = hf is not null && text.Trim().Length > 0;
        if (!_hfPreview.IsVisible) return;
        var stamp = StampPlanner.HeaderFooter(hf!, _options.PageWidth, _options.PageHeight, text.Trim());
        _hfPreview.Text = stamp.Text;
        _hfPreview.FontSize = Math.Max(1, stamp.FontSize * _scale);
        _hfPreview.Foreground = new SolidColorBrush(Color.FromRgb(stamp.Color.R, stamp.Color.G, stamp.Color.B));
        _hfPreview.Measure(Size.Infinity);
        double w = _hfPreview.DesiredSize.Width;
        double x = stamp.Anchor.X * _scale - stamp.Align switch { StampAlign.Left => 0, StampAlign.Right => w, _ => w / 2 };
        // Grundlinie liegt etwa 0,9 × Schriftgröße unter der Oberkante des TextBlocks
        Canvas.SetLeft(_hfPreview, x);
        Canvas.SetTop(_hfPreview, stamp.Anchor.Y * _scale - _hfPreview.FontSize * 0.9);
    }

    private static int ColorIndex(PdfColor? color, int fallback)
    {
        if (color is not { } c) return fallback;
        int i = Array.FindIndex(Colors, x => x.Color == c);
        return i >= 0 ? i : fallback;
    }

    private static ComboBox Combo(string name, string[] items, int selected) =>
        new() { Name = name, ItemsSource = items, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 13.5 };

    private static NumericUpDown Number(string name, decimal min, decimal max, decimal value) =>
        new() { Name = name, Minimum = min, Maximum = max, Increment = 1, Value = value, FormatString = "0", Width = 120, FontSize = 13.5, HorizontalAlignment = HorizontalAlignment.Left };

    private static Control WithUnit(Control box, string unit) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 6,
        Children = { box, new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Opacity = 0.7 } },
    };

    private static Grid Row(string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("130,*") };
        grid.Children.Add(new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12.5, FontWeight = FontWeight.SemiBold };
}
