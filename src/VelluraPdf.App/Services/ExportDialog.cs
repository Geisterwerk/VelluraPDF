using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using VelluraPdf.Core;

namespace VelluraPdf.App.Services;

/// <summary>Dialog „Seiten exportieren“: als PNG, JPEG oder Text, mit Auflösung, Seitenauswahl, Ziel und Vorschau.</summary>
public sealed class ExportDialog
{
    private readonly ExportDialogOptions _options;
    private readonly Window _window;
    private readonly RadioButton[] _formats;
    private readonly RadioButton[] _resolutions;
    private readonly StackPanel _resolutionRow;
    private readonly TextBox _ranges;
    private readonly TextBlock _folderText;
    private readonly TextBox _baseName;
    private readonly TextBlock _preview;
    private readonly Button _ok;
    private string _folder;
    private ExportFormat _format = ExportFormat.Png;
    private int _dpi = ExportPlanner.DefaultDpi;
    private ExportRequest? _result;

    private static (ExportFormat Format, string Name, string Text)[] Formats =>
    [
        (ExportFormat.Png, "Png", Strings.Export_FormatPng),
        (ExportFormat.Jpeg, "Jpeg", Strings.Export_FormatJpeg),
        (ExportFormat.Text, "Text", Strings.Export_FormatText),
        (ExportFormat.Images, "Images", Strings.Export_FormatImages),
    ];

    public ExportDialog(ExportDialogOptions options)
    {
        _options = options;
        _folder = options.Folder;
        _window = DialogService.CreateDialogWindow(Strings.Export_Title, 500);

        var body = new StackPanel { Margin = new Thickness(24, 22, 24, 20), Spacing = 12 };
        body.Children.Add(new TextBlock { Text = Strings.Export_Title, FontSize = 17, FontWeight = FontWeight.SemiBold });

        var formatPanel = new StackPanel { Spacing = 2 };
        _formats = Formats.Select((f, i) =>
        {
            var rb = new RadioButton { Name = "Format" + f.Name, Content = f.Text, GroupName = "exportFormat", IsChecked = i == 0, FontSize = 13.5 };
            rb.IsCheckedChanged += (_, _) => { if (rb.IsChecked == true) { _format = f.Format; Update(); } };
            formatPanel.Children.Add(rb);
            return rb;
        }).ToArray();
        body.Children.Add(new StackPanel { Spacing = 6, Children = { Label(Strings.Export_Format), formatPanel } });

        var dpiPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        _resolutions = ExportPlanner.Resolutions.Select(dpi =>
        {
            var rb = new RadioButton
            {
                Name = "Dpi" + dpi, Content = string.Format(Strings.Export_Dpi, dpi), GroupName = "exportDpi",
                IsChecked = dpi == ExportPlanner.DefaultDpi, FontSize = 13.5,
            };
            rb.IsCheckedChanged += (_, _) => { if (rb.IsChecked == true) { _dpi = dpi; Update(); } };
            dpiPanel.Children.Add(rb);
            return rb;
        }).ToArray();
        _resolutionRow = new StackPanel { Spacing = 6, Children = { Label(Strings.Export_Resolution), dpiPanel } };
        body.Children.Add(_resolutionRow);

        _ranges = new TextBox { Name = "RangesBox", Text = options.Ranges, PlaceholderText = Strings.Split_RangesPlaceholder, FontSize = 13.5 };
        _ranges.TextChanged += (_, _) => Update();
        body.Children.Add(new StackPanel { Spacing = 6, Children = { Label(Strings.Split_Pages), _ranges } });

        _folderText = new TextBlock { TextTrimming = TextTrimming.PathSegmentEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        var change = new Button { Content = Strings.Split_Change, Padding = new Thickness(12, 5), CornerRadius = new CornerRadius(6) };
        change.Click += async (_, _) => await PickFolderAsync();
        var folderRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(change, Dock.Right);
        folderRow.Children.Add(change);
        folderRow.Children.Add(_folderText);
        _baseName = new TextBox { Name = "BaseNameBox", Text = options.BaseName, FontSize = 13.5 };
        _baseName.TextChanged += (_, _) => Update();
        body.Children.Add(new StackPanel { Spacing = 6, Children = { Label(Strings.Split_TargetFolder), folderRow, Label(Strings.Split_BaseName), _baseName } });

        _preview = new TextBlock { Name = "ExportPreview", TextWrapping = TextWrapping.Wrap, FontSize = 12.5, LineHeight = 18 };
        var previewBox = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10), Child = _preview };
        previewBox.Bind(Border.BackgroundProperty, _window.GetResourceObservable("HoverBrush"));
        body.Children.Add(previewBox);

        _ok = new Button
        {
            Name = "ExportButton", Content = Strings.Export_Button, MinWidth = 110, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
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
        body.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0), Children = { _ok, cancel },
        });

        _window.Content = body;
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        Update();
    }

    /// <summary>Für Tests: das Fenster des Dialogs.</summary>
    public Window Window => _window;

    public async Task<ExportRequest?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }

    /// <summary>Was „Exportieren“ liefern würde.</summary>
    public ExportRequest BuildRequest() => new(_format, _dpi, _ranges.Text ?? "", _folder, _baseName.Text ?? "");

    private void Update()
    {
        var format = _format;
        _resolutionRow.IsVisible = format is ExportFormat.Png or ExportFormat.Jpeg;
        _folderText.Text = _folder;
        ToolTip.SetTip(_folderText, _folder);

        string? error = null, text = "";
        try
        {
            if (!Directory.Exists(_folder)) throw new FormatException(Strings.Split_FolderMissing);
            var r = BuildRequest();
            var files = ExportPlanner.Plan(r.Format, _options.PageCount, r.Ranges, r.Folder, r.BaseName);
            if (format == ExportFormat.Images)
            {
                int n = files[0].Pages.Count;
                var example = ExportPlanner.ImageFileName(r.BaseName, _options.PageCount, files[0].Pages[0], 1, "jpg");
                text = string.Format(n == 1 ? Strings.Export_ImagesPreviewOne : Strings.Export_ImagesPreviewMany, n, example);
            }
            else if (format == ExportFormat.Text)
            {
                int n = files[0].Pages.Count;
                text = string.Format(n == 1 ? Strings.Export_TextPreviewOne : Strings.Export_TextPreviewMany, Path.GetFileName(files[0].Path), n);
            }
            else
            {
                var names = files.Take(3).Select(f => Path.GetFileName(f.Path)).ToList();
                if (files.Count > 4) names.Add("…");
                if (files.Count > 3) names.Add(Path.GetFileName(files[^1].Path));
                var (w, h) = ExportPlanner.PixelSize(_options.FirstPageWidth, _options.FirstPageHeight, r.Dpi);
                text = string.Format(files.Count == 1 ? Strings.Split_ResultFilesOne : Strings.Split_ResultFilesMany, files.Count)
                       + "\n" + string.Join("\n", names) + "\n" + string.Format(Strings.Export_PixelHint, w, h);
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
}
