using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Leere Seite einfügen und Seiten als Bild oder Text exportieren (Headless).</summary>
public sealed class BlankPageExportUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public BlankPageExportUiTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = _dialogs;
    }

    public void Dispose()
    {
        _session.History.Clear();
        _window.Close();
        _session.Dispose();
        _tmp.Dispose();
    }

    private static void Pump(int ms = 100)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        } while (DateTime.UtcNow < end);
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 15_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("Bedingung nicht erfüllt");
            Pump(10);
        }
    }

    private void Open(int pages = 3)
    {
        _ = _vm.OpenFileAsync(TestPdf.Create(_tmp.File("doc.pdf"), pages: pages));
        WaitUntil(() => _vm.HasDocument);
        Pump(100);
    }

    private bool Run(Task<bool> task)
    {
        WaitUntil(() => task.IsCompleted, 30_000);
        return task.Result;
    }

    [AvaloniaFact]
    public void Blank_page_is_inserted_after_and_before_the_current_page_and_undone()
    {
        Open(3);
        _vm.GoToPage(1);
        Pump(100);
        _vm.InsertBlankPageAfterCommand.Execute(null);
        WaitUntil(() => _vm.PageCount == 4);
        Assert.Equal(2, _vm.CurrentPage);
        Assert.True(_vm.IsDirty);
        Assert.Equal(_session.Pages[1].Height, _session.Pages[2].Height);
        Assert.Contains("3", _vm.StatusText);

        _vm.GoToPage(0);
        Pump(100);
        _vm.InsertBlankPageBeforeCommand.Execute(null);
        WaitUntil(() => _vm.PageCount == 5);
        Assert.Equal(0, _vm.CurrentPage);

        _vm.UndoCommand.Execute(null);
        WaitUntil(() => _vm.PageCount == 4);
        _vm.UndoCommand.Execute(null);
        WaitUntil(() => _vm.PageCount == 3);
        Assert.False(_vm.IsDirty);
    }

    [AvaloniaFact]
    public void Pages_are_exported_as_png_and_jpeg_at_the_chosen_resolution()
    {
        Open(3);
        var folder = Directory.CreateDirectory(_tmp.File("out")).FullName;
        Assert.True(Run(_vm.ExportPagesAsync(new ExportRequest(ExportFormat.Png, 150, "1, 3", folder, "doc"))));
        var first = Path.Combine(folder, "doc_Seite001.png");
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(Path.Combine(folder, "doc_Seite003.png")));
        Assert.False(File.Exists(Path.Combine(folder, "doc_Seite002.png")));
        using (var bmp = SKBitmap.Decode(first))
        {
            Assert.InRange(bmp.Width, 1239, 1241);
            Assert.InRange(bmp.Height, 1753, 1755);
        }
        Assert.Contains(folder, _vm.StatusText);

        Assert.True(Run(_vm.ExportPagesAsync(new ExportRequest(ExportFormat.Jpeg, 96, "2", folder, "doc"))));
        var jpg = File.ReadAllBytes(Path.Combine(folder, "doc_Seite002.jpg"));
        Assert.Equal([0xFF, 0xD8], jpg[..2]);
        using var decoded = SKBitmap.Decode(jpg);
        Assert.InRange(decoded.Width, 793, 795);
    }

    [AvaloniaFact]
    public void Existing_files_are_only_replaced_after_asking()
    {
        Open(1);
        var folder = _tmp.Path;
        var target = Path.Combine(folder, "doc_Seite001.png");
        File.WriteAllText(target, "alt");
        _dialogs.ConfirmResult = false;
        Assert.False(Run(_vm.ExportPagesAsync(new ExportRequest(ExportFormat.Png, 96, "1", folder, "doc"))));
        Assert.Equal("alt", File.ReadAllText(target));
        Assert.Single(_dialogs.Confirms);

        _dialogs.ConfirmResult = true;
        Assert.True(Run(_vm.ExportPagesAsync(new ExportRequest(ExportFormat.Png, 96, "1", folder, "doc"))));
        Assert.NotEqual("alt", File.ReadAllText(target));
    }

    [AvaloniaFact]
    public void Text_of_chosen_pages_is_written_to_one_file()
    {
        Open(3);
        Assert.True(Run(_vm.ExportPagesAsync(new ExportRequest(ExportFormat.Text, 150, "1-2", _tmp.Path, "doc"))));
        var text = File.ReadAllText(Path.Combine(_tmp.Path, "doc.txt"));
        Assert.Contains("--- Seite 1 ---", text);
        Assert.Contains("Seite 1 Inhalt Suchwort", text);
        Assert.Contains("Seite 2 Inhalt SuchwortX", text);
        Assert.DoesNotContain("Seite 3", text);
    }

    [AvaloniaFact]
    public void Pages_without_text_report_instead_of_writing_an_empty_file()
    {
        Open(1);
        _vm.InsertBlankPageAfterCommand.Execute(null);
        WaitUntil(() => _vm.PageCount == 2);
        Assert.False(Run(_vm.ExportPagesAsync(new ExportRequest(ExportFormat.Text, 150, "2", _tmp.Path, "leer"))));
        Assert.False(File.Exists(Path.Combine(_tmp.Path, "leer.txt")));
        Assert.Single(_dialogs.Errors);
    }

    [AvaloniaFact]
    public void Menu_command_prefills_all_pages_and_dialog_previews_files()
    {
        Open(3);
        _dialogs.ExportResult = null;
        _vm.ExportPagesAsCommand.Execute(null);
        Pump(100);
        var options = _dialogs.LastExportOptions!;
        Assert.Equal("1-3", options.Ranges);
        Assert.Equal("doc", options.BaseName);
        Assert.Equal(_tmp.Path, options.Folder);

        var dialog = new ExportDialog(options);
        dialog.Window.Show();
        Pump(50);
        var preview = dialog.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ExportPreview");
        Assert.Contains("doc_Seite001.png", preview.Text);
        Assert.Contains("1240 × 1754", preview.Text);

        dialog.Window.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "FormatText").IsChecked = true;
        Pump(20);
        Assert.Contains("doc.txt", preview.Text);
        Assert.Equal(new ExportRequest(ExportFormat.Text, 150, "1-3", _tmp.Path, "doc"), dialog.BuildRequest());

        dialog.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "RangesBox").Text = "7";
        Pump(20);
        Assert.False(dialog.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ExportButton").IsEnabled);
        dialog.Window.Close();
    }
}
