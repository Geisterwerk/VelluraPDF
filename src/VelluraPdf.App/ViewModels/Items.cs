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
