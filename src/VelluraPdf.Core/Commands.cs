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
    public string Label => _pages.Length == 1 ? "Seite drehen" : $"{_pages.Length} Seiten drehen";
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
    public string Label => _pages.Length == 1 ? "Seite löschen" : $"{_pages.Length} Seiten löschen";
    public bool KeepsPageOrder => false;

    public void Do(IPdfDocument doc)
    {
        _snapshot = doc.SnapshotPages(_pages);
        _outline = doc.GetOutline();
        doc.DeletePages(_pages);
    }

    public void Undo(IPdfDocument doc)
    {
        // Aufsteigend an den Originalpositionen einfügen stellt die Reihenfolge exakt wieder her.
        for (int k = 0; k < _pages.Length; k++) doc.InsertFromSnapshot(_snapshot!, k, _pages[k]);
        OutlineKeeper.Restore(doc, _outline);
    }
}

public sealed class MovePageCommand(int source, int target) : IEditCommand
{
    public string Label => "Seite verschieben";
    public bool KeepsPageOrder => false;
    public void Do(IPdfDocument doc) => doc.MovePage(source, target);
    public void Undo(IPdfDocument doc) => doc.MovePage(target, source);
}

/// <summary>Alle Seiten eines anderen PDFs einfügen (Zusammenführen).</summary>
public sealed class InsertPagesCommand(IPageSnapshot snapshot, int at, string sourceName, string? label = null) : IEditCommand
{
    private int _at = at;
    public string Label => label ?? $"„{sourceName}“ einfügen";
    public int PageCount => snapshot.PageCount;
    public bool KeepsPageOrder => false;

    public void Do(IPdfDocument doc)
    {
        _at = Math.Clamp(_at, 0, doc.PageCount);
        doc.InsertSnapshot(snapshot, _at);
    }

    public void Undo(IPdfDocument doc) => doc.DeletePages(Enumerable.Range(_at, snapshot.PageCount).ToArray());
}

/// <summary>Bereiche schwärzen (je Seite). Rückgängig stellt die Originalseiten aus einer Kopie im Speicher wieder her.</summary>
public sealed class RedactCommand(IReadOnlyDictionary<int, IReadOnlyList<PdfRect>> areas) : IEditCommand
{
    private readonly int[] _pages = areas.Where(kv => kv.Value.Count > 0).Select(kv => kv.Key).Order().ToArray();
    private IPageSnapshot? _snapshot;
    private IReadOnlyList<OutlineItem>? _outline;
    public IReadOnlyList<int> Pages => _pages;
    public int AreaCount => areas.Values.Sum(a => a.Count);
    public string Label => AreaCount == 1 ? "Bereich schwärzen" : $"{AreaCount} Bereiche schwärzen";

    public void Do(IPdfDocument doc)
    {
        if (_pages.Length == 0) return;
        _snapshot = doc.SnapshotPages(_pages);
        _outline = doc.GetOutline();
        foreach (int p in _pages) doc.Redact(p, areas[p]);
    }

    public void Undo(IPdfDocument doc)
    {
        if (_snapshot is null) return;
        for (int k = 0; k < _pages.Length; k++)
        {
            // Erst das Original davor einfügen, dann die geschwärzte Seite löschen – sonst scheitert ein
            // einseitiges PDF daran, dass immer mindestens eine Seite bleiben muss.
            doc.InsertFromSnapshot(_snapshot, k, _pages[k]);
            doc.DeletePages([_pages[k] + 1]);
        }
        OutlineKeeper.Restore(doc, _outline);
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
    public string Label => $"{AnnotationLabels.Name(annotation.Kind)} hinzufügen";
    public void Do(IPdfDocument doc) => doc.AddAnnotation(page, annotation);
    public void Undo(IPdfDocument doc) => doc.RemoveAnnotation(page, annotation.Id);
}

public sealed class RemoveAnnotationCommand(int page, Annotation annotation) : IEditCommand
{
    public string Label => $"{AnnotationLabels.Name(annotation.Kind)} löschen";
    public void Do(IPdfDocument doc) => doc.RemoveAnnotation(page, annotation.Id);
    public void Undo(IPdfDocument doc) => doc.AddAnnotation(page, annotation);
}

/// <summary>Ändern = ersetzen (verschieben, Text oder Farbe ändern). Beide Fassungen tragen dieselbe Id.</summary>
public sealed class ReplaceAnnotationCommand(int page, Annotation before, Annotation after, string? label = null) : IEditCommand
{
    public string Label => label ?? $"{AnnotationLabels.Name(after.Kind)} ändern";
    public void Do(IPdfDocument doc) { doc.RemoveAnnotation(page, before.Id); doc.AddAnnotation(page, after with { Id = before.Id }); }
    public void Undo(IPdfDocument doc) { doc.RemoveAnnotation(page, before.Id); doc.AddAnnotation(page, before); }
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

public static class AnnotationLabels
{
    public static string Name(AnnotationKind kind) => kind switch
    {
        AnnotationKind.Highlight => "Markierung",
        AnnotationKind.Underline => "Unterstreichung",
        AnnotationKind.StrikeOut => "Durchstreichung",
        AnnotationKind.Rectangle => "Rechteck",
        AnnotationKind.Ellipse => "Ellipse",
        AnnotationKind.Ink => "Freihandlinie",
        AnnotationKind.Note => "Notiz",
        AnnotationKind.FreeText => "Text",
        AnnotationKind.Stamp => "Stempel",
        _ => "Anmerkung",
    };
}

// ---------------------------------------------------------------------- Fester Seiteninhalt
public sealed class InsertImageCommand(int page, RasterImage image, PdfRect target) : IEditCommand
{
    private PageObjectRange _range;
    public string Label => "Bild einfügen";
    public void Do(IPdfDocument doc) => _range = doc.InsertImage(page, image, target);
    public void Undo(IPdfDocument doc) => doc.RemovePageObjects(page, _range);
}

/// <summary>Texterkennung: unsichtbaren Text auf mehrere Seiten legen (ein Schritt für Rückgängig).</summary>
public sealed class RecognizeTextCommand(IReadOnlyDictionary<int, IReadOnlyList<RecognizedWord>> words) : IEditCommand
{
    private readonly List<(int Page, PageObjectRange Range)> _done = [];
    public string Label => "Texterkennung";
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

public sealed class InsertTextCommand(int page, string text, PdfPoint topLeft, double fontSize, PdfColor color, StandardFont font) : IEditCommand
{
    private PageObjectRange _range;
    public string Label => "Text einfügen";
    public void Do(IPdfDocument doc) => _range = doc.InsertText(page, text, topLeft, fontSize, color, font);
    public void Undo(IPdfDocument doc) => doc.RemovePageObjects(page, _range);
}
