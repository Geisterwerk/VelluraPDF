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
            FileTypeFilter = [PdfType, FilePickerFileTypes.All],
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

    private async Task<object?> Show(string title, string message, (string Text, bool Primary, object? Result)[] buttons, Control? extra = null)
    {
        var dialog = CreateDialogWindow(title, 440);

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
