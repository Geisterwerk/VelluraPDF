using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using VelluraPdf.Core;

namespace VelluraPdf.App.Services;

/// <summary>Dialog „Extrahieren / Teilen“ mit Live-Vorschau der entstehenden Dateien.</summary>
public sealed class SplitDialog
{
    private readonly SplitDialogOptions _options;
    private readonly Window _window;
    private readonly RadioButton[] _modes;
    private readonly TextBox _ranges;
    private readonly TextBlock _rangesHint;
    private readonly StackPanel _rangesRow;
    private readonly NumericUpDown _everyN;
    private readonly StackPanel _everyNRow;
    private readonly StackPanel _targetRow;
    private readonly TextBlock _folderText;
    private readonly TextBox _baseName;
    private readonly TextBlock _preview;
    private readonly Button _ok;
    private string _folder;
    private SplitRequest? _result;

    private static (SplitMode Mode, string Text)[] Modes =>
    [
        (SplitMode.Extract, Strings.Split_ModeExtract),
        (SplitMode.Ranges, Strings.Split_ModeRanges),
        (SplitMode.EveryN, Strings.Split_ModeEveryN),
        (SplitMode.SinglePages, Strings.Split_ModeSinglePages),
    ];

    public SplitDialog(SplitDialogOptions options)
    {
        _options = options;
        _folder = options.Folder;
        _window = DialogService.CreateDialogWindow(Strings.Split_Title, 500);

        var body = new StackPanel { Margin = new Thickness(24, 22, 24, 20), Spacing = 12 };
        body.Children.Add(new TextBlock { Text = Strings.Split_Title, FontSize = 17, FontWeight = FontWeight.SemiBold });
        body.Children.Add(Subtle(string.Format(options.PageCount == 1 ? Strings.Split_DocumentPagesOne : Strings.Split_DocumentPagesMany, options.PageCount)));

        var modePanel = new StackPanel { Spacing = 2 };
        _modes = Modes.Select(m =>
        {
            var rb = new RadioButton { Content = m.Text, GroupName = "splitMode", IsChecked = m.Mode == options.Mode, FontSize = 13.5 };
            rb.IsCheckedChanged += (_, _) => { if (rb.IsChecked == true) Update(); };
            modePanel.Children.Add(rb);
            return rb;
        }).ToArray();
        body.Children.Add(modePanel);

        _ranges = new TextBox { Text = options.Ranges, PlaceholderText = Strings.Split_RangesPlaceholder, FontSize = 13.5 };
        _ranges.TextChanged += (_, _) => Update();
        _rangesHint = Subtle("");
        _rangesHint.FontSize = 12;
        _rangesRow = new StackPanel { Spacing = 6, Children = { Label(Strings.Split_Pages), _ranges, _rangesHint } };
        body.Children.Add(_rangesRow);

        _everyN = new NumericUpDown
        {
            Minimum = 1, Maximum = Math.Max(1, options.PageCount), Increment = 1, Value = Math.Min(Math.Max(1, options.PageCount / 2), 10),
            FormatString = "0", Width = 140, HorizontalAlignment = HorizontalAlignment.Left, FontSize = 13.5,
        };
        _everyN.ValueChanged += (_, _) => Update();
        _everyNRow = new StackPanel { Spacing = 6, Children = { Label(Strings.Split_PagesPerFile), _everyN } };
        body.Children.Add(_everyNRow);

        _folderText = new TextBlock { TextTrimming = TextTrimming.PathSegmentEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        var change = new Button { Content = Strings.Split_Change, Padding = new Thickness(12, 5), CornerRadius = new CornerRadius(6) };
        change.Click += async (_, _) => await PickFolderAsync();
        var folderRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(change, Dock.Right);
        folderRow.Children.Add(change);
        folderRow.Children.Add(_folderText);
        _baseName = new TextBox { Text = options.BaseName, FontSize = 13.5 };
        _baseName.TextChanged += (_, _) => Update();
        _targetRow = new StackPanel { Spacing = 6, Children = { Label(Strings.Split_TargetFolder), folderRow, Label(Strings.Split_BaseName), _baseName } };
        body.Children.Add(_targetRow);

        _preview = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, LineHeight = 18 };
        var previewBox = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10), Child = _preview };
        previewBox.Bind(Border.BackgroundProperty, _window.GetResourceObservable("HoverBrush"));
        body.Children.Add(previewBox);

        _ok = new Button { MinWidth = 110, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8), IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { _result = BuildRequest(); _window.Close(); };
        var cancel = new Button { Content = Strings.Common_Cancel, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8), IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => _window.Close();
        body.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0), Children = { _ok, cancel },
        });

        _window.Content = body;
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        _window.Opened += (_, _) => { _ranges.Focus(); _ranges.SelectAll(); };
        Update();
    }

    public async Task<SplitRequest?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }

    private SplitMode Mode => Modes[Array.FindIndex(_modes, r => r.IsChecked == true) is var i and >= 0 ? i : 0].Mode;

    private SplitRequest BuildRequest() =>
        new(Mode, _ranges.Text ?? "", (int)(_everyN.Value ?? 1), _folder, _baseName.Text ?? "");

    private void Update()
    {
        var mode = Mode;
        _rangesRow.IsVisible = mode is SplitMode.Extract or SplitMode.Ranges;
        _everyNRow.IsVisible = mode == SplitMode.EveryN;
        _targetRow.IsVisible = mode != SplitMode.Extract;
        _rangesHint.Text = mode == SplitMode.Ranges
            ? Strings.Split_RangesHintRanges
            : Strings.Split_RangesHintExtract;
        _folderText.Text = _folder;
        ToolTip.SetTip(_folderText, _folder);
        _ok.Content = mode == SplitMode.Extract ? Strings.Split_ExtractButton : Strings.Split_SplitButton;

        string? error = null;
        string text = "";
        try
        {
            if (mode != SplitMode.Extract && !Directory.Exists(_folder)) throw new FormatException(Strings.Split_FolderMissing);
            var r = BuildRequest();
            var parts = SplitPlanner.Plan(r.Mode, _options.PageCount, r.Ranges, r.EveryN, r.Folder, r.BaseName, extractPath: "x.pdf");
            if (mode == SplitMode.Extract)
            {
                int n = parts[0].Pages.Count;
                text = string.Format(n == 1 ? Strings.Split_ExtractPreviewOne : Strings.Split_ExtractPreviewMany, n);
            }
            else
            {
                var lines = parts.Take(4).Select(Describe).ToList();
                if (parts.Count > 5) lines.Add("…");
                if (parts.Count > 4) lines.Add(Describe(parts[^1]));
                text = string.Format(parts.Count == 1 ? Strings.Split_ResultFilesOne : Strings.Split_ResultFilesMany, parts.Count) + "\n" + string.Join("\n", lines);
            }
        }
        catch (FormatException e)
        {
            error = e.Message;
        }

        _preview.Text = error ?? text;
        if (error != null) _preview.Foreground = new SolidColorBrush(Color.Parse("#D13438"));
        else _preview.ClearValue(TextBlock.ForegroundProperty);
        _ok.IsEnabled = error is null;
    }

    private static string Describe(SplitPart p) =>
        string.Format(p.Pages.Count == 1 ? Strings.Split_PartPagesOne : Strings.Split_PartPagesMany, Path.GetFileName(p.Path), PageRanges.Format(p.Pages));

    private async Task PickFolderAsync()
    {
        var start = Directory.Exists(_folder) ? await _window.StorageProvider.TryGetFolderFromPathAsync(_folder) : null;
        var folders = await _window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Strings.Split_PickFolder,
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            _folder = path;
            Update();
        }
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12.5, FontWeight = FontWeight.SemiBold };

    private static TextBlock Subtle(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        t.Classes.Add("subtle");
        return t;
    }
}
