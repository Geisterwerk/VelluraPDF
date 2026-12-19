using CommunityToolkit.Mvvm.Input;
using VelluraPdf.App.Services;
using VelluraPdf.Core;

namespace VelluraPdf.App.ViewModels;

/// <summary>Anmerkungen und Formulare reduzieren (Flatten).</summary>
public partial class MainViewModel
{
    [RelayCommand]
    private async Task FlattenAnnotations()
    {
        if (!CanEdit || Dialogs is null || PageCount == 0) return;
        if (IsEncrypted)
        {
            await Dialogs.ShowErrorAsync(Strings.Flatten_Title, Strings.Flatten_EncryptedHint);
            return;
        }
        await FormKillFocusAsync();
        var (annotations, fields) = await CountFlattenableAsync(Enumerable.Range(0, PageCount));
        if (annotations + fields == 0)
        {
            StatusText = Strings.Flatten_Nothing;
            return;
        }
        int current = Math.Clamp(CurrentPage, 0, PageCount - 1);
        var selected = SelectedPages?.Invoke() ?? [];
        var scope = await Dialogs.AskFlattenAsync(new FlattenDialogOptions(PageCount, current, selected, annotations, fields));
        if (scope is null || !HasDocument) return;
        IReadOnlyList<int> pages = scope switch
        {
            FlattenScope.Current => [current],
            FlattenScope.Selected when selected.Count > 0 => selected,
            _ => Enumerable.Range(0, PageCount).ToList(),
        };
        await FlattenPagesAsync(pages);
    }

    /// <summary>Reduziert die Seiten, auf denen es etwas zu reduzieren gibt (öffentlich für Tests).</summary>
    public async Task<bool> FlattenPagesAsync(IReadOnlyList<int> pages)
    {
        if (!CanEdit) return false;
        var withContent = new List<int>();
        foreach (int p in pages.Distinct().Order())
            if (await CountFlattenableAsync([p]) is var (a, f) && a + f > 0) withContent.Add(p);
        if (withContent.Count == 0)
        {
            StatusText = Strings.Flatten_NothingOnPages;
            return false;
        }
        var cmd = new FlattenCommand(withContent);
        await FormKillFocusAsync();
        await Session.Execute(cmd);
        FormRepainted?.Invoke();
        if (Session.History.CanUndo && Session.History.UndoLabel == cmd.Label)
            StatusText = string.Format(withContent.Count == 1 ? Strings.Flatten_DoneOne : Strings.Flatten_DoneMany, withContent.Count);
        return true;
    }

    /// <summary>Anmerkungen (ohne Links und Popups) und Formularfelder auf den Seiten.</summary>
    private async Task<(int Annotations, int Fields)> CountFlattenableAsync(IEnumerable<int> pages)
    {
        int annotations = 0, fields = 0;
        foreach (int p in pages)
        {
            annotations += (await Session.GetAnnotationsAsync(p, p))?.Count ?? 0;
            fields += (await Session.GetFormFieldsAsync(p))?.Count ?? 0;
        }
        return (annotations, fields);
    }
}
