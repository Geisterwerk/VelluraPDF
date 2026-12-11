using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using VelluraPdf.Core;

namespace VelluraPdf.App.Services;

/// <summary>
/// Sprachausgabe des Betriebssystems ohne zusätzliches Paket: Windows über SAPI (COM, Standardstimme aus den
/// Windows-Einstellungen), macOS mit <c>say</c>, Linux mit <c>spd-say</c> (Speech Dispatcher) oder <c>espeak-ng</c>.
/// </summary>
public static class SystemSpeech
{
    /// <summary>Sprachausgabe dieses Systems; null = keine gefunden.</summary>
    public static ISpeechOutput? TryCreate()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return SapiSpeech.TryCreate();
            if (OperatingSystem.IsMacOS()) return FindTool("say") is { } say ? new ProcessSpeech("say", say, _ => ["-f", "-"]) : null;
            if (FindTool("spd-say") is { } spd)
                return new ProcessSpeech("Speech Dispatcher", spd, text => ["-w", "-l", Language(), "-e"]);
            if (FindTool("espeak-ng") is { } espeak)
                return new ProcessSpeech("eSpeak NG", espeak, _ => ["-v", Language(), "--stdin"]);
        }
        catch (Exception) { /* keine Sprachausgabe */ }
        return null;
    }

    private static string Language() => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is { Length: 2 } l ? l : "de";

    private static string? FindTool(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, name)).FirstOrDefault(File.Exists);

    /// <summary>Externes Programm; der Text geht über die Standardeingabe (nie als Argument), Abbrechen beendet den Prozess.</summary>
    private sealed class ProcessSpeech(string name, string tool, Func<string, string[]> arguments) : ISpeechOutput
    {
        public string Name { get; } = name;

        public async Task SpeakAsync(string text, CancellationToken cancel)
        {
            var info = new ProcessStartInfo(tool) { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in arguments(text)) info.ArgumentList.Add(a);
            using var process = Process.Start(info) ?? throw new InvalidOperationException(tool);
            await process.StandardInput.WriteAsync(text);
            process.StandardInput.Close();
            try
            {
                await process.WaitForExitAsync(cancel);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                if (name == "Speech Dispatcher" && FindTool("spd-say") is { } spd)
                    try { Process.Start(spd, "-S")?.Dispose(); } catch (Exception) { } // bereits gepufferten Text verwerfen
                throw;
            }
        }
    }

    /// <summary>Windows: SAPI-Stimme (SpVoice) über IDispatch, je Ausgabe in einem eigenen Thread.</summary>
    [SupportedOSPlatform("windows")]
    private sealed class SapiSpeech(string name) : ISpeechOutput
    {
        private const int SpeakAsync_ = 1, PurgeBeforeSpeak = 2, IsNotXml = 16;
        private const int SPERR_NOT_FOUND = unchecked((int)0x8004503A);   // u. a.: kein Audioausgabegerät

        public string Name { get; } = name;

        public static SapiSpeech? TryCreate()
        {
            if (Type.GetTypeFromProgID("SAPI.SpVoice") is not { } type) return null;
            return RunSta(() =>
            {
                dynamic voice = Activator.CreateInstance(type)!;
                try
                {
                    if ((int)voice.GetVoices().Count == 0) return null;
                    string description = voice.Voice.GetDescription();
                    return new SapiSpeech(description);
                }
                finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(voice); }
            });
        }

        public Task SpeakAsync(string text, CancellationToken cancel) => Task.Factory.StartNew(() => RunSta<object?>(() =>
        {
            cancel.ThrowIfCancellationRequested();
            dynamic voice = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice")!)!;
            try
            {
                try { voice.Speak(text, SpeakAsync_ | IsNotXml); }
                catch (System.Runtime.InteropServices.COMException e) when (e.HResult == SPERR_NOT_FOUND)
                {
                    throw new InvalidOperationException(Strings.Read_NoAudio, e);
                }
                while (!(bool)voice.WaitUntilDone(100))
                {
                    if (!cancel.IsCancellationRequested) continue;
                    voice.Speak("", SpeakAsync_ | PurgeBeforeSpeak);   // sofort verstummen
                    break;
                }
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(voice); }
            cancel.ThrowIfCancellationRequested();
            return null;
        }), cancel, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        /// <summary>SAPI in einem eigenen STA-Thread (unabhängig vom Apartment des Aufrufers).</summary>
        private static T RunSta<T>(Func<T> work)
        {
            T result = default!;
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try { result = work(); }
                catch (Exception e) { error = e; }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error is OperationCanceledException) throw error;
            if (error is not null) throw new InvalidOperationException(error.Message, error);
            return result;
        }
    }
}
