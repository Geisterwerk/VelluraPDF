using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace VelluraPdf.App.ViewModels;

public enum FitMode { None, Width, Page }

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

public enum AnnotationTool { Select, Highlight, Underline, StrikeOut, Rectangle, Ellipse, Ink, Note, FreeText, Image, Text, Signature }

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
