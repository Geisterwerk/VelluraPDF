using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>
/// Dialog „Lesezeichen aus Überschriften“: zeigt die erkannten Überschriften als Gliederung mit Seitenzahlen;
/// Ebenen, Fettdruck und Ersetzen/Anhängen sind einstellbar, die Vorschau folgt sofort.
/// </summary>
public sealed class HeadingDialog
{
    private const int MaxPreview = 500; // mehr Zeilen zeigt die Vorschau nicht an

    private readonly HeadingDialogOptions _options;
    private readonly Window _window;
    private readonly ComboBox _levels;
    private readonly CheckBox _bold, _replace;
    private readonly StackPanel _list;
    private readonly TextBlock _summary;
    private readonly Button _ok;
    private IReadOnlyList<Heading> _headings = [];
    private HeadingRequest? _result;

    public HeadingDialog(HeadingDialogOptions options)
    {
        _options = options;
        _window = DialogService.CreateDialogWindow(Strings.Heading_Title, 620);
        var last = options.Last ?? new HeadingOptions();

        _levels = new ComboBox
        {
            Name = "HeadingLevels", ItemsSource = new[] { "1", "2", "3", "4" }, SelectedIndex = Math.Clamp(last.MaxLevels, 1, 4) - 1,
            Width = 80, FontSize = 13.5,
        };
        _bold = new CheckBox { Name = "HeadingBold", Content = Strings.Heading_IncludeBold, IsChecked = last.IncludeBold };
        _replace = new CheckBox { Name = "HeadingReplace", Content = Strings.Heading_Replace, IsChecked = true, IsVisible = options.HasOutline };

        _list = new StackPanel { Name = "HeadingList", Spacing = 2, Margin = new Thickness(10, 8) };
        var listBox = new Border
        {
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Height = 340,
            Child = new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
        };
        listBox.Bind(Border.BorderBrushProperty, _window.GetResourceObservable("DividerBrush"));
        _summary = new TextBlock { Name = "HeadingSummary", TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };

        _ok = new Button
        {
            Name = "CreateBookmarksButton", Content = Strings.Heading_Button, MinWidth = 110, Padding = new Thickness(16, 7),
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

        _window.Content = new StackPanel
        {
            Margin = new Thickness(24, 22, 24, 20), Spacing = 12,
            Children =
            {
                new TextBlock { Text = Strings.Heading_Title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Strings.Heading_Intro, FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 10,
                    Children = { new TextBlock { Text = Strings.Heading_Levels, FontSize = 13, VerticalAlignment = VerticalAlignment.Center }, _levels },
                },
                _bold,
                _replace,
                listBox,
                _summary,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0), Children = { _ok, cancel } },
            },
        };
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        _levels.SelectionChanged += (_, _) => Update();
        _bold.IsCheckedChanged += (_, _) => Update();
        Update();
    }

    /// <summary>Für Tests: das Fenster des Dialogs.</summary>
    public Window Window => _window;

    public HeadingOptions Settings => new(_levels.SelectedIndex + 1, _bold.IsChecked == true);

    public HeadingRequest BuildRequest() => new(HeadingPlanner.BuildOutline(_headings), _replace.IsChecked == true || !_options.HasOutline, Settings);

    public async Task<HeadingRequest?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }

    private void Update()
    {
        _headings = HeadingPlanner.Detect(_options.Pages, Settings);
        _list.Children.Clear();
        foreach (var h in _headings.Take(MaxPreview))
        {
            var row = new DockPanel { Margin = new Thickness(h.Level * 18, 0, 0, 0) };
            var page = new TextBlock { Text = (h.PageIndex + 1).ToString(), FontSize = 12.5, Opacity = 0.6, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(page, Dock.Right);
            row.Children.Add(page);
            row.Children.Add(new TextBlock
            {
                Text = h.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = h.Level == 0 ? FontWeight.SemiBold : FontWeight.Normal,
            });
            _list.Children.Add(row);
        }
        if (_headings.Count > MaxPreview)
            _list.Children.Add(new TextBlock { Text = "…", FontSize = 13, Opacity = 0.6 });

        int levels = _headings.Select(h => h.Level).Distinct().Count();
        _summary.Text = _headings.Count == 0 ? Strings.Heading_NoneFound
            : string.Format(_headings.Count == 1 ? Strings.Heading_SummaryOne : Strings.Heading_SummaryMany, _headings.Count, levels);
        _ok.IsEnabled = _headings.Count > 0;
    }
}
