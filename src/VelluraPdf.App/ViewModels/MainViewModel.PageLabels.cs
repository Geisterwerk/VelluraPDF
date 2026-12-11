using CommunityToolkit.Mvvm.Input;
using VelluraPdf.App.Services;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Eigene Seitennummern (z. B. „i, ii, iii“ fürs Vorwort): Anzeige im Seitenfeld und unter den Miniaturen,
/// Sprung per Beschriftung, Bearbeiten im Dialog.
/// </summary>
public sealed partial class MainViewModel
{
    private IReadOnlyList<string>? _pageLabels;

    /// <summary>Hat das Dokument eigene Seitennummern?</summary>
    public bool HasPageLabels => _pageLabels is not null;

    /// <summary>Beschriftung der Seite (eigene Nummer oder Seitenzahl ab 1).</summary>
    public string LabelOf(int page) =>
        _pageLabels is { } labels && page >= 0 && page < labels.Count ? labels[page] : (page + 1).ToString();

    /// <summary>Neben dem Seitenfeld: „/ 120“, mit eigenen Nummern „(4 / 120)“.</summary>
    public string PageCountText => HasPageLabels ? $"({CurrentPage + 1} / {PageCount})" : $"/ {PageCount}";

    private int _labelRequest;

    private async Task LoadPageLabelsAsync()
    {
        int request = ++_labelRequest;
        var labels = await Session.GetPageLabelsAsync(); // beim Öffnen ist HasDocument noch nicht gesetzt
        if (request != _labelRequest) return;
        ApplyPageLabels(labels);
    }

    private void ApplyPageLabels(IReadOnlyList<string>? labels)
    {
        _pageLabels = labels;
        foreach (var t in Thumbnails) t.Label = LabelOf(t.Index);
        static void Refresh(IEnumerable<OutlineNode> nodes)
        {
            foreach (var n in nodes) { n.RefreshPageLabel(); Refresh(n.Children); }
        }
        Refresh(Outline);
        PageInput = LabelOf(CurrentPage);
        OnPropertyChanged(nameof(HasPageLabels));
        OnPropertyChanged(nameof(PageCountText));
    }

    private void ClearPageLabels()
    {
        _labelRequest++;
        ApplyPageLabels(null);
    }

    [RelayCommand]
    private async Task EditPageLabels()
    {
        if (!HasDocument || Dialogs is null || !CanEdit) return;
        if (IsEncrypted)
        {
            await Dialogs.ShowErrorAsync(Strings.Labels_Title, Strings.Labels_EncryptedHint);
            return;
        }
        var before = await Session.GetPageLabelRangesAsync();
        var after = await Dialogs.ShowPageLabelsDialogAsync(new PageLabelsDialogOptions(PageCount, CurrentPage, before));
        if (after is null || !HasDocument) return;
        await SetPageLabelsAsync(after);
    }

    /// <summary>Seitennummern setzen (leer = entfernen) als rückgängig machbarer Schritt (öffentlich für Tests).</summary>
    public async Task SetPageLabelsAsync(IReadOnlyList<PageLabelRange> ranges)
    {
        var before = await Session.GetPageLabelRangesAsync();
        var after = PageLabels.Normalize(ranges, PageCount);
        if (before.SequenceEqual(after)) return;
        await FormKillFocusAsync();
        await Session.Execute(new SetPageLabelsCommand(before, after));
        StatusText = after.Count == 0 ? Strings.Labels_Removed : Strings.Labels_Changed;
    }
}
