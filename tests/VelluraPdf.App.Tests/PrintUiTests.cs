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
    public PrinterCapabilities Capabilities { get; set; } =
        new([new PaperInfo("9", "A4"), new PaperInfo("1", "Letter")], "9", Color: true, DefaultMonochrome: false, Duplex: true);
    public List<PrinterSettings> PaperRequests { get; } = [];
    public PrinterSettings? SettingsAnswer { get; set; }
    public PrintJob? Job { get; private set; }
    public string? OutputFile { get; set; }

    public bool HasPrinterSettings => true;
    public Task<PrinterList> GetPrintersAsync() => Task.FromResult(Printers);
    public Task<PrinterCapabilities> GetCapabilitiesAsync(string printer) => Task.FromResult(Capabilities);

    public Task<PaperMetrics> GetPaperAsync(PrinterSettings settings)
    {
        PaperRequests.Add(settings);
        return Task.FromResult(Cups.Metrics(settings.Paper == "1" ? (612, 792) : (595, 842), settings.Landscape));
    }

    public Task<PrinterSettings?> ShowPrinterSettingsAsync(Avalonia.Controls.Window owner, PrinterSettings settings) =>
        Task.FromResult(SettingsAnswer is null ? null : SettingsAnswer with { Printer = settings.Printer });

    public async Task<PrintOutcome> PrintAsync(PrintJob job, VelluraPdf.Engine.IPrintDocument copy, string title, IProgress<string> status)
    {
        Job = job;
        await Task.Run(() => copy.SaveAs(OutputFile!, job.Pages));
        return PrintOutcome.Printed;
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
        WaitUntil(() => _dialog is { PreviewRenders: > 0 } && _backend.PaperRequests.Count > 0);
        return _dialog!;
    }

    private static void Click(Avalonia.Controls.Button b) =>
        b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

    private void Snapshot(PrintDialog d, string name)
    {
        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is not { Length: > 0 } dir) return;
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        d.Window.CaptureRenderedFrame()?.Save(Path.Combine(dir, name));
    }

    [AvaloniaFact]
    public void Dialog_previews_and_prints_the_chosen_pages()
    {
        var d = OpenDialog(TestPdf.Create(_tmp.File("a.pdf"), 6));
        Assert.Equal("PDF", d.Printer.SelectedItem);
        Assert.Equal("A4", (d.Paper.SelectedItem as PaperInfo)?.Name);
        Assert.Equal("6 Blätter Papier", d.Summary.Text);
        Assert.Equal("Seite 1 von 6", d.PreviewLabel.Text);
        Assert.Single(d.PreviewImages);
        Assert.False(d.PreviousPage.IsEnabled);
        Snapshot(d, "11-druckdialog.png");

        d.PagesMode.SelectedIndex = 2;
        d.RangeText.Text = "2-3, 5";
        WaitUntil(() => d.PreviewLabel.Text == "Seite 2  ·  1 von 3");
        Assert.Equal("3 Blätter Papier", d.Summary.Text);
        int renders = d.PreviewRenders;
        Click(d.NextPage);
        WaitUntil(() => d.PreviewRenders > renders);
        Assert.Equal("Seite 3  ·  2 von 3", d.PreviewLabel.Text);

        d.Copies.Value = 2;
        Assert.Equal("6 Blätter Papier", d.Summary.Text);
        Assert.True(d.Collate.IsVisible);
        d.Orientation.SelectedIndex = 1;
        WaitUntil(() => _backend.PaperRequests.Any(s => s.Landscape) && d.PrintButton.IsEnabled);

        _backend.OutputFile = _tmp.File("druck.pdf");
        Click(d.PrintButton);
        WaitUntil(() => _vm.StatusText == "Druckauftrag gesendet");
        var job = _backend.Job!;
        Assert.Equal([1, 2, 4], job.Pages);
        Assert.Equal(2, job.Copies);
        Assert.True(job.Collate);
        Assert.True(job.Settings.Landscape);
        Assert.Equal("9", job.Settings.Paper);
        Assert.False(job.Settings.Monochrome);
        Assert.Equal(new SheetLayout(), job.Layout);
        using var printed = new PdfiumEngine().Open(_backend.OutputFile).Document;
        Assert.Equal(3, printed.PageCount);
    }

    [AvaloniaFact]
    public void More_settings_change_layout_paper_color_and_duplex()
    {
        var d = OpenDialog(TestPdf.Create(_tmp.File("a.pdf"), 5));
        if (!d.Paper.IsEffectivelyVisible) Click(d.MoreSettings);
        Assert.True(d.Paper.IsEffectivelyVisible);

        d.PagesPerSheet.SelectedItem = 4;
        WaitUntil(() => d.PreviewImages.Count == 4);
        Assert.Equal("Blatt 1 von 2", d.PreviewLabel.Text);
        Assert.Equal("2 Blätter Papier", d.Summary.Text);
        Assert.False(d.Scaling.IsEnabled);
        Snapshot(d, "12-druckdialog-4-seiten.png");
        Click(d.NextPage);
        WaitUntil(() => d.PreviewImages.Count == 1);

        d.Duplex.SelectedIndex = 1;
        Assert.Equal("1 Blatt Papier", d.Summary.Text);
        d.Copies.Value = 3;
        Assert.False(d.Collate.IsEnabled); // beidseitig wird immer sortiert
        d.ColorMode.SelectedIndex = 1;
        d.Paper.SelectedIndex = 1;
        WaitUntil(() => _backend.PaperRequests.Any(s => s.Paper == "1") && d.PrintButton.IsEnabled);

        _backend.OutputFile = _tmp.File("druck.pdf");
        Click(d.PrintButton);
        WaitUntil(() => _backend.Job is not null);
        var job = _backend.Job!;
        Assert.Equal(new PrinterSettings("PDF", false, "1", true, DuplexMode.LongEdge), job.Settings);
        Assert.Equal(4, job.Layout.PagesPerSheet);
        Assert.True(job.Collate);
        Assert.Equal(3, job.Copies);
    }

    [AvaloniaFact]
    public void Custom_scaling_and_grayscale_preview()
    {
        var d = OpenDialog(TestPdf.Create(_tmp.File("a.pdf"), 1));
        if (!d.Paper.IsEffectivelyVisible) Click(d.MoreSettings);
        double normal = d.PreviewImages[0].Width;
        d.Scaling.SelectedIndex = 2;
        d.ScalePercent.Value = 50;
        WaitUntil(() => d.PreviewImages.Count == 1 && d.PreviewImages[0].Width < normal * 0.6);
        d.ColorMode.SelectedIndex = 1;
        int renders = d.PreviewRenders;
        WaitUntil(() => d.PreviewRenders > renders);
        _backend.OutputFile = _tmp.File("druck.pdf");
        Click(d.PrintButton);
        WaitUntil(() => _backend.Job is not null);
        Assert.Equal(new SheetLayout(1, PrintScaling.Custom, 50), _backend.Job!.Layout);
        Assert.True(_backend.Job.Settings.Monochrome);
    }

    [AvaloniaFact]
    public void Printer_without_color_or_duplex_locks_those_options()
    {
        _backend.Capabilities = new([], null, Color: false, DefaultMonochrome: true, Duplex: false);
        var d = OpenDialog(TestPdf.Create(_tmp.File("a.pdf"), 2));
        Assert.Equal(1, d.ColorMode.SelectedIndex);
        Assert.False(d.ColorMode.IsEnabled);
        Assert.False(d.Duplex.IsEnabled);
        Assert.False(d.Paper.IsEnabled);
    }

    [AvaloniaFact]
    public void Invalid_pages_block_printing_and_cancel_prints_nothing()
    {
        var d = OpenDialog(TestPdf.Create(_tmp.File("a.pdf"), 3));
        d.PagesMode.SelectedIndex = 2;
        d.RangeText.Text = "9";
        Assert.True(d.Hint.IsVisible);
        Assert.False(d.PrintButton.IsEnabled);
        Assert.Equal("Keine Seiten ausgewählt", d.PreviewLabel.Text);

        d.PagesMode.SelectedIndex = 1;
        Assert.True(d.PrintButton.IsEnabled);
        Assert.Equal("1 Blatt Papier", d.Summary.Text);
        Click(d.CancelButton);
        WaitUntil(() => _vm.StatusText == "Drucken abgebrochen");
        Assert.Null(_backend.Job);
    }

    [AvaloniaFact]
    public void Printer_settings_dialog_results_are_applied()
    {
        var d = OpenDialog(TestPdf.Create(_tmp.File("a.pdf"), 2));
        Assert.Equal(0, d.Orientation.SelectedIndex);
        Assert.True(d.PrinterSettings.IsVisible);
        _backend.SettingsAnswer = new PrinterSettings("", true, "1", true, DuplexMode.ShortEdge);
        Click(d.PrinterSettings);
        WaitUntil(() => _backend.PaperRequests.Any(s => s.Landscape && s.Paper == "1"));
        Assert.Equal(1, d.Orientation.SelectedIndex);
        Assert.Equal(1, d.ColorMode.SelectedIndex);
        Assert.Equal(2, d.Duplex.SelectedIndex);
        d.Printer.SelectedItem = "Büro";
        WaitUntil(() => _backend.PaperRequests.Any(s => s.Printer == "Büro"));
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

/// <summary>Echter Windows-Druck mit „Microsoft Print to PDF“ in eine Datei (ohne Dialog); fehlt der Drucker, wird übersprungen.</summary>
public sealed class WindowsPrintToFileTests : IDisposable
{
    private const string PdfPrinter = "Microsoft Print to PDF";
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public async Task Prints_two_pages_per_sheet_in_grayscale_to_a_pdf_file()
    {
        if (!OperatingSystem.IsWindows()) return;
        var backend = new WindowsPrinterBackend();
        if (!(await backend.GetPrintersAsync()).Names.Contains(PdfPrinter)) return;

        var caps = await backend.GetCapabilitiesAsync(PdfPrinter);
        var a4 = caps.Papers.First(p => p.Name.StartsWith("A4"));
        var letter = caps.Papers.First(p => p.Name.StartsWith("Letter"));
        var mA4 = await backend.GetPaperAsync(new PrinterSettings(PdfPrinter, false, a4.Id));
        var mLetter = await backend.GetPaperAsync(new PrinterSettings(PdfPrinter, false, letter.Id));
        var mLandscape = await backend.GetPaperAsync(new PrinterSettings(PdfPrinter, true, a4.Id));
        Assert.True(mA4.PaperHeight > mLetter.PaperHeight); // A4 ist länger als Letter
        Assert.Equal(mA4.PaperWidth, mLandscape.PaperHeight);

        using var doc = new PdfiumEngine().Open(TestPdf.Create(_tmp.File("a.pdf"), 3)).Document;
        using var copy = doc.CreatePrintCopy([0, 1, 2]);
        var output = _tmp.File("gedruckt.pdf");
        backend.PrintToFile = output;
        var job = new PrintJob(new PrinterSettings(PdfPrinter, false, a4.Id, Monochrome: true), [0, 1, 2], 1, true, new SheetLayout(2));
        Assert.Equal(PrintOutcome.Printed, await backend.PrintAsync(job, copy, "Test", new Progress<string>()));

        // Der Spooler schreibt die Datei nach EndDoc fertig.
        var end = DateTime.UtcNow.AddSeconds(30);
        VelluraPdf.Engine.PdfOpenResult? result = null;
        while (result is null)
        {
            try { result = new PdfiumEngine().Open(output); }
            catch (Exception) when (DateTime.UtcNow < end) { await Task.Delay(200); }
        }
        using (var printed = result.Document)
        {
            Assert.Equal(2, printed.PageCount); // 3 Seiten, 2 pro Blatt
            var (w, h) = (result.Pages[0].Width, result.Pages[0].Height);
            Assert.InRange(w, 590, 600); // A4 hoch
            Assert.InRange(h, 838, 846);
            // Zwei Seiten untereinander auf dem Blatt (oben und unten bedruckt), alles in Graustufen.
            var img = printed.Render(0, 1);
            int top = 0, bottom = 0, colored = 0;
            for (int y = 0; y < img.Height; y++)
                for (int x = 0; x < img.Width; x++)
                {
                    int i = y * img.Stride + x * 4;
                    byte b = img.Pixels[i], g = img.Pixels[i + 1], r = img.Pixels[i + 2];
                    if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 24) colored++;
                    if (r < 160) { if (y < img.Height / 2) top++; else bottom++; }
                }
            Assert.True(top > 50 && bottom > 50, $"Seiten fehlen auf dem Blatt (oben {top}, unten {bottom})");
            Assert.Equal(0, colored);
        }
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
    public void Lp_arguments_keep_names_intact_and_carry_options()
    {
        var job = new PrintJob(new PrinterSettings("Büro Drucker", false), [0], 2, true, new SheetLayout());
        Assert.Equal(["-d", "Büro Drucker", "-n", "2", "-o", "collate=true", "-o", "sides=one-sided", "-o", "fit-to-page", "-t", "Mein Dokument.pdf", "--", "/tmp/a b.pdf"],
            Cups.LpArguments(job, "Mein Dokument.pdf", "/tmp/a b.pdf"));
        var full = Cups.LpArguments(new PrintJob(new PrinterSettings("P", true, "iso_a5_148x210mm", true, DuplexMode.ShortEdge), [0], 1, false, new SheetLayout(4)), "t", "f");
        foreach (var o in new[] { "landscape", "media=iso_a5_148x210mm", "print-color-mode=monochrome", "sides=two-sided-short-edge", "number-up=4" })
            Assert.Contains(o, full);
        Assert.DoesNotContain("collate=true", full);
        var scaled = Cups.LpArguments(new PrintJob(new PrinterSettings("P", false), [0], 1, true, new SheetLayout(1, PrintScaling.Custom, 80)), "t", "f");
        Assert.Contains("natural-scaling=80", scaled);
    }

    [Fact]
    public void Cups_options_are_parsed()
    {
        const string Options = "PageSize/Media Size: Letter Legal *A4 A5\nColorModel/Color Mode: *Gray RGB\nDuplex/2-Sided: *None DuplexNoTumble DuplexTumble\n";
        Assert.Equal((595, 842), Cups.ParsePaperSize(Options));
        var caps = Cups.ParseCapabilities(Options);
        Assert.Equal(["Letter", "Legal", "A4", "A5"], caps.Papers.Select(p => p.Id));
        Assert.Equal("A4", caps.DefaultPaper);
        Assert.True(caps.Color);
        Assert.True(caps.DefaultMonochrome);
        Assert.True(caps.Duplex);

        var ipp = Cups.ParseCapabilities("media/Media: *iso_a4_210x297mm na_letter_8.5x11in\nprint-color-mode/Color: *monochrome\n");
        Assert.Equal(["A4", "Letter"], ipp.Papers.Select(p => p.Name));
        Assert.False(ipp.Color);
        Assert.False(ipp.Duplex);
        Assert.Equal((612, 792), Cups.PaperSize("na_letter_8.5x11in"));
        var (w, h) = Cups.PaperSize("iso_a5_148x210mm");
        Assert.InRange(w, 419, 420);
        Assert.InRange(h, 595, 596);
        Assert.Equal((595, 842), Cups.ParsePaperSize("")); // unbekannt: A4

        var m = Cups.Metrics((595, 842), landscape: true);
        Assert.True(m.PaperWidth > m.PaperHeight);
        Assert.Equal(m.PaperWidth - 2 * m.PrintableX, m.PrintableWidth);
    }

    [Fact]
    public void Windows_settings_are_read_from_a_devmode()
    {
        var dm = new byte[220];
        BitConverter.TryWriteBytes(dm.AsSpan(72), 0x1u | 0x2u | 0x800u | 0x1000u);
        BitConverter.TryWriteBytes(dm.AsSpan(76), (short)2);  // Querformat
        BitConverter.TryWriteBytes(dm.AsSpan(78), (short)9);  // A4
        BitConverter.TryWriteBytes(dm.AsSpan(92), (short)1);  // schwarz-weiß
        BitConverter.TryWriteBytes(dm.AsSpan(94), (short)3);  // kurze Kante
        Assert.Equal(new PrinterSettings("P", true, "9", true, DuplexMode.ShortEdge), WindowsPrinterBackend.ReadSettings("P", dm));
    }

    [Fact]
    public async Task A_hanging_print_system_is_stopped_after_the_time_limit()
    {
        // Ein Programm, das lange läuft und nichts ausgibt – Stellvertreter für einen hängenden CUPS-Dienst
        var (program, args) = OperatingSystem.IsWindows() ? ("ping", new[] { "-n", "30", "127.0.0.1" }) : ("sleep", new[] { "30" });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var e = await Assert.ThrowsAsync<PrintException>(() => Cups.RunAsync(program, args, TimeSpan.FromMilliseconds(500)));
        Assert.Contains("antwortet nicht", e.Message);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"Abbruch dauerte {watch.Elapsed}");
    }

    [Fact]
    public void Print_copies_go_into_a_folder_only_the_user_can_read()
    {
        var dir = Cups.PrivateTempDirectory();
        try
        {
            Assert.True(dir.Exists);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, dir.UnixFileMode);
        }
        finally { dir.Delete(true); }
    }
}
