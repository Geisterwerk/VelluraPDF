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
    internal static readonly FilePickerFileType PdfType = new(Strings.Dialog_PdfDocuments) { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] };
    private static readonly FilePickerFileType PdfOrImageType = new(Strings.Dialog_PdfAndImages) { Patterns = ["*.pdf", .. ImageLoader.Extensions] };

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
            FileTypeFilter = title.Contains(Strings.Dialog_ImageTitleMarker, StringComparison.OrdinalIgnoreCase) ? [PdfOrImageType, PdfType, FilePickerFileTypes.All] : [PdfType, FilePickerFileTypes.All],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickSaveFileAsync(string suggestedName, string title = "")
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title.Length > 0 ? title : Strings.Dialog_SaveAs,
            SuggestedFileName = suggestedName,
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfType],
            ShowOverwritePrompt = true,
        });
        var path = file?.TryGetLocalPath();
        if (path != null && !path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) path += ".pdf";
        return path;
    }

    public async Task<IReadOnlyList<string>> PickAnyFilesAsync(string title)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = true, FileTypeFilter = [FilePickerFileTypes.All],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickSaveAnyFileAsync(string suggestedName, string title)
    {
        var ext = System.IO.Path.GetExtension(suggestedName);
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = ext.Length > 1 ? ext[1..] : null,
            FileTypeChoices = ext.Length > 1 ? [new FilePickerFileType(ext[1..].ToUpperInvariant()) { Patterns = ["*" + ext] }, FilePickerFileTypes.All] : [FilePickerFileTypes.All],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickCommentSummaryFileAsync(string suggestedName)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.Comments_Title,
            SuggestedFileName = suggestedName,
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfType, new FilePickerFileType(Strings.Comments_TextFiles) { Patterns = ["*.txt"], MimeTypes = ["text/plain"] }],
            ShowOverwritePrompt = true,
        });
        var path = file?.TryGetLocalPath();
        if (path != null && !path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            path += ".pdf";
        return path;
    }

    public async Task<string?> PickImageFileAsync()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.Dialog_InsertImage,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Strings.Dialog_Images) { Patterns = ImageLoader.Extensions }, FilePickerFileTypes.All],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public Task<SplitRequest?> ShowSplitDialogAsync(SplitDialogOptions options) => new SplitDialog(options).ShowAsync(owner);

    public Task ShowSettingsAsync(VelluraPdf.App.ViewModels.SettingsViewModel settings) => new SettingsDialog(settings).Window.ShowDialog(owner);

    public Task ShowAboutAsync(VelluraPdf.App.ViewModels.AboutViewModel about) => new AboutDialog(about).Window.ShowDialog(owner);

    public Task<ExportRequest?> ShowExportDialogAsync(ExportDialogOptions options) => new ExportDialog(options).ShowAsync(owner);
    public Task<CropRequest?> ShowCropDialogAsync(CropDialogOptions options) => new CropDialog(options).ShowAsync(owner);
    public Task<StampRequest?> ShowWatermarkDialogAsync(StampDialogOptions options, WatermarkSettings? last) => new WatermarkDialog(options, last).ShowAsync(owner);
    public Task<StampRequest?> ShowHeaderFooterDialogAsync(StampDialogOptions options, HeaderFooterSettings? last) => new HeaderFooterDialog(options, last).ShowAsync(owner);
    public Task<HeadingRequest?> ShowHeadingDialogAsync(HeadingDialogOptions options) => new HeadingDialog(options).ShowAsync(owner);
    public Task<NUpRequest?> ShowNUpDialogAsync(NUpDialogOptions options) => new NUpDialog(options).ShowAsync(owner);
    public Task<VelluraPdf.Engine.HiddenData?> ShowSanitizeDialogAsync(VelluraPdf.Engine.HiddenDataReport report) => new SanitizeDialog(report).ShowAsync(owner);
    public Task<TocSettings?> ShowTocDialogAsync(TocDialogOptions options) => new TocDialog(options).ShowAsync(owner);
    public Task<IReadOnlyList<VelluraPdf.Engine.PageLabelRange>?> ShowPageLabelsDialogAsync(PageLabelsDialogOptions options) => new PageLabelsDialog(options).ShowAsync(owner);
    public Task<MergeTabsRequest?> ShowMergeTabsDialogAsync(MergeTabsDialogOptions options) => new MergeTabsDialog(options).ShowAsync(owner);
    public Task<BatchRequest?> ShowBatchDialogAsync(BatchDialogOptions options) => new BatchDialog(options).ShowAsync(owner);
    public Task<FormFieldRequest?> ShowFormFieldDialogAsync(FormFieldDialogOptions options) => new FormFieldDialog(options).ShowAsync(owner);
    public Task<LinkRequest?> ShowLinkDialogAsync(LinkDialogOptions options) => new LinkDialog(options).ShowAsync(owner);
    public Task<SignatureAction?> ShowSignaturesAsync(SignatureReport report) => new SignaturesDialog(report).ShowAsync(owner);
    public Task<ProtectRequest?> ShowProtectDialogAsync(ProtectDialogOptions options) => new ProtectDialog(options).ShowAsync(owner);

    public Task<VelluraPdf.App.ViewModels.PropertiesChoice?> ShowPropertiesAsync(VelluraPdf.Engine.DocumentInfo info,
        VelluraPdf.App.ViewModels.DocumentFacts facts, bool canEdit) =>
        new PropertiesDialog(info, facts, canEdit).ShowAsync(owner);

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
        var r = await Show(Strings.Dialog_CompressTitle,
            string.Format(Strings.Dialog_CompressMessage, fileName),
            [(Strings.Dialog_Continue, true, (object?)"ok"), (Strings.Common_Cancel, false, null)], list, width: 480);
        return r is "ok" ? choice : null;
    }

    public async Task<FlattenScope?> AskFlattenAsync(FlattenDialogOptions options)
    {
        var choice = FlattenScope.All;
        var list = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        void Option(FlattenScope scope, string text, bool isChecked = false)
        {
            var radio = new RadioButton { Name = "Flatten" + scope, GroupName = "FlattenScope", Content = text, IsChecked = isChecked, FontSize = 13.5 };
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true) choice = scope; };
            list.Children.Add(radio);
        }
        Option(FlattenScope.All, string.Format(Strings.Flatten_ScopeAll, options.PageCount), isChecked: true);
        Option(FlattenScope.Current, string.Format(Strings.Flatten_ScopeCurrent, options.CurrentPage + 1));
        if (options.SelectedPages.Count > 1)
            Option(FlattenScope.Selected, string.Format(Strings.Flatten_ScopeSelected, VelluraPdf.Core.PageRanges.Format(options.SelectedPages)));
        string? annotations = options.Annotations switch { 0 => null, 1 => Strings.Flatten_AnnotationsOne, var n => string.Format(Strings.Flatten_AnnotationsMany, n) };
        string? fields = options.Fields switch { 0 => null, 1 => Strings.Flatten_FieldsOne, var n => string.Format(Strings.Flatten_FieldsMany, n) };
        var counts = annotations is not null && fields is not null ? string.Format(Strings.Flatten_And, annotations, fields) : annotations ?? fields ?? "";
        var message = string.Format(Strings.Flatten_Message, counts);
        var r = await Show(Strings.Flatten_Title, message,
            [(Strings.Flatten_Confirm, true, (object?)"ok"), (Strings.Common_Cancel, false, null)], list, width: 480);
        return r is "ok" ? choice : null;
    }

    public async Task<string?> AskTextAsync(string title, string message, string initial, string acceptText)
    {
        var box = new TextBox
        {
            Text = initial, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, MaxHeight = 260,
            FontSize = 13.5, PlaceholderText = Strings.Dialog_NewLineHint,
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
        var r = await Show(title, message, [(acceptText, true, (object?)"ok"), (Strings.Common_Cancel, false, null)], box);
        return (r ?? result) is "ok" ? box.Text ?? "" : null;
    }

    public async Task<string?> PickColorAsync(string initialHex)
    {
        var panel = new ColorPickerPanel(Color.TryParse(initialHex, out var c) ? c : Colors.Red);
        var r = await Show(Strings.Dialog_MoreColorsTitle, Strings.Dialog_MoreColorsMessage,
            [(Strings.Common_Apply, true, (object?)"ok"), (Strings.Common_Cancel, false, null)], panel);
        return r is "ok" ? ColorPickerPanel.ToHex(panel.Color) : null;
    }

    /// <summary>Kugelschreiber-Farben für die Unterschrift (Name = fester Bezeichner für den Control-Namen, Label = Anzeige).</summary>
    public static (string Name, string Label, string Hex)[] SignatureInks =>
        [("Schwarz", Strings.Dialog_InkBlack, "#1A1A1A"), ("Blau", Strings.Dialog_InkBlue, "#1E3A8A")];

    public async Task<SavedSignature?> DrawSignatureAsync()
    {
        var pad = new VelluraPdf.App.Controls.SignaturePad { Name = "SignaturePad" };
        var ink = SignatureInks[0].Hex;
        var inkRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (name, label, hex) in SignatureInks)
        {
            var b = new Button { Content = label, Name = "Ink" + name };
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
        var clear = new Button { Content = Strings.Common_Delete, Name = "ClearSignature", HorizontalAlignment = HorizontalAlignment.Right, IsEnabled = false };
        clear.Classes.Add("seg");
        clear.Click += (_, _) => pad.Clear();
        pad.Changed += () => clear.IsEnabled = !pad.IsEmpty;
        var tools = new DockPanel();
        DockPanel.SetDock(clear, Dock.Right);
        tools.Children.Add(clear);
        tools.Children.Add(inkRow);
        var panel = new StackPanel { Spacing = 8, Children = { pad, tools } };

        var r = await Show(Strings.Dialog_SignatureTitle, Strings.Dialog_SignatureMessage,
            [(Strings.Common_Apply, true, (object?)"ok"), (Strings.Common_Cancel, false, null)], panel, width: 520);
        return r is "ok" ? SavedSignature.FromStrokes(pad.Strokes, ink, VelluraPdf.App.Controls.SignaturePad.Thickness) : null;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText) =>
        await Show(title, message, [(confirmText, true, (object?)"ok"), (Strings.Common_Cancel, false, null)]) is "ok";

    public Task ShowErrorAsync(string title, string message) =>
        Show(title, message, [(Strings.Common_OK, true, (object?)null)]);

    public async Task<SaveChoice> AskSaveChangesAsync(string fileName) =>
        (SaveChoice)(await Show(Strings.Dialog_SaveChangesTitle,
            string.Format(Strings.Dialog_SaveChangesMessage, fileName),
            [(Strings.Common_Save, true, SaveChoice.Save), (Strings.Dialog_DontSave, false, SaveChoice.Discard), (Strings.Common_Cancel, false, SaveChoice.Cancel)])
            ?? SaveChoice.Cancel);

    public async Task<string?> AskPasswordAsync(string fileName, bool wasWrong)
    {
        var box = new TextBox { PasswordChar = '•', PlaceholderText = Strings.Dialog_Password, RevealPassword = false, Classes = { "revealPasswordButton" } };
        var message = wasWrong ? Strings.Dialog_PasswordWrong : string.Format(Strings.Dialog_PasswordProtected, fileName);
        var result = await Show(Strings.Dialog_PasswordTitle, message, [(Strings.Common_Open, true, (object?)"ok"), (Strings.Common_Cancel, false, null)], box);
        return result is "ok" ? box.Text ?? "" : null;
    }

    public async Task<string?> AskOwnerPasswordAsync(string fileName, bool wasWrong)
    {
        var box = new TextBox { PasswordChar = '•', PlaceholderText = Strings.Protect_OwnerPassword, RevealPassword = false, Classes = { "revealPasswordButton" } };
        var message = wasWrong ? Strings.Protect_OwnerWrong : string.Format(Strings.Protect_OwnerNeeded, fileName);
        var result = await Show(Strings.Protect_Title, message, [(Strings.Common_OK, true, (object?)"ok"), (Strings.Common_Cancel, false, null)], box);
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
