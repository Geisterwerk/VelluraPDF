using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Core;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Vorlesen mit der Sprachausgabe des Systems: markierten Text oder ab der aktuellen Seite bis zum Ende,
/// Seite für Seite (die Ansicht blättert mit). Strg+Umschalt+Y startet und stoppt.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Liefert die Sprachausgabe (App: <see cref="Services.SystemSpeech"/>); null = Funktion nicht vorhanden.</summary>
    public static Func<ISpeechOutput?>? SpeechFactory { get; set; }
    private static (Func<ISpeechOutput?> Factory, ISpeechOutput? Speech)? _speech;   // einmal ermittelt je Quelle

    private static ISpeechOutput? CurrentSpeech()
    {
        if (SpeechFactory is null) return null;
        if (_speech?.Factory != SpeechFactory) _speech = (SpeechFactory, SpeechFactory());
        return _speech?.Speech;
    }

    public bool CanReadAloud => SpeechFactory is not null;

    [ObservableProperty] private bool _isReadingAloud;
    private CancellationTokenSource? _readCancel;

    [RelayCommand]
    private void StopReading() => _readCancel?.Cancel();

    /// <summary>Starten bzw. – wenn schon vorgelesen wird – anhalten.</summary>
    /// <remarks>Darf während des Vorlesens erneut ausgelöst werden: Sonst wäre der Befehl gesperrt, solange er läuft,
    /// und weder der Knopf in der Titelleiste noch Strg+Umschalt+Y könnten anhalten.</remarks>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ReadAloud()
    {
        if (IsReadingAloud) { StopReading(); return; }
        if (!HasDocument || Dialogs is null) return;
        if (CurrentSpeech() is not { } speech)
        {
            await Dialogs.ShowErrorAsync(Strings.Read_Title, Strings.Read_Unavailable);
            return;
        }
        await ReadAloudAsync(speech);
    }

    /// <summary>Vorlesen (öffentlich für Tests): Auswahl, sonst ab der aktuellen Seite.</summary>
    public async Task ReadAloudAsync(ISpeechOutput speech)
    {
        if (!HasDocument || IsReadingAloud) return;
        using var cancel = new CancellationTokenSource();
        _readCancel = cancel;
        IsReadingAloud = true;
        int spoken = 0;
        try
        {
            if (SelectedText is { Span.IsEmpty: false } sel)
            {
                StatusText = Strings.Read_Selection;
                var text = ReadAloudText.Clean(sel.Span.Text);
                if (text.Length > 0) { await speech.SpeakAsync(text, cancel.Token); spoken++; }
            }
            else
            {
                var session = Session.Document;
                for (int page = Math.Max(0, CurrentPage); page < PageCount && Session.Document == session; page++)
                {
                    var text = ReadAloudText.Clean((await Session.GetPageTextAsync(page)).Text);
                    if (text.Length == 0) continue;
                    if (page != CurrentPage) GoToPage(page);
                    StatusText = string.Format(Strings.Read_Page, LabelOf(page));
                    await speech.SpeakAsync(text, cancel.Token);
                    spoken++;
                }
            }
            StatusText = spoken == 0 ? Strings.Read_NoText : Strings.Read_Done;
        }
        catch (OperationCanceledException)
        {
            StatusText = Strings.Read_Stopped;
        }
        catch (Exception e)
        {
            StatusText = Strings.Read_Stopped;
            if (Dialogs is not null) await Dialogs.ShowErrorAsync(Strings.Read_Title, e.Message);
        }
        finally
        {
            IsReadingAloud = false;
            _readCancel = null;
        }
    }
}
