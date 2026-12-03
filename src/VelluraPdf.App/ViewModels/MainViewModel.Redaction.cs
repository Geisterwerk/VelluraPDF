using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Schwärzen in zwei Schritten: Bereiche werden erst vorgemerkt (aufziehen, Textauswahl oder Suchbegriff) und
/// erst mit „Schwärzen anwenden“ endgültig aus den Seiten entfernt.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly Dictionary<int, List<PdfRect>> _redactions = [];

    /// <summary>Vorgemerkte Bereiche je Seite (Anzeige-Koordinaten).</summary>
    public IReadOnlyDictionary<int, List<PdfRect>> RedactionMarks => _redactions;

    public int RedactionCount => _redactions.Values.Sum(l => l.Count);
    public bool HasRedactions => RedactionCount > 0;
    public string RedactionSummary => RedactionCount == 1 ? "1 Bereich vorgemerkt" : $"{RedactionCount} Bereiche vorgemerkt";
    /// <summary>Leiste „Schwärzen“ zeigen: Werkzeug aktiv oder Bereiche vorgemerkt.</summary>
    public bool ShowRedactionBar => HasDocument && (Tool == AnnotationTool.Redact || HasRedactions);

    /// <summary>Suchbegriff, dessen Fundstellen im ganzen Dokument vorgemerkt werden.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MarkRedactionTermCommand))]
    private string _redactionTerm = "";

    /// <summary>Vorgemerkte Bereiche haben sich geändert (zum Neuzeichnen).</summary>
    public event Action? RedactionsChanged;

    private void NotifyRedactions()
    {
        OnPropertyChanged(nameof(RedactionCount));
        OnPropertyChanged(nameof(HasRedactions));
        OnPropertyChanged(nameof(RedactionSummary));
        OnPropertyChanged(nameof(ShowRedactionBar));
        ApplyRedactionsCommand.NotifyCanExecuteChanged();
        DiscardRedactionsCommand.NotifyCanExecuteChanged();
        RedactionsChanged?.Invoke();
    }

    public void AddRedaction(int page, PdfRect area) => AddRedactions(page, [area]);

    public void AddRedactions(int page, IEnumerable<PdfRect> areas)
    {
        if (!CanEdit) return;
        var list = _redactions.TryGetValue(page, out var l) ? l : _redactions[page] = [];
        foreach (var a in areas)
            if (a.Width > 0.5 && a.Height > 0.5 && !list.Contains(a)) list.Add(a);
        NotifyRedactions();
    }

    /// <summary>Vormerkung unter dem Punkt entfernen. true = es gab eine.</summary>
    public bool RemoveRedactionAt(int page, PdfPoint p)
    {
        if (!_redactions.TryGetValue(page, out var list)) return false;
        int i = list.FindLastIndex(r => p.X >= r.X0 && p.X <= r.X1 && p.Y >= r.Y0 && p.Y <= r.Y1);
        if (i < 0) return false;
        list.RemoveAt(i);
        if (list.Count == 0) _redactions.Remove(page);
        NotifyRedactions();
        return true;
    }

    /// <summary>Ausgewählten Text zum Schwärzen vormerken (Kontextmenü).</summary>
    [RelayCommand(CanExecute = nameof(CanMarkSelection))]
    private void MarkSelectionForRedaction()
    {
        if (SelectedText is not { } sel) return;
        AddRedactions(sel.Page, sel.Span.Rects.Select(r => Pad(r, 1)));
        ClearTextSelection();
        StatusText = $"{RedactionSummary} – „Schwärzen anwenden“ entfernt sie endgültig";
    }

    private bool CanMarkSelection() => HasTextSelection && CanEdit;

    /// <summary>Alle Fundstellen des Suchbegriffs im Dokument vormerken.</summary>
    [RelayCommand(CanExecute = nameof(CanMarkTerm))]
    private async Task MarkRedactionTerm()
    {
        var term = RedactionTerm.Trim();
        if (term.Length == 0 || !CanEdit) return;
        var hits = await Session.SearchAllAsync(term);
        int count = 0;
        foreach (var (page, rects) in hits)
        {
            AddRedactions(page, rects.Select(r => Pad(r, 1)));
            count += rects.Count;
        }
        StatusText = count == 0 ? $"„{term}“ kommt im Dokument nicht vor."
            : $"„{term}“: {count} Fundstelle{(count == 1 ? "" : "n")} auf {hits.Count} Seite{(hits.Count == 1 ? "" : "n")} vorgemerkt";
    }

    private bool CanMarkTerm() => RedactionTerm.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(HasRedactions))]
    private void DiscardRedactions()
    {
        ClearRedactions();
        StatusText = "Vorgemerkte Bereiche verworfen";
    }

    private void ClearRedactions()
    {
        if (_redactions.Count == 0) return;
        _redactions.Clear();
        NotifyRedactions();
    }

    [RelayCommand(CanExecute = nameof(HasRedactions))]
    private async Task ApplyRedactions()
    {
        if (!HasRedactions || !CanEdit || Dialogs is null) return;
        int pages = _redactions.Count;
        bool ok = await Dialogs.ConfirmAsync("Schwärzen anwenden",
            $"{RedactionSummary.Replace(" vorgemerkt", "")} auf {pages} Seite{(pages == 1 ? "" : "n")} werden geschwärzt.\n\n" +
            "Der Inhalt darunter wird vollständig entfernt. Die betroffenen Seiten werden dabei zu Bildern: " +
            "Text darauf lässt sich danach nicht mehr auswählen oder durchsuchen.\n\n" +
            "Rückgängig ist bis zum Speichern möglich. Prüfe das Ergebnis vor der Weitergabe selbst.",
            "Schwärzen");
        if (!ok) return;
        await FormKillFocusAsync();
        var areas = _redactions.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<PdfRect>)kv.Value.ToArray());
        var cmd = new RedactCommand(areas);
        ClearRedactions();
        Tool = AnnotationTool.Select;
        await Session.Execute(cmd);
        StatusText = $"{cmd.Label.Replace("schwärzen", "geschwärzt")} – beim Speichern wird der Inhalt endgültig aus der Datei entfernt";
    }

    private static PdfRect Pad(PdfRect r, double by) => new(r.X0 - by, r.Y0 - by, r.X1 + by, r.Y1 + by);
}
