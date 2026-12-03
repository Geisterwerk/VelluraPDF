using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Lesezeichen (Gliederung) anlegen und bearbeiten. Der Baum in der Seitenleiste wird direkt geändert (Aufklappzustand
/// und Auswahl bleiben so erhalten); jede Änderung geht dann als ein Rückgängig-Schritt mit dem ganzen Baum an die
/// Sitzung. Gespeichert werden die Lesezeichen als normale PDF-Gliederung, die auch andere PDF-Programme zeigen.
/// </summary>
public sealed partial class MainViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeBookmark))]
    private OutlineNode? _selectedOutline;

    /// <summary>Lesezeichen lassen sich ändern (nicht bei verschlüsselten PDFs – die Titel müssten verschlüsselt werden).</summary>
    public bool CanEditBookmarks => CanEdit && IsEncrypted == false;
    public bool CanChangeBookmark => CanEditBookmarks && SelectedOutline is not null;

    partial void OnCanEditChanged(bool value) => NotifyBookmarkState();
    partial void OnIsEncryptedChanged(bool value) => NotifyBookmarkState();

    private void NotifyBookmarkState()
    {
        OnPropertyChanged(nameof(CanEditBookmarks));
        OnPropertyChanged(nameof(CanChangeBookmark));
        OnPropertyChanged(nameof(OutlineHint));
    }

    /// <summary>Hinweis im leeren Tab „Inhalt“.</summary>
    public string OutlineHint => IsEncrypted
        ? "Dieses Dokument hat keine Lesezeichen. In verschlüsselten PDFs lassen sie sich nicht anlegen."
        : "Noch keine Lesezeichen. „Lesezeichen“ (Strg+B) merkt sich die oben sichtbare Stelle – gespeichert in der PDF-Datei, sichtbar auch in anderen PDF-Programmen.";

    /// <summary>Programmatische Auswahl (nach dem Bearbeiten) springt nicht zum Ziel.</summary>
    private bool _selectingBookmark;

    /// <summary>Lesezeichen angeklickt bzw. per Tastatur ausgewählt: zum Ziel springen.</summary>
    public void OpenBookmark(OutlineNode node)
    {
        if (_selectingBookmark || node.PageIndex < 0) return;
        if (node.Top is { } top) Viewport?.GoToPosition(node.PageIndex, top);
        else GoToPage(node.PageIndex);
    }

    private void SelectBookmark(OutlineNode? node)
    {
        _selectingBookmark = true;
        try
        {
            SelectedOutline = null;     // erneut setzen, auch wenn der Knoten im Baum neu eingehängt wurde
            SelectedOutline = node;
        }
        finally
        {
            _selectingBookmark = false;
        }
    }

    private IList<OutlineNode> Siblings(OutlineNode node) => node.Parent?.Children ?? (IList<OutlineNode>)Outline;

    /// <summary>Oben sichtbare Stelle (in Tests ohne Ansicht: Anfang der aktuellen Seite).</summary>
    private (int Page, double? Top) CurrentPlace()
    {
        if (Viewport is { } v && v.CurrentPosition is var (page, top) && page >= 0 && page < Session.Pages.Count)
            return (page, Math.Round(Math.Clamp(top, 0, Session.Pages[page].Height), 1));
        return (Math.Clamp(CurrentPage, 0, Math.Max(0, Session.Pages.Count - 1)), 0);
    }

    private static string? CleanTitle(string? text)
    {
        if (text is null) return null;
        var t = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return t.Length == 0 ? null : t;
    }

    [RelayCommand]
    private async Task AddBookmark()
    {
        if (!CanEditBookmarks || Dialogs is null || !HasDocument) return;
        var (page, top) = CurrentPlace();
        var title = CleanTitle(await Dialogs.AskTextAsync("Lesezeichen hinzufügen",
            $"Name des Lesezeichens für die oben sichtbare Stelle (Seite {page + 1}):", $"Seite {page + 1}", "Hinzufügen"));
        if (title is null || !CanEditBookmarks) return;
        var node = new OutlineNode(title, page, top);
        if (SelectedOutline is { } after)
        {
            // hinter dem ausgewählten Lesezeichen, auf derselben Ebene
            node.Parent = after.Parent;
            var siblings = Siblings(after);
            siblings.Insert(siblings.IndexOf(after) + 1, node);
        }
        else
        {
            // sonst oben in Dokumentreihenfolge einsortieren
            int at = Outline.TakeWhile(n => n.PageIndex < 0 || n.PageIndex < page || (n.PageIndex == page && (n.Top ?? 0) <= (top ?? 0))).Count();
            Outline.Insert(at, node);
        }
        HasOutline = true;
        SidebarTab = 1;
        SelectBookmark(node);
        await CommitOutline("Lesezeichen hinzufügen");
        StatusText = $"Lesezeichen „{title}“ hinzugefügt – F2 benennt um, Entf löscht";
    }

    [RelayCommand]
    private async Task RenameBookmark()
    {
        if (!CanChangeBookmark || Dialogs is null || SelectedOutline is not { } node) return;
        var title = CleanTitle(await Dialogs.AskTextAsync("Lesezeichen umbenennen", "Name des Lesezeichens:", node.Title, "Übernehmen"));
        if (title is null || title == node.Title || !CanEditBookmarks) return;
        node.Title = title;
        await CommitOutline("Lesezeichen umbenennen");
    }

    [RelayCommand]
    private async Task DeleteBookmark()
    {
        if (!CanChangeBookmark || SelectedOutline is not { } node) return;
        var siblings = Siblings(node);
        int index = siblings.IndexOf(node);
        siblings.RemoveAt(index);
        HasOutline = Outline.Count > 0;
        SelectBookmark(index < siblings.Count ? siblings[index] : index > 0 ? siblings[index - 1] : node.Parent);
        await CommitOutline(node.Children.Count > 0 ? "Lesezeichen samt Unterpunkten löschen" : "Lesezeichen löschen");
    }

    [RelayCommand] private Task MoveBookmarkUp() => MoveBookmark(-1);
    [RelayCommand] private Task MoveBookmarkDown() => MoveBookmark(1);

    private async Task MoveBookmark(int delta)
    {
        if (!CanChangeBookmark || SelectedOutline is not { } node) return;
        var siblings = (System.Collections.ObjectModel.ObservableCollection<OutlineNode>)Siblings(node);
        int index = siblings.IndexOf(node), target = index + delta;
        if (target < 0 || target >= siblings.Count) return;
        siblings.Move(index, target);
        SelectBookmark(node);
        await CommitOutline("Lesezeichen verschieben");
    }

    /// <summary>Unter das vorherige Lesezeichen einrücken.</summary>
    [RelayCommand]
    private async Task IndentBookmark()
    {
        if (!CanChangeBookmark || SelectedOutline is not { } node) return;
        var siblings = Siblings(node);
        int index = siblings.IndexOf(node);
        if (index <= 0 || Depth(siblings[index - 1]) >= 30) return;
        var parent = siblings[index - 1];
        siblings.RemoveAt(index);
        node.Parent = parent;
        parent.Children.Add(node);
        parent.IsExpanded = true;
        SelectBookmark(node);
        await CommitOutline("Lesezeichen einrücken");
    }

    /// <summary>Eine Ebene nach oben, direkt hinter das bisher übergeordnete Lesezeichen.</summary>
    [RelayCommand]
    private async Task OutdentBookmark()
    {
        if (!CanChangeBookmark || SelectedOutline is not { Parent: { } parent } node) return;
        parent.Children.Remove(node);
        var target = Siblings(parent);
        node.Parent = parent.Parent;
        target.Insert(target.IndexOf(parent) + 1, node);
        SelectBookmark(node);
        await CommitOutline("Lesezeichen ausrücken");
    }

    /// <summary>Ziel des Lesezeichens auf die oben sichtbare Stelle setzen.</summary>
    [RelayCommand]
    private async Task SetBookmarkTarget()
    {
        if (!CanChangeBookmark || SelectedOutline is not { } node) return;
        var (page, top) = CurrentPlace();
        if (node.PageIndex == page && node.Top == top) return;
        node.PageIndex = page;
        node.Top = top;
        await CommitOutline("Lesezeichen-Ziel ändern");
        StatusText = $"„{node.DisplayTitle}“ führt jetzt zu Seite {page + 1}";
    }

    private static int Depth(OutlineNode node)
    {
        int d = 0;
        for (var p = node.Parent; p is not null; p = p.Parent) d++;
        return d;
    }

    private Task CommitOutline(string label) =>
        Session.Execute(new SetOutlineCommand(Outline.Select(n => n.ToItem()).ToList(), label));

    // ------------------------------------------------------------------ Baum aus der Sitzung
    private void OnOutlineChanged()
    {
        // Eigene Änderung: Der Baum stimmt schon (Positionen nur bis auf Rundung) – nichts neu aufbauen.
        if (SameTree(Outline, Session.Outline)) return;
        RebuildOutline(keepState: true);
    }

    private static bool SameTree(IList<OutlineNode> nodes, IReadOnlyList<OutlineItem> items) =>
        nodes.Count == items.Count && nodes.Zip(items).All(p => p.First.Title == p.Second.Title && p.First.PageIndex == p.Second.PageIndex
            && (p.First.Top is null) == (p.Second.Top is null) && Math.Abs((p.First.Top ?? 0) - (p.Second.Top ?? 0)) < 0.5
            && SameTree(p.First.Children, p.Second.Children));

    /// <summary>Baum neu aufbauen (Öffnen, Rückgängig, Seitenänderungen); aufgeklappte Zweige und Auswahl bleiben nach Möglichkeit.</summary>
    private void RebuildOutline(bool keepState)
    {
        var expanded = new HashSet<string>();
        string? selected = null;
        if (keepState)
        {
            Walk(Outline, "", (node, path) => { if (node.IsExpanded) expanded.Add(path); if (node == SelectedOutline) selected = path; });
        }
        _selectingBookmark = true;
        try
        {
            SelectedOutline = null;
            Outline.Clear();
            foreach (var item in Session.Outline) Outline.Add(ToNode(item, null));
            OutlineNode? select = null;
            Walk(Outline, "", (node, path) => { if (expanded.Contains(path)) node.IsExpanded = true; if (path == selected) select = node; });
            HasOutline = Outline.Count > 0;
            SelectedOutline = select;
        }
        finally
        {
            _selectingBookmark = false;
        }
    }

    private static void Walk(IEnumerable<OutlineNode> nodes, string prefix, Action<OutlineNode, string> visit)
    {
        int i = 0;
        foreach (var node in nodes)
        {
            var path = $"{prefix}/{i++}";
            visit(node, path);
            Walk(node.Children, path, visit);
        }
    }

    private static OutlineNode ToNode(OutlineItem item, OutlineNode? parent)
    {
        var node = new OutlineNode(item.Title, item.PageIndex, item.Top) { Parent = parent };
        foreach (var child in item.Children) node.Children.Add(ToNode(child, node));
        return node;
    }
}
