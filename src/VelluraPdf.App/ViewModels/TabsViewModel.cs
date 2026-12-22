using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Core;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Die offenen Tabs eines Fensters. Jeder Tab ist ein eigenes <see cref="MainViewModel"/> mit eigener Sitzung
/// (Dokument, Verlauf, Ansicht); das Fenster zeigt immer den aktuellen Tab.
/// </summary>
public sealed partial class TabsViewModel : ObservableObject
{
    private readonly Func<MainViewModel> _factory;

    public TabsViewModel(Func<MainViewModel> factory)
    {
        _factory = factory;
        Items.CollectionChanged += (_, _) => { foreach (var t in Items) t.NotifyTabsChanged(); };
    }

    public ObservableCollection<MainViewModel> Items { get; } = [];

    [ObservableProperty] private MainViewModel? _current;

    /// <summary>Suche über alle offenen Tabs (gilt für alle Tabs des Fensters).</summary>
    [ObservableProperty] private bool _searchAllTabs;

    /// <summary>Groß-/Kleinschreibung und ganze Wörter (gilt für alle Tabs, damit Treffer in anderen Tabs gleich gesucht werden).</summary>
    [ObservableProperty] private Engine.SearchOptions _searchOptions;

    /// <summary>Treffer aus einem anderen Tab zeigen: zum Tab wechseln, dort suchen und zur Seite springen.</summary>
    public void ShowSearchResult(MainViewModel tab, string query, int? page)
    {
        if (!Items.Contains(tab) || !tab.HasDocument) return;
        Current = tab;
        tab.SearchFor(query, page);
    }

    public void Add(MainViewModel tab)
    {
        tab.Host = this;
        Items.Add(tab);
        Current ??= tab;
    }

    [RelayCommand] private void AddTab() => NewTab();

    /// <summary>Neuer, leerer Tab (Startseite), wird aktiviert.</summary>
    public MainViewModel NewTab()
    {
        var tab = _factory();
        int at = Current is { } c ? Items.IndexOf(c) + 1 : Items.Count;
        tab.Host = this;
        Items.Insert(at, tab);
        Current = tab;
        return tab;
    }

    [RelayCommand] private void SelectTab(MainViewModel tab) => Current = tab;

    /// <summary>Tab an die Position <paramref name="index"/> verschieben (Drag &amp; Drop, Strg+Umschalt+Bild↑/↓).</summary>
    public void Move(MainViewModel tab, int index)
    {
        int from = Items.IndexOf(tab);
        index = Math.Clamp(index, 0, Items.Count - 1);
        if (from < 0 || from == index) return;
        var current = Current;
        Items.Move(from, index);
        Current = current; // Auswahl bleibt beim selben Tab
    }

    [RelayCommand] private void MoveTabLeft() { if (Current is { } c) Move(c, Items.IndexOf(c) - 1); }
    [RelayCommand] private void MoveTabRight() { if (Current is { } c) Move(c, Items.IndexOf(c) + 1); }

    // ------------------------------------------------------------------ Sitzung
    /// <summary>Ablage der Sitzung; wird von der App gesetzt (Tests: eigener Pfad oder keine).</summary>
    public SessionStore? SessionStore { get; set; }

    /// <summary>Offene Dateien (in Tab-Reihenfolge) und den aktiven Tab merken.</summary>
    public void SaveSession()
    {
        if (SessionStore is null) return;
        var open = Items.Where(t => t.HasDocument && t.Session.FilePath is not null).ToList();
        int current = Current is { } c ? open.IndexOf(c) : 0;
        SessionStore.Save(open.Select(t => new SessionTab(t.Session.FilePath!, t.Session.IsEncrypted)), Math.Max(current, 0));
    }

    /// <summary>Tabs der letzten Sitzung wieder öffnen. Liefert die Zahl geöffneter Dateien.</summary>
    public async Task<int> RestoreSessionAsync()
    {
        if (SessionStore is not { } store) return 0;
        var last = store.Last;
        var tabs = store.ToRestore();
        if (tabs.Count == 0) return 0;
        var active = last.Current >= 0 && last.Current < last.Tabs.Count ? last.Tabs[last.Current].Path : null;
        await OpenEachAsync(tabs.Select(t => t.Path));
        int opened = Items.Count(t => t.HasDocument);
        if (active is not null && FindOpen(active) is { } tab) Current = tab;
        int skipped = last.Tabs.Count - tabs.Count;
        if (Current is { } cur)
            cur.StatusText = string.Format(opened == 1 ? Strings.Tabs_SessionRestoredOne : Strings.Tabs_SessionRestoredMany, opened) +
                (skipped > 0 ? " " + string.Format(Strings.Tabs_SessionSkipped, skipped) : "");
        return opened;
    }

    [RelayCommand] private Task CloseTab(MainViewModel? tab) => CloseAsync(tab ?? Current);

    [RelayCommand]
    private void NextTab()
    {
        if (Items.Count > 1 && Current is { } c) Current = Items[(Items.IndexOf(c) + 1) % Items.Count];
    }

    [RelayCommand]
    private void PreviousTab()
    {
        if (Items.Count > 1 && Current is { } c) Current = Items[(Items.IndexOf(c) - 1 + Items.Count) % Items.Count];
    }

    /// <summary>
    /// Schließt den Tab (fragt bei ungespeicherten Änderungen nach). Der letzte Tab bleibt als Startseite stehen.
    /// false = abgebrochen.
    /// </summary>
    public async Task<bool> CloseAsync(MainViewModel? tab)
    {
        if (tab is null || !Items.Contains(tab)) return false;
        if (tab.Session.IsSaving) return false;
        if (tab.Session.IsDirty) Current = tab; // erst zeigen, worum es geht
        if (!await tab.ConfirmDiscardAsync()) return false;
        tab.RememberPosition();
        if (Items.Count == 1)
        {
            if (tab.HasDocument) tab.Session.Close();
            return true;
        }
        int i = Items.IndexOf(tab);
        if (tab == Current) Current = Items[i + 1 < Items.Count ? i + 1 : i - 1]; // wie im Browser: rechter Nachbar
        Items.Remove(tab);
        tab.Session.Dispose();
        return true;
    }

    /// <summary>Tab, in dem die Datei bereits offen ist (außer <paramref name="except"/>).</summary>
    public MainViewModel? FindOpen(string path, MainViewModel? except = null)
    {
        var full = Path.GetFullPath(path);
        return Items.FirstOrDefault(t => t != except && t.HasDocument && t.Session.FilePath is { } p &&
                                         string.Equals(Path.GetFullPath(p), full, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Öffnet Dateien wie im Browser: im aktuellen Tab, wenn der leer ist, sonst in einem neuen.
    /// Mehrere Dateien werden zu einem Dokument zusammengeführt (wie bisher), eine bereits offene Datei wird nur angezeigt.
    /// </summary>
    public async Task OpenAsync(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;
        if (files.Count == 1 && FindOpen(files[0]) is { } open)
        {
            Current = open;
            open.StatusText = string.Format(Strings.Tabs_AlreadyOpen, open.FileName);
            return;
        }
        // Dieselbe Datei wird gerade schon geöffnet (z. B. Doppelklick in „Zuletzt geöffnet“): nichts doppelt tun.
        var key = files.Count == 1 ? Path.GetFullPath(files[0]) : null;
        if (key is not null && !_openingFiles.Add(key)) return;
        try
        {
            var previous = Current;
            // Ein leerer Tab, in den gerade schon geöffnet wird, ist nicht mehr frei.
            var target = Current is { HasDocument: false } empty && !_openingInto.Contains(empty) ? empty : NewTab();
            Current = target;
            _openingInto.Add(target);
            try
            {
                await target.OpenFilesAsync(files);
            }
            finally
            {
                _openingInto.Remove(target);
            }
            // Öffnen abgebrochen oder fehlgeschlagen: den eben angelegten Tab wieder entfernen.
            if (!target.HasDocument && target != previous && Items.Contains(target))
            {
                if (previous is not null && Items.Contains(previous)) Current = previous;
                Items.Remove(target);
                target.Session.Dispose();
            }
        }
        finally
        {
            if (key is not null) _openingFiles.Remove(key);
        }
    }

    private readonly HashSet<MainViewModel> _openingInto = [];
    private readonly HashSet<string> _openingFiles = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>Jede Datei in einem eigenen Tab öffnen (z. B. beim Ablegen auf ein offenes Dokument).</summary>
    public async Task OpenEachAsync(IEnumerable<string> files)
    {
        foreach (var f in files) await OpenAsync([f]);
    }

    public IEnumerable<MainViewModel> Dirty => Items.Where(t => t.Session.IsDirty || t.Session.IsSaving);

    public void DisposeAll()
    {
        foreach (var t in Items) t.Session.Dispose();
    }
}
