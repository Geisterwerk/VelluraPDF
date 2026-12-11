using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.App.Services;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.App.ViewModels;

/// <summary>Stapelverarbeitung: mehrere Dateien mit OCR, Wasserzeichen, Komprimieren und/oder Passwortschutz.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Läuft gerade eine Stapelverarbeitung (Knopf „Abbrechen“ in der Statusleiste)?</summary>
    [ObservableProperty] private bool _isBatchRunning;
    private CancellationTokenSource? _batchCancel;

    [RelayCommand]
    private void CancelBatch() => _batchCancel?.Cancel();

    /// <summary>Texterkennung, einmal je Quelle ermittelt; null = nicht verfügbar.</summary>
    private static ITextRecognizer? CurrentRecognizer()
    {
        if (TextRecognizerFactory is null) return null;
        if (_recognizer?.Factory != TextRecognizerFactory)
            _recognizer = TextRecognizerFactory() is { } created ? (TextRecognizerFactory, created) : null;
        return _recognizer?.Ocr;
    }

    [RelayCommand]
    private async Task BatchProcess()
    {
        if (Dialogs is null || IsBatchRunning) return;
        var files = Session.FilePath is { } fp && HasDocument ? new[] { fp } : [];
        var folder = files.Length > 0 ? Path.GetDirectoryName(files[0])! : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var request = await Dialogs.ShowBatchDialogAsync(new BatchDialogOptions(files, folder, CurrentRecognizer()?.LanguageName, _lastWatermark));
        if (request is null) return;
        await RunBatchAsync(request);
    }

    /// <summary>Stapel ausführen, Fortschritt in der Statusleiste, am Ende Zusammenfassung (öffentlich für Tests).</summary>
    public async Task<IReadOnlyList<BatchFileResult>?> RunBatchAsync(BatchRequest request)
    {
        if (Dialogs is null || IsBatchRunning) return null;
        var options = request.Options;
        if (options.Watermark is { } wm) _lastWatermark = wm;
        using var cancel = new CancellationTokenSource();
        _batchCancel = cancel;
        IsBatchRunning = true;
        IReadOnlyList<BatchFileResult> results;
        try
        {
            var progress = new Progress<BatchProgress>(p => StatusText = string.Format(Strings.Batch_Progress, p.Index + 1, p.Count, p.FileName));
            results = await new BatchProcessor(new PdfiumEngine(), ImageCodec, options.RecognizeText ? CurrentRecognizer() : null)
                .RunAsync(request.Files, options, progress, cancel.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = Strings.Batch_Canceled;
            return null;
        }
        catch (Exception e)
        {
            await Dialogs.ShowErrorAsync(Strings.Batch_Title, e.Message);
            return null;
        }
        finally
        {
            IsBatchRunning = false;
            _batchCancel = null;
        }

        int ok = results.Count(r => r.Succeeded);
        StatusText = string.Format(Strings.Batch_Status, ok, results.Count);
        var failures = string.Join("\n", results.Where(r => !r.Succeeded).Select(r => $"• {Path.GetFileName(r.Source)}: {r.Error}"));
        if (ok == 0)
        {
            await Dialogs.ShowErrorAsync(Strings.Batch_Title, Strings.Batch_FailedAll + "\n\n" + failures);
            return results;
        }
        var message = ok == results.Count
            ? results.Count == 1 ? string.Format(Strings.Batch_DoneOne, options.OutputFolder) : string.Format(Strings.Batch_DoneAll, ok, options.OutputFolder)
            : string.Format(Strings.Batch_DoneSome, ok, results.Count, options.OutputFolder) + "\n\n" + Strings.Batch_Failures + "\n" + failures;
        if (await Dialogs.ConfirmAsync(Strings.Batch_Title, message, Strings.Batch_OpenFolder))
            OpenFileExternally(options.OutputFolder);
        return results;
    }
}
