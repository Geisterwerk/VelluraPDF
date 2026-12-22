using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services.Printing;

/// <summary>
/// Druckdialog mit Vorschau: links das Blatt Papier, wie es aus dem Drucker kommt (Ränder, Drehung, Skalierung,
/// mehrere Seiten pro Blatt, Graustufen), rechts die Einstellungen – oben die häufigen, darunter aufklappbar
/// „Weitere Einstellungen“. Die Vorschau zeigt die Druckfassung (Formularfelder eingebrannt).
/// </summary>
public sealed class PrintDialog
{
    private static bool s_moreExpanded;

    private readonly PrintRequest _request;
    private readonly IPrintDocument _copy;
    private readonly IPrinterBackend _backend;
    private readonly Panel _previewHost;
    private readonly Border _paper;
    private readonly Canvas _sheet;
    private readonly TextBlock _paperError;
    private readonly StackPanel _more;
    private readonly Control _percentRow;
    private PaperMetrics _metrics = Cups.Metrics((595, 842), false);
    private PrinterCapabilities? _caps;
    private IReadOnlyList<int>? _pages;
    private IReadOnlyList<IReadOnlyList<int>> _sheets = [];
    private int _sheetIndex;
    private int _previewVersion, _paperVersion, _capsVersion;
    private bool _paperLoading, _updating;
    private PrintJob? _result;

    public Window Window { get; }
    public ComboBox Printer { get; }
    public Button PrinterSettings { get; }
    public ComboBox PagesMode { get; }
    public TextBox RangeText { get; }
    public TextBlock Hint { get; }
    public NumericUpDown Copies { get; }
    public CheckBox Collate { get; }
    public ComboBox Orientation { get; }
    public ComboBox ColorMode { get; }
    public Button MoreSettings { get; }
    public ComboBox Paper { get; }
    public ComboBox PagesPerSheet { get; }
    public ComboBox Scaling { get; }
    public NumericUpDown ScalePercent { get; }
    public ComboBox Duplex { get; }
    public TextBlock Summary { get; }
    public TextBlock PreviewLabel { get; }
    public Button PreviousPage { get; }
    public Button NextPage { get; }
    public Button PrintButton { get; }
    public Button CancelButton { get; }

    /// <summary>Bilder der Seiten auf dem aktuell gezeigten Blatt.</summary>
    public IReadOnlyList<Image> PreviewImages => _sheet.Children.OfType<Image>().ToArray();
    /// <summary>Für Tests: Anzahl fertig gezeichneter Vorschau-Blätter.</summary>
    public int PreviewRenders { get; private set; }

    public PrintDialog(PrintRequest request, IPrintDocument copy, IPrinterBackend backend, PrinterList printers)
    {
        _request = request;
        _copy = copy;
        _backend = backend;

        Window = DialogService.CreateDialogWindow(Strings.Print_Title, 980);
        Window.SizeToContent = SizeToContent.Manual;
        Window.Height = 700;
        Window.MinWidth = 780;
        Window.MinHeight = 560;
        Window.CanResize = true;

        // ---------------------------------------------------------- Vorschau (links)
        _sheet = new Canvas();
        _paper = new Border
        {
            Background = Brushes.White,
            BoxShadow = BoxShadows.Parse("0 2 12 0 #38000000"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _sheet,
            ClipToBounds = true,
        };
        // Steht über dem weißen Blatt der Vorschau: in beiden Designs dunkles Rot
        _paperError = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = new SolidColorBrush(Color.Parse("#C42B30")), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24, 0), IsVisible = false };
        _previewHost = new Panel { Children = { _paper } };
        _previewHost.SizeChanged += (_, _) => RefreshPreview();
        _previewHost.PointerWheelChanged += (_, e) => { Navigate(e.Delta.Y < 0 ? 1 : -1); e.Handled = true; };

        PreviousPage = NavButton("M15.41,16.58L10.83,12L15.41,7.41L14,6L8,12L14,18L15.41,16.58Z", Strings.Print_PreviousSheetTip);
        NextPage = NavButton("M8.59,16.58L13.17,12L8.59,7.41L10,6L16,12L10,18L8.59,16.58Z", Strings.Print_NextSheetTip);
        PreviousPage.Click += (_, _) => Navigate(-1);
        NextPage.Click += (_, _) => Navigate(1);
        PreviewLabel = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, MinWidth = 170, TextAlignment = TextAlignment.Center };
        var nav = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 14), Children = { PreviousPage, PreviewLabel, NextPage } };

        var left = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto") };
        Grid.SetRow(_paperError, 1);
        Grid.SetRow(nav, 2);
        left.Children.AddRange([_previewHost, _paperError, nav]);
        var leftBorder = new Border { Child = left };
        leftBorder.Bind(Border.BackgroundProperty, leftBorder.GetResourceObservable("CanvasBrush"));

        // ---------------------------------------------------------- Einstellungen (rechts)
        Summary = new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 4) };
        header.Children.Add(new TextBlock { Text = Strings.Print_Title, FontSize = 18, FontWeight = FontWeight.SemiBold });
        Grid.SetColumn(Summary, 1);
        header.Children.Add(Summary);

        Printer = Combo(printers.Names);
        Printer.SelectedItem = printers.Default is { } d && printers.Names.Contains(d) ? d : printers.Names[0];
        Printer.SelectionChanged += (_, _) => LoadCapabilities();
        PrinterSettings = new Button { Content = Strings.Print_PrinterSettings, FontSize = 12.5, Padding = new Thickness(10, 4), CornerRadius = new CornerRadius(6), IsVisible = backend.HasPrinterSettings, HorizontalAlignment = HorizontalAlignment.Left };
        ToolTip.SetTip(PrinterSettings, Strings.Print_PrinterSettingsTip);
        PrinterSettings.Click += async (_, _) => await ShowPrinterSettings();

        PagesMode = Combo(new[] { Strings.Print_PagesAll, string.Format(Strings.Print_PagesCurrent, request.CurrentPage + 1), Strings.Print_Custom });
        PagesMode.SelectedIndex = 0;
        RangeText = new TextBox { PlaceholderText = Strings.Print_RangePlaceholder, FontSize = 13.5, IsVisible = false };
        RangeText.TextChanged += (_, _) => UpdatePages();
        PagesMode.SelectionChanged += (_, _) =>
        {
            RangeText.IsVisible = PagesMode.SelectedIndex == 2;
            if (RangeText.IsVisible) RangeText.Focus();
            UpdatePages();
        };
        Hint = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false, Classes = { "error" } };

        Copies = new NumericUpDown { Minimum = 1, Maximum = 999, Increment = 1, Value = 1, FormatString = "0", Width = 130, FontSize = 13.5, HorizontalAlignment = HorizontalAlignment.Left };
        Collate = new CheckBox { Content = Strings.Print_Collate, IsChecked = true, IsVisible = false, FontSize = 13.5 };
        ToolTip.SetTip(Collate, Strings.Print_CollateTip);
        Copies.ValueChanged += (_, _) => { UpdateCollate(); UpdateSummary(); };

        var (w0, h0) = copy.PageSize(Math.Clamp(request.CurrentPage, 0, request.PageCount - 1));
        Orientation = Combo(new[] { Strings.Print_Portrait, Strings.Print_Landscape });
        Orientation.SelectedIndex = w0 > h0 ? 1 : 0;
        Orientation.SelectionChanged += (_, _) => { if (!_updating) RefreshPaper(); };

        ColorMode = Combo(new[] { Strings.Print_Color, Strings.Print_BlackWhite });
        ColorMode.SelectedIndex = 0;
        ColorMode.SelectionChanged += (_, _) => { if (!_updating) RefreshPreview(); };

        Paper = Combo(Array.Empty<PaperInfo>());
        Paper.SelectionChanged += (_, _) => { if (!_updating) RefreshPaper(); };
        PagesPerSheet = Combo(SheetLayout.PagesPerSheetChoices);
        PagesPerSheet.SelectedIndex = 0;
        PagesPerSheet.SelectionChanged += (_, _) => { Scaling!.IsEnabled = PagesPerSheetValue == 1; UpdatePages(); };
        Scaling = Combo(new[] { Strings.Print_ScaleDefault, Strings.Print_ScaleFit, Strings.Print_Custom });
        Scaling.SelectedIndex = 0;
        ToolTip.SetTip(Scaling, Strings.Print_ScaleTip);
        ScalePercent = new NumericUpDown { Minimum = 10, Maximum = 400, Increment = 5, Value = 100, FormatString = "0", Width = 130, FontSize = 13.5, HorizontalAlignment = HorizontalAlignment.Left };
        ScalePercent.ValueChanged += (_, _) => RefreshPreview();
        _percentRow = Row("", new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Children = { ScalePercent, new TextBlock { Text = "%", FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center } } });
        _percentRow.IsVisible = false;
        Scaling.SelectionChanged += (_, _) => { _percentRow.IsVisible = Scaling.SelectedIndex == 2; RefreshPreview(); };
        Duplex = Combo(new[] { Strings.Print_DuplexOff, Strings.Print_DuplexLongEdge, Strings.Print_DuplexShortEdge });
        Duplex.SelectedIndex = 0;
        Duplex.SelectionChanged += (_, _) => { UpdateCollate(); UpdateSummary(); };

        _more = new StackPanel
        {
            Spacing = 12,
            IsVisible = s_moreExpanded,
            Children = { Row(Strings.Print_Paper, Paper), Row(Strings.Print_PagesPerSheet, PagesPerSheet), Row(Strings.Print_Scale, Scaling), _percentRow, Row(Strings.Print_Duplex, Duplex) },
        };
        var chevron = new PathIcon { Width = 14, Height = 14, Data = StreamGeometry.Parse("M7.41,8.58L12,13.17L16.59,8.58L18,10L12,16L6,10L7.41,8.58Z") };
        chevron.RenderTransform = new RotateTransform(s_moreExpanded ? 180 : 0);
        var moreContent = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        moreContent.Children.Add(new TextBlock { Text = Strings.Print_MoreSettings, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(chevron, 1);
        moreContent.Children.Add(chevron);
        MoreSettings = new Button { Content = moreContent, Background = Brushes.Transparent, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0, 8), CornerRadius = new CornerRadius(6) };
        MoreSettings.Click += (_, _) =>
        {
            s_moreExpanded = _more.IsVisible = !_more.IsVisible;
            chevron.RenderTransform = new RotateTransform(_more.IsVisible ? 180 : 0);
        };

        var divider = new Border { Height = 1, Margin = new Thickness(0, 4) };
        divider.Bind(Border.BackgroundProperty, divider.GetResourceObservable("DividerBrush"));
        var body = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                header,
                Row(Strings.Print_Printer, Printer), Row("", PrinterSettings),
                Row(Strings.Print_Pages, PagesMode), Row("", RangeText), Row("", Hint),
                Row(Strings.Print_Copies, Copies), Row("", Collate),
                Row(Strings.Print_Layout, Orientation),
                Row(Strings.Print_Color, ColorMode),
                divider, MoreSettings, _more,
            },
        };
        // Leere Zeilen (Knopf/Feld unsichtbar) nicht als Abstand zählen
        foreach (var row in body.Children.OfType<Grid>().Where(g => g.Tag is Control))
            row.Bind(Visual.IsVisibleProperty, ((Control)row.Tag!).GetObservable(Visual.IsVisibleProperty));

        PrintButton = new Button { Content = Strings.Print_PrintButton, MinWidth = 110, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8), IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        PrintButton.Classes.Add("accent");
        PrintButton.Click += (_, _) => Confirm();
        CancelButton = new Button { Content = Strings.Common_Cancel, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8), IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        CancelButton.Click += (_, _) => Window.Close();
        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(24, 12, 24, 20), Children = { PrintButton, CancelButton } };

        var right = new DockPanel { Width = 390 };
        DockPanel.SetDock(buttons, Dock.Bottom);
        right.Children.Add(buttons);
        right.Children.Add(new ScrollViewer { Content = new Border { Padding = new Thickness(24, 20, 24, 8), Child = body } });

        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(right, 1);
        root.Children.AddRange([leftBorder, right]);
        Window.Content = root;
        Window.KeyDown += OnKeyDown;

        UpdatePages();
        LoadCapabilities();
    }

    public async Task<PrintJob?> ShowAsync(Window owner)
    {
        await Window.ShowDialog(owner);
        _previewVersion++; // laufende Vorschau verwerfen
        ClearSheet();
        return _result;
    }

    // ---------------------------------------------------------- aktuelle Auswahl
    private int CopyCount => (int)Math.Max(1, Copies.Value ?? 1);
    private int PagesPerSheetValue => PagesPerSheet.SelectedItem is int n ? n : 1;
    private string SelectedPrinter => (string)Printer.SelectedItem!;
    private DuplexMode DuplexValue => Duplex.SelectedIndex switch { 1 => DuplexMode.LongEdge, 2 => DuplexMode.ShortEdge, _ => DuplexMode.Off };

    private PrinterSettings CurrentSettings() => new(
        SelectedPrinter, Orientation.SelectedIndex == 1, (Paper.SelectedItem as PaperInfo)?.Id, ColorMode.SelectedIndex == 1, DuplexValue);

    private SheetLayout CurrentLayout() => new(
        PagesPerSheetValue,
        PagesPerSheetValue > 1 ? PrintScaling.Fit : Scaling.SelectedIndex switch { 1 => PrintScaling.Fit, 2 => PrintScaling.Custom, _ => PrintScaling.ShrinkOnly },
        (int)(ScalePercent.Value ?? 100));

    private void Confirm()
    {
        if (_pages is not { Count: > 0 } || _paperLoading) return;
        bool duplex = DuplexValue != DuplexMode.Off;
        _result = new PrintJob(CurrentSettings(), _pages, CopyCount, duplex || Collate.IsChecked == true, CurrentLayout());
        Window.Close();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Window.Close(); e.Handled = true; return; }
        if (e.Source is TextBox) return; // Pfeiltasten gehören dem Eingabefeld
        if (e.Key == Key.PageDown) { Navigate(1); e.Handled = true; }
        else if (e.Key == Key.PageUp) { Navigate(-1); e.Handled = true; }
    }

    private void Navigate(int delta)
    {
        if (_sheets.Count == 0) return;
        int next = Math.Clamp(_sheetIndex + delta, 0, _sheets.Count - 1);
        if (next == _sheetIndex) return;
        _sheetIndex = next;
        RefreshPreview();
    }

    // ---------------------------------------------------------- Seitenauswahl
    private IReadOnlyList<int> ParsePages() => PagesMode.SelectedIndex switch
    {
        1 => [_request.CurrentPage],
        2 => PageRanges.ParseFlat(RangeText.Text, _request.PageCount).Distinct().Order().ToArray(),
        _ => Enumerable.Range(0, _request.PageCount).ToArray(),
    };

    private void UpdatePages()
    {
        string? error = null;
        int? keep = _sheets.Count > 0 ? _sheets[Math.Min(_sheetIndex, _sheets.Count - 1)][0] : null;
        try
        {
            _pages = ParsePages();
            if (_pages.Count == 0) error = Strings.Print_NoPagesError;
        }
        catch (FormatException e)
        {
            error = e.Message;
        }
        if (error is not null) _pages = null;
        _sheets = _pages is null ? [] : PrintLayout.Sheets(_pages, PagesPerSheetValue);
        // Möglichst dieselbe Seite in der Vorschau behalten.
        int index = keep is { } k ? _sheets.ToList().FindIndex(s => s.Contains(k)) : -1;
        _sheetIndex = Math.Max(0, index);

        Hint.Text = error ?? "";
        Hint.IsVisible = error is not null;
        UpdateSummary();
        RefreshPreview();
    }

    private void UpdateCollate()
    {
        bool duplex = DuplexValue != DuplexMode.Off;
        Collate.IsVisible = CopyCount > 1;
        Collate.IsEnabled = !duplex; // beidseitig wird immer sortiert
        if (duplex) Collate.IsChecked = true;
    }

    private void UpdateSummary()
    {
        PrintButton.IsEnabled = _pages is { Count: > 0 } && !_paperLoading;
        if (_pages is not { Count: > 0 } pages) { Summary.Text = ""; return; }
        int sheets = PrintLayout.SheetCount(pages.Count, CurrentLayout(), CopyCount, DuplexValue != DuplexMode.Off);
        Summary.Text = string.Format(sheets == 1 ? Strings.Print_SheetsOne : Strings.Print_SheetsMany, sheets);
    }

    // ---------------------------------------------------------- Drucker
    private async void LoadCapabilities()
    {
        int version = ++_capsVersion;
        _paperLoading = true;
        UpdateSummary();
        string printer = SelectedPrinter;
        PrinterCapabilities caps;
        try { caps = await _backend.GetCapabilitiesAsync(printer); }
        catch (Exception) { caps = new PrinterCapabilities([], null, true, false, false); }
        if (version != _capsVersion) return;
        _caps = caps;
        _updating = true;
        try
        {
            Paper.ItemsSource = caps.Papers;
            Paper.SelectedItem = caps.Papers.FirstOrDefault(p => p.Id == caps.DefaultPaper) ?? caps.Papers.FirstOrDefault();
            Paper.IsEnabled = caps.Papers.Count > 0;
            ColorMode.IsEnabled = caps.Color;
            ColorMode.SelectedIndex = caps.DefaultMonochrome || !caps.Color ? 1 : 0;
            Duplex.IsEnabled = caps.Duplex;
            if (!caps.Duplex) Duplex.SelectedIndex = 0;
        }
        finally
        {
            _updating = false;
        }
        UpdateCollate();
        RefreshPaper();
    }

    private async void RefreshPaper()
    {
        if (_caps is null) return; // kommt nach dem Laden der Druckerdaten
        int version = ++_paperVersion;
        _paperLoading = true;
        UpdateSummary();
        var settings = CurrentSettings();
        try
        {
            var metrics = await _backend.GetPaperAsync(settings);
            if (version != _paperVersion) return;
            _metrics = metrics;
            _paperError.IsVisible = false;
        }
        catch (Exception e)
        {
            if (version != _paperVersion) return;
            _metrics = Cups.Metrics((595, 842), settings.Landscape);
            _paperError.Text = e is PrintException ? e.Message : string.Format(Strings.Print_PrinterNotResponding, settings.Printer);
            _paperError.IsVisible = true;
        }
        _paperLoading = false;
        UpdateSummary();
        RefreshPreview();
    }

    private async Task ShowPrinterSettings()
    {
        try
        {
            if (await _backend.ShowPrinterSettingsAsync(Window, CurrentSettings()) is not { } s) return;
            _updating = true;
            try
            {
                Orientation.SelectedIndex = s.Landscape ? 1 : 0;
                if (s.Paper is not null && _caps?.Papers.FirstOrDefault(p => p.Id == s.Paper) is { } paper) Paper.SelectedItem = paper;
                if (ColorMode.IsEnabled) ColorMode.SelectedIndex = s.Monochrome ? 1 : 0;
                if (Duplex.IsEnabled) Duplex.SelectedIndex = s.Duplex switch { DuplexMode.LongEdge => 1, DuplexMode.ShortEdge => 2, _ => 0 };
            }
            finally
            {
                _updating = false;
            }
            UpdateCollate();
            RefreshPaper();
        }
        catch (PrintException e)
        {
            _paperError.Text = e.Message;
            _paperError.IsVisible = true;
        }
    }

    // ---------------------------------------------------------- Vorschau
    private async void RefreshPreview()
    {
        int version = ++_previewVersion;
        if (_sheets.Count == 0)
        {
            _paper.IsVisible = false;
            PreviewLabel.Text = Strings.Print_NoPagesSelected;
            PreviousPage.IsEnabled = NextPage.IsEnabled = false;
            return;
        }
        _sheetIndex = Math.Clamp(_sheetIndex, 0, _sheets.Count - 1);
        var pages = _sheets[_sheetIndex];
        PreviewLabel.Text = PagesPerSheetValue > 1 ? string.Format(Strings.Print_PreviewSheetOf, _sheetIndex + 1, _sheets.Count)
            : _sheets.Count == _request.PageCount ? string.Format(Strings.Print_PreviewPageOf, pages[0] + 1, _sheets.Count)
            : string.Format(Strings.Print_PreviewPageIndexOf, pages[0] + 1, _sheetIndex + 1, _sheets.Count);
        PreviousPage.IsEnabled = _sheetIndex > 0;
        NextPage.IsEnabled = _sheetIndex < _sheets.Count - 1;

        var paper = _metrics;
        var layout = CurrentLayout();
        bool gray = ColorMode.SelectedIndex == 1;
        double availW = _previewHost.Bounds.Width - 56, availH = _previewHost.Bounds.Height - 40;
        if (availW < 20 || availH < 20) return; // noch kein Layout
        double view = Math.Min(availW / paper.PaperWidth, availH / paper.PaperHeight);
        double scaling = Window.RenderScaling;
        try
        {
            var rendered = await Task.Run(() =>
            {
                var sizes = pages.Select(_copy.PageSize).ToArray();
                var places = PrintLayout.PlaceSheet(sizes, paper, layout);
                return places.Select((p, i) =>
                {
                    var (w, h) = sizes[i];
                    double scale = p.Width * view * scaling / (p.Rotate ? h : w);
                    return (Bitmap: App.ToBitmap(_copy.Render(pages[i], scale, p.Rotate, gray)), Place: p);
                }).ToArray();
            });
            if (version != _previewVersion)
            {
                foreach (var r in rendered) r.Bitmap.Dispose();
                return;
            }
            ClearSheet();
            _paper.Width = paper.PaperWidth * view;
            _paper.Height = paper.PaperHeight * view;
            foreach (var (bitmap, place) in rendered)
            {
                var image = new Image { Source = bitmap, Stretch = Stretch.Fill, Width = place.Width * view, Height = place.Height * view };
                Canvas.SetLeft(image, (paper.PrintableX + place.X) * view);
                Canvas.SetTop(image, (paper.PrintableY + place.Y) * view);
                _sheet.Children.Add(image);
            }
            _paper.IsVisible = true;
            PreviewRenders++;
        }
        catch (Exception)
        {
            // Dialog geschlossen (Druckfassung freigegeben) oder Seite defekt: Vorschau bleibt, wie sie ist.
        }
    }

    private void ClearSheet()
    {
        foreach (var image in _sheet.Children.OfType<Image>())
            (image.Source as IDisposable)?.Dispose();
        _sheet.Children.Clear();
    }

    // ---------------------------------------------------------- Hilfen
    private static ComboBox Combo(System.Collections.IEnumerable items) =>
        new() { ItemsSource = items, HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 13.5 };

    /// <summary>Zeile „Beschriftung | Steuerelement“; leere Beschriftung = Fortsetzung der Zeile darüber.</summary>
    private static Grid Row(string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("120,*"), Tag = control };
        if (label.Length > 0)
            grid.Children.Add(new TextBlock { Text = label, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    private static Button NavButton(string chevron, string tip)
    {
        var b = new Button
        {
            Content = new PathIcon { Data = StreamGeometry.Parse(chevron), Width = 18, Height = 18 },
            Width = 36, Height = 32, Padding = new Thickness(0), CornerRadius = new CornerRadius(8),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(b, tip);
        return b;
    }
}
