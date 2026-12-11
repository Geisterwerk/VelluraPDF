using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Versteckte Daten entfernen (Headless): Ablauf, verschlüsselte Dokumente, Dialog.</summary>
public sealed class SanitizeUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public SanitizeUiTests()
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

    [AvaloniaFact]
    public void Removes_hidden_data_and_continues_with_the_cleaned_file()
    {
        var source = TestPdf.CreateHidden(_tmp.File("bericht.pdf"));
        var vm = Open(source);
        var target = _tmp.File("bericht (bereinigt).pdf");
        _dialogs.SanitizeResult = HiddenData.All;
        _dialogs.SavePaths.Enqueue(target);
        Run(vm.SanitizeCommand.ExecuteAsync(null));
        Pump();
        Assert.Equal(1, _dialogs.LastSanitizeReport!.Comments);
        Assert.Empty(_dialogs.Errors);
        Assert.Equal(target, vm.Session.FilePath);
        Assert.False(vm.Session.IsDirty);
        Assert.False(vm.Session.History.CanUndo);
        Assert.Contains("bereinigt", vm.StatusText);
        Assert.Equal(new HiddenDataReport(0, 0, 0, 0), Run(vm.Session.InspectHiddenDataAsync()));
        Assert.Contains("Max Mustermann", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(source)));
    }

    [AvaloniaFact]
    public void Cancel_and_encrypted_documents_change_nothing()
    {
        var vm = Open(TestPdf.CreateHidden(_tmp.File("a.pdf")));
        _dialogs.SanitizeResult = null;
        Run(vm.SanitizeCommand.ExecuteAsync(null));
        Assert.NotNull(_dialogs.LastSanitizeReport);
        _dialogs.SanitizeResult = HiddenData.Metadata; // Speichern-Dialog abgebrochen
        Run(vm.SanitizeCommand.ExecuteAsync(null));
        Assert.EndsWith("a.pdf", vm.Session.FilePath);

        _dialogs.Passwords.Enqueue("pw");
        var secret = Open(TestPdf.Create(_tmp.File("geheim.pdf"), pages: 1, password: "pw"));
        Run(secret.SanitizeCommand.ExecuteAsync(null));
        Assert.Contains(_dialogs.Errors, e => e.Contains("Passwortschutz"));
    }

    [AvaloniaFact]
    public void Dialog_offers_only_what_was_found()
    {
        var dialog = new SanitizeDialog(new HiddenDataReport(3, 0, 2, 0));
        dialog.Window.Show();
        Pump();
        CheckBox Box(string name) => dialog.Window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == name);
        Assert.False(Box("SanitizeComments").IsEnabled);
        Assert.Equal(HiddenData.Metadata | HiddenData.Attachments, dialog.Selection);
        Box("SanitizeMetadata").IsChecked = false;
        Box("SanitizeAttachments").IsChecked = false;
        Pump();
        Assert.False(dialog.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SanitizeButton").IsEnabled);
        dialog.Window.Close();
    }
}
