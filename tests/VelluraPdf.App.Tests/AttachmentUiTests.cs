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

/// <summary>Dateianhänge (Headless): Liste, anhängen, Rückgängig, öffnen, speichern, entfernen.</summary>
public sealed class AttachmentUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public AttachmentUiTests()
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
    public void Lists_attaches_undoes_and_removes()
    {
        var path = TestPdf.CreateHidden(_tmp.File("rechnung.pdf"));
        var vm = Open(path);
        Pump();
        var item = Assert.Single(vm.Attachments);
        Assert.True(vm.HasAttachments);
        Assert.Equal("geheim.txt", item.Name);
        Assert.StartsWith("20 Bytes", item.Details);

        var a = _tmp.File("daten.xml");
        var b = _tmp.File("foto.png");
        File.WriteAllText(a, "<rechnung/>");
        File.WriteAllBytes(b, [1, 2, 3]);
        _dialogs.AnyFiles.Enqueue([a, b]);
        Run(vm.AddAttachmentCommand.ExecuteAsync(null));
        Pump();
        Assert.Equal(["daten.xml", "foto.png", "geheim.txt"], vm.Attachments.Select(x => x.Name));
        Assert.Equal(MainViewModel.AttachmentsTab, vm.SidebarTab);
        Assert.Equal("foto.png", vm.SelectedAttachment?.Name);
        Assert.Contains("2 Dateien", vm.StatusText);

        Run(vm.UndoCommand.ExecuteAsync(null));
        Pump();
        Assert.Equal(["daten.xml", "geheim.txt"], vm.Attachments.Select(x => x.Name));

        vm.SelectedAttachment = vm.Attachments.Single(x => x.Name == "geheim.txt");
        Run(vm.RemoveAttachmentCommand.ExecuteAsync(null));
        Pump();
        Assert.Equal(["daten.xml"], vm.Attachments.Select(x => x.Name));
        Assert.True(vm.Session.IsDirty);

        Run(vm.SaveCommand.ExecuteAsync(null));
        using (var doc = new PdfiumEngine().Open(path).Document)
            Assert.Equal("<rechnung/>", System.Text.Encoding.UTF8.GetString(doc.GetAttachmentData("daten.xml")));

        vm.SelectedAttachment = vm.Attachments[0];
        Run(vm.RemoveAttachmentCommand.ExecuteAsync(null));
        Pump();
        Assert.False(vm.HasAttachments);
        Assert.Equal(0, vm.SidebarTab); // leerer Tab verschwindet
    }

    [AvaloniaFact]
    public void Opens_harmless_files_saves_any_and_blocks_programs()
    {
        var opened = new List<string>();
        var previous = MainViewModel.OpenFileExternally;
        MainViewModel.OpenFileExternally = opened.Add;
        try
        {
            var vm = Open(TestPdf.CreateHidden(_tmp.File("a.pdf")));
            Pump();
            Run(vm.OpenAttachmentCommand.ExecuteAsync(vm.Attachments[0]));
            var file = Assert.Single(opened);
            Assert.Equal("geheim.txt", Path.GetFileName(file));
            Assert.Equal("Vertraulicher Anhang", File.ReadAllText(file));
            Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly));
            File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(Path.GetDirectoryName(file)!, true);

            var target = _tmp.File("kopie.txt");
            _dialogs.AnySavePaths.Enqueue(target);
            Run(vm.SaveAttachmentCommand.ExecuteAsync(vm.Attachments[0]));
            Assert.Equal("geheim.txt", _dialogs.LastAnySaveName);
            Assert.Equal("Vertraulicher Anhang", File.ReadAllText(target));

            var exe = _tmp.File("setup.exe");
            File.WriteAllBytes(exe, [0x4D, 0x5A]);
            Assert.Equal(1, Run(vm.AttachFilesAsync([exe])));
            Pump();
            Run(vm.OpenAttachmentCommand.ExecuteAsync(vm.Attachments.Single(x => x.Name == "setup.exe")));
            Assert.Single(opened);
            Assert.Contains(_dialogs.Errors, e => e.Contains("setup.exe"));
        }
        finally
        {
            MainViewModel.OpenFileExternally = previous;
        }
    }

    [AvaloniaFact]
    public void Encrypted_documents_and_documents_without_attachments()
    {
        var plain = Open(TestPdf.Create(_tmp.File("p.pdf"), pages: 1));
        Pump();
        Assert.False(plain.HasAttachments);
        Assert.True(plain.CanEditAttachments);

        _dialogs.Passwords.Enqueue("pw");
        var secret = Open(TestPdf.Create(_tmp.File("s.pdf"), pages: 1, password: "pw"));
        Pump();
        Assert.False(secret.CanEditAttachments);
        Run(secret.AddAttachmentCommand.ExecuteAsync(null));
        Assert.Contains(_dialogs.Errors, e => e.Contains("passwortgeschützt"));
        Assert.Equal(0, Run(secret.AttachFilesAsync([_tmp.File("p.pdf")])));
    }

}
