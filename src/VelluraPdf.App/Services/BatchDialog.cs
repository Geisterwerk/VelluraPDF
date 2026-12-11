using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>Stapelverarbeitung: Dateien wählen, Schritte (OCR, Wasserzeichen, Komprimieren, Passwort), Zielordner.</summary>
public sealed class BatchDialog
{
    private readonly BatchDialogOptions _options;
    private readonly Window _window;
    private readonly ObservableCollection<string> _files;
    private readonly ListBox _list;
    private readonly CheckBox _ocr, _watermark, _compress, _protect;
    private readonly TextBox _watermarkText, _suffix, _password, _repeat;
    private readonly ComboBox _preset;
    private readonly TextBlock _folderText, _problem;
    private readonly Button _start;
    private string _folder;
    private BatchRequest? _result;

    public BatchDialog(BatchDialogOptions options)
    {
        _options = options;
        _folder = options.Folder;
        _files = new ObservableCollection<string>(options.Files);
        _window = DialogService.CreateDialogWindow(Strings.Batch_Title, 540);

        _list = new ListBox
        {
            Name = "BatchFiles", Height = 130, ItemsSource = _files, SelectionMode = SelectionMode.Multiple,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((path, _) =>
                new TextBlock { Text = Path.GetFileName(path), FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, [ToolTip.TipProperty] = path }),
        };
        var add = SmallButton("BatchAddFiles", Strings.Batch_AddFiles);
        add.Click += async (_, _) => await PickFilesAsync();
        var remove = SmallButton("BatchRemoveFiles", Strings.Batch_RemoveFiles);
        remove.Click += (_, _) =>
        {
            foreach (var f in _list.SelectedItems?.Cast<string>().ToList() ?? []) _files.Remove(f);
            Update();
        };

        _ocr = Step("BatchOcr", options.OcrLanguage is null ? Strings.Batch_Ocr : string.Format(Strings.Batch_OcrLanguage, options.OcrLanguage));
        _ocr.IsEnabled = options.OcrLanguage is not null;
        if (!_ocr.IsEnabled) ToolTip.SetTip(_ocr, Strings.Batch_OcrUnavailable);

        _watermark = Step("BatchWatermark", Strings.Batch_Watermark);
        _watermarkText = new TextBox { Name = "BatchWatermarkText", Text = options.LastWatermark?.Text ?? Strings.Batch_DefaultWatermark, Margin = Indent, FontSize = 13.5 };

        _compress = Step("BatchCompress", Strings.Batch_Compress);
        _preset = new ComboBox
        {
            Name = "BatchPreset", Margin = Indent, MinWidth = 260, FontSize = 13.5,
            ItemsSource = CompressionPreset.All.Select(p => p.Name).ToArray(), SelectedIndex = 1,
        };

        _protect = Step("BatchProtect", Strings.Batch_Protect);
        _password = ProtectDialog.PasswordBox("BatchPassword", Strings.Batch_Password);
        _repeat = ProtectDialog.PasswordBox("BatchRepeat", Strings.Batch_Repeat);
        var passwords = new StackPanel { Spacing = 6, Margin = Indent, Children = { _password, _repeat } };

        _folderText = new TextBlock { Name = "BatchFolder", TextTrimming = TextTrimming.PathSegmentEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        var change = SmallButton("BatchChangeFolder", Strings.Split_Change);
        change.Click += async (_, _) => await PickFolderAsync();
        var folderRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(change, Dock.Right);
        folderRow.Children.Add(change);
        folderRow.Children.Add(_folderText);
        _suffix = new TextBox { Name = "BatchSuffix", Text = Strings.Batch_DefaultSuffix, FontSize = 13.5 };

        _problem = new TextBlock { Name = "BatchProblem", FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#D13438")) };
        _start = new Button
        {
            Name = "BatchStartButton", Content = Strings.Batch_Start, MinWidth = 110, Padding = new Thickness(16, 7),
            CornerRadius = new CornerRadius(8), IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        _start.Classes.Add("accent");
        _start.Click += (_, _) => { if (Build() is { } r) { _result = r; _window.Close(); } };
        var cancel = new Button
        {
            Content = Strings.Common_Cancel, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        cancel.Click += (_, _) => _window.Close();

        foreach (var box in new[] { _ocr, _watermark, _compress, _protect }) box.IsCheckedChanged += (_, _) => Update();
        foreach (var box in new[] { _watermarkText, _suffix, _password, _repeat }) box.TextChanged += (_, _) => Update();

        _window.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(24, 22, 24, 20), Spacing = 12,
                Children =
                {
                    new TextBlock { Text = Strings.Batch_Title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = Strings.Batch_Intro, FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap },
                    new StackPanel
                    {
                        Spacing = 6,
                        Children =
                        {
                            Label(Strings.Batch_Files), _list,
                            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, remove } },
                        },
                    },
                    new StackPanel
                    {
                        Spacing = 6,
                        Children = { Label(Strings.Batch_Steps), _ocr, _watermark, _watermarkText, _compress, _preset, _protect, passwords },
                    },
                    new StackPanel { Spacing = 6, Children = { Label(Strings.Split_TargetFolder), folderRow, Label(Strings.Batch_Suffix), _suffix } },
                    new TextBlock { Text = Strings.Batch_UnsavedHint, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
                    _problem,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _start, cancel } },
                },
            },
        };
        _window.MaxHeight = 900;
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        Update();
    }

    private static readonly Thickness Indent = new(28, 0, 0, 4);

    private static CheckBox Step(string name, string text) => new() { Name = name, Content = text, FontSize = 13.5 };
    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12.5, FontWeight = FontWeight.SemiBold };
    private static Button SmallButton(string name, string text) => new() { Name = name, Content = text, Padding = new Thickness(12, 5), CornerRadius = new CornerRadius(6) };

    /// <summary>Für Tests: Fenster, Dateiliste und aktueller Hinweis.</summary>
    public Window Window => _window;
    public IList<string> Files => _files;
    public string Problem => _problem.Text ?? "";
    public string Folder { get => _folder; set { _folder = value; Update(); } }

    private void Update()
    {
        _watermarkText.IsEnabled = _watermark.IsChecked == true;
        _preset.IsEnabled = _compress.IsChecked == true;
        _password.IsEnabled = _repeat.IsEnabled = _protect.IsChecked == true;
        _folderText.Text = _folder;
        _problem.Text = Validate(out _) ?? "";
        _start.IsEnabled = _problem.Text.Length == 0;
    }

    private string? Validate(out BatchOptions? options)
    {
        options = null;
        if (_files.Count == 0) return Strings.Batch_ErrNoFiles;
        bool wm = _watermark.IsChecked == true, protect = _protect.IsChecked == true;
        if (_ocr.IsChecked != true && !wm && _compress.IsChecked != true && !protect) return Strings.Batch_ErrNoSteps;
        var text = _watermarkText.Text?.Trim() ?? "";
        if (wm && text.Length == 0) return Strings.Batch_ErrWatermark;
        if (wm && StampPlanner.FirstUnsupported(text) is { } bad) return string.Format(Strings.Stamp_UnsupportedChar, bad);
        if (protect && string.IsNullOrEmpty(_password.Text)) return Strings.Batch_ErrPassword;
        if (protect && _password.Text != _repeat.Text) return Strings.Batch_ErrRepeat;
        if (string.IsNullOrWhiteSpace(_folder)) return Strings.Split_FolderMissing;
        var suffix = _suffix.Text ?? "";
        if (suffix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return Strings.Batch_ErrSuffix;
        var last = _options.LastWatermark;
        options = new BatchOptions(_folder, suffix,
            RecognizeText: _ocr.IsChecked == true,
            Watermark: wm ? last is null ? new WatermarkSettings(text, WatermarkSize.Medium, true, new PdfColor(128, 128, 128), 0.3) : last with { Text = text } : null,
            Compression: _compress.IsChecked == true ? CompressionPreset.All[Math.Max(0, _preset.SelectedIndex)].Options : null,
            Protection: protect ? new PdfProtection(_password.Text, null) : null);
        return null;
    }

    /// <summary>Eingaben prüfen; null bei Problem (öffentlich für Tests).</summary>
    public BatchRequest? Build()
    {
        var problem = Validate(out var options);
        _problem.Text = problem ?? "";
        return options is null ? null : new BatchRequest(_files.ToList(), options);
    }

    private async Task PickFilesAsync()
    {
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.Batch_AddFiles, AllowMultiple = true, FileTypeFilter = [DialogService.PdfType],
        });
        foreach (var path in files.Select(f => f.TryGetLocalPath()).OfType<string>())
            if (!_files.Contains(path, StringComparer.OrdinalIgnoreCase)) _files.Add(path);
        if (string.IsNullOrEmpty(_folder) && _files.Count > 0) _folder = Path.GetDirectoryName(_files[0])!;
        Update();
    }

    private async Task PickFolderAsync()
    {
        var start = Directory.Exists(_folder) ? await _window.StorageProvider.TryGetFolderFromPathAsync(_folder) : null;
        var folders = await _window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Strings.Split_PickFolder, AllowMultiple = false, SuggestedStartLocation = start,
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) Folder = path;
    }

    public async Task<BatchRequest?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }
}
