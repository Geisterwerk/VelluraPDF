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

/// <summary>Passwortschutz (Headless): schützen, entfernen, Berechtigungspasswort, Dialog.</summary>
public sealed class ProtectUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public ProtectUiTests()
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
    public void Protects_the_open_file_and_keeps_working()
    {
        var path = TestPdf.Create(_tmp.File("vertrag.pdf"), pages: 3);
        var vm = Open(path);
        Run(vm.ProtectCommand.ExecuteAsync(null)); // Dialog abgebrochen
        var o = _dialogs.LastProtectOptions!;
        Assert.Equal(("vertrag.pdf", false, PdfPermissions.All), (o.FileName, o.IsEncrypted, o.Permissions));
        Assert.Equal(0, _dialogs.OwnerPasswordAsks);

        Assert.True(Run(vm.ProtectAsync(new PdfProtection("geheim", "chef", PdfPermissions.Print))));
        Pump();
        Assert.True(vm.IsEncrypted);
        Assert.False(vm.IsDirty);
        Assert.Equal(3, vm.PageCount);
        Assert.Equal(path, vm.Session.FilePath);
        Assert.Empty(Directory.GetFiles(_tmp.Path, "*.tmp"));
        Assert.Throws<PdfPasswordRequiredException>(() => new PdfiumEngine().Open(path));
        using (var doc = new PdfiumEngine().Open(path, "geheim").Document)
            Assert.Equal(PdfPermissions.Print, doc.Permissions);

        // Selbst geschützt: ändern ohne Rückfrage nach dem Berechtigungspasswort
        _dialogs.ProtectResult = new ProtectRequest(null);
        Run(vm.ProtectCommand.ExecuteAsync(null));
        Assert.Equal(0, _dialogs.OwnerPasswordAsks);
        Assert.True(_dialogs.LastProtectOptions!.IsEncrypted);
        Assert.False(vm.IsEncrypted);
        using var open = new PdfiumEngine().Open(path).Document;
        Assert.False(open.IsEncrypted);
    }

    [AvaloniaFact]
    public void Restrictions_need_the_owner_password()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        using (var doc = new PdfiumEngine().Open(path).Document)
            doc.SaveWithProtection(path, new PdfProtection(null, "chef", PdfPermissions.Copy));
        var vm = Open(path);
        Assert.True(vm.IsEncrypted);

        // abgebrochen: kein Dialog
        Run(vm.ProtectCommand.ExecuteAsync(null));
        Assert.Equal(1, _dialogs.OwnerPasswordAsks);
        Assert.Null(_dialogs.LastProtectOptions);

        _dialogs.OwnerPasswords.Enqueue("falsch");
        _dialogs.OwnerPasswords.Enqueue("chef");
        _dialogs.ProtectResult = new ProtectRequest(new PdfProtection("neu", null));
        Run(vm.ProtectCommand.ExecuteAsync(null));
        Assert.Equal(3, _dialogs.OwnerPasswordAsks);
        Assert.Equal(PdfPermissions.Copy, _dialogs.LastProtectOptions!.Permissions);
        Assert.Contains("Passwort geschützt", vm.StatusText);
        using var doc2 = new PdfiumEngine().Open(path, "neu").Document;
        Assert.Equal(PdfPermissions.All, doc2.Permissions);
    }

    [AvaloniaFact]
    public void Dialog_checks_passwords()
    {
        var dialog = new ProtectDialog(new ProtectDialogOptions("a.pdf", false, PdfPermissions.All));
        dialog.Window.Show();
        Pump();
        T Find<T>(string name) where T : Control => dialog.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        var ok = Find<Button>("ProtectButton");
        Assert.False(ok.IsEnabled);
        Assert.False(Find<Button>("RemoveProtectionButton").IsVisible);
        Assert.False(Find<TextBox>("ProtectOwner").IsEffectivelyVisible);

        Find<TextBox>("ProtectOpen").Text = "geheim";
        Find<TextBox>("ProtectOpenRepeat").Text = "geheimx";
        Pump();
        Assert.False(ok.IsEnabled);
        Assert.Contains("nicht überein", dialog.Problem);
        Find<TextBox>("ProtectOpenRepeat").Text = "geheim";
        Pump();
        Assert.True(ok.IsEnabled);
        Assert.Equal(new PdfProtection("geheim", null, PdfPermissions.All), dialog.BuildProtection());

        // Einschränkungen: Berechtigungspasswort nötig und anders als das zum Öffnen
        Find<CheckBox>("ProtectUseRestrict").IsChecked = true;
        Pump();
        Assert.False(ok.IsEnabled);
        Find<TextBox>("ProtectOwner").Text = "geheim";
        Find<TextBox>("ProtectOwnerRepeat").Text = "geheim";
        Pump();
        Assert.Contains("unterscheiden", dialog.Problem);
        Find<TextBox>("ProtectOwner").Text = "chef";
        Find<TextBox>("ProtectOwnerRepeat").Text = "chef";
        Find<CheckBox>("ProtectAllowCopy").IsChecked = false;
        Find<CheckBox>("ProtectAllowModify").IsChecked = false;
        Pump();
        Assert.True(ok.IsEnabled);
        Assert.Equal(new PdfProtection("geheim", "chef", PdfPermissions.Print), dialog.BuildProtection());

        // nur Einschränkungen
        Find<CheckBox>("ProtectUseOpen").IsChecked = false;
        Pump();
        Assert.Equal(new PdfProtection(null, "chef", PdfPermissions.Print), dialog.BuildProtection());
        Find<TextBox>("ProtectOwner").Text = new string('ä', 64);
        Pump();
        Assert.Contains("zu lang", dialog.Problem);
        dialog.Window.Close();
    }

    [AvaloniaFact]
    public void Dialog_for_protected_document_shows_current_restrictions()
    {
        var dialog = new ProtectDialog(new ProtectDialogOptions("a.pdf", true, PdfPermissions.Print | PdfPermissions.Modify));
        dialog.Window.Show();
        Pump();
        T Find<T>(string name) where T : Control => dialog.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        Assert.True(Find<Button>("RemoveProtectionButton").IsVisible);
        Assert.True(Find<CheckBox>("ProtectUseRestrict").IsChecked);
        Assert.Equal((true, false, true), (Find<CheckBox>("ProtectAllowPrint").IsChecked, Find<CheckBox>("ProtectAllowCopy").IsChecked, Find<CheckBox>("ProtectAllowModify").IsChecked));
        dialog.Window.Close();
    }
}
