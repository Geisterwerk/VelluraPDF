using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Controls;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Links anlegen, ändern und entfernen (Headless): Werkzeug, Rückgängig, Dialog.</summary>
public sealed class LinkEditUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public LinkEditUiTests()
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
    public void Creates_changes_and_removes_links_with_undo()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 4, outline: false);
        var vm = Open(path);
        vm.Tool = AnnotationTool.Link;
        Assert.True(vm.ShowLinkFrames);
        var doc = vm.Session.Document!;
        var area = new PdfRect(72, 100, 220, 124);

        // abgebrochen: nichts passiert
        Run(vm.CreateLinkAsync(0, area));
        Assert.Equal((4, 0, false), (_dialogs.LastLinkOptions!.PageCount, _dialogs.LastLinkOptions.Page, vm.IsDirty));

        _dialogs.LinkResults.Enqueue(new LinkRequest(null, 2));
        Run(vm.CreateLinkAsync(0, area));
        var link = Assert.Single(doc.GetLinks(0));
        Assert.Equal(2, link.PageIndex);
        Assert.True(vm.IsDirty);

        // ändern: Webadresse
        _dialogs.LinkResults.Enqueue(new LinkRequest("https://example.org"));
        Run(vm.EditLinkAsync(0, link));
        Assert.Same(link, _dialogs.LastLinkOptions!.Existing);
        Assert.Equal("https://example.org", Assert.Single(doc.GetLinks(0)).Uri);
        Run(vm.UndoCommand.ExecuteAsync(null));
        Assert.Equal(2, Assert.Single(doc.GetLinks(0)).PageIndex);
        Run(vm.RedoCommand.ExecuteAsync(null));

        // entfernen, rückgängig
        _dialogs.LinkResults.Enqueue(new LinkRequest(null, Remove: true));
        Run(vm.EditLinkAsync(0, Assert.Single(doc.GetLinks(0))));
        Assert.Empty(doc.GetLinks(0));
        Run(vm.UndoCommand.ExecuteAsync(null));
        Assert.Single(doc.GetLinks(0));

        Run(vm.SaveCommand.ExecuteAsync(null));
        using var saved = new PdfiumEngine().Open(path).Document;
        Assert.Equal("https://example.org", Assert.Single(saved.GetLinks(0)).Uri);
    }

    [AvaloniaFact]
    public void Link_tool_by_key_and_frames()
    {
        var vm = Open(TestPdf.CreateLinks(_tmp.File("links.pdf")));
        Assert.False(vm.ShowLinkFrames);
        var view = _window.GetVisualDescendants().OfType<DocumentView>().First();
        Assert.True(view.HandleAnnotationKey(Avalonia.Input.Key.L));
        Assert.Equal(AnnotationTool.Link, vm.Tool);
        Assert.True(vm.ShowLinkFrames);
        var canvas = view.GetVisualDescendants().OfType<PageCanvas>().First();
        Assert.NotNull(canvas.LinkFrames);
        vm.LinksOf(0);
        Pump(300);
        Assert.NotEmpty(canvas.LinkFrames!(0));
        vm.Tool = AnnotationTool.Select;
        Assert.Null(canvas.LinkFrames);
    }

    [AvaloniaTheory]
    [InlineData("https://example.org/a?b=1", "https://example.org/a?b=1")]
    [InlineData("www.example.org", "https://www.example.org")]
    [InlineData("example.org/seite", "https://example.org/seite")]
    [InlineData("name@example.org", "mailto:name@example.org")]
    [InlineData("mailto:name@example.org", "mailto:name@example.org")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("file:///C:/x.exe", null)]
    [InlineData("hallo", null)]
    [InlineData("zwei wörter.de", null)]
    [InlineData("", null)]
    public void Addresses_are_normalized(string input, string? expected) =>
        Assert.Equal(expected, MainViewModel.NormalizeUri(input));

    [AvaloniaFact]
    public void Dialog_validates_and_offers_remove()
    {
        var dialog = new LinkDialog(new LinkDialogOptions(5, 1, false, null));
        dialog.Window.Show();
        Pump();
        T Find<T>(string name) where T : Control => dialog.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        Assert.False(Find<Button>("LinkRemoveButton").IsVisible);
        Assert.True(Find<RadioButton>("LinkToPage").IsChecked);
        Assert.Equal(new LinkRequest(null, 2), dialog.BuildRequest()); // nächste Seite vorgeschlagen
        Find<TextBox>("LinkPage").Text = "9";
        Pump();
        Assert.False(Find<Button>("LinkOkButton").IsEnabled);
        Assert.Contains("zwischen 1 und 5", dialog.Problem);
        Find<RadioButton>("LinkToWeb").IsChecked = true;
        Find<TextBox>("LinkUri").Text = "www.example.org";
        Pump();
        Assert.Equal(new LinkRequest("https://www.example.org"), dialog.BuildRequest());
        dialog.Window.Close();

        var edit = new LinkDialog(new LinkDialogOptions(5, 0, true, new PdfLink(new PdfRect(0, 0, 10, 10), Uri: "https://a.de") { Id = "x" }));
        edit.Window.Show();
        Pump();
        T FindE<T>(string name) where T : Control => edit.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        Assert.True(FindE<Button>("LinkRemoveButton").IsVisible);
        Assert.False(FindE<RadioButton>("LinkToPage").IsEnabled); // verschlüsselt: nur Adressen
        Assert.Equal(new LinkRequest("https://a.de"), edit.BuildRequest());
        edit.Window.Close();
    }
}
