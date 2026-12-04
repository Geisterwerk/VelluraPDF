using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using VelluraPdf.Core;

namespace VelluraPdf.App.Services;

/// <summary>Schlanke, im Stil der App gehaltene Dialoge (Avalonia hat keine eingebaute MessageBox).</summary>
public sealed class DialogService(Window owner) : IDialogService
{
    private static readonly FilePickerFileType PdfType = new("PDF-Dokumente") { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] };
    private static readonly FilePickerFileType PdfOrImageType = new("PDF-Dokumente und Bilder") { Patterns = ["*.pdf", .. ImageLoader.Extensions] };

    public async Task<int> PresentAsync(DocumentSession<Avalonia.Media.Imaging.Bitmap> session, int startPage)
    {
        var window = new VelluraPdf.App.Views.PresentationWindow(session.Render, session.Pages, startPage);
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        // Die Präsentation ist nicht modal: Wird der Tab geschlossen oder ein anderes Dokument geöffnet, darf sie
        // nicht mit der entsorgten bzw. veralteten Sitzung weiterlaufen.
        void End() => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (!closed.Task.IsCompleted) window.Close(); });
        session.Closed += End;
        session.Opened += End;
        session.Disposed += End;
        try
        {
            window.Show(owner);
            await closed.Task;
        }
        finally
        {
            session.Closed -= End;
            session.Opened -= End;
            session.Disposed -= End;
        }
        owner.Activate();
        return window.Page;
    }

    public Task ShowComparisonAsync(ComparisonSession comparison) =>
        new VelluraPdf.App.Views.CompareWindow(comparison).ShowDialog(owner);

    public async Task SetClipboardTextAsync(string text)
    {
        if (owner.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }

    public async Task<IReadOnlyList<string>> PickOpenFilesAsync(string title, bool allowMultiple)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = allowMultiple,
            FileTypeFilter = title.Contains("Bild") ? [PdfOrImageType, PdfType, FilePickerFileTypes.All] : [PdfType, FilePickerFileTypes.All],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickSaveFileAsync(string suggestedName, string title = "Speichern unter")
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfType],
            ShowOverwritePrompt = true,
        });
        var path = file?.TryGetLocalPath();
        if (path != null && !path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) path += ".pdf";
        return path;
    }

    public async Task<string?> PickImageFileAsync()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Bild einfügen",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Bilder") { Patterns = ImageLoader.Extensions }, FilePickerFileTypes.All],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public Task<SplitRequest?> ShowSplitDialogAsync(SplitDialogOptions options) => new SplitDialog(options).ShowAsync(owner);

    public Task ShowSettingsAsync(VelluraPdf.App.ViewModels.SettingsViewModel settings) => new SettingsDialog(settings).Window.ShowDialog(owner);

    public Task ShowAboutAsync(VelluraPdf.App.ViewModels.AboutViewModel about) => new AboutDialog(about).Window.ShowDialog(owner);

    public async Task<CompressionPreset?> AskCompressionAsync(string fileName)
    {
        var choice = CompressionPreset.All[CompressionPreset.Default];
        var list = new StackPanel { Spacing = 6 };
        for (int i = 0; i < CompressionPreset.All.Length; i++)
        {
            var preset = CompressionPreset.All[i];
            var radio = new RadioButton
            {
                Name = "Preset" + i, GroupName = "Compression", IsChecked = i == CompressionPreset.Default,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = preset.Name, FontSize = 13.5, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = preset.Description, FontSize = 12.5, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
                    },
                },
            };
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true) choice = preset; };
            list.Children.Add(radio);
        }
        var r = await Show("PDF komprimieren",
            $"Bilder in „{fileName}“ werden auf die gewählte Auflösung verkleinert, Fotos als JPEG neu gespeichert und "
            + "Unbenutztes entfernt. Das Ergebnis wird eine neue Datei – das Original bleibt unverändert.",
            [("Weiter", true, (object?)"ok"), ("Abbrechen", false, null)], list, width: 480);
        return r is "ok" ? choice : null;
    }

    public async Task<string?> AskTextAsync(string title, string message, string initial, string acceptText)
    {
        var box = new TextBox
        {
            Text = initial, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, MaxHeight = 260,
            FontSize = 13.5, PlaceholderText = "Umschalt+Eingabe für eine neue Zeile",
        };
        object? result = null;
        // Eingabe bestätigt, Umschalt+Eingabe bricht die Zeile um.
        box.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && TopLevel.GetTopLevel(box) is Window w)
            {
                result = "ok";
                w.Close();
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var r = await Show(title, message, [(acceptText, true, (object?)"ok"), ("Abbrechen", false, null)], box);
        return (r ?? result) is "ok" ? box.Text ?? "" : null;
    }

    public async Task<string?> PickColorAsync(string initialHex)
    {
        var panel = new ColorPickerPanel(Color.TryParse(initialHex, out var c) ? c : Colors.Red);
        var r = await Show("Weitere Farben", "Farbe im Feld wählen, Helligkeit links einstellen oder als Hex-Wert eingeben, z. B. #FF8800.",
            [("Übernehmen", true, (object?)"ok"), ("Abbrechen", false, null)], panel);
        return r is "ok" ? ColorPickerPanel.ToHex(panel.Color) : null;
    }

    /// <summary>Kugelschreiber-Farben für die Unterschrift.</summary>
    public static readonly (string Name, string Hex)[] SignatureInks = [("Schwarz", "#1A1A1A"), ("Blau", "#1E3A8A")];

    public async Task<SavedSignature?> DrawSignatureAsync()
    {
        var pad = new VelluraPdf.App.Controls.SignaturePad { Name = "SignaturePad" };
        var ink = SignatureInks[0].Hex;
        var inkRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (name, hex) in SignatureInks)
        {
            var b = new Button { Content = name, Name = "Ink" + name };
            b.Classes.Add("seg");
            if (hex == ink) b.Classes.Add("active");
            b.Click += (_, _) =>
            {
                ink = hex;
                pad.Ink = Color.Parse(hex);
                foreach (var other in inkRow.Children.OfType<Button>()) other.Classes.Set("active", other == b);
            };
            inkRow.Children.Add(b);
        }
        var clear = new Button { Content = "Löschen", Name = "ClearSignature", HorizontalAlignment = HorizontalAlignment.Right, IsEnabled = false };
        clear.Classes.Add("seg");
        clear.Click += (_, _) => pad.Clear();
        pad.Changed += () => clear.IsEnabled = !pad.IsEmpty;
        var tools = new DockPanel();
        DockPanel.SetDock(clear, Dock.Right);
        tools.Children.Add(clear);
        tools.Children.Add(inkRow);
        var panel = new StackPanel { Spacing = 8, Children = { pad, tools } };

        var r = await Show("Unterschrift zeichnen",
            "Mit Maus, Stift oder Finger im Feld unterschreiben. Die Unterschrift wird nur auf diesem Rechner gespeichert.",
            [("Übernehmen", true, (object?)"ok"), ("Abbrechen", false, null)], panel, width: 520);
        return r is "ok" ? SavedSignature.FromStrokes(pad.Strokes, ink, VelluraPdf.App.Controls.SignaturePad.Thickness) : null;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText) =>
        await Show(title, message, [(confirmText, true, (object?)"ok"), ("Abbrechen", false, null)]) is "ok";

    public Task ShowErrorAsync(string title, string message) =>
        Show(title, message, [("OK", true, (object?)null)]);

    public async Task<SaveChoice> AskSaveChangesAsync(string fileName) =>
        (SaveChoice)(await Show("Änderungen speichern?",
            $"„{fileName}“ enthält ungespeicherte Änderungen.",
            [("Speichern", true, SaveChoice.Save), ("Nicht speichern", false, SaveChoice.Discard), ("Abbrechen", false, SaveChoice.Cancel)])
            ?? SaveChoice.Cancel);

    public async Task<string?> AskPasswordAsync(string fileName, bool wasWrong)
    {
        var box = new TextBox { PasswordChar = '•', PlaceholderText = "Passwort", RevealPassword = false, Classes = { "revealPasswordButton" } };
        var message = wasWrong ? "Das Passwort war falsch. Bitte erneut versuchen." : $"„{fileName}“ ist passwortgeschützt.";
        var result = await Show("Passwort erforderlich", message, [("Öffnen", true, (object?)"ok"), ("Abbrechen", false, null)], box);
        return result is "ok" ? box.Text ?? "" : null;
    }

    /// <summary>Gemeinsames Fenster-Gerüst aller Dialoge (randlos, Kartenhintergrund, mittig über dem Hauptfenster).</summary>
    internal static Window CreateDialogWindow(string title, double width)
    {
        var dialog = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ExtendClientAreaToDecorationsHint = true,
            ExtendClientAreaTitleBarHeightHint = -1,
            WindowDecorations = WindowDecorations.BorderOnly,
        };
        dialog.Bind(Window.BackgroundProperty, dialog.GetResourceObservable("CardBrush"));
        return dialog;
    }

    private async Task<object?> Show(string title, string message, (string Text, bool Primary, object? Result)[] buttons, Control? extra = null, double width = 440)
    {
        var dialog = CreateDialogWindow(title, width);

        object? result = null;
        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (text, primary, value) in buttons)
        {
            var b = new Button { Content = text, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8), HorizontalContentAlignment = HorizontalAlignment.Center };
            if (primary) { b.Classes.Add("accent"); b.IsDefault = true; }
            if (value is null || value is SaveChoice.Cancel) b.IsCancel = true;
            b.Click += (_, _) => { result = value; dialog.Close(); };
            buttonRow.Children.Add(b);
        }

        var body = new StackPanel { Margin = new Thickness(24, 22, 24, 20), Spacing = 12 };
        body.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold });
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13.5, LineHeight = 20 });
        if (extra != null) body.Children.Add(extra);
        buttonRow.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(buttonRow);
        dialog.Content = body;
        dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        if (extra != null) dialog.Opened += (_, _) => extra.Focus();

        await dialog.ShowDialog(owner);
        return result;
    }
}
