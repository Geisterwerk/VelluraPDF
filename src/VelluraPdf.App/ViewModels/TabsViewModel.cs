using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Die offenen Tabs eines Fensters. Jeder Tab ist ein eigenes <see cref="MainViewModel"/> mit eigener Sitzung
/// (Dokument, Verlauf, Ansicht); das Fenster zeigt immer den aktuellen Tab.
/// </summary>
public sealed partial class TabsViewModel : ObservableObject
{
    private readonly Func<MainViewModel> _factory;

    public TabsViewModel(Func<MainViewModel> factory) => _factory = factory;

    public ObservableCollection<MainViewModel> Items { get; } = [];

    [ObservableProperty] private MainViewModel? _current;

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

    /// <summary>Tab, in dem die Datei bereits offen ist.</summary>
    public MainViewModel? FindOpen(string path)
    {
        var full = Path.GetFullPath(path);
        return Items.FirstOrDefault(t => t.HasDocument && t.Session.FilePath is { } p &&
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
            open.StatusText = $"{open.FileName} ist bereits geöffnet";
            return;
        }
        var previous = Current;
        var target = Current is { HasDocument: false } empty ? empty : NewTab();
        Current = target;
        await target.OpenFilesAsync(files);
        // Öffnen abgebrochen oder fehlgeschlagen: den eben angelegten Tab wieder entfernen.
        if (!target.HasDocument && target != previous && Items.Contains(target))
        {
            if (previous is not null && Items.Contains(previous)) Current = previous;
            Items.Remove(target);
            target.Session.Dispose();
        }
    }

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
