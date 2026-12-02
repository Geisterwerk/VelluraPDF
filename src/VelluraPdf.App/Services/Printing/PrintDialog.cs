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
/// Druckdialog mit Vorschau: links das Blatt Papier, wie es aus dem Drucker kommt (Ränder, Drehung, Verkleinerung),
/// rechts Drucker, Seiten, Kopien und Ausrichtung. Die Vorschau zeigt die Druckfassung (Formularfelder eingebrannt).
/// </summary>
public sealed class PrintDialog
{
    private readonly PrintRequest _request;
    private readonly IPrintDocument _copy;
    private readonly IPrinterBackend _backend;
    private readonly Panel _previewHost;
    private readonly Border _paper;
    private readonly Canvas _sheet;
    private readonly TextBlock _paperError;
    private PaperMetrics _metrics = Cups.Metrics((595, 842), false);
    private IReadOnlyList<int>? _pages;
    private int _previewIndex;
    private int _previewVersion, _paperVersion;
    private bool _paperLoading;
    private PrintJob? _result;

    public Window Window { get; }
    public ComboBox Printer { get; }
    public Button PrinterSettings { get; }
    public RadioButton AllPages { get; }
    public RadioButton CurrentPage { get; }
    public RadioButton PageRange { get; }
    public TextBox RangeText { get; }
    public TextBlock Hint { get; }
    public NumericUpDown Copies { get; }
    public CheckBox Collate { get; }
    public RadioButton Portrait { get; }
    public RadioButton Landscape { get; }
    public TextBlock Summary { get; }
    public Image Preview { get; }
    public TextBlock PreviewLabel { get; }
    public Button PreviousPage { get; }
    public Button NextPage { get; }
    public Button PrintButton { get; }
    public Button CancelButton { get; }

    /// <summary>Für Tests: Anzahl fertig gezeichneter Vorschaubilder.</summary>
    public int PreviewRenders { get; private set; }

    public PrintDialog(PrintRequest request, IPrintDocument copy, IPrinterBackend backend, PrinterList printers)
    {
        _request = request;
        _copy = copy;
        _backend = backend;

        Window = DialogService.CreateDialogWindow("Drucken", 960);
        Window.SizeToContent = SizeToContent.Manual;
        Window.Height = 680;
        Window.MinWidth = 760;
        Window.MinHeight = 540;
        Window.CanResize = true;

        // ---------------------------------------------------------- Vorschau (links)
        Preview = new Image { Stretch = Stretch.Fill };
        _sheet = new Canvas { Children = { Preview } };
        _paper = new Border
        {
            Background = Brushes.White,
            BoxShadow = BoxShadows.Parse("0 2 12 0 #38000000"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _sheet,
            ClipToBounds = true,
        };
        _paperError = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = new SolidColorBrush(Color.Parse("#D13438")), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24, 0), IsVisible = false };
        _previewHost = new Panel { Children = { _paper } };
        _previewHost.SizeChanged += (_, _) => RefreshPreview();
        _previewHost.PointerWheelChanged += (_, e) => { Navigate(e.Delta.Y < 0 ? 1 : -1); e.Handled = true; };

        PreviousPage = NavButton("M15.41,16.58L10.83,12L15.41,7.41L14,6L8,12L14,18L15.41,16.58Z", "Vorherige Seite (Bild ↑)");
        NextPage = NavButton("M8.59,16.58L13.17,12L8.59,7.41L10,6L16,12L10,18L8.59,16.58Z", "Nächste Seite (Bild ↓)");
        PreviousPage.Click += (_, _) => Navigate(-1);
        NextPage.Click += (_, _) => Navigate(1);
        PreviewLabel = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, MinWidth = 150, TextAlignment = TextAlignment.Center };
        var nav = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 14), Children = { PreviousPage, PreviewLabel, NextPage } };

        var left = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto") };
        Grid.SetRow(_previewHost, 0);
        Grid.SetRow(_paperError, 1);
        Grid.SetRow(nav, 2);
        left.Children.AddRange([_previewHost, _paperError, nav]);
        var leftBorder = new Border { Child = left };
        leftBorder.Bind(Border.BackgroundProperty, leftBorder.GetResourceObservable("CanvasBrush"));

        // ---------------------------------------------------------- Einstellungen (rechts)
        var body = new StackPanel { Spacing = 14 };
        Summary = new TextBlock { FontSize = 12.5 };
        Summary.Bind(TextBlock.ForegroundProperty, Summary.GetResourceObservable("SubtleTextBrush"));
        body.Children.Add(new StackPanel { Spacing = 2, Children = { new TextBlock { Text = "Drucken", FontSize = 17, FontWeight = FontWeight.SemiBold }, Summary } });

        Printer = new ComboBox { ItemsSource = printers.Names, HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 13.5 };
        Printer.SelectedItem = printers.Default is { } d && printers.Names.Contains(d) ? d : printers.Names[0];
        Printer.SelectionChanged += (_, _) => RefreshPaper();
        PrinterSettings = new Button { Content = "Druckereinstellungen …", FontSize = 12.5, Padding = new Thickness(10, 4), CornerRadius = new CornerRadius(6), IsVisible = backend.HasPrinterSettings };
        ToolTip.SetTip(PrinterSettings, "Einstellungen des Druckertreibers, z. B. Papierformat, Farbe oder beidseitiger Druck");
        PrinterSettings.Click += async (_, _) => await ShowPrinterSettings();
        body.Children.Add(Section("Drucker", Printer, PrinterSettings));

        int pageCount = request.PageCount;
        AllPages = new RadioButton { Content = $"Alle Seiten ({pageCount})", GroupName = "printPages", IsChecked = true, FontSize = 13.5 };
        CurrentPage = new RadioButton { Content = $"Aktuelle Seite ({request.CurrentPage + 1})", GroupName = "printPages", FontSize = 13.5 };
        PageRange = new RadioButton { Content = "Seiten:", GroupName = "printPages", FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        RangeText = new TextBox { PlaceholderText = "z. B. 1-3, 5, 8-", FontSize = 13.5, Width = 170, Margin = new Thickness(8, 0, 0, 0) };
        RangeText.GotFocus += (_, _) => PageRange.IsChecked = true;
        RangeText.TextChanged += (_, _) => UpdatePages();
        foreach (var rb in new[] { AllPages, CurrentPage, PageRange }) rb.IsCheckedChanged += (_, _) => { if (rb.IsChecked == true) UpdatePages(); };
        Hint = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        body.Children.Add(Section("Seiten", AllPages, CurrentPage, new StackPanel { Orientation = Orientation.Horizontal, Children = { PageRange, RangeText } }, Hint));

        Copies = new NumericUpDown { Minimum = 1, Maximum = 999, Increment = 1, Value = 1, FormatString = "0", Width = 130, FontSize = 13.5, HorizontalAlignment = HorizontalAlignment.Left };
        Collate = new CheckBox { Content = "Sortieren (1, 2, 3 – 1, 2, 3)", IsChecked = true, IsEnabled = false, FontSize = 13.5 };
        Copies.ValueChanged += (_, _) => { Collate.IsEnabled = CopyCount > 1; UpdateSummary(); };
        body.Children.Add(Section("Kopien", Copies, Collate));

        var (w0, h0) = copy.PageSize(Math.Clamp(request.CurrentPage, 0, pageCount - 1));
        Portrait = new RadioButton { Content = "Hochformat", GroupName = "printOrientation", IsChecked = w0 <= h0, FontSize = 13.5 };
        Landscape = new RadioButton { Content = "Querformat", GroupName = "printOrientation", IsChecked = w0 > h0, FontSize = 13.5, Margin = new Thickness(18, 0, 0, 0) };
        Landscape.IsCheckedChanged += (_, _) => RefreshPaper();
        body.Children.Add(Section("Ausrichtung", new StackPanel { Orientation = Orientation.Horizontal, Children = { Portrait, Landscape } }));

        PrintButton = new Button { Content = "Drucken", MinWidth = 110, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8), IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        PrintButton.Classes.Add("accent");
        PrintButton.Click += (_, _) => Confirm();
        CancelButton = new Button { Content = "Abbrechen", MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8), IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        CancelButton.Click += (_, _) => Window.Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(24, 12, 24, 20), Children = { PrintButton, CancelButton } };

        var right = new DockPanel { Width = 340 };
        DockPanel.SetDock(buttons, Dock.Bottom);
        right.Children.Add(buttons);
        right.Children.Add(new ScrollViewer { Content = new Border { Padding = new Thickness(24, 22, 24, 8), Child = body } });

        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(right, 1);
        root.Children.AddRange([leftBorder, right]);
        Window.Content = root;
        Window.KeyDown += OnKeyDown;

        UpdatePages();
        RefreshPaper();
    }

    public async Task<PrintJob?> ShowAsync(Window owner)
    {
        await Window.ShowDialog(owner);
        _previewVersion++; // laufende Vorschau verwerfen
        if (Preview.Source is IDisposable old) { Preview.Source = null; old.Dispose(); }
        return _result;
    }

    private int CopyCount => (int)Math.Max(1, Copies.Value ?? 1);
    private bool IsLandscape => Landscape.IsChecked == true;
    private string SelectedPrinter => (string)Printer.SelectedItem!;

    private void Confirm()
    {
        if (_pages is not { Count: > 0 } || _paperLoading) return;
        _result = new PrintJob(SelectedPrinter, _pages, CopyCount, Collate.IsChecked == true, IsLandscape);
        Window.Close();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Window.Close(); e.Handled = true; return; }
        if (e.Source is TextBox) return; // Pfeiltasten gehören dem Eingabefeld
        if (e.Key is Key.PageDown or Key.Right) { Navigate(1); e.Handled = true; }
        else if (e.Key is Key.PageUp or Key.Left) { Navigate(-1); e.Handled = true; }
    }

    private void Navigate(int delta)
    {
        if (_pages is not { Count: > 0 }) return;
        int next = Math.Clamp(_previewIndex + delta, 0, _pages.Count - 1);
        if (next == _previewIndex) return;
        _previewIndex = next;
        RefreshPreview();
    }

    // ---------------------------------------------------------- Seitenauswahl
    private IReadOnlyList<int> ParsePages()
    {
        if (CurrentPage.IsChecked == true) return [_request.CurrentPage];
        if (PageRange.IsChecked == true) return PageRanges.ParseFlat(RangeText.Text, _request.PageCount).Distinct().Order().ToArray();
        return Enumerable.Range(0, _request.PageCount).ToArray();
    }

    private void UpdatePages()
    {
        string? error = null;
        int? keep = _pages is { Count: > 0 } ? _pages[_previewIndex] : null;
        try
        {
            _pages = ParsePages();
            if (_pages.Count == 0) error = "Bitte mindestens eine Seite angeben.";
        }
        catch (FormatException e)
        {
            _pages = null;
            error = e.Message;
        }
        if (error is not null) _pages = null;
        // Möglichst dieselbe Seite in der Vorschau behalten.
        _previewIndex = _pages is { } p && keep is { } k && p.Contains(k) ? p.ToList().IndexOf(k) : 0;

        Hint.Text = error ?? "";
        Hint.IsVisible = error is not null;
        Hint.Foreground = new SolidColorBrush(Color.Parse("#D13438"));
        UpdateSummary();
        RefreshPreview();
    }

    private void UpdateSummary()
    {
        PrintButton.IsEnabled = _pages is { Count: > 0 } && !_paperLoading;
        if (_pages is not { Count: > 0 } pages) { Summary.Text = " "; return; }
        int sheets = pages.Count * CopyCount;
        Summary.Text = $"{sheets} {(sheets == 1 ? "Blatt" : "Blätter")} Papier";
    }

    // ---------------------------------------------------------- Drucker
    private async void RefreshPaper()
    {
        int version = ++_paperVersion;
        _paperLoading = true;
        UpdateSummary();
        string printer = SelectedPrinter;
        bool landscape = IsLandscape;
        try
        {
            var metrics = await _backend.GetPaperAsync(printer, landscape);
            if (version != _paperVersion) return;
            _metrics = metrics;
            _paperError.IsVisible = false;
        }
        catch (Exception e)
        {
            if (version != _paperVersion) return;
            _metrics = Cups.Metrics(landscape ? (842, 595) : (595, 842), false);
            _paperError.Text = e is PrintException ? e.Message : $"Der Drucker „{printer}“ antwortet nicht.";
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
            var landscape = await _backend.ShowPrinterSettingsAsync(Window, SelectedPrinter, IsLandscape);
            if (landscape is not { } l) return;
            if (l != IsLandscape) (l ? Landscape : Portrait).IsChecked = true; // lädt das Papier neu
            else RefreshPaper(); // Papierformat kann sich geändert haben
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
        if (_pages is not { Count: > 0 } pages)
        {
            _paper.IsVisible = false;
            PreviewLabel.Text = "Keine Seiten ausgewählt";
            PreviousPage.IsEnabled = NextPage.IsEnabled = false;
            return;
        }
        _previewIndex = Math.Clamp(_previewIndex, 0, pages.Count - 1);
        int page = pages[_previewIndex];
        PreviewLabel.Text = pages.Count == _request.PageCount
            ? $"Seite {page + 1} von {pages.Count}"
            : $"Seite {page + 1}  ·  {_previewIndex + 1} von {pages.Count}";
        PreviousPage.IsEnabled = _previewIndex > 0;
        NextPage.IsEnabled = _previewIndex < pages.Count - 1;

        var paper = _metrics;
        double availW = _previewHost.Bounds.Width - 56, availH = _previewHost.Bounds.Height - 40;
        if (availW < 20 || availH < 20) return; // noch kein Layout
        double view = Math.Min(availW / paper.PaperWidth, availH / paper.PaperHeight);
        double scaling = Window.RenderScaling;
        try
        {
            var (bitmap, place) = await Task.Run(() =>
            {
                var (w, h) = _copy.PageSize(page);
                var p = PrintLayout.Place(w, h, paper);
                double scale = p.Width * view * scaling / (p.Rotate ? h : w);
                return (App.ToBitmap(_copy.Render(page, scale, p.Rotate)), p);
            });
            if (version != _previewVersion) { bitmap.Dispose(); return; }
            _paper.Width = paper.PaperWidth * view;
            _paper.Height = paper.PaperHeight * view;
            Canvas.SetLeft(Preview, (paper.PrintableX + place.X) * view);
            Canvas.SetTop(Preview, (paper.PrintableY + place.Y) * view);
            Preview.Width = place.Width * view;
            Preview.Height = place.Height * view;
            var old = Preview.Source as IDisposable;
            Preview.Source = bitmap;
            old?.Dispose();
            _paper.IsVisible = true;
            PreviewRenders++;
        }
        catch (Exception)
        {
            // Dialog geschlossen (Druckfassung freigegeben) oder Seite defekt: Vorschau bleibt leer.
        }
    }

    // ---------------------------------------------------------- Hilfen
    private static StackPanel Section(string title, params Control[] content)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeight.SemiBold });
        panel.Children.AddRange(content);
        return panel;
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
