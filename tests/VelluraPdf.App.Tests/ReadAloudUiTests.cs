using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Controls;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Vorlesen (Headless): Seiten ab der aktuellen, Auswahl, Stopp, fehlende Sprachausgabe.</summary>
public sealed class ReadAloudUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;

    public ReadAloudUiTests()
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
        Pump(200);
        return vm;
    }

    /// <summary>Merkt sich die Texte; mit <see cref="Gate"/> hält das „Sprechen“ an, bis der Test es freigibt.</summary>
    private sealed class FakeSpeech : ISpeechOutput
    {
        public List<string> Spoken { get; } = [];
        public TaskCompletionSource? Gate { get; set; }
        public string Name => "Teststimme";
        public async Task SpeakAsync(string text, CancellationToken cancel)
        {
            Spoken.Add(text);
            if (Gate is { } gate) await gate.Task.WaitAsync(cancel);
        }
    }

    [AvaloniaFact]
    public void Reads_from_current_page_and_skips_empty_pages()
    {
        var vm = Open(TestPdf.CreateWithContent(_tmp.File("a.pdf"),
            "BT /F1 12 Tf 72 700 Td (Erste Seite) Tj ET", "", "BT /F1 12 Tf 72 700 Td (Dritte lan-) Tj 0 -14 Td (ge Seite) Tj ET"));
        var speech = new FakeSpeech();
        Run(vm.ReadAloudAsync(speech));
        Assert.Equal(["Erste Seite", "Dritte lange Seite"], speech.Spoken);
        Assert.Equal(2, vm.CurrentPage); // Ansicht blättert mit
        Assert.Equal(Strings.Read_Done, vm.StatusText);
        Assert.False(vm.IsReadingAloud);

        speech.Spoken.Clear();
        vm.GoToPage(1);
        Pump(200);
        Run(vm.ReadAloudAsync(speech));
        Assert.Equal(["Dritte lange Seite"], speech.Spoken);
    }

    [AvaloniaFact]
    public void Stops_and_reads_selection()
    {
        var vm = Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 3));
        var speech = new FakeSpeech { Gate = new TaskCompletionSource() };
        var reading = vm.ReadAloudAsync(speech);
        Pump(200);
        Assert.True(vm.IsReadingAloud);
        Assert.Single(speech.Spoken);
        Assert.True(vm.ReadAloudCommand.CanExecute(null));
        Run(vm.ReadAloudCommand.ExecuteAsync(null)); // zweites Mal = anhalten
        Run(reading);
        Assert.False(vm.IsReadingAloud);
        Assert.Equal(Strings.Read_Stopped, vm.StatusText);
        Assert.Single(speech.Spoken);

        speech.Gate = null;
        speech.Spoken.Clear();
        vm.SelectText(0, new TextSpan([new PdfRect(0, 0, 10, 10)], "nur\ndas hier"));
        Run(vm.ReadAloudAsync(speech));
        Assert.Equal(["nur das hier"], speech.Spoken);
    }

    [AvaloniaFact]
    public void Title_bar_button_shows_stop_while_reading()
    {
        var vm = Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 2));
        var button = _window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ReadAloudButton");
        Assert.Same(vm.ReadAloudCommand, button.Command);
        Assert.False(button.Classes.Contains("active"));

        var speech = new FakeSpeech { Gate = new TaskCompletionSource() };
        var reading = vm.ReadAloudAsync(speech);
        Pump(200);
        Assert.True(button.Classes.Contains("active"));          // hervorgehoben, Stopp-Symbol
        var icons = button.GetLogicalDescendants().OfType<Material.Icons.Avalonia.MaterialIcon>().ToList();   // Knopf ohne Sprachausgabe unsichtbar
        Assert.Equal(Material.Icons.MaterialIconKind.StopCircleOutline, Assert.Single(icons, i => i.IsVisible).Kind);

        Run(vm.ReadAloudCommand.ExecuteAsync(null));               // Klick auf den Knopf = anhalten
        Run(reading);
        Pump(100);
        Assert.False(button.Classes.Contains("active"));
    }

    [AvaloniaFact]
    public void Button_and_menu_entry_appear_when_speech_is_registered_before_the_window()
    {
        // Wie beim Start der App: Sprachausgabe anmelden, dann erst das Fenster bauen
        var previous = MainViewModel.SpeechFactory;
        MainViewModel.SpeechFactory = () => new FakeSpeech();
        var tabs = new TabsViewModel(() => new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)));
        tabs.Add(new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)));
        var window = new MainWindow { Width = 1280, Height = 860, Tabs = tabs };
        try
        {
            window.Show();
            Pump(100);
            Assert.True(window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ReadAloudButton").IsVisible);
            var view = window.FindControl<MenuItem>("CategoryViewMenu")!;
            Assert.True(view.Items.OfType<MenuItem>().Single(m => Equals(m.Header, Strings.Tool_ReadAloud)).IsVisible);
        }
        finally
        {
            window.Close();
            tabs.DisposeAll();
            MainViewModel.SpeechFactory = previous;
        }
    }

    [AvaloniaFact]
    public void Started_by_command_the_same_button_and_shortcut_stop_it()
    {
        var vm = Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 3));
        var speech = new FakeSpeech { Gate = new TaskCompletionSource() };
        var previous = MainViewModel.SpeechFactory;
        MainViewModel.SpeechFactory = () => speech;
        try
        {
            // Wie in der App: Start über den Befehl (Knopf, Menü, Strg+Umschalt+Y)
            var reading = vm.ReadAloudCommand.ExecuteAsync(null);
            Pump(200);
            Assert.True(vm.IsReadingAloud);
            Assert.True(vm.ReadAloudCommand.CanExecute(null));      // Knopf und Kürzel bleiben bedienbar
            var button = _window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ReadAloudButton");
            Assert.True(button.IsEnabled && button.IsEffectivelyEnabled);

            Run(vm.ReadAloudCommand.ExecuteAsync(null));           // zweiter Klick = anhalten
            Run(reading);
            Assert.False(vm.IsReadingAloud);
            Assert.Equal(Strings.Read_Stopped, vm.StatusText);
            Assert.Single(speech.Spoken);
        }
        finally { MainViewModel.SpeechFactory = previous; }
    }

    [AvaloniaFact]
    public void No_text_and_no_speech_output()
    {
        var vm = Open(TestPdf.CreateWithContent(_tmp.File("leer.pdf"), ""));
        var speech = new FakeSpeech();
        Run(vm.ReadAloudAsync(speech));
        Assert.Empty(speech.Spoken);
        Assert.Equal(Strings.Read_NoText, vm.StatusText);

        var previous = MainViewModel.SpeechFactory;
        MainViewModel.SpeechFactory = () => null;
        try
        {
            Run(vm.ReadAloudCommand.ExecuteAsync(null));
            Assert.Contains("keine Sprachausgabe", _dialogs.Errors.Last());
        }
        finally { MainViewModel.SpeechFactory = previous; }
    }

    [AvaloniaFact]
    public void System_speech_is_found_on_windows_without_speaking()
    {
        if (!OperatingSystem.IsWindows()) return;
        var speech = SystemSpeech.TryCreate();
        if (speech is null) return; // Rechner ohne SAPI-Stimme
        Assert.False(string.IsNullOrWhiteSpace(speech.Name));
        // Nicht sprechen: Build-Rechner haben oft eine Stimme, aber kein Audiogerät.
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Run(speech.SpeakAsync("Hallo", cancel.Token)));
    }
}
