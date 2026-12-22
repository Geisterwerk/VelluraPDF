using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Controls;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Formularfeld-Werkzeug (Headless): anlegen, ändern, entfernen, Rückgängig, Dialog.</summary>
public sealed class FormFieldUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public FormFieldUiTests()
    {
        _tabs = new TabsViewModel(() => new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Dialogs = _dialogs });
        _tabs.Add(new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Dialogs = _dialogs });
        _window = new MainWindow { Width = 1280, Height = 860 };
        _window.Tabs = _tabs;
        _window.Show();
    }

    public void Dispose()
    {
        foreach (var t in _tabs.Items) t.Session.History.Clear();
        _window.Close();
        _tabs.DisposeAll();
        _tmp.Dispose();
    }

    private static void Pump(int ms = 50)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        } while (DateTime.UtcNow < end);
    }

    private static T Run<T>(Task<T> task, int timeoutMs = 60_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            Pump(5);
        }
        Dispatcher.UIThread.RunJobs();
        return task.GetAwaiter().GetResult();
    }

    private static void Run(Task task) => Run(task.ContinueWith(t => { t.GetAwaiter().GetResult(); return true; }));

    private MainViewModel Open(string path)
    {
        Run(_tabs.OpenAsync([path]));
        var vm = _tabs.Current!;
        Assert.True(vm.HasDocument);
        return vm;
    }

    /// <summary>Formularfelder der Seite laden lassen (Trefferprüfung nutzt den Zwischenspeicher).</summary>
    private static void LoadFields(MainViewModel vm, int page)
    {
        vm.FormFieldsOf(page);
        Pump(300);
    }

    [AvaloniaFact]
    public void Creates_changes_and_removes_fields_with_undo()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 2, outline: false);
        var vm = Open(path);
        vm.Tool = AnnotationTool.FormField;
        Assert.True(vm.ShowFieldFrames);
        var area = new PdfRect(72, 100, 272, 124);

        // abgebrochen: nichts passiert, Name vorgeschlagen
        Run(vm.CreateFormFieldAsync(0, area));
        Assert.Equal("Feld 1", _dialogs.LastFormFieldOptions!.Field.Name);
        Assert.True(_dialogs.LastFormFieldOptions.IsNew);
        Assert.False(vm.IsDirty);

        _dialogs.FormFieldResults.Enqueue(o => new FormFieldRequest(o.Field with { Name = "Vorname", Value = "Anna" }));
        Run(vm.CreateFormFieldAsync(0, area));
        var doc = vm.Session.Document!;
        Assert.True(vm.IsDirty);
        Assert.Equal("Anna", Assert.Single(doc.GetFormFields(0)).Value);

        // nächster Vorschlag zählt weiter, vergebene Namen werden mitgegeben
        Run(vm.CreateFormFieldAsync(1, area));
        Assert.Contains("Vorname", _dialogs.LastFormFieldOptions!.TakenNames);

        // ändern: Kontrollkästchen
        LoadFields(vm, 0);
        _dialogs.FormFieldResults.Enqueue(o => new FormFieldRequest(o.Field with { Kind = FormFieldKind.CheckBox, Value = "ja" }));
        Run(vm.EditFormFieldAsync(0, new PdfPoint(100, 110)));
        Assert.False(_dialogs.LastFormFieldOptions!.IsNew);
        Assert.Equal("Anna", _dialogs.LastFormFieldOptions.Field.Value);
        var box = Assert.Single(doc.GetFormFields(0));
        Assert.Equal(FormFieldKind.CheckBox, box.Kind);
        Assert.True(box.IsChecked);
        Run(vm.UndoCommand.ExecuteAsync(null));
        Assert.Equal(FormFieldKind.Text, Assert.Single(doc.GetFormFields(0)).Kind);

        // unverändert übernehmen: kein neuer Schritt
        LoadFields(vm, 0);
        string label = vm.Session.History.UndoLabel;
        _dialogs.FormFieldResults.Enqueue(o => new FormFieldRequest(o.Field with { Options = [] }));
        Run(vm.EditFormFieldAsync(0, new PdfPoint(100, 110)));
        Assert.Equal(label, vm.Session.History.UndoLabel);

        // entfernen, rückgängig
        LoadFields(vm, 0);
        _dialogs.FormFieldResults.Enqueue(_ => new FormFieldRequest(null, Remove: true));
        Run(vm.EditFormFieldAsync(0, new PdfPoint(100, 110)));
        Assert.Empty(doc.GetFormFields(0));
        Run(vm.UndoCommand.ExecuteAsync(null));
        Assert.Single(doc.GetFormFields(0));

        // daneben geklickt
        LoadFields(vm, 0);
        Run(vm.EditFormFieldAsync(0, new PdfPoint(500, 700)));
        Assert.Equal(Strings.Field_NoFieldHere, vm.StatusText);

        Run(vm.SaveCommand.ExecuteAsync(null));
        using var saved = new PdfiumEngine().Open(path).Document;
        Assert.Equal("Anna", Assert.Single(saved.GetFormFields(0)).Value);
    }

    [AvaloniaFact]
    public void Tool_by_key_frames_and_encrypted_documents()
    {
        var vm = Open(TestPdf.CreateForm(_tmp.File("f.pdf")));
        var view = _window.GetVisualDescendants().OfType<DocumentView>().First();
        Assert.True(view.HandleAnnotationKey(Avalonia.Input.Key.D));
        Assert.Equal(AnnotationTool.FormField, vm.Tool);
        var canvas = view.GetVisualDescendants().OfType<PageCanvas>().First();
        Assert.NotNull(canvas.FieldFrames);
        LoadFields(vm, 0);
        Assert.NotEmpty(canvas.FieldFrames!(0));
        vm.Tool = AnnotationTool.Select;
        Assert.Null(canvas.FieldFrames);

        _dialogs.Passwords.Enqueue("pw");
        var secret = Open(TestPdf.Create(_tmp.File("s.pdf"), pages: 1, password: "pw"));
        Assert.True(secret.IsEncrypted);
        Run(secret.CreateFormFieldAsync(0, new PdfRect(72, 100, 272, 124)));
        Assert.Contains(Strings.Field_EncryptedHint, _dialogs.Errors.Last());
        Assert.False(secret.IsDirty);
    }

    [AvaloniaFact]
    public void Dialog_validates_and_switches_kind()
    {
        var field = new FormFieldDefinition("Feld 1", FormFieldKind.Text, 0, new PdfRect(0, 0, 100, 20));
        var dialog = new FormFieldDialog(new FormFieldDialogOptions(field, true, new HashSet<string> { "Vorname" }));
        dialog.Window.Show();
        Pump();
        T Find<T>(string name) where T : Control => dialog.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        Assert.False(Find<Button>("FieldRemoveButton").IsVisible);
        Assert.Equal(field, dialog.Build());

        Find<TextBox>("FieldName").Text = "Vorname";
        Assert.Null(dialog.Build());
        Assert.Equal(Strings.Field_ErrTaken, dialog.Problem);
        Find<TextBox>("FieldName").Text = "a.b";
        Assert.Null(dialog.Build());
        Find<TextBox>("FieldName").Text = " Land ";

        Find<ComboBox>("FieldKind").SelectedIndex = 3;
        Pump();
        Assert.True(Find<TextBox>("FieldOptions").IsVisible);
        Assert.Null(dialog.Build());
        Assert.Equal(Strings.Field_ErrOptions, dialog.Problem);
        Find<TextBox>("FieldOptions").Text = "Deutschland\n\n Schweiz \nDeutschland";
        Find<CheckBox>("FieldRequired").IsChecked = true;
        var combo = dialog.Build()!;
        Assert.Equal(("Land", FormFieldKind.ComboBox, true), (combo.Name, combo.Kind, combo.Required));
        Assert.Equal(["Deutschland", "Schweiz"], combo.Options);

        Find<ComboBox>("FieldKind").SelectedIndex = 2;
        Pump();
        Find<CheckBox>("FieldChecked").IsChecked = true;
        var check = dialog.Build()!;
        Assert.True(check.IsChecked);
        Assert.Null(check.Options);
        dialog.Window.Close();

        var edit = new FormFieldDialog(new FormFieldDialogOptions(field with { Multiline = true, Value = "x" }, false, new HashSet<string> { "Feld 1" }));
        edit.Window.Show();
        Pump();
        Assert.True(edit.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "FieldRemoveButton").IsVisible);
        Assert.Equal(field with { Multiline = true, Value = "x" }, edit.Build()); // eigener Name ist erlaubt
        edit.Window.Close();

        var grouped = new FormFieldDialog(new FormFieldDialogOptions(field with { Name = "Person.Ort" }, false, new HashSet<string> { "Person.Ort" }));
        Assert.Equal("Person.Ort", grouped.Build()?.Name); // Punkt im vorhandenen Namen: Feld einer Gruppe
    }
}
