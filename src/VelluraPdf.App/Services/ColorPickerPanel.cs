using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.Core;

namespace VelluraPdf.App.Services;

/// <summary>
/// Inhalt des Dialogs „Weitere Farben“: Farbfeld (Farbton × Sättigung), Helligkeitsregler, Vorschau und Hex-Feld.
/// Alle Teile werden über HSV abgeglichen, damit Farbton und Sättigung bei sehr dunklen Farben nicht verloren gehen.
/// </summary>
public sealed class ColorPickerPanel : StackPanel
{
    private readonly ColorSpectrum _spectrum;
    private readonly ColorSlider _slider;
    private readonly Border _preview;
    private bool _syncing;

    public TextBox HexBox { get; }

    public ColorPickerPanel(Color initial)
    {
        Spacing = 14;
        _spectrum = new ColorSpectrum
        {
            Width = 280, Height = 220,
            Components = ColorSpectrumComponents.HueSaturation,
            Shape = ColorSpectrumShape.Box,
            CornerRadius = new CornerRadius(8),
        };
        _slider = new ColorSlider
        {
            Orientation = Orientation.Vertical,
            Width = 22, Height = 220,
            ColorModel = ColorModel.Hsva,
            ColorComponent = ColorComponent.Component3, // Helligkeit (V)
            IsAlphaVisible = false,
        };
        _preview = new Border { Height = 30, CornerRadius = new CornerRadius(8) };
        HexBox = new TextBox
        {
            Width = 110, MaxLength = 7,
            FontFamily = new FontFamily("Consolas, Menlo, monospace"),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
        top.Children.Add(_slider);
        top.Children.Add(_spectrum);

        var hexRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        hexRow.Children.Add(new TextBlock { Text = "Hex", VerticalAlignment = VerticalAlignment.Center });
        hexRow.Children.Add(HexBox);
        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _preview.Margin = new Thickness(0, 0, 14, 0);
        bottom.Children.Add(_preview);
        Grid.SetColumn(hexRow, 1);
        bottom.Children.Add(hexRow);

        Children.Add(top);
        Children.Add(bottom);

        Apply(initial.ToHsv(), null);
        _spectrum.PropertyChanged += (_, e) =>
        {
            if (e.Property == ColorSpectrum.HsvColorProperty) Apply(_spectrum.HsvColor, _spectrum);
        };
        _slider.PropertyChanged += (_, e) =>
        {
            if (e.Property == ColorSlider.HsvColorProperty) Apply(_slider.HsvColor, _slider);
        };
        HexBox.TextChanged += (_, _) =>
        {
            if (!_syncing && RecentColors.Normalize(HexBox.Text) is { } h) Apply(Color.Parse(h).ToHsv(), HexBox);
        };
    }

    /// <summary>Aktuelle Farbe (ohne Transparenz).</summary>
    public Color Color
    {
        get => _spectrum.HsvColor.ToRgb() is var c ? Color.FromRgb(c.R, c.G, c.B) : default;
        set => Apply(value.ToHsv(), null);
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private void Apply(HsvColor hsv, object? source)
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            hsv = new HsvColor(1, hsv.H, hsv.S, hsv.V);
            if (source != _spectrum) _spectrum.HsvColor = hsv;
            if (source != _slider) _slider.HsvColor = hsv;
            var rgb = hsv.ToRgb();
            _preview.Background = new SolidColorBrush(rgb);
            if (source != HexBox) HexBox.Text = ToHex(rgb);
        }
        finally
        {
            _syncing = false;
        }
    }
}
