using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Formulare ausfüllen: Die Ansicht meldet Maus- und Tastatureingaben, PDFium bedient die Felder selbst.
/// Hier liegen nur der Zwischenspeicher der Feldpositionen (für Mauszeiger und Trefferprüfung) und das Neuzeichnen.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly Dictionary<int, IReadOnlyList<FormField>> _formCache = [];
    private readonly HashSet<int> _formLoading = [];
    private int _formRevision = -1;

    /// <summary>Seiten wurden durch eine Formulareingabe verändert und müssen neu gezeichnet werden.</summary>
    public event Action? FormRepainted;

    /// <summary>Hat ein Formularfeld den Eingabefokus? Dann gehen Tasten an das Feld statt an die Ansicht.</summary>
    public bool FormFocused => Session.FormFocused;

    /// <summary>Formularfelder der Seite aus dem Zwischenspeicher; lädt im Hintergrund nach.</summary>
    public IReadOnlyList<FormField> FormFieldsOf(int page)
    {
        if (_formRevision != Session.Revision)
        {
            _formCache.Clear();
            _formLoading.Clear();
            _formRevision = Session.Revision;
        }
        if (_formCache.TryGetValue(page, out var list)) return list;
        if (HasDocument && _formLoading.Add(page)) _ = LoadFormFieldsAsync(page);
        return [];
    }

    private async Task LoadFormFieldsAsync(int page)
    {
        var result = await Session.GetFormFieldsAsync(page);
        if (result is null || _formRevision != Session.Revision) return;
        _formCache[page] = result;
        if (ShowFieldFrames) FieldsLoaded?.Invoke();
    }

    /// <summary>Bedienbares Formularfeld an der Stelle (Anzeige-Koordinaten), sonst null.</summary>
    public FormField? FormFieldAt(int page, PdfPoint p)
    {
        var fields = FormFieldsOf(page);
        for (int i = fields.Count - 1; i >= 0; i--)
        {
            var b = fields[i].Bounds;
            if (p.X >= b.X0 && p.X <= b.X1 && p.Y >= b.Y0 && p.Y <= b.Y1) return fields[i];
        }
        return null;
    }

    public Task FormMouseAsync(int page, FormMouseAction action, PdfPoint point, FormModifiers modifiers) =>
        RunForm(doc => doc.FormMouse(page, action, point, modifiers));

    /// <summary>Taste an das fokussierte Feld; true = vom Feld verarbeitet.</summary>
    public async Task<bool> FormKeyAsync(int virtualKey, FormModifiers modifiers)
    {
        bool edits = virtualKey is 0x08 or 0x0D or 0x2E; // Rücktaste, Eingabe, Entf
        return (await RunForm(doc => doc.FormKey(virtualKey, modifiers), edits)).Handled;
    }

    public Task FormTextAsync(string text) => RunForm(doc => doc.FormText(text), edits: true);

    public Task FormPasteAsync(string text) => RunForm(doc => doc.FormPaste(text), edits: true);

    public Task FormCommandAsync(FormEditCommand command) =>
        RunForm(doc => doc.FormCommand(command), edits: command != FormEditCommand.SelectAll);

    public async Task<string> FormSelectedTextAsync() =>
        Session.Document is { } doc ? await Session.Worker.Run(WorkPriority.Edit, doc.FormSelectedText) : "";

    /// <summary>Eingabe im Feld abschließen (z. B. Escape oder Klick daneben).</summary>
    public Task FormKillFocusAsync() => Session.FormFocused ? RunForm(doc => doc.FormKillFocus()) : Task.CompletedTask;

    private async Task<FormResult> RunForm(Func<IPdfDocument, FormResult> action, bool edits = false)
    {
        var result = await Session.FormAsync(action, edits);
        if (result.Repaint.Count > 0)
        {
            FormRepainted?.Invoke();
            if (result.Changed) foreach (var page in result.Repaint) RefreshThumbnail(page);
        }
        return result;
    }

    private void RefreshThumbnail(int page)
    {
        if (page >= Thumbnails.Count) return;
        if (Session.Render.Request(page, ThumbScale(page), RenderChannel.Thumbnail) is { } image) Thumbnails[page].Image = image;
    }
}
