using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>Anmerkungen: Werkzeuge, Auswahl, Zwischenspeicher je Seite und die Seitenleiste „Anmerkungen“.</summary>
public sealed partial class MainViewModel
{
    public const int AnnotationsTab = 3;

    /// <summary>Feste Farben in drei Reihen zu sechs: kräftig, gedeckt/neutral, hell (Textmarker).</summary>
    public static IReadOnlyList<ColorChoice> Palette { get; } =
    [
        new(Strings.Annot_ColorRed, "#E53935"), new(Strings.Annot_ColorOrange, "#FB8C00"), new(Strings.Annot_ColorYellow, "#FFD600"),
        new(Strings.Annot_ColorGreen, "#43A047"), new(Strings.Annot_ColorTurquoise, "#00ACC1"), new(Strings.Annot_ColorBlue, "#1E88E5"),
        new(Strings.Annot_ColorViolet, "#8E24AA"), new(Strings.Annot_ColorPink, "#D81B60"), new(Strings.Annot_ColorBrown, "#6D4C41"),
        new(Strings.Annot_ColorGray, "#757575"), new(Strings.Annot_ColorBlack, "#212121"), new(Strings.Annot_ColorWhite, "#FFFFFF"),
        new(Strings.Annot_ColorLightYellow, "#FFF176"), new(Strings.Annot_ColorLightGreen, "#AED581"), new(Strings.Annot_ColorLightBlue, "#81D4FA"),
        new(Strings.Annot_ColorRose, "#F48FB1"), new(Strings.Annot_ColorLavender, "#B39DDB"), new(Strings.Annot_ColorApricot, "#FFCC80"),
    ];

    private RecentColors? _colors;

    /// <summary>Zuletzt frei gewählte Farben; wird von der App gesetzt und von allen Tabs geteilt.</summary>
    public RecentColors? Colors
    {
        get => _colors;
        set { _colors = value; RefreshCustomColorItems(); }
    }

    /// <summary>Reihe „Eigene Farben“ im Farbmenü.</summary>
    public ObservableCollection<ColorChoice> CustomColors { get; } = [];

    private void RefreshCustomColorItems()
    {
        CustomColors.Clear();
        foreach (var hex in _colors?.Items ?? []) CustomColors.Add(new ColorChoice(hex, hex));
    }

    /// <summary>Farbwähler öffnen; die gewählte Farbe wird gesetzt und unter „Eigene Farben“ gemerkt.</summary>
    [RelayCommand]
    private async Task PickCustomColor()
    {
        if (Dialogs is null) return;
        var initial = EditFill ? FillColor ?? PenColor : CurrentColor;
        if (RecentColors.Normalize(await Dialogs.PickColorAsync(initial)) is not { } hex) return;
        if (Palette.All(c => c.Hex != hex))
        {
            _colors?.Add(hex);
            RefreshCustomColorItems();
            foreach (var tab in Host?.Items ?? [])
                if (tab != this && tab._colors == _colors) tab.RefreshCustomColorItems();
        }
        await SetColor(hex);
    }

    [ObservableProperty] private AnnotationTool _tool = AnnotationTool.Select;
    [ObservableProperty] private string _markupColor = "#FFD600";
    [ObservableProperty] private string _penColor = "#E53935";
    [ObservableProperty] private double _lineWidth = 2;
    /// <summary>Füllfarbe für neue Rechtecke und Ellipsen; null = ohne Füllung.</summary>
    [ObservableProperty] private string? _fillColor;
    /// <summary>Deckkraft neuer Anmerkungen (außer Freitext), 0–1.</summary>
    [ObservableProperty] private double _opacity = 1;
    /// <summary>Palette wählt die Füllfarbe statt der Rand-/Linienfarbe.</summary>
    [ObservableProperty] private bool _editFill;
    [ObservableProperty] private double _fontSize = 14;
    [ObservableProperty] private string _annotationStatus = "";

    /// <summary>Ausgewählte Anmerkung (Seite, Id); wird von der Ansicht gezeichnet.</summary>
    public (int Page, string Id)? SelectedAnnotation { get; private set; }

    public ObservableCollection<AnnotationItem> AnnotationList { get; } = [];

    /// <summary>Anmerkungen einer Seite sind (neu) verfügbar oder die Auswahl hat sich geändert.</summary>
    public event Action? AnnotationsChanged;

    private readonly Dictionary<int, IReadOnlyList<Annotation>> _annotCache = [];
    private readonly HashSet<int> _annotLoading = [];
    private int _annotRevision = -1;

    public string CurrentColor => Tool == AnnotationTool.Highlight ? MarkupColor : PenColor;
    partial void OnToolChanged(AnnotationTool value)
    {
        OnPropertyChanged(nameof(CurrentColor));
        OnPropertyChanged(nameof(PaletteMark));
        if (value != AnnotationTool.Select) SelectAnnotation(null);
        if (value != AnnotationTool.Signature) PendingSignature = null;
        if (value != AnnotationTool.Stamp) PendingStamp = null;
        OnPropertyChanged(nameof(ShowRedactionBar));
        OnPropertyChanged(nameof(ShowLinkFrames));
        OnPropertyChanged(nameof(ShowFieldFrames));
        AnnotationStatus = value switch
        {
            AnnotationTool.Highlight or AnnotationTool.Underline or AnnotationTool.StrikeOut => Strings.Annot_HintMarkup,
            AnnotationTool.Rectangle or AnnotationTool.Ellipse => Strings.Annot_HintShape,
            AnnotationTool.Line or AnnotationTool.Arrow => Strings.Annot_HintLine,
            AnnotationTool.Ink => Strings.Annot_HintInk,
            AnnotationTool.Note => Strings.Annot_HintNote,
            AnnotationTool.FreeText => Strings.Annot_HintFreeText,
            AnnotationTool.Image => Strings.Annot_HintImage,
            AnnotationTool.Text => Strings.Annot_HintText,
            AnnotationTool.Signature => Strings.Annot_HintSignature,
            AnnotationTool.Stamp => Strings.Annot_HintStamp,
            AnnotationTool.Redact => Strings.Annot_HintRedact,
            AnnotationTool.Link => Strings.Annot_HintLink,
            AnnotationTool.FormField => Strings.Annot_HintFormField,
            _ => "",
        };
    }
    partial void OnMarkupColorChanged(string value) { OnPropertyChanged(nameof(CurrentColor)); OnPropertyChanged(nameof(PaletteMark)); }
    partial void OnPenColorChanged(string value) { OnPropertyChanged(nameof(CurrentColor)); OnPropertyChanged(nameof(PaletteMark)); }

    /// <summary>In der Palette markierte Farbe: Füllfarbe oder Rand-/Linienfarbe, je nach Umschalter.</summary>
    public string PaletteMark => EditFill ? FillColor ?? "" : CurrentColor;
    public bool HasNoFill => FillColor is null;
    public string OpacityText => string.Format(Strings.Annot_OpacityPercent, Opacity * 100);

    /// <summary>Deckkraft in Prozent ohne Einheit („75“), sprachunabhängig – für den aktiven Knopf.</summary>
    public string OpacityPercent => Math.Round(Opacity * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
    partial void OnEditFillChanged(bool value) => OnPropertyChanged(nameof(PaletteMark));
    partial void OnFillColorChanged(string? value)
    {
        OnPropertyChanged(nameof(PaletteMark));
        OnPropertyChanged(nameof(HasNoFill));
    }
    partial void OnOpacityChanged(double value)
    {
        OnPropertyChanged(nameof(OpacityText));
        OnPropertyChanged(nameof(OpacityPercent));
    }

    /// <summary>Wendet Deckkraft und Füllung der aktuellen Einstellungen auf eine neue Anmerkung an.</summary>
    public Annotation Styled(Annotation a) => a with
    {
        Opacity = a.HasOpacity ? Opacity : 1,
        Fill = a.CanFill && FillColor is { } f ? PdfColor.FromHex(f) : null,
    };

    [RelayCommand] private void SetEditFill(bool fill) => EditFill = fill;

    [RelayCommand]
    private async Task NoFill()
    {
        FillColor = null;
        if (SelectedAnnotationData() is { } sel && sel.A.IsEditable && sel.A.CanFill && sel.A.Fill is not null)
            await Session.Execute(new ReplaceAnnotationCommand(sel.Page, sel.A, sel.A with { Fill = null }, Strings.Annot_UndoRemoveFill));
    }

    [RelayCommand]
    private async Task SetOpacity(string percent)
    {
        Opacity = Math.Clamp(double.Parse(percent, System.Globalization.CultureInfo.InvariantCulture) / 100, 0.05, 1);
        if (SelectedAnnotationData() is { } sel && sel.A.IsEditable && sel.A.HasOpacity && Math.Abs(sel.A.Opacity - Opacity) > 0.005)
            await Session.Execute(new ReplaceAnnotationCommand(sel.Page, sel.A, sel.A with { Opacity = Opacity }, Strings.Annot_UndoOpacity));
    }

    [RelayCommand] private void SetTool(AnnotationTool tool) => Tool = HasDocument ? tool : AnnotationTool.Select;

    [RelayCommand]
    private async Task SetColor(string hex)
    {
        if (EditFill)
        {
            FillColor = hex;
            if (SelectedAnnotationData() is { } s && s.A.IsEditable && s.A.CanFill && s.A.Fill?.ToHex() != hex)
                await Session.Execute(new ReplaceAnnotationCommand(s.Page, s.A, s.A with { Fill = PdfColor.FromHex(hex) }, Strings.Annot_UndoFill));
            return;
        }
        if (Tool == AnnotationTool.Highlight) MarkupColor = hex; else PenColor = hex;
        // Ausgewählte Anmerkung direkt umfärben
        if (SelectedAnnotationData() is { } sel && sel.A.IsEditable && sel.A.Color.ToHex() != hex)
            await Session.Execute(new ReplaceAnnotationCommand(sel.Page, sel.A, sel.A with { Color = PdfColor.FromHex(hex) }, Strings.Annot_UndoColor));
    }

    [RelayCommand] private void SetLineWidth(string width) => LineWidth = double.Parse(width, System.Globalization.CultureInfo.InvariantCulture);

    // ================================================================== Zwischenspeicher
    /// <summary>Anmerkungen der Seite aus dem Zwischenspeicher; lädt im Hintergrund nach und meldet sich per <see cref="AnnotationsChanged"/>.</summary>
    public IReadOnlyList<Annotation> AnnotationsOf(int page)
    {
        if (_annotRevision != Session.Revision)
        {
            _annotCache.Clear();
            _annotLoading.Clear();
            _annotRevision = Session.Revision;
        }
        if (_annotCache.TryGetValue(page, out var list)) return list;
        if (HasDocument && _annotLoading.Add(page)) _ = LoadAnnotationsAsync(page);
        return [];
    }

    private async Task LoadAnnotationsAsync(int page)
    {
        var result = await Session.GetAnnotationsAsync(page, page);
        if (result is null || _annotRevision != Session.Revision) return;
        _annotCache[page] = result.Select(r => r.Annotation).ToList();
        AnnotationsChanged?.Invoke();
    }

    /// <summary>Für die Ansicht: zuletzt bekannte Anmerkungen (ohne Nachladen).</summary>
    public Annotation? FindAnnotation(int page, string id) =>
        _annotCache.TryGetValue(page, out var list) ? list.FirstOrDefault(a => a.Id == id) : null;

    private (int Page, Annotation A)? SelectedAnnotationData() =>
        SelectedAnnotation is { } s && FindAnnotation(s.Page, s.Id) is { } a ? (s.Page, a) : null;

    public void SelectAnnotation((int Page, string Id)? selection)
    {
        if (SelectedAnnotation == selection) return;
        SelectedAnnotation = selection;
        if (selection is { } s && FindAnnotation(s.Page, s.Id) is { } a)
            StatusText = a.IsEditable
                ? string.Format(a.Kind is AnnotationKind.Note or AnnotationKind.FreeText or AnnotationKind.Stamp ? Strings.Annot_SelectedEditText : Strings.Annot_Selected, AnnotationLabels.Name(a.Kind))
                : Strings.Annot_ForeignNotEditable;
        AnnotationsChanged?.Invoke();
    }

    private void ResetAnnotations()
    {
        _annotCache.Clear();
        _annotLoading.Clear();
        _annotRevision = -1;
        SelectedAnnotation = null;
        SelectedText = null;
        AnnotationList.Clear();
        AnnotationsChanged?.Invoke();
        if (SidebarTab == AnnotationsTab) _ = LoadAnnotationListAsync();
    }

    /// <summary>Nach einer Bearbeitung: Zwischenspeicher neu laden, Auswahl behalten, sofern es die Anmerkung noch gibt.</summary>
    private void ResetAnnotationCacheKeepSelection()
    {
        var keep = SelectedAnnotation;
        ResetAnnotations();
        SelectedAnnotation = keep;
    }

    partial void OnSidebarTabChanged(int value)
    {
        if (value == AnnotationsTab) _ = LoadAnnotationListAsync();
    }

    private int _listGeneration;

    /// <summary>Alle Anmerkungen des Dokuments für die Seitenleiste – in Häppchen, damit große Dokumente flüssig bleiben.</summary>
    private async Task LoadAnnotationListAsync()
    {
        int gen = ++_listGeneration;
        AnnotationList.Clear();
        int count = Session.Pages.Count;
        for (int first = 0; first < count; first += 40)
        {
            var chunk = await Session.GetAnnotationsAsync(first, Math.Min(count, first + 40) - 1, WorkPriority.Search);
            if (chunk is null || gen != _listGeneration) return;
            foreach (var (page, a) in chunk) AnnotationList.Add(new AnnotationItem(page, a));
        }
    }

    public void ShowAnnotation(AnnotationItem item)
    {
        JumpTo(item.Page);
        Tool = AnnotationTool.Select;
        _annotCache.TryAdd(item.Page, AnnotationList.Where(i => i.Page == item.Page).Select(i => i.Annotation).ToList());
        SelectAnnotation((item.Page, item.Annotation.Id));
    }

    // ================================================================== Bearbeiten
    public Task AddAnnotation(int page, Annotation annotation)
    {
        if (!CanEdit) return Task.CompletedTask;
        _keepPageAfterEdit = CurrentPage;
        return Session.Execute(new AddAnnotationCommand(page, annotation));
    }

    public Task MoveAnnotation(int page, Annotation annotation, double dx, double dy)
    {
        if (!CanEdit || !annotation.IsEditable || (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5)) return Task.CompletedTask;
        _keepPageAfterEdit = CurrentPage;
        return Session.Execute(new ReplaceAnnotationCommand(page, annotation, annotation.Offset(dx, dy), string.Format(Strings.Annot_UndoMove, AnnotationLabels.Name(annotation.Kind))));
    }

    [RelayCommand]
    private async Task DeleteAnnotation()
    {
        if (SelectedAnnotationData() is not { } sel || !CanEdit) return;
        if (!sel.A.IsEditable)
        {
            if (Dialogs is not null) await Dialogs.ShowErrorAsync(Strings.Annot_CannotDeleteTitle, Strings.Annot_CannotDeleteText);
            return;
        }
        _keepPageAfterEdit = CurrentPage;
        SelectAnnotation(null);
        await Session.Execute(new RemoveAnnotationCommand(sel.Page, sel.A));
        StatusText = string.Format(Strings.Annot_Deleted, AnnotationLabels.Name(sel.A.Kind));
    }

    /// <summary>Notiz an der Stelle <paramref name="at"/> (Anzeige-Koordinaten) setzen; fragt nach dem Text.</summary>
    public async Task CreateNoteAsync(int page, PdfPoint at)
    {
        if (Dialogs is null || !CanEdit) return;
        var text = await Dialogs.AskTextAsync(Strings.Annot_NoteTitle, Strings.Annot_NotePrompt, "", Strings.Annot_AddButton);
        if (string.IsNullOrWhiteSpace(text)) return;
        var bounds = new PdfRect(at.X, at.Y, at.X + 22, at.Y + 22);
        await AddAnnotation(page, new Annotation(Annotation.NewId(), AnnotationKind.Note, bounds, PdfColor.FromHex(PenColor), text.Trim()));
    }

    /// <summary>Freitext setzen; ohne aufgezogenen Bereich wird die Größe aus dem Text geschätzt.</summary>
    public async Task CreateFreeTextAsync(int page, PdfRect area, bool sized, double pageWidth)
    {
        if (Dialogs is null || !CanEdit) return;
        var text = await Dialogs.AskTextAsync(Strings.Annot_InsertTextTitle, Strings.Annot_InsertTextPrompt, "", Strings.Annot_InsertButton);
        if (string.IsNullOrWhiteSpace(text) || !await CheckStandardFontAsync(text)) return;
        await AddAnnotation(page, new Annotation(Annotation.NewId(), AnnotationKind.FreeText, FreeTextBounds(text, area, sized, pageWidth, FontSize),
            PdfColor.FromHex(PenColor), text.TrimEnd(), FontSize: FontSize));
    }

    /// <summary>
    /// Rahmen eines Freitexts: mit <paramref name="sized"/> so breit wie <paramref name="area"/>, sonst nach der längsten
    /// Zeile, höchstens bis zum Seitenrand. Hoch genug für den umbrochenen Text.
    /// </summary>
    private static PdfRect FreeTextBounds(string text, PdfRect area, bool sized, double pageWidth, double fontSize)
    {
        var lines = text.TrimEnd().ReplaceLineEndings("\n").Split('\n');
        double width = sized ? area.Width : Math.Min(FreeTextWidth(lines, fontSize), Math.Max(40, pageWidth - area.X0));
        double height = Math.Max(sized ? area.Height : 0, lines.Sum(l => WrappedLines(l, fontSize, width - 6)) * fontSize * 1.25 + 8);
        return new PdfRect(area.X0, area.Y0, area.X0 + width, area.Y0 + height);
    }

    private static double FreeTextWidth(string[] lines, double fontSize) => Math.Max(40, lines.Max(l => l.Length) * fontSize * 0.56 + 10);

    /// <summary>Zeilen nach dem Umbruch; gerechnet mit den etwas breiteren Buchstaben der fetten Schrift, also eher zu viele.</summary>
    private static int WrappedLines(string line, double fontSize, double width)
    {
        int count = 1;
        double x = 0;
        foreach (var word in line.Split(' '))
        {
            double w = StampLayout.TextWidth(word) * fontSize, space = x > 0 ? StampLayout.TextWidth(" ") * fontSize : 0;
            if (x > 0 && x + space + w > width) { count++; x = 0; space = 0; }
            if (w > width) count += (int)(w / Math.Max(width, 1)); // langes Wort: mitten im Wort getrennt
            x += space + (w > width ? w % Math.Max(width, 1) : w);
        }
        return count;
    }

    public async Task EditAnnotationTextAsync(int page, Annotation a)
    {
        if (Dialogs is null || !CanEdit || a.Kind is not (AnnotationKind.Note or AnnotationKind.FreeText or AnnotationKind.Stamp)) return;
        var title = a.Kind switch { AnnotationKind.Note => Strings.Annot_EditNoteTitle, AnnotationKind.Stamp => Strings.Annot_EditStampTitle, _ => Strings.Annot_EditTextTitle };
        var undoLabel = a.Kind switch { AnnotationKind.Note => Strings.Annot_UndoEditNote, AnnotationKind.Stamp => Strings.Annot_UndoEditStamp, _ => Strings.Annot_UndoEditText };
        var prompt = a.Kind switch { AnnotationKind.Note => Strings.Annot_EditNotePrompt, AnnotationKind.Stamp => Strings.Annot_EditStampPrompt, _ => Strings.Annot_EditTextPrompt };
        var text = await Dialogs.AskTextAsync(title, prompt, a.Contents, Strings.Common_Apply);
        if (text is null || text == a.Contents) return;
        if (string.IsNullOrWhiteSpace(text))
        {
            SelectAnnotation((page, a.Id));
            await DeleteAnnotation();
            return;
        }
        if (a.Kind is AnnotationKind.FreeText or AnnotationKind.Stamp && !await CheckStandardFontAsync(text)) return;
        var updated = a with { Contents = a.Kind == AnnotationKind.Stamp ? string.Join("\n", StampLayout.Lines(text)) : text.TrimEnd() };
        if (a.Kind == AnnotationKind.FreeText && page < Session.Pages.Count)
        {
            // Ein aufgezogener Rahmen behält seine Breite; war er nach dem Text bemessen, wächst er mit (bis zum Seitenrand)
            bool sized = Math.Abs(FreeTextWidth(a.Contents.TrimEnd().ReplaceLineEndings("\n").Split('\n'), a.FontSize) - a.Bounds.Width) > 1;
            updated = updated with { Bounds = FreeTextBounds(text, a.Bounds, sized, Session.Pages[page].Width, a.FontSize) };
        }
        _keepPageAfterEdit = CurrentPage;
        await Session.Execute(new ReplaceAnnotationCommand(page, a, updated, undoLabel));
    }

    /// <summary>Freitext nutzt die PDF-Standardschrift (WinAnsi): andere Zeichen würden fehlen.</summary>
    private async Task<bool> CheckStandardFontAsync(string text)
    {
        var bad = text.Where(c => !IsWinAnsi(c)).Distinct().Take(5).ToArray();
        if (bad.Length == 0) return true;
        if (Dialogs is not null)
            await Dialogs.ShowErrorAsync(Strings.Annot_CharsUnsupportedTitle,
                string.Format(Strings.Annot_CharsUnsupportedText, string.Join(" ", bad)));
        return false;
    }

    private static bool IsWinAnsi(char c) => c is '\n' or '\r' or '\t' || (c >= 0x20 && c <= 0x7E) || (c >= 0xA0 && c <= 0xFF) || "€‚ƒ„…†‡ˆ‰Š‹ŒŽ‘’“”•–—˜™š›œžŸ".Contains(c);

    public Task<IReadOnlyList<PdfRect>> TextRectsAsync(int page, PdfPoint from, PdfPoint to) => Session.GetTextRectsAsync(page, from, to);

    public static AnnotationKind? KindOf(AnnotationTool tool) => tool switch
    {
        AnnotationTool.Highlight => AnnotationKind.Highlight,
        AnnotationTool.Underline => AnnotationKind.Underline,
        AnnotationTool.StrikeOut => AnnotationKind.StrikeOut,
        AnnotationTool.Rectangle => AnnotationKind.Rectangle,
        AnnotationTool.Ellipse => AnnotationKind.Ellipse,
        AnnotationTool.Line => AnnotationKind.Line,
        AnnotationTool.Arrow => AnnotationKind.Arrow,
        AnnotationTool.Ink => AnnotationKind.Ink,
        AnnotationTool.Note => AnnotationKind.Note,
        AnnotationTool.FreeText => AnnotationKind.FreeText,
        _ => null,
    };
}
