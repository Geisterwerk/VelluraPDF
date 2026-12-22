using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>Zusammenfassung aller Kommentare (Anmerkungen) als PDF oder Textdatei.</summary>
public sealed partial class MainViewModel
{
    [RelayCommand]
    private async Task ExportComments()
    {
        if (!HasDocument || Dialogs is null) return;
        var doc = Session.Document;
        var entries = await Session.CollectCommentsAsync();
        if (Session.Document != doc) return;
        if (entries.Count == 0)
        {
            await Dialogs.ShowErrorAsync(Strings.Comments_Title, Strings.Comments_None);
            return;
        }
        var name = string.Format(Strings.Comments_FileSuffix, System.IO.Path.GetFileNameWithoutExtension(Session.DisplayName)) + ".pdf";
        var path = await Dialogs.PickCommentSummaryFileAsync(name);
        if (path is null || Session.Document != doc) return;
        await ExportCommentsToAsync(path, entries);
    }

    /// <summary>Zusammenfassung nach <paramref name="path"/> schreiben (öffentlich für Tests).</summary>
    public async Task<bool> ExportCommentsToAsync(string path, IReadOnlyList<VelluraPdf.Core.CommentEntry>? entries = null)
    {
        if (!HasDocument || Dialogs is null) return false;
        entries ??= await Session.CollectCommentsAsync();
        if (entries.Count == 0) return false;
        if (Host?.FindOpen(path) is not null)
        {
            await Dialogs.ShowErrorAsync(Strings.Comments_Title, string.Format(Strings.Doc_OpenInOtherTab, System.IO.Path.GetFileName(path)));
            return false;
        }
        try
        {
            await Session.WriteCommentSummaryAsync(path, entries, DateTimeOffset.Now);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PdfEditException)
        {
            await Dialogs.ShowErrorAsync(Strings.Comments_Title, string.Format(Strings.Comments_Failed, e.Message));
            return false;
        }
        var file = System.IO.Path.GetFileName(path);
        StatusText = entries.Count == 1 ? string.Format(Strings.Comments_DoneOne, file) : string.Format(Strings.Comments_DoneMany, entries.Count, file);
        return true;
    }
}
