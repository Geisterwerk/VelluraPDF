using System.Globalization;
using Avalonia.Data.Converters;

namespace VelluraPdf.App;

public static class Converters
{
    /// <summary>true, wenn der gebundene Wert dem Parameter entspricht (für „aktives Werkzeug“).</summary>
    public static readonly IValueConverter EqualsParameter = new FuncValueConverter<object?, object?, bool>((v, p) => Equals(v, p));
    public static readonly IValueConverter NotEqualsParameter = new FuncValueConverter<object?, object?, bool>((v, p) => !Equals(v, p));

    /// <summary>true, wenn die gebundene Zahl dem als Text angegebenen Parameter entspricht (Strichstärke, Schriftgröße).</summary>
    public static readonly IValueConverter EqualsNumber = new FuncValueConverter<double, string?, bool>(
        (v, p) => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && Math.Abs(v - n) < 0.001);

    /// <summary>true, wenn alle Werte gleich sind (Text ohne Groß-/Kleinschreibung; z. B. „aktuelle Farbe“).</summary>
    public static readonly IMultiValueConverter AllEqual = new FuncMultiValueConverter<object?, bool>(values =>
    {
        var list = values.Select(v => v?.ToString()).ToList();
        return list.Count > 1 && list.All(v => v is not null && string.Equals(v, list[0], StringComparison.OrdinalIgnoreCase));
    });

    /// <summary>„#RRGGBB“ → Pinsel.</summary>
    public static readonly IValueConverter HexToBrush = new FuncValueConverter<string?, Avalonia.Media.IBrush?>(
        hex => hex is null ? null : new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(hex)));
}
