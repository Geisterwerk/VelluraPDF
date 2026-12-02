using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VelluraPdf.App.Services.Printing;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Druck-Attrappe: wählt vorgegebene Seiten und schreibt die Druckfassung in eine Datei.</summary>
internal sealed class FakePrinter : IPrintService
{
    public PrintRequest? Last { get; private set; }
    public IReadOnlyList<int> Pages { get; set; } = [];
    public string? OutputFile { get; set; }
    public string? Fail { get; set; }

    public async Task<PrintOutcome> PrintAsync(PrintRequest request)
    {
        Last = request;
        if (Fail is not null) throw new PrintException(Fail);
        if (OutputFile is null) return PrintOutcome.Cancelled;
        await request.WithPrintCopy(Pages, copy => copy.SaveAs(OutputFile));
        return PrintOutcome.Printed;
    }
}

public sealed class PrintUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();
    private readonly FakePrinter _printer = new();

    public PrintUiTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = _dialogs;
        _vm.Printing = _printer;
    }

    public void Dispose()
    {
        _window.Close();
        _session.Dispose();
        _tmp.Dispose();
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 10_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("Bedingung nicht erfüllt");
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(10);
        }
    }

    private void Open(string path)
    {
        _ = _vm.OpenFileAsync(path);
        WaitUntil(() => _vm.HasDocument);
    }

    [AvaloniaFact]
    public void Ctrl_P_prints_selected_pages_with_current_page_known()
    {
        Open(TestPdf.Create(_tmp.File("a.pdf"), 6));
        WaitUntil(() => _vm.Viewport is not null);
        _vm.Viewport!.GoToPage(3);
        _printer.Pages = [1, 4];
        _printer.OutputFile = _tmp.File("druck.pdf");
        _window.KeyPress(Key.P, RawInputModifiers.Control, PhysicalKey.None, null);
        WaitUntil(() => _vm.StatusText == "Druckauftrag gesendet");

        Assert.Equal(6, _printer.Last!.PageCount);
        Assert.Equal("a.pdf", _printer.Last.Title);
        Assert.Equal(3, _printer.Last.CurrentPage);
        using var printed = new PdfiumEngine().Open(_printer.OutputFile).Document;
        Assert.Equal(2, printed.PageCount);
        Assert.False(_vm.IsDirty);
    }

    [AvaloniaFact]
    public void Print_errors_are_shown_and_cancel_is_quiet()
    {
        Open(TestPdf.Create(_tmp.File("a.pdf"), 2));
        _vm.PrintCommand.Execute(null);
        WaitUntil(() => _vm.StatusText == "Drucken abgebrochen");
        Assert.Empty(_dialogs.Errors);

        _printer.Fail = "Es ist kein Drucker eingerichtet.";
        _vm.PrintCommand.Execute(null);
        WaitUntil(() => _dialogs.Errors.Count == 1);
        Assert.Contains("kein Drucker", _dialogs.Errors[0]);
    }

    [AvaloniaFact]
    public void Printing_commits_a_running_form_entry()
    {
        Open(TestPdf.CreateForm(_tmp.File("f.pdf")));
        var at = new VelluraPdf.Engine.PdfPoint(TestPdf.FormLayout.Name.X, TestPdf.FormLayout.Name.Y);
        _ = _vm.FormMouseAsync(0, VelluraPdf.Engine.FormMouseAction.Down, at, 0);
        _ = _vm.FormMouseAsync(0, VelluraPdf.Engine.FormMouseAction.Up, at, 0);
        _ = _vm.FormTextAsync("Druck");
        WaitUntil(() => _vm.FormFocused);
        _printer.Pages = [0];
        _printer.OutputFile = _tmp.File("druck.pdf");
        _vm.PrintCommand.Execute(null);
        WaitUntil(() => _vm.StatusText == "Druckauftrag gesendet");
        Assert.False(_vm.FormFocused);
        var fields = _session.GetFormFieldsAsync(0);
        WaitUntil(() => fields.IsCompleted);
        Assert.Equal("Druck", fields.Result!.Single(f => f.Name == "Name").Value);
        // Die Druckfassung ist eingebrannt: keine Formularfelder mehr.
        using var printed = new PdfiumEngine().Open(_printer.OutputFile).Document;
        Assert.Empty(printed.GetFormFields(0));
    }
}

public sealed class PrintHelperTests
{
    [Fact]
    public void Lpstat_output_is_parsed()
    {
        Assert.Equal(["Buero", "PDF"], Cups.ParseDestinations("Buero\nPDF\n\n"));
        Assert.Equal(["Buero", "PDF"], Cups.ParseDestinations("Buero accepting requests since Mon\nPDF accepting requests since Tue\n"));
        Assert.Equal("Buero", Cups.ParseDefault("system default destination: Buero\n"));
        Assert.Null(Cups.ParseDefault("no system default destination\n"));
        Assert.Null(Cups.ParseDefault(""));
    }

    [Fact]
    public void Lp_arguments_keep_names_intact()
    {
        var args = Cups.LpArguments("Büro Drucker", 2, "Mein Dokument.pdf", "/tmp/a b.pdf");
        Assert.Equal(["-d", "Büro Drucker", "-n", "2", "-o", "collate=true", "-o", "fit-to-page", "-t", "Mein Dokument.pdf", "--", "/tmp/a b.pdf"], args);
        Assert.DoesNotContain("collate=true", Cups.LpArguments("P", 1, "t", "f"));
    }

    [Fact]
    public void Copies_are_collated_or_grouped()
    {
        Assert.Equal([0, 1, 2, 0, 1, 2], WindowsPrintService.Order(3, 2, collate: true));
        Assert.Equal([0, 0, 1, 1, 2, 2], WindowsPrintService.Order(3, 2, collate: false));
        Assert.Equal([0, 1], WindowsPrintService.Order(2, 1, collate: false));
    }
}
