using Avalonia;
using Avalonia.Controls;

namespace VelluraPdf.App.Controls;

/// <summary>
/// Senkrechte Werkzeugleiste: eine Spalte, solange sie in <see cref="MaxColumnHeight"/> passt, sonst zwei. Die zweite
/// Spalte beginnt an der Trennlinie, die die Spalten am gleichmäßigsten aufteilt (die Trennlinie selbst entfällt dann).
/// Reichen auch zwei Spalten nicht, wird die Leiste so hoch wie nötig – <see cref="ToolbarScrollViewer"/> scrollt sie.
/// </summary>
public sealed class ToolbarPanel : Panel
{
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<ToolbarPanel, double>(nameof(Spacing), 2);

    public static readonly StyledProperty<double> ColumnSpacingProperty =
        AvaloniaProperty.Register<ToolbarPanel, double>(nameof(ColumnSpacing), 4);

    static ToolbarPanel() => AffectsMeasure<ToolbarPanel>(SpacingProperty, ColumnSpacingProperty);

    private double _maxColumnHeight = double.PositiveInfinity;
    private int _split = -1; // Index des Elements, an dem die zweite Spalte beginnt (-1 = eine Spalte)
    private double _columnWidth;

    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }
    public double ColumnSpacing { get => GetValue(ColumnSpacingProperty); set => SetValue(ColumnSpacingProperty, value); }

    /// <summary>Verfügbare Höhe (vom umgebenden Scrollbereich gesetzt, der seinem Inhalt sonst unendlich Platz gibt).</summary>
    public double MaxColumnHeight
    {
        get => _maxColumnHeight;
        set
        {
            if (_maxColumnHeight.Equals(value)) return;
            _maxColumnHeight = value;
            InvalidateMeasure();
        }
    }

    /// <summary>Zahl der Spalten nach der letzten Messung (1 oder 2).</summary>
    public int Columns => _split < 0 ? 1 : 2;

    protected override Size MeasureOverride(Size availableSize)
    {
        var items = Children.Where(c => c.IsVisible).ToList();
        foreach (var c in items) c.Measure(Size.Infinity);
        _columnWidth = items.Count == 0 ? 0 : items.Max(c => c.DesiredSize.Width);

        double single = Height(items, 0, items.Count);
        double limit = Math.Min(MaxColumnHeight, availableSize.Height);
        _split = -1;
        if (single <= limit || items.Count < 2) return new Size(_columnWidth, single);

        // Bevorzugt an einer Trennlinie teilen; gibt es keine, in der Mitte.
        int best = -1;
        double bestHeight = double.PositiveInfinity;
        for (int i = 1; i < items.Count - 1; i++)
        {
            if (items[i] is not Separator) continue;
            double h = Math.Max(Height(items, 0, i), Height(items, i + 1, items.Count));
            if (h < bestHeight) (best, bestHeight) = (i, h);
        }
        if (best < 0)
        {
            for (int i = 1; i < items.Count; i++)
            {
                double h = Math.Max(Height(items, 0, i), Height(items, i, items.Count));
                if (h < bestHeight) (best, bestHeight) = (i, h);
            }
        }
        _split = Children.IndexOf(items[best]);
        return new Size(_columnWidth * 2 + ColumnSpacing, bestHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0, y = 0;
        bool first = true;
        for (int i = 0; i < Children.Count; i++)
        {
            var c = Children[i];
            if (!c.IsVisible) continue;
            if (i == _split)
            {
                x += _columnWidth + ColumnSpacing;
                y = 0;
                first = true;
                if (c is Separator)
                {
                    // Trennlinie am Spaltenwechsel entfällt: außerhalb anordnen – mit leerer Fläche bliebe sie wegen
                    // ihrer festen Breite und Höhe als kurzer Strich oben links stehen.
                    c.Arrange(new Rect(new Point(-10_000, -10_000), c.DesiredSize));
                    continue;
                }
            }
            if (!first) y += Spacing;
            first = false;
            var d = c.DesiredSize;
            c.Arrange(new Rect(x + (_columnWidth - d.Width) / 2, y, d.Width, d.Height));
            y += d.Height;
        }
        return finalSize;
    }

    private double Height(List<Control> items, int from, int to) =>
        to <= from ? 0 : items.Skip(from).Take(to - from).Sum(c => c.DesiredSize.Height) + Spacing * (to - from - 1);
}

/// <summary>Scrollbereich der Werkzeugleiste: gibt der <see cref="ToolbarPanel"/> die tatsächlich verfügbare Höhe weiter.</summary>
public sealed class ToolbarScrollViewer : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Content is ToolbarPanel panel)
            panel.MaxColumnHeight = Math.Max(0, availableSize.Height - Padding.Top - Padding.Bottom);
        return base.MeasureOverride(availableSize);
    }
}
