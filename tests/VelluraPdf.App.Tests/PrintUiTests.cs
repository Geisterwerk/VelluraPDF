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
        using var copy = await request.CreateCopy();
        copy.SaveAs(OutputFile, Pages);
        return PrintOutcome.Printed;
    }
}

/// <summary>Drucksystem-Attrappe für den echten Druckdialog: schreibt den Auftrag in eine Datei.</summary>
internal sealed class FakeBackend : IPrinterBackend
{
    public PrinterList Printers { get; set; } = new(["Büro", "PDF"], "PDF");
    public List<(string Printer, bool Landscape)> PaperRequests { get; } = [];
    public bool? SettingsAnswer { get; set; }
    public PrintJob? Job { get; private set; }
    public string? OutputFile { get; set; }

    public bool HasPrinterSettings => true;
    public Task<PrinterList> GetPrintersAsync() => Task.FromResult(Printers);

    public Task<PaperMetrics> GetPaperAsync(string printer, bool landscape)
    {
        PaperRequests.Add((printer, landscape));
        return Task.FromResult(Cups.Metrics((595, 842), landscape));
    }

    public Task<bool?> ShowPrinterSettingsAsync(Avalonia.Controls.Window owner, string printer, bool landscape) => Task.FromResult(SettingsAnswer);

    public async Task<PrintOutcome> PrintAsync(PrintJob job, VelluraPdf.Engine.IPrintDocument copy, string title, IProgress<string> status)
    {
        Job = job;
        await Task.Run(() => copy.SaveAs(OutputFile!, job.Pages));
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

public sealed class PrintDialogTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeBackend _backend = new();
    private PrintDialog? _dialog;

    public PrintDialogTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = _dialogs;
        var service = new PrintDialogService(_window, _backend);
        service.DialogOpened += d => _dialog = d;
        _vm.Printing = service;
    }

    public void Dispose()
    {
        _dialog?.Window.Close();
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

    private void Open(string pdf)
    {
        _ = _vm.OpenFileAsync(pdf);
        WaitUntil(() => _vm.HasDocument);
    }

    private PrintDialog OpenDialog(string pdf)
    {
        Open(pdf);
        _window.KeyPress(Key.P, RawInputModifiers.Control, PhysicalKey.None, null);
        WaitUntil(() => _dialog is { PreviewRenders: > 0 });
        return _dialog!;
    }

    private static void Click(Avalonia.Controls.Button b) =>
        b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

    [AvaloniaFact]
    public void Dialog_previews_and_prints_the_chosen_pages()
    {
        var d = OpenDialog(TestPdf.Create(_tmp.File("a.pdf"), 6));
        Assert.Equal("PDF", d.Printer.SelectedItem);
        Assert.Equal("6 Blätter Papier", d.Summary.Text);
        Assert.Equal("Seite 1 von 6", d.PreviewLabel.Text);
        Assert.NotNull(d.Preview.Source);
        Assert.False(d.PreviousPage.IsEnabled);
        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is { Length: > 0 } dir)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            d.Window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "11-druckdialog.png"));
        }

        d.PageRange.IsChecked = true;
        d.RangeText.Text = "2-3, 5";
        WaitUntil(() => d.PreviewLabel.Text == "Seite 2  ·  1 von 3");
        Assert.Equal("3 Blätter Papier", d.Summary.Text);
        int renders = d.PreviewRenders;
        Click(d.NextPage);
        WaitUntil(() => d.PreviewRenders > renders);
        Assert.Equal("Seite 3  ·  2 von 3", d.PreviewLabel.Text);

        d.Copies.Value = 2;
        Assert.Equal("6 Blätter Papier", d.Summary.Text);
        Assert.True(d.Collate.IsEnabled);
        d.Landscape.IsChecked = true;
        WaitUntil(() => _backend.PaperRequests.Contains(("PDF", true)) && d.PrintButton.IsEnabled);

        _backend.OutputFile = _tmp.File("druck.pdf");
        Click(d.PrintButton);
        WaitUntil(() => _vm.StatusText == "Druckauftrag gesendet");
        Assert.Equal([1, 2, 4], _backend.Job!.Pages);
        Assert.Equal(2, _backend.Job.Copies);
        Assert.True(_backend.Job.Landscape);
        Assert.True(_backend.Job.Collate);
        using var printed = new PdfiumEngine().Open(_backend.OutputFile).Document;
        Assert.Equal(3, printed.PageCount);
    }

    [AvaloniaFact]
    public void Invalid_pages_block_printing_and_cancel_prints_nothing()
    {
        var d = OpenDialog(TestPdf.Create(_tmp.File("a.pdf"), 3));
        d.PageRange.IsChecked = true;
        d.RangeText.Text = "9";
        Assert.True(d.Hint.IsVisible);
        Assert.False(d.PrintButton.IsEnabled);
        Assert.Equal("Keine Seiten ausgewählt", d.PreviewLabel.Text);

        d.CurrentPage.IsChecked = true;
        Assert.True(d.PrintButton.IsEnabled);
        Assert.Equal("1 Blatt Papier", d.Summary.Text);
        Click(d.CancelButton);
        WaitUntil(() => _vm.StatusText == "Drucken abgebrochen");
        Assert.Null(_backend.Job);
    }

    [AvaloniaFact]
    public void Printer_settings_can_switch_the_orientation()
    {
        var d = OpenDialog(TestPdf.Create(_tmp.File("a.pdf"), 2));
        Assert.True(d.Portrait.IsChecked);
        Assert.True(d.PrinterSettings.IsVisible);
        _backend.SettingsAnswer = true;
        Click(d.PrinterSettings);
        WaitUntil(() => d.Landscape.IsChecked == true && _backend.PaperRequests.Contains(("PDF", true)));
        d.Printer.SelectedItem = "Büro";
        WaitUntil(() => _backend.PaperRequests.Contains(("Büro", true)));
    }

    [AvaloniaFact]
    public void Missing_printers_are_reported_before_the_dialog()
    {
        _backend.Printers = new([], null);
        Open(TestPdf.Create(_tmp.File("a.pdf"), 1));
        _vm.PrintCommand.Execute(null);
        WaitUntil(() => _dialogs.Errors.Count == 1);
        Assert.Contains("kein Drucker", _dialogs.Errors[0]);
        Assert.Null(_dialog);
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
        var args = Cups.LpArguments("Büro Drucker", 2, true, false, "Mein Dokument.pdf", "/tmp/a b.pdf");
        Assert.Equal(["-d", "Büro Drucker", "-n", "2", "-o", "collate=true", "-o", "fit-to-page", "-t", "Mein Dokument.pdf", "--", "/tmp/a b.pdf"], args);
        Assert.DoesNotContain("collate=true", Cups.LpArguments("P", 1, true, false, "t", "f"));
        Assert.DoesNotContain("collate=true", Cups.LpArguments("P", 3, false, false, "t", "f"));
        Assert.Contains("landscape", Cups.LpArguments("P", 1, true, true, "t", "f"));
    }

    [Fact]
    public void Cups_paper_size_is_parsed()
    {
        Assert.Equal((595, 842), Cups.ParsePaperSize("PageSize/Media Size: Letter Legal *A4 A5\nDuplex/2-Sided: *None\n"));
        Assert.Equal((612, 792), Cups.ParsePaperSize("PageSize/Media Size: *Letter A4\n"));
        var (w, h) = Cups.ParsePaperSize("media/Media: *iso_a5_148x210mm na_letter_8.5x11in\n");
        Assert.InRange(w, 419, 420);
        Assert.InRange(h, 595, 596);
        Assert.Equal((612, 792), Cups.ParsePaperSize("media/Media: iso_a4_210x297mm *na_letter_8.5x11in\n"));
        Assert.Equal((595, 842), Cups.ParsePaperSize("")); // unbekannt: A4
        var m = Cups.Metrics((595, 842), landscape: true);
        Assert.True(m.PaperWidth > m.PaperHeight);
        Assert.Equal(m.PaperWidth - 2 * m.PrintableX, m.PrintableWidth);
    }

    [Fact]
    public void Copies_are_collated_or_grouped()
    {
        Assert.Equal([0, 1, 2, 0, 1, 2], WindowsPrinterBackend.Order(3, 2, collate: true));
        Assert.Equal([0, 0, 1, 1, 2, 2], WindowsPrinterBackend.Order(3, 2, collate: false));
        Assert.Equal([0, 1], WindowsPrinterBackend.Order(2, 1, collate: false));
    }
}
