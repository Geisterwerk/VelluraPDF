using VelluraPdf.Engine;

namespace VelluraPdf.Core;

/// <summary>Bearbeitungsschritt (Command-Pattern). <see cref="Do"/>/<see cref="Undo"/> laufen im Worker-Thread.</summary>
public interface IEditCommand
{
    string Label { get; }
    void Do(IPdfDocument doc);
    void Undo(IPdfDocument doc);

    /// <summary>
    /// Bleibt jede Seite an ihrem Index? false bei Befehlen, die Seiten umsortieren, einfügen oder löschen – dann
    /// passen alte Seitenbilder nicht mehr als Platzhalter, auch wenn Anzahl und Größen gleich bleiben.
    /// </summary>
    bool KeepsPageOrder => true;
}

public sealed class RotatePagesCommand(IReadOnlyList<int> pages, int delta) : IEditCommand
{
    private readonly int[] _pages = pages.Distinct().Order().ToArray();
    public string Label => _pages.Length == 1 ? Strings.Commands_RotatePage : string.Format(Strings.Commands_RotatePages, _pages.Length);
    public void Do(IPdfDocument doc) => doc.RotatePages(_pages, delta);
    public void Undo(IPdfDocument doc) => doc.RotatePages(_pages, -delta);
}

/// <summary>
/// Lesezeichen über ein Löschen und Wiedereinfügen von Seiten retten: Die wiederhergestellten Seiten sind neue Objekte,
/// Lesezeichen auf die alten zeigen danach ins Leere. Rückgängig setzt deshalb den Stand von vorher wieder.
/// </summary>
internal static class OutlineKeeper
{
    public static void Restore(IPdfDocument doc, IReadOnlyList<OutlineItem>? before)
    {
        if (before is null || OutlineItem.SameTree(doc.GetOutline(), before)) return;
        try { doc.SetOutline(before); }
        catch (PdfEditException) { /* z. B. verschlüsselt: Lesezeichen lassen sich nicht ändern */ }
    }
}

public sealed class DeletePagesCommand(IReadOnlyList<int> pages) : IEditCommand
{
    private readonly int[] _pages = pages.Distinct().Order().ToArray();
    private IPageSnapshot? _snapshot;
    private IReadOnlyList<OutlineItem>? _outline;
    private object? _state; // bei Seiten mit Formularfeldern der Dateistand, sonst Ziele betroffener Links
    private IReadOnlyList<PageLabelRange> _labels = [];
    public string Label => _pages.Length == 1 ? Strings.Commands_DeletePage : string.Format(Strings.Commands_DeletePages, _pages.Length);
    public bool KeepsPageOrder => false;

    public void Do(IPdfDocument doc)
    {
        _snapshot = doc.SnapshotPages(_pages);
        _outline = doc.GetOutline();
        _labels = doc.GetPageLabelRanges();
        _state = doc.DeletePagesForUndo(_pages);
    }

    public void Undo(IPdfDocument doc)
    {
        if (_state is not null && doc.RestorePages(_state)) return;
        // Aufsteigend an den Originalpositionen einfügen stellt die Reihenfolge exakt wieder her.
        for (int k = 0; k < _pages.Length; k++) doc.InsertFromSnapshot(_snapshot!, k, _pages[k]);
        if (_state is not null) doc.RestoreLinkTargets(_state);
        if (_labels.Count > 0 && !doc.IsEncrypted && !_labels.SequenceEqual(doc.GetPageLabelRanges())) doc.SetPageLabelRanges(_labels);
        OutlineKeeper.Restore(doc, _outline);
    }
}

public sealed class MovePageCommand(int source, int target) : IEditCommand
{
    public string Label => Strings.Commands_MovePage;
    public bool KeepsPageOrder => false;
    public void Do(IPdfDocument doc) => doc.MovePage(source, target);
    public void Undo(IPdfDocument doc) => doc.MovePage(target, source);
}

/// <summary>Alle Seiten eines anderen PDFs einfügen (Zusammenführen).</summary>
public sealed class InsertPagesCommand(IPageSnapshot snapshot, int at, string sourceName, string? label = null) : IEditCommand
{
    private int _at = at;
    private object? _state; // nur bei Seiten mit Formularfeldern
    public string Label => label ?? string.Format(Strings.Commands_InsertFile, sourceName);
    public int PageCount => snapshot.PageCount;
    public bool KeepsPageOrder => false;

    public void Do(IPdfDocument doc)
    {
        _at = Math.Clamp(_at, 0, doc.PageCount);
        _state = doc.InsertSnapshotForUndo(snapshot, _at);
    }

    public void Undo(IPdfDocument doc)
    {
        if (_state is not null && doc.RestorePages(_state)) return;
        doc.DeletePages(Enumerable.Range(_at, snapshot.PageCount).ToArray());
    }
}

/// <summary>Leere Seite einfügen (Maße in Punkten, wie die angezeigte Nachbarseite).</summary>
public sealed class AddBlankPageCommand(int at, double width, double height) : IEditCommand
{
    private int _at = at;
    public string Label => Strings.Commands_InsertBlankPage;
    public bool KeepsPageOrder => false;

    public void Do(IPdfDocument doc)
    {
        _at = Math.Clamp(_at, 0, doc.PageCount);
        doc.InsertBlankPage(_at, width, height);
    }

    public void Undo(IPdfDocument doc) => doc.DeletePages([_at]);
}

/// <summary>
/// Bereiche schwärzen (je Seite). Rückgängig öffnet den vorherigen Stand wieder (die Engine hält ihn im Speicher) – nur so
/// kommen auch geleerte Felder auf anderen Seiten und Links auf die Seite zurück.
/// </summary>
public sealed class RedactCommand(IReadOnlyDictionary<int, IReadOnlyList<PdfRect>> areas) : IEditCommand
{
    private readonly int[] _pages = areas.Where(kv => kv.Value.Count > 0).Select(kv => kv.Key).Order().ToArray();
    private object? _state;
    public IReadOnlyList<int> Pages => _pages;
    public int AreaCount => areas.Values.Sum(a => a.Count);
    public string Label => AreaCount == 1 ? Strings.Commands_RedactArea : string.Format(Strings.Commands_RedactAreas, AreaCount);

    public void Do(IPdfDocument doc)
    {
        if (_pages.Length > 0) _state = doc.RedactPages(_pages.ToDictionary(p => p, p => areas[p]));
    }

    public void Undo(IPdfDocument doc)
    {
        if (_state is null) return;
        doc.RestoreRedaction(_state);
        _state = null;
    }
}

/// <summary>
/// Anmerkungen und Formularfelder der Seiten reduzieren (Flatten). Rückgängig öffnet den vorherigen Stand wieder
/// (die Engine hält ihn im Speicher).
/// </summary>
public sealed class FlattenCommand(IReadOnlyList<int> pages) : IEditCommand
{
    private object? _state;
    public IReadOnlyList<int> Pages => pages;
    public string Label => Strings.Commands_Flatten;
    public void Do(IPdfDocument doc) => _state = doc.FlattenPages(pages);
    public void Undo(IPdfDocument doc)
    {
        if (_state is null) return;
        doc.RestoreFlatten(_state);
        _state = null;
    }
}

/// <summary>Undo/Redo-Verlauf mit Marke für den gespeicherten Zustand. Nur aus dem UI-Thread verwenden.</summary>
public sealed class EditHistory(int limit = 200)
{
    private readonly List<IEditCommand> _done = [];
    private readonly Stack<IEditCommand> _undone = new();
    private int? _cleanIndex = 0; // null = gespeicherter Zustand nicht mehr erreichbar

    public bool IsDirty => _cleanIndex != _done.Count;
    public bool CanUndo => _done.Count > 0;
    public bool CanRedo => _undone.Count > 0;
    public string UndoLabel => CanUndo ? _done[^1].Label : "";
    public string RedoLabel => CanRedo ? _undone.Peek().Label : "";

    public void Push(IEditCommand cmd)
    {
        if (_cleanIndex > _done.Count) _cleanIndex = null; // lag im verworfenen Redo-Zweig
        _done.Add(cmd);
        _undone.Clear();
        if (_done.Count > limit)
        {
            _done.RemoveAt(0);
            _cleanIndex = _cleanIndex > 0 ? _cleanIndex - 1 : null;
        }
    }

    public IEditCommand? PopUndo()
    {
        if (_done.Count == 0) return null;
        var cmd = _done[^1];
        _done.RemoveAt(_done.Count - 1);
        _undone.Push(cmd);
        return cmd;
    }

    public IEditCommand? PopRedo()
    {
        if (_undone.Count == 0) return null;
        var cmd = _undone.Pop();
        _done.Add(cmd);
        return cmd;
    }

    public void MarkClean() => _cleanIndex = _done.Count;

    public void Clear(bool clean = true)
    {
        _done.Clear();
        _undone.Clear();
        _cleanIndex = clean ? 0 : null;
    }
}

// ---------------------------------------------------------------------- Anmerkungen
public sealed class AddAnnotationCommand(int page, Annotation annotation) : IEditCommand
{
    public Annotation Annotation => annotation;
    public string Label => string.Format(Strings.Commands_AddAnnotation, AnnotationLabels.Name(annotation.Kind));
    public void Do(IPdfDocument doc) => doc.AddAnnotation(page, annotation);
    public void Undo(IPdfDocument doc) => doc.RemoveAnnotation(page, annotation.Id);
}

public sealed class RemoveAnnotationCommand(int page, Annotation annotation) : IEditCommand
{
    public string Label => string.Format(Strings.Commands_DeleteAnnotation, AnnotationLabels.Name(annotation.Kind));
    public void Do(IPdfDocument doc) => doc.RemoveAnnotation(page, annotation.Id);
    public void Undo(IPdfDocument doc) => doc.AddAnnotation(page, annotation);
}

/// <summary>Ändern = ersetzen (verschieben, Text oder Farbe ändern). Beide Fassungen tragen dieselbe Id.</summary>
public sealed class ReplaceAnnotationCommand(int page, Annotation before, Annotation after, string? label = null) : IEditCommand
{
    public string Label => label ?? string.Format(Strings.Commands_ChangeAnnotation, AnnotationLabels.Name(after.Kind));
    public void Do(IPdfDocument doc) { doc.RemoveAnnotation(page, before.Id); doc.AddAnnotation(page, after with { Id = before.Id }); }
    public void Undo(IPdfDocument doc) { doc.RemoveAnnotation(page, before.Id); doc.AddAnnotation(page, before); }
}

// ---------------------------------------------------------------------- Links
public sealed class AddLinkCommand(int page, PdfLink link) : IEditCommand
{
    public string Label => Strings.Commands_AddLink;
    public void Do(IPdfDocument doc) => doc.AddLink(page, link);
    public void Undo(IPdfDocument doc) => doc.RemoveLink(page, link.Id!);
}

public sealed class RemoveLinkCommand(int page, PdfLink link) : IEditCommand
{
    public string Label => Strings.Commands_RemoveLink;
    public void Do(IPdfDocument doc) => doc.RemoveLink(page, link.Id!);
    public void Undo(IPdfDocument doc) => doc.AddLink(page, link);
}

/// <summary>Ziel eines Links ändern: alten entfernen, neuen (mit eigener Id) anlegen.</summary>
public sealed class ReplaceLinkCommand(int page, PdfLink before, PdfLink after) : IEditCommand
{
    public string Label => Strings.Commands_ChangeLink;
    public void Do(IPdfDocument doc) { doc.RemoveLink(page, before.Id!); doc.AddLink(page, after); }
    public void Undo(IPdfDocument doc) { doc.RemoveLink(page, after.Id!); doc.AddLink(page, before); }
}

/// <summary>Eigene Seitennummern festlegen; Rückgängig stellt die vorherigen Bereiche wieder her.</summary>
public sealed class SetPageLabelsCommand(IReadOnlyList<PageLabelRange> before, IReadOnlyList<PageLabelRange> after) : IEditCommand
{
    public string Label => after.Count == 0 ? Strings.Commands_RemovePageLabels : Strings.Commands_SetPageLabels;
    public void Do(IPdfDocument doc) => doc.SetPageLabelRanges(after);
    public void Undo(IPdfDocument doc) => doc.SetPageLabelRanges(before);
}

/// <summary>Formularfeld anlegen; Rückgängig entfernt es wieder.</summary>
public sealed class AddFormFieldCommand(FormFieldDefinition field) : IEditCommand
{
    public string Label => Strings.Commands_AddFormField;
    public void Do(IPdfDocument doc) => doc.AddFormField(field);
    public void Undo(IPdfDocument doc) => doc.RemoveFormField(field.Name);
}

/// <summary>Formularfeld entfernen; Rückgängig stellt es samt allen Eigenschaften und seinem Platz im Feldbaum wieder her.</summary>
public sealed class RemoveFormFieldCommand(FormFieldDefinition field) : IEditCommand
{
    public string Label => Strings.Commands_RemoveFormField;
    private object? _state;
    public void Do(IPdfDocument doc) => _state = doc.RemoveFormFieldForUndo(field.Name);
    public void Undo(IPdfDocument doc) => doc.RestoreFormFields(_state!);
}

/// <summary>Formularfeld ändern (altes entfernen, neues anlegen); Rückgängig stellt das alte vollständig wieder her.</summary>
public sealed class ReplaceFormFieldCommand(FormFieldDefinition before, FormFieldDefinition after) : IEditCommand
{
    public string Label => Strings.Commands_ChangeFormField;
    private object? _state;
    public void Do(IPdfDocument doc) => _state = doc.ReplaceFormField(before.Name, after);
    public void Undo(IPdfDocument doc) => doc.RestoreFormFields(_state!);
}

/// <summary>Datei anhängen; der tatsächlich verwendete Name steht danach in <see cref="Name"/>.</summary>
public sealed class AddAttachmentCommand(string requested, byte[] data) : IEditCommand
{
    private string? _name;
    /// <summary>Verwendeter Name (vor dem ersten Ausführen der gewünschte).</summary>
    public string Name => _name ?? requested;
    public string Label => Strings.Commands_AddAttachment;
    public void Do(IPdfDocument doc) => _name = doc.AddAttachment(requested, data);
    public void Undo(IPdfDocument doc) => doc.RemoveAttachment(Name);
}

/// <summary>Anhang entfernen; Rückgängig hängt dieselben Daten unter demselben Namen wieder an.</summary>
public sealed class RemoveAttachmentCommand(string name) : IEditCommand
{
    private byte[]? _data;
    public string Label => Strings.Commands_RemoveAttachment;
    private string _name = name; // nach Rückgängig evtl. „… (2)“, wenn es den Namen mehrfach gab
    public void Do(IPdfDocument doc)
    {
        _data ??= doc.GetAttachmentData(_name);
        doc.RemoveAttachment(_name);
    }
    public void Undo(IPdfDocument doc) => _name = doc.AddAttachment(_name, _data ?? []);
}

/// <summary>Lesezeichen (Gliederung) ersetzen; Rückgängig stellt den vorherigen Stand wieder her.</summary>
public sealed class SetOutlineCommand(IReadOnlyList<OutlineItem> outline, string label) : IEditCommand
{
    private object? _previous;
    public string Label => label;
    public IReadOnlyList<OutlineItem> Outline => outline;
    public void Do(IPdfDocument doc) => _previous = doc.SetOutline(outline);
    public void Undo(IPdfDocument doc) => doc.RestoreOutline(_previous!);
}

public sealed class SetInfoCommand(DocumentInfo info) : IEditCommand
{
    private object? _previous;
    public string Label => Strings.Commands_EditProperties;
    public DocumentInfo Info => info;
    public void Do(IPdfDocument doc) => _previous = doc.SetInfo(info);
    public void Undo(IPdfDocument doc) => doc.RestoreInfo(_previous!);
}

/// <summary>Seiten zuschneiden (Ränder in Punkten, bezogen auf die angezeigte Seite) bzw. mit null den Zuschnitt aufheben.</summary>
public sealed class CropPagesCommand(IReadOnlyList<int> pages, PageMargins? margins) : IEditCommand
{
    private readonly int[] _pages = pages.Distinct().Order().ToArray();
    private object? _previous;
    public string Label => margins is null ? Strings.Commands_Uncrop
        : _pages.Length == 1 ? Strings.Commands_CropPage : string.Format(Strings.Commands_CropPages, _pages.Length);
    public PageMargins? Margins => margins;
    public void Do(IPdfDocument doc) => _previous = doc.CropPages(_pages, margins);
    public void Undo(IPdfDocument doc) => doc.RestoreCrop(_previous!);
}

public sealed class RemoveMetadataCommand : IEditCommand
{
    private object? _previous;
    public string Label => Strings.Commands_RemoveMetadata;
    public void Do(IPdfDocument doc) => _previous = doc.RemoveMetadata();
    public void Undo(IPdfDocument doc) => doc.RestoreInfo(_previous!);
}

public static class AnnotationLabels
{
    public static string Name(AnnotationKind kind) => kind switch
    {
        AnnotationKind.Highlight => Strings.Annot_Highlight,
        AnnotationKind.Underline => Strings.Annot_Underline,
        AnnotationKind.StrikeOut => Strings.Annot_StrikeOut,
        AnnotationKind.Rectangle => Strings.Annot_Rectangle,
        AnnotationKind.Ellipse => Strings.Annot_Ellipse,
        AnnotationKind.Ink => Strings.Annot_Ink,
        AnnotationKind.Note => Strings.Annot_Note,
        AnnotationKind.FreeText => Strings.Annot_FreeText,
        AnnotationKind.Stamp => Strings.Annot_Stamp,
        AnnotationKind.Line => Strings.Annot_Line,
        AnnotationKind.Arrow => Strings.Annot_Arrow,
        _ => Strings.Annot_Annotation,
    };
}

// ---------------------------------------------------------------------- Fester Seiteninhalt
public sealed class InsertImageCommand(int page, RasterImage image, PdfRect target) : IEditCommand
{
    private PageObjectRange _range;
    public string Label => Strings.Commands_InsertImage;
    public void Do(IPdfDocument doc) => _range = doc.InsertImage(page, image, target);
    public void Undo(IPdfDocument doc) => doc.RemovePageObjects(page, _range);
}

/// <summary>Texterkennung: unsichtbaren Text auf mehrere Seiten legen (ein Schritt für Rückgängig).</summary>
public sealed class RecognizeTextCommand(IReadOnlyDictionary<int, IReadOnlyList<RecognizedWord>> words) : IEditCommand
{
    private readonly List<(int Page, PageObjectRange Range)> _done = [];
    public string Label => Strings.Commands_RecognizeText;
    public int Pages => words.Count;
    public void Do(IPdfDocument doc)
    {
        _done.Clear();
        foreach (var (page, list) in words.OrderBy(w => w.Key))
        {
            var range = doc.InsertInvisibleText(page, list);
            if (range.Count > 0) _done.Add((page, range));
        }
    }
    public void Undo(IPdfDocument doc)
    {
        foreach (var (page, range) in Enumerable.Reverse(_done)) doc.RemovePageObjects(page, range);
        _done.Clear();
    }
}

/// <summary>Wasserzeichen und/oder Kopf-/Fußzeile auf mehrere Seiten schreiben (ein Schritt für Rückgängig).</summary>
public sealed class AddTextStampsCommand(IReadOnlyDictionary<int, IReadOnlyList<TextStamp>> stamps, string label) : IEditCommand
{
    private readonly List<(int Page, PageObjectRange Range)> _done = [];
    public string Label => label;
    public IReadOnlyDictionary<int, IReadOnlyList<TextStamp>> Stamps => stamps;
    public void Do(IPdfDocument doc)
    {
        _done.Clear();
        try
        {
            foreach (var (page, list) in stamps.OrderBy(s => s.Key)) _done.Add((page, doc.InsertTextStamps(page, list)));
        }
        catch
        {
            Undo(doc); // bereits beschriftete Seiten zurücknehmen
            throw;
        }
    }
    public void Undo(IPdfDocument doc)
    {
        foreach (var (page, range) in Enumerable.Reverse(_done)) doc.RemovePageObjects(page, range);
        _done.Clear();
    }
}

public sealed class InsertTextCommand(int page, string text, PdfPoint topLeft, double fontSize, PdfColor color, StandardFont font) : IEditCommand
{
    private PageObjectRange _range;
    public string Label => Strings.Commands_InsertText;
    public void Do(IPdfDocument doc) => _range = doc.InsertText(page, text, topLeft, fontSize, color, font);
    public void Undo(IPdfDocument doc) => doc.RemovePageObjects(page, _range);
}
