using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.Core;

namespace VelluraPdf.App.Services;

/// <summary>Dialog „Wasserzeichen hinzufügen“: Text, Ausrichtung, Größe, Farbe und Deckkraft.</summary>
public sealed class WatermarkDialog : StampDialogBase
{
    private readonly TextBox _text;
    private readonly ComboBox _layout, _size, _color;
    private readonly Slider _opacity;
    private readonly TextBlock _opacityText;
    private readonly TextBlock _preview;

    public WatermarkDialog(StampDialogOptions options, WatermarkSettings? last) : base(options, Strings.Stamp_WatermarkTitle)
    {
        _preview = new TextBlock { FontFamily = new FontFamily(PreviewFont), FontWeight = FontWeight.Bold, RenderTransformOrigin = RelativePoint.Center, IsHitTestVisible = false };
        Overlay.Children.Add(_preview);

        _text = Text("WatermarkText", last?.Text ?? Strings.Stamp_DefaultWatermark);
        _layout = Combo("WatermarkLayout", [Strings.Stamp_Diagonal, Strings.Stamp_Horizontal], last is { Diagonal: false } ? 1 : 0);
        _size = Combo("WatermarkSize", [Strings.Stamp_Small, Strings.Stamp_Medium, Strings.Stamp_Large], (int)(last?.Size ?? WatermarkSize.Medium));
        _color = Combo("WatermarkColor", Colors.Select(c => c.Name).ToArray(), ColorIndex(last?.Color, 0));
        _opacity = new Slider
        {
            Name = "WatermarkOpacity", Minimum = 10, Maximum = 100, Value = Math.Round((last?.Opacity ?? 0.3) * 100),
            SmallChange = 5, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 5, MinWidth = 150,
        };
        _opacity.ValueChanged += (_, _) => Update();
        _opacityText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 13, MinWidth = 40 };

        Build(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Label(Strings.Stamp_Text), _text,
                Row(Strings.Stamp_Layout, _layout),
                Row(Strings.Stamp_Size, _size),
                Row(Strings.Stamp_Color, _color),
                Row(Strings.Stamp_Opacity, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _opacity, _opacityText } }),
            },
        }, _text);
    }

    public WatermarkSettings Settings => new(_text.Text ?? "", (WatermarkSize)Math.Max(0, _size.SelectedIndex), _layout.SelectedIndex != 1,
                                             ColorAt(_color), Math.Round(_opacity.Value) / 100);

    public override StampRequest BuildRequest() => new(Settings, null, Ranges);

    protected override string? Validate() =>
        string.IsNullOrWhiteSpace(_text.Text) ? Strings.Stamp_WatermarkEmpty : Unsupported(_text.Text);

    protected override void DrawPreview(int number, int total)
    {
        _opacityText.Text = $"{Math.Round(_opacity.Value):0} %";
        var s = Settings;
        _preview.IsVisible = !string.IsNullOrWhiteSpace(s.Text);
        if (!_preview.IsVisible) return;
        var stamp = StampPlanner.Watermark(s, Options.PageWidth, Options.PageHeight);
        _preview.Text = stamp.Text;
        _preview.FontSize = 100;
        _preview.Measure(Size.Infinity);
        _preview.FontSize = 100 * stamp.FitWidth * Scale / Math.Max(_preview.DesiredSize.Width, 1);
        _preview.Foreground = Brush(stamp.Color);
        _preview.Opacity = stamp.Opacity;
        _preview.Measure(Size.Infinity);
        var size = _preview.DesiredSize;
        Canvas.SetLeft(_preview, stamp.Anchor.X * Scale - size.Width / 2);
        Canvas.SetTop(_preview, stamp.Anchor.Y * Scale - size.Height / 2);
        _preview.RenderTransform = new RotateTransform(-stamp.Angle);
    }
}
