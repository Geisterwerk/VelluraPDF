using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace VelluraPdf.App.ViewModels;

public enum FitMode { None, Width, Page }

/// <summary>Seitenanordnung: Einzelseiten untereinander oder Doppelseiten (Buchansicht).</summary>
public enum PageLayout { Single, TwoPage, TwoPageCover }

/// <summary>Welche Seiten nebeneinander stehen. Bei <see cref="PageLayout.TwoPageCover"/> steht die Titelseite allein rechts.</summary>
public static class Spreads
{
    public static bool IsTwoPage(PageLayout layout) => layout != PageLayout.Single;

    /// <summary>Erste Seite der Zeile, in der <paramref name="page"/> steht.</summary>
    public static int RowStart(int page, PageLayout layout) => layout switch
    {
        PageLayout.TwoPage => page - page % 2,
        PageLayout.TwoPageCover => page <= 0 ? 0 : page - (page + 1) % 2,
        _ => page,
    };

    /// <summary>Anzahl Seiten in der Zeile, die bei <paramref name="start"/> beginnt.</summary>
    public static int RowCount(int start, int pageCount, PageLayout layout) =>
        layout == PageLayout.Single || (layout == PageLayout.TwoPageCover && start == 0) ? 1 : Math.Clamp(pageCount - start, 1, 2);

    /// <summary>Steht die Seite auf der rechten Hälfte der Doppelseite?</summary>
    public static bool IsRight(int page, PageLayout layout) => layout switch
    {
        PageLayout.TwoPage => page % 2 == 1,
        PageLayout.TwoPageCover => page % 2 == 0,
        _ => false,
    };

    /// <summary>Erste Seite der nächsten (<paramref name="delta"/> = 1) bzw. vorigen (−1) Zeile, auf das Dokument begrenzt.</summary>
    public static int Step(int page, int delta, int pageCount, PageLayout layout)
    {
        if (pageCount <= 0) return 0;
        int start = RowStart(Math.Clamp(page, 0, pageCount - 1), layout);
        int target = delta > 0 ? start + RowCount(start, pageCount, layout) : RowStart(start - 1, layout);
        return target >= pageCount ? start : Math.Max(0, target);
    }
}

public sealed partial class ThumbnailItem(int index, double width, double height) : ObservableObject
{
    public int Index { get; } = index;
    public string Label => (Index + 1).ToString();
    /// <summary>Anzeigegröße in DIP (Seitenverhältnis der Seite, in eine feste Box eingepasst).</summary>
    public double Width { get; } = width;
    public double Height { get; } = height;

    [ObservableProperty] private Bitmap? _image;

    /// <summary>Das Bild zeigt einen älteren Stand der Seite und wird neu angefordert, sobald die Miniatur sichtbar ist.</summary>
    public bool Stale { get; set; }
}

public sealed class OutlineNode(string title, int pageIndex)
{
    public string Title { get; } = string.IsNullOrWhiteSpace(title) ? "(ohne Titel)" : title;
    public int PageIndex { get; } = pageIndex;
    public ObservableCollection<OutlineNode> Children { get; } = [];
}

public sealed class SearchResultItem(int page, int count)
{
    public int Page { get; } = page;
    public string Label { get; } = $"Seite {page + 1}";
    public string CountText { get; } = count == 1 ? "1 Treffer" : $"{count} Treffer";
}

public enum AnnotationTool { Select, Highlight, Underline, StrikeOut, Rectangle, Ellipse, Ink, Note, FreeText, Image, Text, Signature, Redact }

/// <summary>Farbe der Palette (für Bindungen als Pinsel).</summary>
public sealed class ColorChoice(string name, string hex)
{
    public string Name { get; } = name;
    public string Hex { get; } = hex;
    public Avalonia.Media.IBrush Brush { get; } = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(hex));
}

/// <summary>Eintrag in der Seitenleiste „Anmerkungen“.</summary>
public sealed class AnnotationItem(int page, VelluraPdf.Engine.Annotation annotation)
{
    public int Page { get; } = page;
    public VelluraPdf.Engine.Annotation Annotation { get; } = annotation;
    public string Title { get; } = $"{VelluraPdf.Core.AnnotationLabels.Name(annotation.Kind)} · Seite {page + 1}";
    public string Text { get; } = annotation.Contents.ReplaceLineEndings(" ");
    public bool HasText => Text.Length > 0;
    public Avalonia.Media.IBrush Brush { get; } = new Avalonia.Media.SolidColorBrush(
        Avalonia.Media.Color.FromRgb(annotation.Color.R, annotation.Color.G, annotation.Color.B));
}
