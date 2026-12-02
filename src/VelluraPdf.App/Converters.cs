using System.Globalization;
using Avalonia.Data.Converters;

namespace VelluraPdf.App;

public static class Converters
{
    /// <summary>true, wenn der gebundene Wert dem Parameter entspricht (für „aktives Werkzeug“).</summary>
    public static readonly IValueConverter EqualsParameter = new FuncValueConverter<object?, object?, bool>((v, p) => Equals(v, p));

    /// <summary>„#RRGGBB“ → Pinsel.</summary>
    public static readonly IValueConverter HexToBrush = new FuncValueConverter<string?, Avalonia.Media.IBrush?>(
        hex => hex is null ? null : new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(hex)));
}
