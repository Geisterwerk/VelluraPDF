using Avalonia.Controls;
using Avalonia.Media;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>Dialog „Kopf- oder Fußzeile hinzufügen“: Text mit Platzhaltern, Position, Schrift, Abstand, erste Seitenzahl.</summary>
public sealed class HeaderFooterDialog : StampDialogBase
{
    private static string[] Positions =>
    [
        Strings.Stamp_TopLeft, Strings.Stamp_TopCenter, Strings.Stamp_TopRight,
        Strings.Stamp_BottomLeft, Strings.Stamp_BottomCenter, Strings.Stamp_BottomRight,
    ];

    private readonly TextBox _text;
    private readonly ComboBox _position, _color;
    private readonly NumericUpDown _size, _margin, _start;
    private readonly TextBlock _preview;

    public HeaderFooterDialog(StampDialogOptions options, HeaderFooterSettings? last) : base(options, Strings.Stamp_HeaderTitle)
    {
        _preview = new TextBlock { FontFamily = new FontFamily(PreviewFont), IsHitTestVisible = false };
        Overlay.Children.Add(_preview);

        _text = Text("HeaderText", last?.Text ?? Strings.Stamp_DefaultHeader);
        _position = Combo("HeaderPosition", Positions, (int)(last?.Position ?? HeaderPosition.BottomCenter));
        _size = Number("HeaderSize", 6, 48, (decimal)(last?.FontSize ?? 10));
        _margin = Number("HeaderMargin", 0, 100, Math.Round((decimal)CropPlanner.ToMm(last?.Margin ?? CropPlanner.ToPoints(10)), 0));
        _start = Number("HeaderStart", 0, 99999, last?.StartNumber ?? 1);
        _color = Combo("HeaderColor", Colors.Select(c => c.Name).ToArray(), ColorIndex(last?.Color, 3));

        Build(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Label(Strings.Stamp_Text), _text,
                new TextBlock { Text = Strings.Stamp_Placeholders, FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap },
                Row(Strings.Stamp_Position, _position),
                Row(Strings.Stamp_FontSize, _size),
                Row(Strings.Stamp_Margin, WithUnit(_margin, "mm")),
                Row(Strings.Stamp_StartNumber, _start),
                Row(Strings.Stamp_Color, _color),
            },
        }, _text);
    }

    public HeaderFooterSettings Settings => new(_text.Text ?? "", (HeaderPosition)Math.Max(0, _position.SelectedIndex), (double)(_size.Value ?? 10),
                                                CropPlanner.ToPoints((double)(_margin.Value ?? 10)), (int)(_start.Value ?? 1), ColorAt(_color));

    public override StampRequest BuildRequest() => new(null, Settings, Ranges);

    protected override int StartNumber => (int)(_start.Value ?? 1);

    protected override string? Validate() =>
        string.IsNullOrWhiteSpace(_text.Text) ? Strings.Stamp_HeaderEmpty : Unsupported(_text.Text) ?? Unsupported(Options.FileName);

    protected override string? Note(bool previewPageChosen) => previewPageChosen ? null : Strings.Stamp_PreviewPageNotChosen;

    protected override void DrawPreview(int number, int total)
    {
        var s = Settings;
        var text = StampPlanner.Expand(s.Text, number, total, Now, Options.FileName).Trim();
        _preview.IsVisible = text.Length > 0;
        if (!_preview.IsVisible) return;
        var stamp = StampPlanner.HeaderFooter(s, Options.PageWidth, Options.PageHeight, text);
        _preview.Text = stamp.Text;
        _preview.FontSize = Math.Max(1, stamp.FontSize * Scale);
        _preview.Foreground = Brush(stamp.Color);
        _preview.Measure(Avalonia.Size.Infinity);
        double w = _preview.DesiredSize.Width;
        double x = stamp.Anchor.X * Scale - stamp.Align switch { StampAlign.Left => 0, StampAlign.Right => w, _ => w / 2 };
        // Grundlinie liegt etwa 0,9 × Schriftgröße unter der Oberkante des TextBlocks
        Canvas.SetLeft(_preview, x);
        Canvas.SetTop(_preview, stamp.Anchor.Y * Scale - _preview.FontSize * 0.9);
    }
}
