using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>Formularfeld anlegen oder ändern: Art, Name, Optionen bzw. Vorgabe, Pflichtfeld, Schriftgröße.</summary>
public sealed class FormFieldDialog
{
    private static readonly double[] FontSizes = [0, 8, 9, 10, 11, 12, 14, 16, 18];

    private readonly FormFieldDialogOptions _options;
    private readonly Window _window;
    private readonly ComboBox _kind, _fontSize;
    private readonly TextBox _name, _optionsBox, _default;
    private readonly CheckBox _checked, _required;
    private readonly StackPanel _optionsPanel, _defaultPanel;
    private readonly TextBlock _problem;
    private readonly Button _ok;
    private FormFieldRequest? _result;

    public FormFieldDialog(FormFieldDialogOptions options)
    {
        _options = options;
        var f = options.Field;
        _window = DialogService.CreateDialogWindow(Strings.Field_Title, 460);

        _kind = new ComboBox
        {
            Name = "FieldKind", MinWidth = 220, FontSize = 13.5,
            ItemsSource = new[] { Strings.Field_KindText, Strings.Field_KindMultiline, Strings.Field_KindCheckBox, Strings.Field_KindComboBox },
            SelectedIndex = f.Kind switch
            {
                FormFieldKind.CheckBox => 2,
                FormFieldKind.ComboBox => 3,
                _ => f.Multiline ? 1 : 0,
            },
        };
        _name = new TextBox { Name = "FieldName", Text = f.Name };
        _optionsBox = new TextBox
        {
            Name = "FieldOptions", AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 96,
            Text = string.Join(Environment.NewLine, f.Options ?? []),
        };
        _optionsPanel = new StackPanel { Spacing = 4, Children = { Label(Strings.Field_Options), _optionsBox } };
        _default = new TextBox { Name = "FieldDefault", Text = f.Kind == FormFieldKind.Text ? f.Value : "" };
        _defaultPanel = new StackPanel { Spacing = 4, Children = { Label(Strings.Field_Default), _default } };
        _checked = new CheckBox { Name = "FieldChecked", Content = Strings.Field_Checked, IsChecked = f.IsChecked };
        _required = new CheckBox { Name = "FieldRequired", Content = Strings.Field_Required, IsChecked = f.Required };
        _fontSize = new ComboBox
        {
            Name = "FieldFontSize", Width = 140, FontSize = 13.5,
            ItemsSource = FontSizes.Select(s => s == 0 ? Strings.Field_FontAuto : s.ToString(System.Globalization.CultureInfo.CurrentCulture) + " pt").ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(FontSizes, f.FontSize)),
        };
        _problem = new TextBlock { Name = "FieldProblem", FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#D13438")) };

        _ok = new Button
        {
            Name = "FieldOkButton", Content = options.IsNew ? Strings.Field_Create : Strings.Field_Apply, MinWidth = 110, Padding = new Thickness(16, 7),
            CornerRadius = new CornerRadius(8), IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { if (Build() is { } field) { _result = new FormFieldRequest(field); _window.Close(); } };
        var remove = new Button
        {
            Name = "FieldRemoveButton", Content = Strings.Field_Remove, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsVisible = !options.IsNew,
        };
        remove.Click += (_, _) => { _result = new FormFieldRequest(null, Remove: true); _window.Close(); };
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
                new TextBlock { Text = Strings.Field_Title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = options.IsNew ? Strings.Field_IntroNew : Strings.Field_IntroEdit, FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap },
                new StackPanel { Spacing = 4, Children = { Label(Strings.Field_Kind), _kind } },
                new StackPanel
                {
                    Spacing = 4,
                    Children = { Label(Strings.Field_Name), _name, new TextBlock { Text = Strings.Field_NameHint, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap } },
                },
                _optionsPanel, _defaultPanel, _checked,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 16,
                    Children =
                    {
                        _required,
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal, Spacing = 8,
                            Children = { new TextBlock { Text = Strings.Field_FontSize, FontSize = 13, VerticalAlignment = VerticalAlignment.Center }, _fontSize },
                        },
                    },
                },
                _problem,
                buttons,
            },
        };
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        _kind.SelectionChanged += (_, _) => UpdateKind();
        _window.Opened += (_, _) => { _name.Focus(); _name.SelectAll(); };
        UpdateKind();
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 13 };

    /// <summary>Für Tests: das Fenster des Dialogs.</summary>
    public Window Window => _window;

    public string Problem => _problem.Text ?? "";

    private FormFieldKind Kind => _kind.SelectedIndex switch
    {
        2 => FormFieldKind.CheckBox,
        3 => FormFieldKind.ComboBox,
        _ => FormFieldKind.Text,
    };

    private void UpdateKind()
    {
        _optionsPanel.IsVisible = Kind == FormFieldKind.ComboBox;
        _defaultPanel.IsVisible = Kind == FormFieldKind.Text;
        _checked.IsVisible = Kind == FormFieldKind.CheckBox;
        _fontSize.IsEnabled = Kind != FormFieldKind.CheckBox;
        _problem.Text = "";
    }

    /// <summary>Eingaben prüfen; null und Hinweis, wenn etwas fehlt (öffentlich für Tests).</summary>
    public FormFieldDefinition? Build()
    {
        var name = _name.Text?.Trim() ?? "";
        string? problem = name.Length == 0 ? Strings.Field_ErrName
            : name != _options.Field.Name && name.Contains('.') ? Strings.Field_ErrDot
            : name != _options.Field.Name && _options.TakenNames.Contains(name) ? Strings.Field_ErrTaken
            : null;
        var options = (_optionsBox.Text ?? "").ReplaceLineEndings("\n").Split('\n').Select(o => o.Trim()).Where(o => o.Length > 0).Distinct().ToList();
        if (problem is null && Kind == FormFieldKind.ComboBox && options.Count == 0) problem = Strings.Field_ErrOptions;
        _problem.Text = problem ?? "";
        if (problem is not null) return null;
        var value = Kind switch
        {
            FormFieldKind.Text => _default.Text ?? "",
            FormFieldKind.CheckBox => _checked.IsChecked == true ? "ja" : "",
            _ => options.Contains(_options.Field.Value) ? _options.Field.Value : "",
        };
        return _options.Field with
        {
            Name = name, Kind = Kind, Multiline = _kind.SelectedIndex == 1, Required = _required.IsChecked == true,
            Options = Kind == FormFieldKind.ComboBox ? options : null, Value = value,
            FontSize = Kind == FormFieldKind.CheckBox ? 0 : FontSizes[Math.Max(0, _fontSize.SelectedIndex)],
        };
    }

    public async Task<FormFieldRequest?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }
}
