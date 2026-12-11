using VelluraPdf.App.Services;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Formularfelder anlegen, ändern und entfernen (Werkzeug „Formularfeld“): Rahmen aufziehen legt ein neues Feld an,
/// ein Klick auf ein Feld öffnet es zum Bearbeiten. Ausgefüllt wird wie gewohnt im Auswahl-Werkzeug.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Formularfelder wurden (nach)geladen – Rahmen neu zeichnen.</summary>
    public event Action? FieldsLoaded;

    public bool ShowFieldFrames => HasDocument && Tool == AnnotationTool.FormField;

    public async Task CreateFormFieldAsync(int page, PdfRect bounds)
    {
        if (!HasDocument || Dialogs is null || !CanEdit) return;
        if (IsEncrypted)
        {
            await Dialogs.ShowErrorAsync(Strings.Field_Title, Strings.Field_EncryptedHint);
            return;
        }
        var names = await FieldNamesAsync();
        int n = 1;
        while (names.Contains(string.Format(Strings.Field_DefaultName, n))) n++;
        var proposal = new FormFieldDefinition(string.Format(Strings.Field_DefaultName, n), FormFieldKind.Text, page, bounds);
        var request = await Dialogs.ShowFormFieldDialogAsync(new FormFieldDialogOptions(proposal, IsNew: true, names));
        if (request?.Field is not { } field || !HasDocument) return;
        await ExecuteFieldCommand(new AddFormFieldCommand(field with { PageIndex = page, Bounds = bounds }), string.Format(Strings.Field_Created, field.Name));
    }

    public async Task EditFormFieldAsync(int page, PdfPoint point)
    {
        if (!HasDocument || Dialogs is null || !CanEdit || Session.Document is not { } doc) return;
        if (FormFieldAt(page, point) is null)
        {
            StatusText = Strings.Field_NoFieldHere;
            return;
        }
        var existing = await Session.Worker.Run(WorkPriority.Edit, () => doc.GetFormFieldAt(page, point));
        if (existing is null || IsEncrypted)
        {
            StatusText = IsEncrypted ? Strings.Field_EncryptedHint : Strings.Field_NotEditable;
            return;
        }
        var names = await FieldNamesAsync();
        var request = await Dialogs.ShowFormFieldDialogAsync(new FormFieldDialogOptions(existing, IsNew: false, names));
        if (request is null || !HasDocument) return;
        if (request.Remove)
            await ExecuteFieldCommand(new RemoveFormFieldCommand(existing), string.Format(Strings.Field_Removed, existing.Name));
        else if (request.Field is { } changed && !Same(changed, existing))
            await ExecuteFieldCommand(new ReplaceFormFieldCommand(existing, changed with { PageIndex = existing.PageIndex, Bounds = existing.Bounds }),
                string.Format(Strings.Field_Changed, changed.Name));
    }

    /// <summary>Gleiche Angaben? (Records vergleichen die Optionsliste sonst nur als Verweis.)</summary>
    private static bool Same(FormFieldDefinition a, FormFieldDefinition b) =>
        a with { Options = null } == b with { Options = null } && (a.Options ?? []).SequenceEqual(b.Options ?? []);

    private async Task<IReadOnlySet<string>> FieldNamesAsync() =>
        Session.Document is { } doc ? await Session.Worker.Run(WorkPriority.Edit, doc.GetFormFieldNames) : new HashSet<string>();

    private async Task ExecuteFieldCommand(IEditCommand cmd, string done)
    {
        await FormKillFocusAsync();
        await Session.Execute(cmd);
        FormRepainted?.Invoke();
        if (Session.History.CanUndo && Session.History.UndoLabel == cmd.Label) StatusText = done;
    }
}
