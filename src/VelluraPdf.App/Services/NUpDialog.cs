using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>
/// Dialog „Seiten pro Blatt“: Anordnung (2–16 Seiten oder Broschüre), Blattgröße, Reihenfolge, Rand, Rahmen und Seitenauswahl;
/// die Vorschau zeigt die ersten Blätter schematisch mit Seitenzahlen.
/// </summary>
public sealed class NUpDialog
{
    private const double PreviewBox = 190; // je Blatt; zwei Blätter nebeneinander

    private readonly NUpDialogOptions _options;
    private readonly Window _window;
    private readonly ComboBox _layout, _size, _order;
    private readonly NumericUpDown _margin;
    private readonly CheckBox _frames;
    private readonly TextBox _ranges;
    private readonly StackPanel _preview;
    private readonly TextBlock _summary;
    private readonly Button _ok;
    private NUpRequest? _result;

    public NUpDialog(NUpDialogOptions options)
    {
        _options = options;
        _window = DialogService.CreateDialogWindow(Strings.NUp_Title, 880);
        var last = options.Last ?? new NUpSettings();

        var layouts = SheetPlanner.Choices.Select(n => string.Format(Strings.NUp_PerSheet, n)).Append(Strings.NUp_Booklet).ToArray();
        _layout = Combo("NUpLayout", layouts, last.Booklet ? SheetPlanner.Choices.Length : Math.Max(0, Array.IndexOf(SheetPlanner.Choices, last.PerSheet)));
        _size = Combo("NUpSize", [Strings.NUp_SizeA4, Strings.NUp_SizeA3, Strings.NUp_SizeLetter, Strings.NUp_SizeOriginal], (int)last.Size);
        _order = Combo("NUpOrder", [Strings.NUp_OrderRows, Strings.NUp_OrderColumns], (int)last.Order);
        _margin = new NumericUpDown
        {
            Name = "NUpMargin", Minimum = 0, Maximum = (decimal)SheetPlanner.MaxMarginMm, Increment = 1, Value = (decimal)last.MarginMm,
            FormatString = "0", Width = 120, FontSize = 13.5, HorizontalAlignment = HorizontalAlignment.Left,
        };
        _margin.ValueChanged += (_, _) => Update();
        _frames = new CheckBox { Name = "NUpFrames", Content = Strings.NUp_Frames, IsChecked = last.Frames };
        _frames.IsCheckedChanged += (_, _) => Update();

        _ranges = new TextBox { Name = "RangesBox", Text = options.Ranges, PlaceholderText = Strings.Split_RangesPlaceholder, FontSize = 13.5 };
        _ranges.TextChanged += (_, _) => Update();
        var all = new Button { Content = Strings.Crop_AllPages, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6), Margin = new Thickness(8, 0, 0, 0) };
        all.Click += (_, _) => _ranges.Text = options.PageCount == 1 ? "1" : $"1-{options.PageCount}";
        var rangeRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(all, Dock.Right);
        rangeRow.Children.Add(all);
        rangeRow.Children.Add(_ranges);

        _preview = new StackPanel { Name = "NUpPreview", Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
        _summary = new TextBlock { Name = "NUpSummary", TextWrapping = TextWrapping.Wrap, FontSize = 12.5, LineHeight = 18 };
        var summaryBox = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10), Child = _summary };
        summaryBox.Bind(Border.BackgroundProperty, _window.GetResourceObservable("HoverBrush"));

        _ok = new Button
        {
            Name = "CreateNUpButton", Content = Strings.NUp_Button, MinWidth = 110, Padding = new Thickness(16, 7),
            CornerRadius = new CornerRadius(8), IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { _result = BuildRequest(); _window.Close(); };
        var cancel = new Button
        {
            Content = Strings.Common_Cancel, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        cancel.Click += (_, _) => _window.Close();

        var settings = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Row(Strings.NUp_Layout, _layout),
                Row(Strings.NUp_Size, _size),
                Row(Strings.NUp_Order, _order),
                Row(Strings.NUp_Margin, new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6,
                    Children = { _margin, new TextBlock { Text = "mm", VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Opacity = 0.7 } },
                }),
                _frames,
                new Separator { Margin = new Thickness(0, 4) },
                new StackPanel { Spacing = 6, Children = { new TextBlock { Text = Strings.Split_Pages, FontSize = 12.5, FontWeight = FontWeight.SemiBold }, rangeRow } },
                summaryBox,
            },
        };
        settings.MinWidth = 400;
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 24 };
        var previewHost = new Border { Width = PreviewBox * 2 + 14, Height = PreviewBox + 24, Child = _preview };
        columns.Children.Add(previewHost);
        Grid.SetColumn(settings, 1);
        columns.Children.Add(settings);

        _window.Content = new StackPanel
        {
            Margin = new Thickness(24, 22, 24, 20), Spacing = 14,
            Children =
            {
                new TextBlock { Text = Strings.NUp_Title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Strings.NUp_Intro, FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap },
                columns,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0), Children = { _ok, cancel } },
            },
        };
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        Update();
    }

    /// <summary>Für Tests: das Fenster des Dialogs.</summary>
    public Window Window => _window;

    public NUpSettings Settings
    {
        get
        {
            bool booklet = _layout.SelectedIndex >= SheetPlanner.Choices.Length;
            int perSheet = booklet ? 2 : SheetPlanner.Choices[Math.Max(0, _layout.SelectedIndex)];
            return new NUpSettings(perSheet, (SheetSize)Math.Max(0, _size.SelectedIndex), (SheetOrder)Math.Max(0, _order.SelectedIndex),
                                   (double)(_margin.Value ?? 5), _frames.IsChecked == true, booklet);
        }
    }

    public NUpRequest BuildRequest() => new(Settings, _ranges.Text ?? "");

    public async Task<NUpRequest?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }

    private void Update()
    {
        if (_window.Content is null) return; // noch im Aufbau
        var s = Settings;
        _order.IsEnabled = !s.Booklet;
        _preview.Children.Clear();
        int[] pages;
        try
        {
            pages = PageRanges.ParseFlat(_ranges.Text, _options.PageCount);
            if (pages.Length == 0) throw new FormatException(Strings.NUp_NoPages);
        }
        catch (FormatException e)
        {
            _summary.Text = e.Message;
            _summary.Foreground = new SolidColorBrush(Color.Parse("#D13438"));
            _ok.IsEnabled = false;
            return;
        }

        var plan = SheetPlanner.Plan(_options.Sizes, pages, s);
        for (int i = 0; i < Math.Min(2, plan.Sheets.Count); i++)
        {
            var label = s.Booklet ? string.Format(i % 2 == 0 ? Strings.NUp_BookletFront : Strings.NUp_BookletBack, i / 2 + 1)
                                  : string.Format(Strings.NUp_SheetLabel, i + 1);
            _preview.Children.Add(DrawSheet(plan, plan.Sheets[i], label, s.Booklet));
        }

        string name = s.Size == SheetSize.Original
            ? $"{Math.Round(CropPlanner.ToMm(Math.Min(plan.Width, plan.Height)))} × {Math.Round(CropPlanner.ToMm(Math.Max(plan.Width, plan.Height)))} mm"
            : (string)_size.SelectedItem!;
        string paper = string.Format(plan.Width > plan.Height ? Strings.NUp_Landscape : Strings.NUp_Portrait, name);
        int sides = plan.Sheets.Count;
        if (s.Booklet)
        {
            int blanks = (pages.Length + 3) / 4 * 4 - pages.Length;
            _summary.Text = string.Format(Strings.NUp_SummaryBooklet, pages.Length, sides / 2, paper)
                            + (blanks > 0 ? "\n" + string.Format(Strings.NUp_BlankPages, blanks) : "");
        }
        else
            _summary.Text = string.Format(sides == 1 ? Strings.NUp_SummaryOne : Strings.NUp_SummaryMany, pages.Length, sides, paper);
        _summary.ClearValue(TextBlock.ForegroundProperty);
        _ok.IsEnabled = true;
    }

    /// <summary>Ein Blatt schematisch: weißes Blatt, Seiten als graue Flächen mit ihrer Nummer.</summary>
    private Control DrawSheet(SheetPlan plan, IReadOnlyList<PlacedPage> sheet, string label, bool booklet)
    {
        double scale = Math.Min(PreviewBox / plan.Width, PreviewBox / plan.Height);
        var canvas = new Canvas { Width = plan.Width * scale, Height = plan.Height * scale, Background = Brushes.White, ClipToBounds = true };
        foreach (var p in sheet)
        {
            double w = p.Width * scale, h = p.Height * scale;
            var box = new Border
            {
                Width = w, Height = h, Background = new SolidColorBrush(Color.Parse("#E9EBF0")),
                BorderBrush = new SolidColorBrush(Color.Parse(plan.Frames ? "#8A8A8A" : "#C9CCD4")), BorderThickness = new Thickness(plan.Frames ? 1 : 0.5),
                Child = new TextBlock
                {
                    Text = (p.PageIndex + 1).ToString(), Foreground = new SolidColorBrush(Color.Parse("#555A66")),
                    FontSize = Math.Clamp(Math.Min(w, h) * 0.35, 8, 28), FontWeight = FontWeight.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            Canvas.SetLeft(box, p.X * scale);
            Canvas.SetTop(box, (plan.Height - p.Y - p.Height) * scale);
            canvas.Children.Add(box);
        }
        // Broschüre: leere Hälfte (aufgefüllte Seite) gestrichelt andeuten, gespiegelt am Falz
        if (booklet && sheet.Count == 1)
        {
            var p = sheet[0];
            var blank = new Border
            {
                Name = "BlankPage", Width = p.Width * scale, Height = p.Height * scale,
                Child = new TextBlock
                {
                    Text = Strings.NUp_Blank, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#8A8F99")),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var outline = new Avalonia.Controls.Shapes.Rectangle
            {
                Width = p.Width * scale, Height = p.Height * scale, Stroke = new SolidColorBrush(Color.Parse("#B5B9C2")),
                StrokeThickness = 1, StrokeDashArray = [4, 3],
            };
            double x = (plan.Width - p.X - p.Width) * scale, y = (plan.Height - p.Y - p.Height) * scale;
            foreach (var c in new Control[] { outline, blank })
            {
                Canvas.SetLeft(c, x);
                Canvas.SetTop(c, y);
                canvas.Children.Add(c);
            }
        }
        return new StackPanel
        {
            Spacing = 6, VerticalAlignment = VerticalAlignment.Top,
            Children =
            {
                new Border { Child = canvas, BoxShadow = BoxShadows.Parse("0 1 6 0 #2A000000"), HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = label, FontSize = 12, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center },
            },
        };
    }

    private ComboBox Combo(string name, string[] items, int selected)
    {
        var combo = new ComboBox { Name = name, ItemsSource = items, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 13.5 };
        combo.SelectionChanged += (_, _) => Update();
        return combo;
    }

    private static Grid Row(string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("130,*") };
        grid.Children.Add(new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }
}
