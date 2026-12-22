using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Dialog-Attrappe: liefert vorbereitete Antworten und protokolliert Aufrufe.</summary>
internal sealed class FakeDialogs : IDialogService
{
    public Queue<IReadOnlyList<string>> OpenFiles { get; } = new();
    public Queue<string?> SavePaths { get; } = new();
    public Queue<string?> Passwords { get; } = new();
    public bool ConfirmResult { get; set; } = true;
    public SplitRequest? SplitResult { get; set; }
    public SplitDialogOptions? LastSplitOptions { get; private set; }
    public List<string> Errors { get; } = [];
    public List<string> Confirms { get; } = [];

    public Task<IReadOnlyList<string>> PickOpenFilesAsync(string title, bool allowMultiple) =>
        Task.FromResult(OpenFiles.TryDequeue(out var f) ? f : (IReadOnlyList<string>)[]);
    public Task<string?> PickSaveFileAsync(string suggestedName, string title = "Speichern unter") =>
        Task.FromResult(SavePaths.TryDequeue(out var p) ? p : null);
    public Task ShowErrorAsync(string title, string message) { Errors.Add($"{title}: {message}"); return Task.CompletedTask; }
    public Task<bool> ConfirmAsync(string title, string message, string confirmText) { Confirms.Add(message); return Task.FromResult(ConfirmResult); }
    public List<SignatureReport> SignaturesShown { get; } = [];
    public Queue<Func<SignatureReport, SignatureAction?>> SignatureActions { get; } = new();
    public Task<SignatureAction?> ShowSignaturesAsync(SignatureReport report)
    {
        SignaturesShown.Add(report);
        return Task.FromResult(SignatureActions.TryDequeue(out var a) ? a(report) : null);
    }
    public FlattenScope? FlattenChoice { get; set; } = FlattenScope.All;
    public FlattenDialogOptions? LastFlattenOptions { get; private set; }
    public Task<FlattenScope?> AskFlattenAsync(FlattenDialogOptions options) { LastFlattenOptions = options; return Task.FromResult(FlattenChoice); }
    public CompressionPreset? CompressionChoice { get; set; } = CompressionPreset.All[CompressionPreset.Default];
    public int CompressionAsked { get; private set; }
    public Task<CompressionPreset?> AskCompressionAsync(string fileName) { CompressionAsked++; return Task.FromResult(CompressionChoice); }
    public SaveChoice SaveAnswer { get; set; } = SaveChoice.Discard;
    public List<string> SaveQuestions { get; } = [];
    /// <summary>Antworten der Reihe nach; ist die Schlange leer, gilt <see cref="SaveAnswer"/>.</summary>
    public Queue<SaveChoice> SaveAnswers { get; } = new();
    public Task<SaveChoice> AskSaveChangesAsync(string fileName)
    {
        SaveQuestions.Add(fileName);
        return Task.FromResult(SaveAnswers.TryDequeue(out var a) ? a : SaveAnswer);
    }
    public Task<string?> AskPasswordAsync(string fileName, bool wasWrong) => Task.FromResult(Passwords.TryDequeue(out var p) ? p : null);
    public Task<SplitRequest?> ShowSplitDialogAsync(SplitDialogOptions options) { LastSplitOptions = options; return Task.FromResult(SplitResult); }
    public Queue<string?> Texts { get; } = new();
    public Task<string?> AskTextAsync(string title, string message, string initial, string acceptText) =>
        Task.FromResult(Texts.TryDequeue(out var t) ? t : null);
    public Queue<string?> ImagePaths { get; } = new();
    public Task<string?> PickImageFileAsync() => Task.FromResult(ImagePaths.TryDequeue(out var p) ? p : null);
    public Queue<string?> PickedColors { get; } = new();
    public List<string> ColorRequests { get; } = [];
    public Task<string?> PickColorAsync(string initialHex) { ColorRequests.Add(initialHex); return Task.FromResult(PickedColors.TryDequeue(out var c) ? c : null); }
    public Queue<SavedSignature?> DrawnSignatures { get; } = new();
    public Task<SavedSignature?> DrawSignatureAsync() => Task.FromResult(DrawnSignatures.TryDequeue(out var s) ? s : null);
    public List<ComparisonResult> Comparisons { get; } = [];
    public Task ShowComparisonAsync(ComparisonSession comparison)
    {
        Comparisons.Add(comparison.Result);
        return Task.CompletedTask;
    }
    public List<int> Presentations { get; } = [];
    public int PresentationEndPage { get; set; } = -1;
    public Task<int> PresentAsync(DocumentSession<Bitmap> session, int startPage)
    {
        Presentations.Add(startPage);
        return Task.FromResult(PresentationEndPage < 0 ? startPage : PresentationEndPage);
    }
    public List<string> Clipboard { get; } = [];
    public Task SetClipboardTextAsync(string text) { Clipboard.Add(text); return Task.CompletedTask; }
    public List<SettingsViewModel> SettingsShown { get; } = [];
    /// <summary>Was „im Dialog“ passiert; die Aufgabe endet, wenn er schließt.</summary>
    public Func<SettingsViewModel, Task>? OnSettings { get; set; }
    public Task ShowSettingsAsync(SettingsViewModel settings)
    {
        SettingsShown.Add(settings);
        return OnSettings?.Invoke(settings) ?? Task.CompletedTask;
    }
    public List<(DocumentInfo Info, DocumentFacts Facts, bool CanEdit)> PropertiesShown { get; } = [];
    public Func<DocumentInfo, PropertiesChoice?> OnProperties { get; set; } = _ => null;
    public Task<PropertiesChoice?> ShowPropertiesAsync(DocumentInfo info, DocumentFacts facts, bool canEdit)
    {
        PropertiesShown.Add((info, facts, canEdit));
        return Task.FromResult(OnProperties(info));
    }
    public StampRequest? StampResult { get; set; }
    public StampDialogOptions? LastStampOptions { get; private set; }
    /// <summary>Welcher Dialog zuletzt kam und mit welchen Einstellungen vom letzten Mal.</summary>
    public (string Kind, object? Last)? LastStampDialog { get; private set; }
    public Task<StampRequest?> ShowWatermarkDialogAsync(StampDialogOptions options, WatermarkSettings? last)
    { LastStampOptions = options; LastStampDialog = ("watermark", last); return Task.FromResult(StampResult); }
    public Task<StampRequest?> ShowHeaderFooterDialogAsync(StampDialogOptions options, HeaderFooterSettings? last)
    { LastStampOptions = options; LastStampDialog = ("header", last); return Task.FromResult(StampResult); }
    public HeadingRequest? HeadingResult { get; set; }
    public HeadingDialogOptions? LastHeadingOptions { get; private set; }
    public Task<HeadingRequest?> ShowHeadingDialogAsync(HeadingDialogOptions options) { LastHeadingOptions = options; return Task.FromResult(HeadingResult); }
    public NUpRequest? NUpResult { get; set; }
    public NUpDialogOptions? LastNUpOptions { get; private set; }
    public Task<NUpRequest?> ShowNUpDialogAsync(NUpDialogOptions options) { LastNUpOptions = options; return Task.FromResult(NUpResult); }
    public HiddenData? SanitizeResult { get; set; }
    public HiddenDataReport? LastSanitizeReport { get; private set; }
    public Task<HiddenData?> ShowSanitizeDialogAsync(HiddenDataReport report) { LastSanitizeReport = report; return Task.FromResult(SanitizeResult); }
    public TocSettings? TocResult { get; set; }
    public TocDialogOptions? LastTocOptions { get; private set; }
    public Task<TocSettings?> ShowTocDialogAsync(TocDialogOptions options) { LastTocOptions = options; return Task.FromResult(TocResult); }
    public Queue<IReadOnlyList<string>> AnyFiles { get; } = new();
    public Task<IReadOnlyList<string>> PickAnyFilesAsync(string title) =>
        Task.FromResult(AnyFiles.TryDequeue(out var f) ? f : (IReadOnlyList<string>)[]);
    public Queue<string?> AnySavePaths { get; } = new();
    public string? LastAnySaveName { get; private set; }
    public Task<string?> PickSaveAnyFileAsync(string suggestedName, string title)
    {
        LastAnySaveName = suggestedName;
        return Task.FromResult(AnySavePaths.TryDequeue(out var p) ? p : null);
    }
    public string? CommentSummaryPath { get; set; }
    public string? LastCommentSummaryName { get; private set; }
    public Task<string?> PickCommentSummaryFileAsync(string suggestedName) { LastCommentSummaryName = suggestedName; return Task.FromResult(CommentSummaryPath); }
    public Queue<IReadOnlyList<PageLabelRange>?> PageLabelResults { get; } = new();
    public PageLabelsDialogOptions? LastPageLabelOptions { get; private set; }
    public Task<IReadOnlyList<PageLabelRange>?> ShowPageLabelsDialogAsync(PageLabelsDialogOptions options)
    {
        LastPageLabelOptions = options;
        return Task.FromResult(PageLabelResults.TryDequeue(out var r) ? r : null);
    }
    public Queue<Func<MergeTabsDialogOptions, MergeTabsRequest?>> MergeTabsResults { get; } = new();
    public MergeTabsDialogOptions? LastMergeTabsOptions { get; private set; }
    public Task<MergeTabsRequest?> ShowMergeTabsDialogAsync(MergeTabsDialogOptions options)
    {
        LastMergeTabsOptions = options;
        return Task.FromResult(MergeTabsResults.TryDequeue(out var f) ? f(options) : null);
    }
    public Queue<Func<BatchDialogOptions, BatchRequest?>> BatchResults { get; } = new();
    public BatchDialogOptions? LastBatchOptions { get; private set; }
    public Task<BatchRequest?> ShowBatchDialogAsync(BatchDialogOptions options)
    {
        LastBatchOptions = options;
        return Task.FromResult(BatchResults.TryDequeue(out var f) ? f(options) : null);
    }
    public Queue<Func<FormFieldDialogOptions, FormFieldRequest?>> FormFieldResults { get; } = new();
    public FormFieldDialogOptions? LastFormFieldOptions { get; private set; }
    public Task<FormFieldRequest?> ShowFormFieldDialogAsync(FormFieldDialogOptions options)
    {
        LastFormFieldOptions = options;
        return Task.FromResult(FormFieldResults.TryDequeue(out var f) ? f(options) : null);
    }
    public Queue<LinkRequest?> LinkResults { get; } = new();
    public LinkDialogOptions? LastLinkOptions { get; private set; }
    public Task<LinkRequest?> ShowLinkDialogAsync(LinkDialogOptions options) { LastLinkOptions = options; return Task.FromResult(LinkResults.Count > 0 ? LinkResults.Dequeue() : null); }
    public ProtectRequest? ProtectResult { get; set; }
    public ProtectDialogOptions? LastProtectOptions { get; private set; }
    public Task<ProtectRequest?> ShowProtectDialogAsync(ProtectDialogOptions options) { LastProtectOptions = options; return Task.FromResult(ProtectResult); }
    public Queue<string?> OwnerPasswords { get; } = new();
    public int OwnerPasswordAsks { get; private set; }
    public Task<string?> AskOwnerPasswordAsync(string fileName, bool wasWrong) { OwnerPasswordAsks++; return Task.FromResult(OwnerPasswords.Count > 0 ? OwnerPasswords.Dequeue() : null); }
    public CropRequest? CropResult { get; set; }
    public CropDialogOptions? LastCropOptions { get; private set; }
    public Task<CropRequest?> ShowCropDialogAsync(CropDialogOptions options) { LastCropOptions = options; return Task.FromResult(CropResult); }
    public ExportRequest? ExportResult { get; set; }
    public ExportDialogOptions? LastExportOptions { get; private set; }
    public Task<ExportRequest?> ShowExportDialogAsync(ExportDialogOptions options) { LastExportOptions = options; return Task.FromResult(ExportResult); }
    public List<AboutViewModel> AboutShown { get; } = [];
    public Task ShowAboutAsync(AboutViewModel about)
    {
        AboutShown.Add(about);
        return Task.CompletedTask;
    }
}

public sealed class MergeSplitUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public MergeSplitUiTests()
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

    private static void Run(Task task, int timeoutMs = 15_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        }
        task.GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
    }

    private static T Run<T>(Task<T> task) { Run((Task)task); return task.Result; }

    private static int[] PageOrder(string path, string? pw = null)
    {
        using var doc = new PdfiumEngine().Open(path, pw).Document;
        return Enumerable.Range(0, doc.PageCount)
            .Select(i => Enumerable.Range(1, 50).First(n => doc.Search(i, $"Seite {n} Inhalt").Count > 0))
            .ToArray();
    }

    [AvaloniaFact]
    public void Opening_several_files_merges_into_untitled_document()
    {
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 2);
        var b = TestPdf.Create(_tmp.File("b.pdf"), pages: 3);
        _dialogs.OpenFiles.Enqueue([a, b]);
        Run(_vm.OpenCommand.ExecuteAsync(null));

        Assert.Equal(5, _vm.PageCount);
        Assert.Equal(5, _vm.Thumbnails.Count);
        Assert.Equal(MainViewModel.MergedName, _vm.FileName);
        Assert.True(_vm.IsDirty);
        Assert.False(_vm.CanUndo); // neues Dokument beginnt mit leerem Verlauf

        // Strg+S fragt bei unbenannten Dokumenten nach dem Ziel
        var target = _tmp.File("zusammen.pdf");
        _dialogs.SavePaths.Enqueue(target);
        Run(_vm.SaveCommand.ExecuteAsync(null));
        Assert.False(_vm.IsDirty);
        Assert.Equal("zusammen.pdf", _vm.FileName);
        Assert.Equal([1, 2, 1, 2, 3], PageOrder(target));
        Assert.Equal([1, 2], PageOrder(a)); // Quellen unverändert
    }

    [AvaloniaFact]
    public void Inserts_protected_file_after_password_and_undoes()
    {
        var a = TestPdf.Create(_tmp.File("a.pdf"), pages: 3);
        var secret = TestPdf.Create(_tmp.File("geheim.pdf"), pages: 2, password: "pw");
        Run(_vm.OpenFileAsync(a));
        _vm.GoToPage(0);

        _dialogs.Passwords.Enqueue("falsch");
        _dialogs.Passwords.Enqueue("pw");
        Assert.Equal(1, Run(_vm.InsertFilesAsync([secret], at: 1)));
        Assert.Equal(5, _vm.PageCount);
        Assert.True(_vm.CanUndo);
        Assert.Contains("eingefügt", _vm.StatusText);

        Run(_vm.UndoCommand.ExecuteAsync(null));
        Assert.Equal(3, _vm.PageCount);
        Assert.False(_vm.IsDirty);
    }

    [AvaloniaFact]
    public void Cancelled_password_and_broken_files_are_reported_not_inserted()
    {
        Run(_vm.OpenFileAsync(TestPdf.Create(_tmp.File("a.pdf"), pages: 2)));
        var secret = TestPdf.Create(_tmp.File("geheim.pdf"), pages: 2, password: "pw");
        var broken = _tmp.File("kaputt.pdf");
        File.WriteAllText(broken, "kein pdf");

        Assert.Equal(0, Run(_vm.InsertFilesAsync([secret, broken], at: 2)));
        Assert.Equal(2, _vm.PageCount);
        Assert.Contains(_dialogs.Errors, e => e.Contains("kaputt.pdf"));
    }

    [AvaloniaFact]
    public void Split_dialog_result_is_exported_and_overwrite_is_confirmed()
    {
        Run(_vm.OpenFileAsync(TestPdf.Create(_tmp.File("bericht.pdf"), pages: 5)));
        var outDir = Directory.CreateDirectory(_tmp.File("out")).FullName;
        File.WriteAllText(Path.Combine(outDir, "bericht_Teil01.pdf"), "alt");

        _dialogs.SplitResult = new SplitRequest(SplitMode.EveryN, "", 2, outDir, "bericht");
        _dialogs.ConfirmResult = false;
        Run(_vm.ExtractPagesCommand.ExecuteAsync(null));
        Assert.Single(_dialogs.Confirms);
        Assert.Equal("alt", File.ReadAllText(Path.Combine(outDir, "bericht_Teil01.pdf")));
        Assert.Equal(SplitMode.Extract, _dialogs.LastSplitOptions!.Mode);
        Assert.Equal("1", _dialogs.LastSplitOptions.Ranges);

        _dialogs.ConfirmResult = true;
        Run(_vm.ExtractPagesCommand.ExecuteAsync(null));
        Assert.Equal([1, 2], PageOrder(Path.Combine(outDir, "bericht_Teil01.pdf")));
        Assert.Equal([3, 4], PageOrder(Path.Combine(outDir, "bericht_Teil02.pdf")));
        Assert.Equal([5], PageOrder(Path.Combine(outDir, "bericht_Teil03.pdf")));
        Assert.False(_vm.IsDirty);
    }

    [AvaloniaFact]
    public void Extract_asks_for_target_and_rejects_bad_ranges()
    {
        Run(_vm.OpenFileAsync(TestPdf.Create(_tmp.File("a.pdf"), pages: 4)));
        var target = _tmp.File("auszug.pdf");

        Assert.False(Run(_vm.ExportAsync(new SplitRequest(SplitMode.Extract, "9", 1, "", "a"))));
        Assert.Contains(_dialogs.Errors, e => e.Contains("Seite 9 gibt es nicht"));

        _dialogs.SavePaths.Enqueue(target);
        Assert.True(Run(_vm.ExportAsync(new SplitRequest(SplitMode.Extract, "4, 2", 1, "", "a"))));
        Assert.Equal([4, 2], PageOrder(target));
    }

    [AvaloniaFact]
    public void Split_dialog_renders_preview()
    {
        var dir = Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR");
        var dialog = new SplitDialog(new SplitDialogOptions(12, "1-3, 5", SplitMode.Ranges, _tmp.File(""), "Bericht"));
        var window = (Window)typeof(SplitDialog).GetField("_window", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(dialog)!;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var preview = window.GetVisualDescendantsText();
        Assert.Contains(preview, t => t.StartsWith("Ergibt 2 Dateien"));
        Assert.Contains(preview, t => t.Contains("Bericht_Teil02.pdf  ·  Seite 5"));
        if (!string.IsNullOrEmpty(dir)) window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "06-teilen.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        window.Close();
    }
}

internal static class VisualTextExtensions
{
    public static List<string> GetVisualDescendantsText(this Window window) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
}
