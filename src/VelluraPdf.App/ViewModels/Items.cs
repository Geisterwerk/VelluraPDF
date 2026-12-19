using VelluraPdf.Engine;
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
    /// <summary>Seitenbeschriftung unter der Miniatur (eigene Seitennummer oder Seitenzahl).</summary>
    [ObservableProperty] private string _label = (index + 1).ToString();
    /// <summary>Anzeigegröße in DIP (Seitenverhältnis der Seite, in eine feste Box eingepasst).</summary>
    public double Width { get; } = width;
    public double Height { get; } = height;

    [ObservableProperty] private Bitmap? _image;

    /// <summary>Das Bild zeigt einen älteren Stand der Seite und wird neu angefordert, sobald die Miniatur sichtbar ist.</summary>
    public bool Stale { get; set; }
}

/// <summary>Lesezeichen im Baum der Seitenleiste (bearbeitbar; Änderungen übernimmt das ViewModel als Ganzes).</summary>
public sealed partial class OutlineNode(string title, int pageIndex, double? top = null) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    private string _title = title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageLabel))]
    private int _pageIndex = pageIndex;

    /// <summary>Zielposition (Anzeige-Koordinaten ab Seitenoberkante); null = Seitenanfang.</summary>
    public double? Top { get; set; } = top;

    [ObservableProperty] private bool _isExpanded;

    public OutlineNode? Parent { get; set; }
    public ObservableCollection<OutlineNode> Children { get; } = [];

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Strings.Doc_Untitled : Title;
    public string PageLabel => PageIndex < 0 ? "–" : LabelOf?.Invoke(PageIndex) ?? (PageIndex + 1).ToString();

    /// <summary>Liefert die Seitenbeschriftung (eigene Seitennummern des Dokuments); null = Seitenzahl.</summary>
    public Func<int, string>? LabelOf { get; set; }

    /// <summary>Beschriftungen haben sich geändert: neu anzeigen.</summary>
    public void RefreshPageLabel() => OnPropertyChanged(nameof(PageLabel));

    public OutlineItem ToItem() => new(Title, PageIndex, Children.Select(c => c.ToItem()).ToList(), Top);
}

/// <summary>
/// Zeile der Trefferliste: eine Seite mit Treffern, oder – bei der Suche über alle Tabs – die Überschrift eines Dokuments.
/// <see cref="Tab"/> ist null für das Dokument des eigenen Tabs.
/// </summary>
public sealed partial class SearchResultItem : ObservableObject
{
    public SearchResultItem(int page, int count, MainViewModel? tab = null, bool grouped = false)
    {
        Page = page;
        Tab = tab;
        Label = string.Format(Strings.Doc_PageN, page + 1);
        IsGrouped = grouped;
        _count = count;
    }

    private SearchResultItem(string title, MainViewModel? tab, int count)
    {
        Page = -1;
        Tab = tab;
        Label = title;
        IsHeader = true;
        _count = count;
    }

    /// <summary>Überschrift eines Dokuments (Tab-Titel und Gesamtzahl der Treffer).</summary>
    public static SearchResultItem Header(string title, MainViewModel? tab, int count = 0) => new(title, tab, count);

    public int Page { get; }
    public MainViewModel? Tab { get; }
    public string Label { get; }
    public bool IsHeader { get; }
    public bool IsGrouped { get; }
    /// <summary>Seitenzeilen unter einer Dokument-Überschrift sind eingerückt.</summary>
    public Avalonia.Thickness Indent => IsGrouped ? new(20, 0, 0, 0) : default;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    private int _count;

    public string CountText => Count == 1 ? Strings.Doc_HitCountOne : string.Format(Strings.Doc_HitCountMany, Count);
}

public enum AnnotationTool { Select, Highlight, Underline, StrikeOut, Rectangle, Ellipse, Line, Arrow, Ink, Note, FreeText, Image, Text, Signature, Stamp, Redact, Link, FormField }

/// <summary>Farbe der Palette (für Bindungen als Pinsel).</summary>
public sealed class ColorChoice(string name, string hex)
{
    public string Name { get; } = name;
    public string Hex { get; } = hex;
    public Avalonia.Media.IBrush Brush { get; } = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(hex));
}

/// <summary>Eintrag in der Seitenleiste „Ebenen“: Ebene mit Schalter oder Überschrift einer Gruppe.</summary>
public sealed partial class LayerItem(VelluraPdf.Engine.PdfLayer layer, Func<LayerItem, bool, Task> toggle) : ObservableObject
{
    public int Id { get; } = layer.Id;
    public string Name { get; } = layer.Name;
    public bool IsHeading { get; } = layer.IsHeading;
    public bool IsToggle => !IsHeading;
    public bool IsLocked { get; } = layer.Locked;
    public bool CanToggle => !IsHeading && !IsLocked;
    public Avalonia.Thickness Indent { get; } = new(layer.Depth * 18, 0, 0, 0);

    private bool _isVisible = layer.Visible;
    private bool _silent;

    /// <summary>Schalter in der Liste; eine Änderung durch den Nutzer blendet die Ebene um.</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (!SetProperty(ref _isVisible, value) || _silent) return;
            _ = toggle(this, value);
        }
    }

    /// <summary>Stand aus dem Dokument übernehmen, ohne erneut umzuschalten.</summary>
    public void Sync(bool visible)
    {
        _silent = true;
        try { IsVisible = visible; }
        finally { _silent = false; }
    }
}

/// <summary>Eintrag in der Seitenleiste „Anhänge“.</summary>
public sealed class AttachmentItem(VelluraPdf.Engine.PdfAttachment attachment)
{
    public VelluraPdf.Engine.PdfAttachment Attachment { get; } = attachment;
    public string Name => Attachment.Name;
    public string Details { get; } = string.Join(" · ", new[]
    {
        attachment.Size >= 0 ? FormatSize(attachment.Size) : "",
        attachment.Modified is { } m ? m.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture) : "",
    }.Where(s => s.Length > 0));

    public Material.Icons.MaterialIconKind Icon { get; } = System.IO.Path.GetExtension(attachment.Name).ToLowerInvariant() switch
    {
        ".pdf" => Material.Icons.MaterialIconKind.FilePdfBox,
        ".xml" or ".json" or ".html" or ".htm" => Material.Icons.MaterialIconKind.FileCodeOutline,
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff" or ".svg" => Material.Icons.MaterialIconKind.FileImageOutline,
        ".doc" or ".docx" or ".odt" or ".rtf" => Material.Icons.MaterialIconKind.FileWordOutline,
        ".xls" or ".xlsx" or ".ods" or ".csv" => Material.Icons.MaterialIconKind.FileExcelOutline,
        ".zip" or ".7z" or ".rar" or ".gz" => Material.Icons.MaterialIconKind.FolderZipOutline,
        ".txt" or ".md" => Material.Icons.MaterialIconKind.FileDocumentOutline,
        _ => Material.Icons.MaterialIconKind.FileOutline,
    };

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => string.Format(Strings.Attach_Bytes, bytes),
        < 1024 * 1024 => string.Format(Strings.Attach_KB, (bytes / 1024.0).ToString("0.#", System.Globalization.CultureInfo.CurrentCulture)),
        _ => string.Format(Strings.Attach_MB, (bytes / (1024.0 * 1024)).ToString("0.#", System.Globalization.CultureInfo.CurrentCulture)),
    };
}

/// <summary>Eintrag in der Seitenleiste „Anmerkungen“.</summary>
public sealed class AnnotationItem(int page, VelluraPdf.Engine.Annotation annotation)
{
    public int Page { get; } = page;
    public VelluraPdf.Engine.Annotation Annotation { get; } = annotation;
    public string Title { get; } = string.Format(Strings.Doc_AnnotationTitle, VelluraPdf.Core.AnnotationLabels.Name(annotation.Kind), page + 1);
    public string Text { get; } = annotation.Contents.ReplaceLineEndings(" ");
    public bool HasText => Text.Length > 0;
    public Avalonia.Media.IBrush Brush { get; } = new Avalonia.Media.SolidColorBrush(
        Avalonia.Media.Color.FromRgb(annotation.Color.R, annotation.Color.G, annotation.Color.B));
}
