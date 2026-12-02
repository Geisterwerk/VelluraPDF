using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace VelluraPdf.App.Services;

/// <summary>Schlanke, im Stil der App gehaltene Dialoge (Avalonia hat keine eingebaute MessageBox).</summary>
public sealed class DialogService(Window owner) : IDialogService
{
    private static readonly FilePickerFileType PdfType = new("PDF-Dokumente") { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] };

    public async Task<string?> PickOpenFileAsync()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "PDF öffnen",
            AllowMultiple = false,
            FileTypeFilter = [PdfType, FilePickerFileTypes.All],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickSaveFileAsync(string suggestedName)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Speichern unter",
            SuggestedFileName = suggestedName,
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfType],
            ShowOverwritePrompt = true,
        });
        var path = file?.TryGetLocalPath();
        if (path != null && !path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) path += ".pdf";
        return path;
    }

    public Task ShowErrorAsync(string title, string message) =>
        Show(title, message, [("OK", true, (object?)null)]);

    public async Task<SaveChoice> AskSaveChangesAsync(string fileName) =>
        (SaveChoice)(await Show("Änderungen speichern?",
            $"„{fileName}“ enthält ungespeicherte Änderungen.",
            [("Speichern", true, SaveChoice.Save), ("Nicht speichern", false, SaveChoice.Discard), ("Abbrechen", false, SaveChoice.Cancel)])
            ?? SaveChoice.Cancel);

    public async Task<string?> AskPasswordAsync(string fileName, bool wasWrong)
    {
        var box = new TextBox { PasswordChar = '•', Watermark = "Passwort", RevealPassword = false, Classes = { "revealPasswordButton" } };
        var message = wasWrong ? "Das Passwort war falsch. Bitte erneut versuchen." : $"„{fileName}“ ist passwortgeschützt.";
        var result = await Show("Passwort erforderlich", message, [("Öffnen", true, (object?)"ok"), ("Abbrechen", false, null)], box);
        return result is "ok" ? box.Text ?? "" : null;
    }

    private async Task<object?> Show(string title, string message, (string Text, bool Primary, object? Result)[] buttons, Control? extra = null)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ExtendClientAreaToDecorationsHint = true,
            ExtendClientAreaChromeHints = Avalonia.Platform.ExtendClientAreaChromeHints.NoChrome,
            ExtendClientAreaTitleBarHeightHint = -1,
            SystemDecorations = SystemDecorations.BorderOnly,
        };
        dialog.Bind(Window.BackgroundProperty, dialog.GetResourceObservable("CardBrush"));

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
