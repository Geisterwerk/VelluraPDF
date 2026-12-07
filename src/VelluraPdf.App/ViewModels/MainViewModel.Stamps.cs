using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>Fertiger Stempel im Auswahlmenü.</summary>
public sealed class StampPreset(string text, string color, bool date = true)
{
    public string Text { get; } = text;
    public string Color { get; } = color;
    /// <summary>Bekommt der Stempel das heutige Datum als zweite Zeile (sofern im Menü eingeschaltet)?</summary>
    public bool Date { get; } = date;
    public IBrush Brush { get; } = new SolidColorBrush(Avalonia.Media.Color.Parse(color));
}

/// <summary>
/// Stempel („Entwurf“, „Geprüft“ + Datum …) als PDF-Stempel-Anmerkung: auswählen, dann wie die Unterschrift per Klick
/// (Standardgröße) oder aufgezogenem Rahmen setzen. Verschieben, umfärben, Text ändern (Doppelklick) und löschen wie
/// bei anderen Anmerkungen.
/// </summary>
public sealed partial class MainViewModel
{
    public const string StampRed = "#D32F2F", StampGreen = "#2E7D32", StampBlue = "#1565C0";

    public static IReadOnlyList<StampPreset> StampPresets { get; } =
    [
        new(Strings.Stamp_Draft, StampRed, date: false),
        new(Strings.Stamp_Reviewed, StampGreen),
        new(Strings.Stamp_Approved, StampGreen),
        new(Strings.Stamp_Rejected, StampRed),
        new(Strings.Stamp_Done, StampBlue),
        new(Strings.Stamp_Received, StampBlue),
        new(Strings.Stamp_Confidential, StampRed, date: false),
        new(Strings.Stamp_Copy, StampBlue, date: false),
    ];

    /// <summary>Heutiges Datum an Stempel anhängen (gilt für alle Tabs, wird in den Einstellungen gemerkt).</summary>
    public bool StampWithDate
    {
        get => Settings.Current.StampWithDate;
        set
        {
            if (StampWithDate == value) return;
            Settings.Update(s => s with { StampWithDate = value });
            OnPropertyChanged();
            foreach (var tab in Host?.Items ?? [])
                if (tab != this) tab.OnPropertyChanged(nameof(StampWithDate));
        }
    }

    /// <summary>Für Tests austauschbar.</summary>
    public static Func<DateTime> Today { get; set; } = () => DateTime.Today;

    /// <summary>Stempel, der beim nächsten Klick gesetzt wird (Werkzeug „Stempel“): Text und Farbe.</summary>
    public (string Text, string Color)? PendingStamp { get; private set; }

    private string _lastCustomStamp = "";

    [RelayCommand] private void ToggleStampDate() => StampWithDate = !StampWithDate;

    [RelayCommand]
    private void UseStamp(StampPreset? preset)
    {
        if (preset is null) return;
        BeginPlacingStamp(StampText(preset.Text, preset.Date), preset.Color);
    }

    [RelayCommand]
    private async Task CustomStamp()
    {
        if (Dialogs is null || !CanEdit) return;
        var text = await Dialogs.AskTextAsync(Strings.Stamp_CustomTitle, Strings.Stamp_CustomPrompt, _lastCustomStamp, Strings.Doc_Continue);
        text = text?.Replace("\r", " ").Replace("\n", " ").Trim();
        if (string.IsNullOrEmpty(text) || !await CheckStandardFontAsync(text)) return;
        _lastCustomStamp = text;
        BeginPlacingStamp(StampText(text, date: true), PenColor);
    }

    private string StampText(string text, bool date) =>
        date && StampWithDate ? $"{text}\n{Today().ToString("d", CultureInfo.CurrentUICulture)}" : text;

    private void BeginPlacingStamp(string text, string color)
    {
        if (!HasDocument || !CanEdit) return;
        PendingStamp = (text, color);
        Tool = AnnotationTool.Stamp;
    }

    /// <summary>
    /// Stempel-Anmerkung für den wartenden Stempel: im aufgezogenen Rahmen oder in Standardgröße um <paramref name="at"/>
    /// zentriert, jeweils innerhalb der Seite. null, wenn kein Stempel wartet.
    /// </summary>
    public Annotation? StampAnnotation(int page, PdfRect? frame, PdfPoint at)
    {
        if (PendingStamp is not { } stamp || page < 0 || page >= Session.Pages.Count) return null;
        var info = Session.Pages[page];
        PdfRect box;
        if (frame is { } f) box = f;
        else
        {
            var (w, h) = StampLayout.DefaultSize(stamp.Text);
            double shrink = Math.Min(1, info.Width * 0.8 / w);
            (w, h) = (w * shrink, h * shrink);
            double x0 = Math.Clamp(at.X - w / 2, 0, Math.Max(0, info.Width - w)), y0 = Math.Clamp(at.Y - h / 2, 0, Math.Max(0, info.Height - h));
            box = new PdfRect(x0, y0, x0 + w, y0 + h);
        }
        return new Annotation(Annotation.NewId(), AnnotationKind.Stamp, box, PdfColor.FromHex(stamp.Color), stamp.Text, Opacity: Opacity);
    }

    /// <summary>Wartenden Stempel setzen; danach zurück zum Auswahl-Werkzeug.</summary>
    public async Task PlaceStampAsync(int page, PdfRect? frame, PdfPoint at)
    {
        if (!CanEdit || StampAnnotation(page, frame, at) is not { } annotation) return;
        Tool = AnnotationTool.Select;
        await AddAnnotation(page, annotation);
        StatusText = Strings.Stamp_Placed;
    }
}
