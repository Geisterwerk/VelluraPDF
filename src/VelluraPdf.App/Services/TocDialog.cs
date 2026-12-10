using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.Core;

namespace VelluraPdf.App.Services;

/// <summary>Dialog „Inhaltsverzeichnis einfügen“: Überschrift, Ebenen und Position; zeigt Einträge und Seitenzahl.</summary>
public sealed class TocDialog
{
    private readonly TocDialogOptions _options;
    private readonly Window _window;
    private readonly TextBox _title;
    private readonly ComboBox _levels;
    private readonly CheckBox _afterCover;
    private readonly TextBlock _summary;
    private readonly Button _ok;
    private TocSettings? _result;

    public TocDialog(TocDialogOptions options)
    {
        _options = options;
        _window = DialogService.CreateDialogWindow(Strings.Toc_Title, 480);
        var last = options.Last ?? new TocSettings(Strings.Toc_DefaultTitle);

        _title = new TextBox { Name = "TocHeading", Text = last.Title, PlaceholderText = Strings.Toc_Heading };
        _levels = new ComboBox
        {
            Name = "TocLevels", ItemsSource = new[] { "1", "2", "3", "4" }, SelectedIndex = Math.Clamp(last.MaxLevels, 1, 4) - 1, Width = 80, FontSize = 13.5,
        };
        _afterCover = new CheckBox { Name = "TocAfterCover", Content = Strings.Toc_AfterCover, IsChecked = last.AfterFirstPage, IsEnabled = options.PageCount > 1 };
        _summary = new TextBlock { Name = "TocSummary", FontSize = 12.5, Opacity = 0.8, TextWrapping = TextWrapping.Wrap };

        _ok = new Button
        {
            Name = "TocInsertButton", Content = Strings.Toc_Button, MinWidth = 110, Padding = new Thickness(16, 7),
            CornerRadius = new CornerRadius(8), IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { _result = Settings; _window.Close(); };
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
                new TextBlock { Text = Strings.Toc_Title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Strings.Toc_Intro, FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = Strings.Toc_Heading, FontSize = 13 },
                _title,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 10,
                    Children = { new TextBlock { Text = Strings.Toc_Levels, FontSize = 13, VerticalAlignment = VerticalAlignment.Center }, _levels },
                },
                _afterCover,
                _summary,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0), Children = { _ok, cancel } },
            },
        };
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        _levels.SelectionChanged += (_, _) => Update();
        Update();
    }

    /// <summary>Für Tests: das Fenster des Dialogs.</summary>
    public Window Window => _window;

    public TocSettings Settings => new(_title.Text?.Trim() ?? "", _levels.SelectedIndex + 1, _afterCover.IsChecked == true && _options.PageCount > 1);

    public string Summary => _summary.Text ?? "";

    public async Task<TocSettings?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }

    private void Update()
    {
        var entries = TocPlanner.Entries(_options.Outline, _levels.SelectedIndex + 1);
        int pages = TocPlanner.Paginate(entries, _options.Width, _options.Height).Count;
        _summary.Text = entries.Count == 0 ? Strings.Toc_SummaryNone
            : string.Format(pages == 1 ? Strings.Toc_SummaryOne : Strings.Toc_SummaryMany, entries.Count, pages);
        _ok.IsEnabled = entries.Count > 0;
    }
}
