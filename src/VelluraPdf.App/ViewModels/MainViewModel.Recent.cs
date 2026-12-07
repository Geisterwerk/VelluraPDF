using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Core;

namespace VelluraPdf.App.ViewModels;

public sealed class RecentItem(RecentFile file)
{
    public string Path { get; } = file.Path;
    public string Name { get; } = System.IO.Path.GetFileName(file.Path);
    public string Folder { get; } = System.IO.Path.GetDirectoryName(file.Path) ?? "";
    public string When { get; } = Describe(file.LastOpened);

    private static string Describe(DateTime t)
    {
        var days = (DateTime.Now.Date - t.Date).Days;
        return days switch
        {
            0 => string.Format(System.Globalization.CultureInfo.CurrentUICulture, Strings.Recent_Today, t),
            1 => string.Format(System.Globalization.CultureInfo.CurrentUICulture, Strings.Recent_Yesterday, t),
            < 7 => string.Format(Strings.Recent_DaysAgo, days),
            _ => t.ToString("d", System.Globalization.CultureInfo.CurrentUICulture),
        };
    }
}

/// <summary>Zuletzt geöffnete Dateien und „weiterlesen, wo man aufgehört hat“.</summary>
public sealed partial class MainViewModel
{
    private RecentFiles? _recent;

    /// <summary>Wird von der App gesetzt; ohne (z. B. in Tests) wird nichts gemerkt.</summary>
    public RecentFiles? Recent
    {
        get => _recent;
        set { _recent = value; RefreshRecent(); }
    }

    public ObservableCollection<RecentItem> RecentItems { get; } = [];
    [ObservableProperty] private bool _hasRecent;

    /// <summary>Liste neu aufbauen – in allen Tabs, die dieselbe Liste nutzen.</summary>
    public void RefreshRecent()
    {
        RefreshRecentItems();
        foreach (var tab in Host?.Items ?? [])
            if (tab != this && tab._recent == _recent) tab.RefreshRecentItems();
    }

    private void RefreshRecentItems()
    {
        RecentItems.Clear();
        foreach (var f in _recent?.Items ?? []) RecentItems.Add(new RecentItem(f));
        HasRecent = RecentItems.Count > 0;
    }

    /// <summary>Aktuelle Seite zur geöffneten Datei merken (vor dem Schließen/Wechseln).</summary>
    public void RememberPosition()
    {
        if (_recent is not null && Session.FilePath is { } path && HasDocument) _recent.SetLastPage(path, CurrentPage);
    }

    /// <summary>Nach dem Öffnen: Datei vorne einsortieren und ggf. zur zuletzt gelesenen Seite springen.</summary>
    private void OnFileOpened(string path)
    {
        if (_recent is null) return;
        var last = _recent.Find(path)?.LastPage ?? 0;
        _recent.Add(path);
        RefreshRecent();
        if (last > 0 && last < PageCount)
        {
            Viewport?.GoToPage(last);
            StatusText = string.Format(Strings.Recent_ResumeAt, last + 1);
        }
    }

    private void OnFileSavedAs(string path)
    {
        if (_recent is null) return;
        _recent.Add(path);
        RefreshRecent();
    }

    // Alle Einträge teilen sich diesen Befehl: ohne parallele Ausführung wären während des Öffnens alle Knöpfe
    // deaktiviert (Fluent hinterlegt sie dann grau – die ganze Liste sah markiert aus).
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task OpenRecent(string path)
    {
        if (!File.Exists(path))
        {
            _recent?.Remove(path);
            RefreshRecent();
            if (Dialogs is not null) await Dialogs.ShowErrorAsync(Strings.Recent_FileNotFound, string.Format(Strings.Recent_FileGone, System.IO.Path.GetFileName(path), path));
            return;
        }
        if (Host is not null) await Host.OpenAsync([path]);
        else await OpenFileAsync(path);
    }

    [RelayCommand]
    private void ClearRecent()
    {
        _recent?.Clear();
        RefreshRecent();
    }
}
