using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>Ausgewählter Text auf einer Seite.</summary>
public sealed record TextSelection(int Page, TextSpan Span);

/// <summary>Text auswählen und kopieren. Die Ansicht meldet die Mausbewegung, der Text kommt aus der Engine.</summary>
public sealed partial class MainViewModel
{
    private readonly Dictionary<int, IReadOnlyList<PdfRect>> _textLineCache = [];
    private readonly HashSet<int> _textLineLoading = [];
    private int _textLineRevision = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTextSelection))]
    [NotifyCanExecuteChangedFor(nameof(CopyTextCommand))]
    [NotifyCanExecuteChangedFor(nameof(MarkSelectionForRedactionCommand))]
    private TextSelection? _selectedText;

    public bool HasTextSelection => SelectedText is { Span.IsEmpty: false };

    /// <summary>Wird bei jeder Änderung der Textauswahl ausgelöst (zum Neuzeichnen).</summary>
    public event Action? TextSelectionChanged;

    partial void OnSelectedTextChanged(TextSelection? value) => TextSelectionChanged?.Invoke();

    public Task<TextSpan> TextAsync(int page, PdfPoint from, PdfPoint to) => Session.GetTextAsync(page, from, to);

    public void SelectText(int page, TextSpan span) => SelectedText = span.IsEmpty ? null : new TextSelection(page, span);

    public void ClearTextSelection() => SelectedText = null;

    /// <summary>Zeilenrechtecke einer Seite aus dem Zwischenspeicher (für den Textcursor); lädt im Hintergrund nach.</summary>
    public IReadOnlyList<PdfRect> TextLinesOf(int page)
    {
        if (_textLineRevision != Session.Revision)
        {
            _textLineCache.Clear();
            _textLineLoading.Clear();
            _textLineRevision = Session.Revision;
        }
        if (_textLineCache.TryGetValue(page, out var list)) return list;
        if (HasDocument && _textLineLoading.Add(page)) _ = LoadTextLinesAsync(page);
        return [];
    }

    private async Task LoadTextLinesAsync(int page)
    {
        int revision = Session.Revision;
        var span = await Session.GetPageTextAsync(page);
        if (revision != Session.Revision || _textLineRevision != revision) return;
        _textLineCache[page] = span.Rects;
    }

    /// <summary>Liegt an der Stelle (Anzeige-Koordinaten) Text? Nur aus dem Zwischenspeicher.</summary>
    public bool IsTextAt(int page, PdfPoint p) =>
        TextLinesOf(page).Any(r => p.X >= r.X0 - 1 && p.X <= r.X1 + 1 && p.Y >= r.Y0 - 2 && p.Y <= r.Y1 + 2);

    /// <summary>Strg+A: gesamten Text der aktuellen Seite auswählen.</summary>
    [RelayCommand]
    private async Task SelectPageText()
    {
        if (!HasDocument) return;
        int page = CurrentPage;
        var span = await Session.GetPageTextAsync(page);
        SelectText(page, span);
        StatusText = span.IsEmpty
            ? "Auf dieser Seite gibt es keinen auswählbaren Text (bei gescannten Seiten ist der Text nur ein Bild)."
            : $"Text von Seite {page + 1} ausgewählt – Strg+C kopiert";
    }

    [RelayCommand(CanExecute = nameof(HasTextSelection))]
    private async Task CopyText()
    {
        if (SelectedText is not { } sel || sel.Span.IsEmpty || Dialogs is null) return;
        await Dialogs.SetClipboardTextAsync(sel.Span.Text.Replace("\n", Environment.NewLine));
        int n = sel.Span.Text.Count(c => !char.IsWhiteSpace(c));
        StatusText = n == 1 ? "1 Zeichen kopiert" : $"{n} Zeichen kopiert";
    }
}
