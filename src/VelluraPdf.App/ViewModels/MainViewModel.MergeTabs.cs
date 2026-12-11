using CommunityToolkit.Mvvm.Input;
using VelluraPdf.App.Services;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Offene Tabs zusammenführen: zu einem neuen Dokument oder an das Dokument dieses Tabs angehängt.
/// Übernommen wird der aktuelle Stand jedes Tabs – auch ungespeicherte Änderungen.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Gibt es weitere Tabs, die man zusammenführen kann?</summary>
    public bool CanMergeTabs => _host is { } h && h.Items.Count > 1;

    [RelayCommand] private Task MergeTabs() => ShowMergeTabsAsync(append: false);
    [RelayCommand] private Task InsertFromTabs() => ShowMergeTabsAsync(append: true);

    private async Task ShowMergeTabsAsync(bool append)
    {
        if (Dialogs is null || Host is null) return;
        var tabs = Host.Items.Where(t => t.HasDocument).ToList();
        if (tabs.Count(t => t != this) == 0 || (!append && tabs.Count < 2))
        {
            await Dialogs.ShowErrorAsync(Strings.MergeTabs_Title, Strings.MergeTabs_NoOthers);
            return;
        }
        if (append && !CanEdit) append = false;
        var entries = tabs.Select(t => new MergeTabEntry(t.Session.DisplayName, t.PageCount, t == this)).ToList();
        var request = await Dialogs.ShowMergeTabsDialogAsync(new MergeTabsDialogOptions(entries, append));
        if (request is null) return;
        await MergeTabsAsync(request.Order.Select(i => tabs[i]).ToList(), request.Append);
    }

    /// <summary>
    /// Tabs in dieser Reihenfolge zusammenführen (öffentlich für Tests). <paramref name="append"/>: an dieses Dokument
    /// anhängen (ein Schritt im Verlauf), sonst neues, unbenanntes Dokument in einem neuen Tab.
    /// </summary>
    public async Task<bool> MergeTabsAsync(IReadOnlyList<MainViewModel> tabs, bool append)
    {
        if (Dialogs is null || Host is not { } host) return false;
        var sources = append ? tabs.Where(t => t != this).ToList() : tabs.ToList();
        if (sources.Count == 0 || (!append && sources.Count < 2)) return false;
        await FormKillFocusAsync();

        var parts = new List<(IPageSnapshot Snapshot, string Name)>();
        try
        {
            foreach (var tab in sources)
            {
                await tab.FormKillFocusAsync();
                if (await tab.Session.SnapshotAllPagesAsync() is { } snapshot) parts.Add((snapshot, tab.Session.DisplayName));
            }
        }
        catch (Exception e)
        {
            await Dialogs.ShowErrorAsync(Strings.MergeTabs_Title, e.Message);
            return false;
        }
        if (parts.Count == 0) return false;

        if (append)
        {
            if (!CanEdit) return false;
            int before = PageCount;
            _keepPageAfterEdit = before;
            foreach (var (snapshot, name) in parts) await Session.InsertSnapshotAsync(snapshot, PageCount, name);
            StatusText = string.Format(Strings.MergeTabs_Appended, PageCount - before, parts.Count);
            return true;
        }

        var target = host.NewTab();
        var result = await target.Session.OpenSnapshotsAsync(parts.Select(p => p.Snapshot).ToList(), MergedName);
        if (result.Outcome != OpenOutcome.Opened)
        {
            host.Current = this;
            host.Items.Remove(target);
            target.Session.Dispose();
            await Dialogs.ShowErrorAsync(Strings.MergeTabs_Title, result.Error ?? "");
            return false;
        }
        target.Viewport?.GoToPage(0);
        target.StatusText = string.Format(Strings.MergeTabs_Done, parts.Count, target.PageCount);
        return true;
    }
}
