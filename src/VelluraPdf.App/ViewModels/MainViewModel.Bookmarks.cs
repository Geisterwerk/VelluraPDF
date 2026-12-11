using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.App.Services;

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
        OnPropertyChanged(nameof(CanEditAttachments));
        OnPropertyChanged(nameof(CanChangeAttachment));
        RemoveAttachmentCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Hinweis im leeren Tab „Inhalt“.</summary>
    public string OutlineHint => IsEncrypted
        ? Strings.Bookmark_HintEncrypted
        : Strings.Bookmark_HintEmpty;

    /// <summary>Programmatische Auswahl (nach dem Bearbeiten) springt nicht zum Ziel.</summary>
    private bool _selectingBookmark;

    /// <summary>Lesezeichen angeklickt bzw. per Tastatur ausgewählt: zum Ziel springen.</summary>
    public void OpenBookmark(OutlineNode node)
    {
        if (_selectingBookmark || node.PageIndex < 0) return;
        JumpTo(node.PageIndex, node.Top);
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

    private static HeadingOptions? _lastHeadings; // Einstellungen vom letzten Mal (für diese Sitzung)

    /// <summary>Textzeilen aller Seiten lesen und den Dialog „Lesezeichen aus Überschriften“ zeigen.</summary>
    [RelayCommand]
    private async Task CreateBookmarksFromHeadings()
    {
        if (!CanEditBookmarks || Dialogs is null || !HasDocument) return;
        var dialogs = Dialogs;
        var session = Session.Document;
        var pages = new List<IReadOnlyList<TextLine>>();
        for (int i = 0, n = PageCount; i < n; i++)
        {
            if (i % 10 == 0) StatusText = string.Format(Strings.Heading_Reading, i + 1, n);
            pages.Add(await Session.GetTextLinesAsync(i));
            if (Session.Document != session) return; // inzwischen geschlossen oder ein anderes geöffnet
        }
        StatusText = "";
        if (pages.All(p => p.Count == 0))
        {
            await dialogs.ShowErrorAsync(Strings.Heading_Title, Strings.Heading_NoText);
            return;
        }
        var request = await dialogs.ShowHeadingDialogAsync(new HeadingDialogOptions(pages, Session.Outline.Count > 0, _lastHeadings));
        if (request is null || !CanEditBookmarks || Session.Document != session) return;
        _lastHeadings = request.Settings;
        await ApplyHeadingsAsync(request);
    }

    private TocSettings? _lastToc;

    /// <summary>Inhaltsverzeichnis-Seite aus den Lesezeichen einfügen (Dialog).</summary>
    [RelayCommand]
    private async Task InsertToc()
    {
        if (!CanEditBookmarks || Dialogs is null || !HasDocument) return;
        if (Session.Outline.Count == 0)
        {
            await Dialogs.ShowErrorAsync(Strings.Toc_Title, Strings.Toc_NoBookmarks);
            return;
        }
        var first = Session.Pages[0];
        var settings = await Dialogs.ShowTocDialogAsync(new TocDialogOptions(Session.Outline, PageCount, first.Width, first.Height, _lastToc));
        if (settings is null || !CanEditBookmarks) return;
        _lastToc = settings;
        await InsertTocAsync(settings);
    }

    /// <summary>Inhaltsverzeichnis setzen und einfügen – ein Schritt zum Rückgängigmachen (öffentlich für Tests).</summary>
    public async Task<bool> InsertTocAsync(TocSettings settings)
    {
        if (!CanEditBookmarks || Session.Document is not { } doc || Session.Outline.Count == 0) return false;
        var outline = Session.Outline;
        var first = Session.Pages[0];
        int count = PageCount;
        var plan = await Session.Worker.Run(WorkPriority.Edit,
            () => TocPlanner.Plan(outline, settings, count, first.Width, first.Height, doc.MeasureText, doc.GetPageLabelRanges()));
        if (Session.Document != doc || plan.Entries == 0) return false;
        await Session.Execute(new InsertTocCommand(plan));
        StatusText = string.Format(plan.Pages.Count == 1 ? Strings.Toc_DoneOne : Strings.Toc_DoneMany, plan.Entries, plan.Pages.Count);
        JumpTo(plan.At);
        return true;
    }

    /// <summary>Erzeugte Lesezeichen übernehmen (ersetzen oder anhängen) – ein Schritt zum Rückgängigmachen.</summary>
    public async Task ApplyHeadingsAsync(HeadingRequest request)
    {
        if (!CanEditBookmarks || request.Outline.Count == 0) return;
        var outline = request.Replace ? request.Outline : Session.Outline.Concat(request.Outline).ToList();
        await Session.Execute(new SetOutlineCommand(outline, Strings.Heading_Undo));
        SidebarTab = 1;
        int count = Count(request.Outline);
        StatusText = string.Format(count == 1 ? Strings.Heading_CreatedOne : Strings.Heading_CreatedMany, count);

        static int Count(IReadOnlyList<OutlineItem> items) => items.Sum(i => 1 + Count(i.Children));
    }

    [RelayCommand]
    private async Task AddBookmark()
    {
        if (!CanEditBookmarks || Dialogs is null || !HasDocument) return;
        var (page, top) = CurrentPlace();
        var title = CleanTitle(await Dialogs.AskTextAsync(Strings.Bookmark_Add,
            string.Format(Strings.Bookmark_AddPrompt, page + 1), string.Format(Strings.Bookmark_DefaultName, page + 1), Strings.Annot_AddButton));
        if (title is null || !CanEditBookmarks) return;
        var node = new OutlineNode(title, page, top) { LabelOf = LabelOf };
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
        await CommitOutline(Strings.Bookmark_Add);
        StatusText = string.Format(Strings.Bookmark_Added, title);
    }

    [RelayCommand]
    private async Task RenameBookmark()
    {
        if (!CanChangeBookmark || Dialogs is null || SelectedOutline is not { } node) return;
        var title = CleanTitle(await Dialogs.AskTextAsync(Strings.Bookmark_Rename, Strings.Bookmark_RenamePrompt, node.Title, Strings.Common_Apply));
        if (title is null || title == node.Title || !CanEditBookmarks) return;
        node.Title = title;
        await CommitOutline(Strings.Bookmark_Rename);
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
        await CommitOutline(node.Children.Count > 0 ? Strings.Bookmark_UndoDeleteWithChildren : Strings.Bookmark_UndoDelete);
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
        await CommitOutline(Strings.Bookmark_UndoMove);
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
        await CommitOutline(Strings.Bookmark_UndoIndent);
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
        await CommitOutline(Strings.Bookmark_UndoOutdent);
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
        await CommitOutline(Strings.Bookmark_UndoSetTarget);
        StatusText = string.Format(Strings.Bookmark_TargetSet, node.DisplayTitle, page + 1);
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

    private OutlineNode ToNode(OutlineItem item, OutlineNode? parent)
    {
        var node = new OutlineNode(item.Title, item.PageIndex, item.Top) { Parent = parent, LabelOf = LabelOf };
        foreach (var child in item.Children) node.Children.Add(ToNode(child, node));
        return node;
    }
}
