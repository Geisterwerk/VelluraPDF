using VelluraPdf.Core;

namespace VelluraPdf.App.Services;

public enum SaveChoice { Save, Discard, Cancel }

/// <summary>Vorbelegung des Dialogs „Extrahieren / Teilen“.</summary>
public sealed record SplitDialogOptions(int PageCount, string Ranges, SplitMode Mode, string Folder, string BaseName);

/// <summary>Ergebnis des Dialogs „Extrahieren / Teilen“; die Dateien plant anschließend das ViewModel.</summary>
public sealed record SplitRequest(SplitMode Mode, string Ranges, int EveryN, string Folder, string BaseName);

/// <summary>Voreinstellungen für den Dialog „Exportieren“; Maße der ersten Seite (Punkte) für die Pixelangabe.</summary>
public sealed record ExportDialogOptions(int PageCount, string Ranges, string Folder, string BaseName, double FirstPageWidth, double FirstPageHeight);

/// <summary>Ergebnis des Dialogs „Exportieren“; die Dateien plant anschließend das ViewModel.</summary>
public sealed record ExportRequest(ExportFormat Format, int Dpi, string Ranges, string Folder, string BaseName);

/// <summary>Vorbelegung des Dialogs „Seiten zuschneiden“: Vorschau und Maße (Punkte) der aktuellen Seite.</summary>
/// <summary>Für „Anmerkungen und Formulare reduzieren“: Seitenzahl, aktuelle und ausgewählte Seiten (ab 0), gefundene Mengen.</summary>
public sealed record FlattenDialogOptions(int PageCount, int CurrentPage, IReadOnlyList<int> SelectedPages, int Annotations, int Fields);

/// <summary>Welche Seiten reduziert werden.</summary>
public enum FlattenScope { All, Current, Selected }

public sealed record CropDialogOptions(int PageCount, string Ranges, int CurrentPage, double PageWidth, double PageHeight,
                                       VelluraPdf.Engine.RasterImage Preview, bool AnyCropped);

/// <summary>Ergebnis des Dialogs „Seiten zuschneiden“; Margins = null heißt „Zuschnitt aufheben“.</summary>
public sealed record CropRequest(VelluraPdf.Engine.PageMargins? Margins, string Ranges);

/// <summary>Vorbelegung der Dialoge „Wasserzeichen“ und „Kopf-/Fußzeile“: Vorschau und Maße (Punkte) der aktuellen Seite.</summary>
public sealed record StampDialogOptions(int PageCount, string Ranges, int CurrentPage, double PageWidth, double PageHeight,
                                        VelluraPdf.Engine.RasterImage Preview, string FileName);

/// <summary>Ergebnis der Dialoge „Wasserzeichen“ bzw. „Kopf-/Fußzeile“ (je Teil null = nicht hinzufügen).</summary>
public sealed record StampRequest(WatermarkSettings? Watermark, HeaderFooterSettings? Header, string Ranges);

/// <summary>Vorbelegung des Dialogs „Seiten pro Blatt“: Seitengrößen (Punkte, gedreht) aller Seiten; <c>Last</c> = Einstellungen vom letzten Mal.</summary>
public sealed record NUpDialogOptions(int PageCount, string Ranges, IReadOnlyList<(double W, double H)> Sizes, NUpSettings? Last);

/// <summary>Ergebnis des Dialogs „Seiten pro Blatt“.</summary>
public sealed record NUpRequest(NUpSettings Settings, string Ranges);

/// <summary>Vorbelegung des Dialogs „Lesezeichen aus Überschriften“: Textzeilen aller Seiten; <c>Last</c> = Einstellungen vom letzten Mal.</summary>
/// <summary>Für den Dialog „Inhaltsverzeichnis einfügen“: Lesezeichen, Seitenzahl und -größe, Einstellungen vom letzten Mal.</summary>
public sealed record TocDialogOptions(IReadOnlyList<VelluraPdf.Engine.OutlineItem> Outline, int PageCount, double Width, double Height, TocSettings? Last);

/// <summary>Für den Link-Dialog: Seitenzahl, Seite des Links, verschlüsselt (nur Adressen) und ggf. der vorhandene Link.</summary>
public sealed record LinkDialogOptions(int PageCount, int Page, bool IsEncrypted, VelluraPdf.Engine.PdfLink? Existing);

/// <summary>Ziel des Links: Adresse oder Seite (0-basiert); <see cref="Remove"/> = Link entfernen.</summary>
/// <summary>Ein offener Tab im Dialog „Tabs zusammenführen“.</summary>
public sealed record MergeTabEntry(string Name, int Pages, bool IsCurrent);

/// <summary>Für „Tabs zusammenführen“: Tabs in Tab-Reihenfolge; <see cref="Append"/> = Vorauswahl „an dieses Dokument anhängen“.</summary>
public sealed record MergeTabsDialogOptions(IReadOnlyList<MergeTabEntry> Tabs, bool Append);

/// <summary>Gewählte Tabs (Indizes in <see cref="MergeTabsDialogOptions.Tabs"/>, in der gewünschten Reihenfolge) und Ziel.</summary>
public sealed record MergeTabsRequest(IReadOnlyList<int> Order, bool Append);

/// <summary>Für den Seitennummern-Dialog: Seitenzahl, aktuelle Seite und die bisherigen Bereiche.</summary>
public sealed record PageLabelsDialogOptions(int PageCount, int CurrentPage, IReadOnlyList<VelluraPdf.Engine.PageLabelRange> Ranges);

/// <summary>Für die Stapelverarbeitung: vorgeschlagene Dateien und Zielordner, OCR-Sprache (null = nicht verfügbar).</summary>
public sealed record BatchDialogOptions(IReadOnlyList<string> Files, string Folder, string? OcrLanguage, VelluraPdf.Core.WatermarkSettings? LastWatermark);

/// <summary>Ergebnis des Stapel-Dialogs.</summary>
public sealed record BatchRequest(IReadOnlyList<string> Files, VelluraPdf.Core.BatchOptions Options);

/// <summary>Für den Formularfeld-Dialog: das Feld (neu mit Vorschlag) und die schon vergebenen Namen.</summary>
public sealed record FormFieldDialogOptions(VelluraPdf.Engine.FormFieldDefinition Field, bool IsNew, IReadOnlySet<string> TakenNames);

/// <summary>Ergebnis des Formularfeld-Dialogs: neue Angaben oder Entfernen.</summary>
public sealed record FormFieldRequest(VelluraPdf.Engine.FormFieldDefinition? Field, bool Remove = false);

public sealed record LinkRequest(string? Uri, int PageIndex = -1, bool Remove = false);

/// <summary>Für den Dialog „Mit Passwort schützen“: ist das Dokument schon geschützt, mit welchen Rechten?</summary>
public sealed record ProtectDialogOptions(string FileName, bool IsEncrypted, VelluraPdf.Engine.PdfPermissions Permissions);

/// <summary>Ergebnis: neuer Schutz; <see cref="Protection"/> null = Schutz entfernen.</summary>
public sealed record ProtectRequest(VelluraPdf.Engine.PdfProtection? Protection);

public sealed record HeadingDialogOptions(IReadOnlyList<IReadOnlyList<VelluraPdf.Engine.TextLine>> Pages, bool HasOutline, HeadingOptions? Last);

/// <summary>Ergebnis des Dialogs „Lesezeichen aus Überschriften“: neue Gliederung, vorhandene ersetzen (sonst anhängen).</summary>
public sealed record HeadingRequest(IReadOnlyList<VelluraPdf.Engine.OutlineItem> Outline, bool Replace, HeadingOptions Settings);

/// <summary>Voreinstellung im Dialog „PDF komprimieren“.</summary>
public sealed record CompressionPreset(string Name, string Description, VelluraPdf.Engine.CompressionOptions Options)
{
    public static readonly CompressionPreset[] All =
    [
        new(Strings.Dialog_CompressSmall, Strings.Dialog_CompressSmallDescription, new(100, 60)),
        new(Strings.Dialog_CompressMedium, Strings.Dialog_CompressMediumDescription, new(150, 75)),
        new(Strings.Dialog_CompressHigh, Strings.Dialog_CompressHighDescription, new(220, 85)),
    ];
    public const int Default = 1;
}

/// <summary>Abstraktion für Dialoge, damit das ViewModel ohne Fenster testbar bleibt.</summary>
public interface IDialogService
{
    /// <summary>Eine oder mehrere PDF-Dateien wählen; leere Liste = abgebrochen.</summary>
    Task<IReadOnlyList<string>> PickOpenFilesAsync(string title, bool allowMultiple);
    /// <summary>Speicherort wählen; leerer <paramref name="title"/> = „Speichern unter“.</summary>
    Task<string?> PickSaveFileAsync(string suggestedName, string title = "");
    /// <summary>Ziel für die Kommentar-Zusammenfassung: PDF oder Text (Endung .pdf bzw. .txt).</summary>
    Task<string?> PickCommentSummaryFileAsync(string suggestedName);
    /// <summary>Beliebige Dateien wählen (zum Anhängen).</summary>
    Task<IReadOnlyList<string>> PickAnyFilesAsync(string title);
    /// <summary>Ziel für einen Anhang (alle Dateitypen, Endung bleibt wie vorgeschlagen).</summary>
    Task<string?> PickSaveAnyFileAsync(string suggestedName, string title);
    Task ShowErrorAsync(string title, string message);
    Task<bool> ConfirmAsync(string title, string message, string confirmText);
    Task<SaveChoice> AskSaveChangesAsync(string fileName);
    Task<string?> AskPasswordAsync(string fileName, bool wasWrong);
    Task<SplitRequest?> ShowSplitDialogAsync(SplitDialogOptions options);
    /// <summary>Mehrzeiliger Text; null = abgebrochen.</summary>
    Task<string?> AskTextAsync(string title, string message, string initial, string acceptText);
    Task<string?> PickImageFileAsync();
    /// <summary>Freie Farbwahl, vorbelegt mit <paramref name="initialHex"/>; Ergebnis „#RRGGBB“ oder null = abgebrochen.</summary>
    Task<string?> PickColorAsync(string initialHex);
    /// <summary>Unterschrift zeichnen; null = abgebrochen oder nichts gezeichnet.</summary>
    Task<SavedSignature?> DrawSignatureAsync();
    /// <summary>Präsentation im Vollbild ab <paramref name="startPage"/>; liefert die zuletzt gezeigte Seite.</summary>
    Task<int> PresentAsync(VelluraPdf.Core.DocumentSession<Avalonia.Media.Imaging.Bitmap> session, int startPage);
    /// <summary>Ergebnis eines PDF-Vergleichs in einem eigenen Fenster zeigen (kehrt nach dem Schließen zurück).</summary>
    Task ShowComparisonAsync(VelluraPdf.Core.ComparisonSession comparison);
    /// <summary>Text in die Zwischenablage legen.</summary>
    Task SetClipboardTextAsync(string text);
    /// <summary>Einstellungen zeigen; Änderungen gelten sofort, der Dialog kehrt nach dem Schließen zurück.</summary>
    Task ShowSettingsAsync(VelluraPdf.App.ViewModels.SettingsViewModel settings);
    /// <summary>Dialog „Über VelluraPDF“ zeigen; kehrt nach dem Schließen zurück.</summary>
    Task ShowAboutAsync(VelluraPdf.App.ViewModels.AboutViewModel about);
    /// <summary>Dialog „Seiten exportieren“ (Bild oder Text); null = abgebrochen.</summary>
    Task<ExportRequest?> ShowExportDialogAsync(ExportDialogOptions options);
    /// <summary>Dialog „Seiten zuschneiden“; null = abgebrochen.</summary>
    Task<CropRequest?> ShowCropDialogAsync(CropDialogOptions options);
    /// <summary>Dialog „Wasserzeichen hinzufügen“ (<paramref name="last"/> = Einstellungen vom letzten Mal); null = abgebrochen.</summary>
    Task<StampRequest?> ShowWatermarkDialogAsync(StampDialogOptions options, WatermarkSettings? last);
    /// <summary>Dialog „Kopf- oder Fußzeile hinzufügen“; null = abgebrochen.</summary>
    Task<StampRequest?> ShowHeaderFooterDialogAsync(StampDialogOptions options, HeaderFooterSettings? last);
    /// <summary>Dialog „Lesezeichen aus Überschriften“; null = abgebrochen.</summary>
    Task<HeadingRequest?> ShowHeadingDialogAsync(HeadingDialogOptions options);
    /// <summary>Dialog „Seiten pro Blatt“; null = abgebrochen.</summary>
    Task<NUpRequest?> ShowNUpDialogAsync(NUpDialogOptions options);
    /// <summary>Dialog „Versteckte Daten entfernen“: gewählte Arten; null = abgebrochen.</summary>
    Task<VelluraPdf.Engine.HiddenData?> ShowSanitizeDialogAsync(VelluraPdf.Engine.HiddenDataReport report);
    /// <summary>Dialog „Inhaltsverzeichnis einfügen“; null = abgebrochen.</summary>
    Task<TocSettings?> ShowTocDialogAsync(TocDialogOptions options);
    /// <summary>Ziel eines Links wählen (neu oder ändern); null = abgebrochen.</summary>
    Task<LinkRequest?> ShowLinkDialogAsync(LinkDialogOptions options);
    /// <summary>Formularfeld anlegen oder bearbeiten; null = abgebrochen.</summary>
    Task<FormFieldRequest?> ShowFormFieldDialogAsync(FormFieldDialogOptions options);
    /// <summary>Stapelverarbeitung einrichten; null = abgebrochen.</summary>
    Task<BatchRequest?> ShowBatchDialogAsync(BatchDialogOptions options);
    /// <summary>Offene Tabs zusammenführen; null = abgebrochen.</summary>
    Task<MergeTabsRequest?> ShowMergeTabsDialogAsync(MergeTabsDialogOptions options);
    /// <summary>Eigene Seitennummern bearbeiten; null = abgebrochen, leer = entfernen.</summary>
    Task<IReadOnlyList<VelluraPdf.Engine.PageLabelRange>?> ShowPageLabelsDialogAsync(PageLabelsDialogOptions options);
    /// <summary>Dialog „Mit Passwort schützen“; null = abgebrochen.</summary>
    Task<ProtectRequest?> ShowProtectDialogAsync(ProtectDialogOptions options);
    /// <summary>Nach dem Berechtigungspasswort fragen (Einschränkungen ändern); null = abgebrochen.</summary>
    Task<string?> AskOwnerPasswordAsync(string fileName, bool wasWrong);
    /// <summary>
    /// Dokumenteigenschaften zeigen; mit <paramref name="canEdit"/> sind Titel, Autor, Betreff und Stichwörter änderbar.
    /// null = abgebrochen bzw. geschlossen.
    /// </summary>
    Task<VelluraPdf.App.ViewModels.PropertiesChoice?> ShowPropertiesAsync(VelluraPdf.Engine.DocumentInfo info,
        VelluraPdf.App.ViewModels.DocumentFacts facts, bool canEdit);
    /// <summary>Geprüfte digitale Signaturen zeigen; liefert die gewählte Aktion, null = geschlossen.</summary>
    Task<SignatureAction?> ShowSignaturesAsync(SignatureReport report);
    /// <summary>Anmerkungen und Formulare reduzieren: Seiten wählen und bestätigen; null = abgebrochen.</summary>
    Task<FlattenScope?> AskFlattenAsync(FlattenDialogOptions options);
    /// <summary>Stärke der Komprimierung wählen; null = abgebrochen.</summary>
    Task<CompressionPreset?> AskCompressionAsync(string fileName);
}

/// <summary>Anzeigeflächen-Steuerung, implementiert von der DocumentView.</summary>
public interface IViewport
{
    void ResetDocument();
    void UpdatePages(int? keepPage);
    void GoToPage(int index);
    /// <summary>Zu einer Stelle springen: <paramref name="top"/> in Punkten ab Seitenoberkante (Anzeige) steht oben.</summary>
    void GoToPosition(int page, double top);
    /// <summary>Oben sichtbare Stelle: Seite und Abstand von deren Oberkante in Punkten.</summary>
    (int Page, double Top) CurrentPosition { get; }
    void SetZoom(double zoom);
    void SetFit(VelluraPdf.App.ViewModels.FitMode fit);
    void SetLayout(VelluraPdf.App.ViewModels.PageLayout layout);
    void SetHits(IReadOnlyDictionary<int, IReadOnlyList<VelluraPdf.Engine.PdfRect>> hits);
    void ShowHit(int page, int index);
    double RenderScaling { get; }
}
