using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Material.Icons;
using Material.Icons.Avalonia;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>Eigene Seitennummern: Bereiche mit Startseite, Format, Präfix und Startzahl; Vorschau der Beschriftungen.</summary>
public sealed class PageLabelsDialog
{
    private static readonly PageNumberStyle[] Styles =
        [PageNumberStyle.Decimal, PageNumberStyle.LowerRoman, PageNumberStyle.UpperRoman, PageNumberStyle.LowerLetters, PageNumberStyle.UpperLetters, PageNumberStyle.None];

    private sealed record Row(Grid Panel, TextBox Page, ComboBox Style, TextBox Prefix, TextBox Start);

    private readonly PageLabelsDialogOptions _options;
    private readonly Window _window;
    private readonly StackPanel _rows = new() { Spacing = 6 };
    private readonly List<Row> _list = [];
    private readonly TextBlock _preview, _problem;
    private readonly Button _ok;
    private IReadOnlyList<PageLabelRange>? _result;

    public PageLabelsDialog(PageLabelsDialogOptions options)
    {
        _options = options;
        _window = DialogService.CreateDialogWindow(Strings.Labels_Title, 600);

        var header = RowGrid();
        AddCell(header, 0, Small(Strings.Labels_FromPage));
        AddCell(header, 1, Small(Strings.Labels_Style));
        AddCell(header, 2, Small(Strings.Labels_Prefix));
        AddCell(header, 3, Small(Strings.Labels_StartAt));

        var initial = options.Ranges.Count > 0 ? options.Ranges
            : [new PageLabelRange(0, PageNumberStyle.LowerRoman), new PageLabelRange(Math.Min(Math.Max(1, options.CurrentPage), Math.Max(0, options.PageCount - 1)), PageNumberStyle.Decimal)];
        foreach (var r in initial.DistinctBy(r => r.StartPage)) AddRow(r);

        var add = new Button { Name = "LabelsAddRange", Content = Strings.Labels_AddRange, Padding = new Thickness(12, 5), CornerRadius = new CornerRadius(6) };
        add.Click += (_, _) =>
        {
            int next = _list.Count == 0 ? 0 : Math.Min(options.PageCount - 1, (ParsePage(_list[^1].Page) ?? 0) + 1);
            AddRow(new PageLabelRange(Math.Max(next, options.CurrentPage > next ? options.CurrentPage : next), PageNumberStyle.Decimal));
            Update();
        };

        _preview = new TextBlock { Name = "LabelsPreview", FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        var previewBox = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10), Child = _preview };
        previewBox.Bind(Border.BackgroundProperty, _window.GetResourceObservable("HoverBrush"));
        _problem = new TextBlock { Name = "LabelsProblem", FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#D13438")) };

        _ok = new Button
        {
            Name = "LabelsOkButton", Content = Strings.Labels_Apply, MinWidth = 110, Padding = new Thickness(16, 7),
            CornerRadius = new CornerRadius(8), IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { if (Build() is { } r) { _result = r; _window.Close(); } };
        var remove = new Button
        {
            Name = "LabelsRemoveAll", Content = Strings.Labels_RemoveAll, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsVisible = options.Ranges.Count > 0,
        };
        remove.Click += (_, _) => { _result = []; _window.Close(); };
        var cancel = new Button
        {
            Content = Strings.Common_Cancel, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        cancel.Click += (_, _) => _window.Close();
        var buttons = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(remove, Dock.Left);
        buttons.Children.Add(remove);
        buttons.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _ok, cancel } });

        _window.Content = new StackPanel
        {
            Margin = new Thickness(24, 22, 24, 20), Spacing = 12,
            Children =
            {
                new TextBlock { Text = Strings.Labels_Title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Strings.Labels_Intro, FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap },
                new StackPanel { Spacing = 4, Children = { header, _rows, add } },
                previewBox,
                _problem,
                buttons,
            },
        };
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        Update();
    }

    private static Grid RowGrid() => new() { ColumnDefinitions = new ColumnDefinitions("90,*,120,100,36"), ColumnSpacing = 8 };
    private static void AddCell(Grid grid, int column, Control c) { Grid.SetColumn(c, column); grid.Children.Add(c); }
    private static TextBlock Small(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, Opacity = 0.8 };

    private void AddRow(PageLabelRange range)
    {
        var grid = RowGrid();
        int n = _list.Count;
        var page = new TextBox { Name = $"LabelsPage{n}", Text = (range.StartPage + 1).ToString(CultureInfo.CurrentCulture), FontSize = 13.5 };
        var style = new ComboBox
        {
            Name = $"LabelsStyle{n}", HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 13.5,
            ItemsSource = new[] { Strings.Labels_StyleDecimal, Strings.Labels_StyleLowerRoman, Strings.Labels_StyleUpperRoman, Strings.Labels_StyleLowerLetters, Strings.Labels_StyleUpperLetters, Strings.Labels_StyleNone },
            SelectedIndex = Array.IndexOf(Styles, range.Style),
        };
        var prefix = new TextBox { Name = $"LabelsPrefix{n}", Text = range.Prefix, FontSize = 13.5 };
        var start = new TextBox { Name = $"LabelsStart{n}", Text = range.Start.ToString(CultureInfo.CurrentCulture), FontSize = 13.5 };
        var delete = new Button { Classes = { "icon" }, Content = new MaterialIcon { Kind = MaterialIconKind.Close }, [ToolTip.TipProperty] = Strings.Labels_RemoveRange };
        var row = new Row(grid, page, style, prefix, start);
        delete.Click += (_, _) => { _list.Remove(row); _rows.Children.Remove(grid); Update(); };
        AddCell(grid, 0, page);
        AddCell(grid, 1, style);
        AddCell(grid, 2, prefix);
        AddCell(grid, 3, start);
        AddCell(grid, 4, delete);
        foreach (var box in new[] { page, prefix, start }) box.TextChanged += (_, _) => Update();
        style.SelectionChanged += (_, _) => Update();
        _list.Add(row);
        _rows.Children.Add(grid);
    }

    private static int? ParsePage(TextBox box) =>
        int.TryParse(box.Text?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out int n) ? n - 1 : null;

    /// <summary>Für Tests: das Fenster und der aktuelle Hinweis.</summary>
    public Window Window => _window;
    public string Problem => _problem.Text ?? "";
    public string Preview => _preview.Text ?? "";

    private string? Validate(out List<PageLabelRange> ranges)
    {
        ranges = [];
        foreach (var row in _list)
        {
            if (ParsePage(row.Page) is not { } page || page < 0 || page >= _options.PageCount)
                return string.Format(Strings.Labels_ErrPage, _options.PageCount);
            if (!int.TryParse(row.Start.Text?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out int start) || start < 1)
                return Strings.Labels_ErrStart;
            if (ranges.Any(r => r.StartPage == page)) return Strings.Labels_ErrDuplicate;
            ranges.Add(new PageLabelRange(page, Styles[Math.Max(0, row.Style.SelectedIndex)], row.Prefix.Text ?? "", start));
        }
        return null;
    }

    private void Update()
    {
        var problem = Validate(out var ranges);
        _problem.Text = problem ?? "";
        _ok.IsEnabled = problem is null;
        if (problem is not null) return;
        var normalized = PageLabels.Normalize(ranges, _options.PageCount);
        var labels = Enumerable.Range(0, _options.PageCount).Select(p => normalized.Count == 0 ? (p + 1).ToString(CultureInfo.CurrentCulture) : PageLabels.Format(normalized, p)).ToList();
        const int shown = 14;
        var text = string.Join(", ", labels.Take(shown));
        if (labels.Count > shown) text += ", … " + labels[^1];
        _preview.Text = string.Format(Strings.Labels_Preview, text);
    }

    /// <summary>Bereiche aus den Eingaben; null bei Fehler (öffentlich für Tests).</summary>
    public IReadOnlyList<PageLabelRange>? Build()
    {
        var problem = Validate(out var ranges);
        _problem.Text = problem ?? "";
        return problem is null ? PageLabels.Normalize(ranges, _options.PageCount) : null;
    }

    public async Task<IReadOnlyList<PageLabelRange>?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }
}
