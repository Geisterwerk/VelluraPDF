using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>
/// Gemeinsamer Aufbau der Dialoge „Wasserzeichen“ und „Kopf-/Fußzeile“: Vorschau der aktuellen Seite (angenähert mit
/// Arial statt Helvetica), Einstellungen der Unterklasse, Seitenauswahl, Zusammenfassung und Knöpfe.
/// </summary>
public abstract class StampDialogBase
{
    private const double PreviewMaxWidth = 280, PreviewMaxHeight = 380;
    protected const string PreviewFont = "Helvetica, Arial, Liberation Sans, sans-serif";

    /// <summary>Farben zur Auswahl (Name für die Anzeige, Wert).</summary>
    protected static (string Name, PdfColor Color)[] Colors =>
    [
        (Strings.Stamp_ColorGray, new PdfColor(128, 128, 128)),
        (Strings.Stamp_ColorRed, new PdfColor(210, 35, 35)),
        (Strings.Stamp_ColorBlue, new PdfColor(25, 90, 200)),
        (Strings.Stamp_ColorBlack, new PdfColor(0, 0, 0)),
    ];

    protected readonly StampDialogOptions Options;
    protected readonly double Scale;        // Vorschau-Pixel je Punkt
    protected readonly Canvas Overlay;      // Zeichenfläche über der Vorschauseite
    protected readonly DateTime Now = DateTime.Now;

    private readonly string _title;
    private readonly Window _window;
    private readonly TextBox _ranges;
    private readonly TextBlock _summary;
    private readonly Button _ok;
    private StampRequest? _result;

    protected StampDialogBase(StampDialogOptions options, string title)
    {
        Options = options;
        _title = title;
        _window = DialogService.CreateDialogWindow(title, 720);
        Scale = Math.Min(PreviewMaxWidth / options.PageWidth, PreviewMaxHeight / options.PageHeight);
        Overlay = new Canvas { Width = options.PageWidth * Scale, Height = options.PageHeight * Scale, ClipToBounds = true };
        _ranges = new TextBox { Name = "RangesBox", Text = options.Ranges, PlaceholderText = Strings.Split_RangesPlaceholder, FontSize = 13.5 };
        _ranges.TextChanged += (_, _) => Update();
        _summary = new TextBlock { Name = "StampSummary", TextWrapping = TextWrapping.Wrap, FontSize = 12.5, LineHeight = 18 };
        _ok = new Button
        {
            Name = "AddStampButton", Content = Strings.Stamp_Button, MinWidth = 110, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
    }

    /// <summary>Aus dem Konstruktor der Unterklasse aufrufen, sobald ihre Steuerelemente stehen.</summary>
    protected void Build(Control settings, Control focus)
    {
        double pw = Overlay.Width, ph = Overlay.Height;
        var preview = new Border
        {
            Width = pw, Height = ph, Background = Brushes.White, BoxShadow = BoxShadows.Parse("0 1 6 0 #2A000000"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Child = new Panel { Children = { new Image { Source = App.ToBitmap(Options.Preview), Width = pw, Height = ph, Stretch = Stretch.Fill }, Overlay } },
        };
        var previewColumn = new StackPanel
        {
            Spacing = 6, Width = PreviewMaxWidth,
            Children =
            {
                new Border { Height = PreviewMaxHeight, Child = preview },
                new TextBlock { Text = string.Format(Strings.Crop_PreviewOf, Options.CurrentPage + 1), FontSize = 12, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center },
            },
        };

        var all = new Button { Content = Strings.Crop_AllPages, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6), Margin = new Thickness(8, 0, 0, 0) };
        all.Click += (_, _) => _ranges.Text = Options.PageCount == 1 ? "1" : $"1-{Options.PageCount}";
        var rangeRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(all, Dock.Right);
        rangeRow.Children.Add(all);
        rangeRow.Children.Add(_ranges);
        var summaryBox = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10), Child = _summary };
        summaryBox.Bind(Border.BackgroundProperty, _window.GetResourceObservable("HoverBrush"));

        var column = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                settings,
                new Separator { Margin = new Thickness(0, 4) },
                new StackPanel { Spacing = 6, Children = { Label(Strings.Split_Pages), rangeRow } },
                summaryBox,
            },
        };
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 24 };
        columns.Children.Add(previewColumn);
        Grid.SetColumn(column, 1);
        columns.Children.Add(column);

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
                    new TextBlock { Text = _title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                    columns,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0), Children = { _ok, cancel } },
                },
            },
        };
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        _window.Opened += (_, _) => focus.Focus();
        Update();
    }

    /// <summary>Für Tests: das Fenster des Dialogs.</summary>
    public Window Window => _window;

    public async Task<StampRequest?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }

    /// <summary>Was „Hinzufügen“ liefern würde.</summary>
    public abstract StampRequest BuildRequest();

    protected string Ranges => _ranges.Text ?? "";

    /// <summary>Fehler in den eigenen Einstellungen (null = alles in Ordnung).</summary>
    protected abstract string? Validate();

    /// <summary>Vorschau zeichnen; <paramref name="number"/>/<paramref name="total"/>: Seitenzahl der Vorschauseite in der Auswahl.</summary>
    protected abstract void DrawPreview(int number, int total);

    /// <summary>Hinweis unter der Zusammenfassung (z. B. dass die Vorschauseite nicht zur Auswahl gehört).</summary>
    protected virtual string? Note(bool previewPageChosen) => null;

    /// <summary>Startnummer der Seitenzählung (Kopf-/Fußzeile); sonst 1.</summary>
    protected virtual int StartNumber => 1;

    protected void Update()
    {
        if (_window.Content is null) return; // noch im Aufbau
        string? error = null;
        List<int> pages = [];
        try { pages = PageRanges.ParseFlat(_ranges.Text, Options.PageCount).Distinct().Order().ToList(); }
        catch (FormatException e) { error = e.Message; }
        error ??= Validate();

        int k = pages.IndexOf(Options.CurrentPage);
        int total = StartNumber + Math.Max(pages.Count, 1) - 1;
        DrawPreview(StartNumber + Math.Max(k, 0), total);

        if (error is null)
        {
            _summary.Text = string.Format(pages.Count == 1 ? Strings.Stamp_SummaryOne : Strings.Stamp_SummaryMany, pages.Count)
                            + (Note(k >= 0) is { } note ? "\n" + note : "");
            _summary.ClearValue(TextBlock.ForegroundProperty);
        }
        else
        {
            _summary.Text = error;
            _summary.Foreground = new SolidColorBrush(Color.Parse("#D13438"));
        }
        _ok.IsEnabled = error is null;
    }

    /// <summary>Fehlertext, wenn die Standardschrift ein Zeichen nicht kann.</summary>
    protected static string? Unsupported(string? text) =>
        text is not null && StampPlanner.FirstUnsupported(text) is { } c ? string.Format(Strings.Stamp_UnsupportedChar, c) : null;

    protected static int ColorIndex(PdfColor? color, int fallback)
    {
        if (color is not { } c) return fallback;
        int i = Array.FindIndex(Colors, x => x.Color == c);
        return i >= 0 ? i : fallback;
    }

    protected static PdfColor ColorAt(ComboBox combo) => Colors[Math.Max(0, combo.SelectedIndex)].Color;

    protected static IBrush Brush(PdfColor c) => new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));

    protected ComboBox Combo(string name, string[] items, int selected)
    {
        var combo = new ComboBox { Name = name, ItemsSource = items, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 13.5 };
        combo.SelectionChanged += (_, _) => Update();
        return combo;
    }

    protected NumericUpDown Number(string name, decimal min, decimal max, decimal value)
    {
        var box = new NumericUpDown { Name = name, Minimum = min, Maximum = max, Increment = 1, Value = value, FormatString = "0", Width = 120, FontSize = 13.5, HorizontalAlignment = HorizontalAlignment.Left };
        box.ValueChanged += (_, _) => Update();
        return box;
    }

    protected TextBox Text(string name, string text)
    {
        var box = new TextBox { Name = name, Text = text, FontSize = 13.5 };
        box.TextChanged += (_, _) => Update();
        return box;
    }

    protected static Control WithUnit(Control box, string unit) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 6,
        Children = { box, new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Opacity = 0.7 } },
    };

    protected static Grid Row(string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("130,*") };
        grid.Children.Add(new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    protected static TextBlock Label(string text) => new() { Text = text, FontSize = 12.5, FontWeight = FontWeight.SemiBold };
}
