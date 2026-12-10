using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>Was der Dialog „Dokumenteigenschaften“ über die Datei zeigt (nur Anzeige).</summary>
public sealed record DocumentFacts(
    string FileName, string? Folder, string? FileSize, int PageCount, string PageSize, string PdfVersion, bool Encrypted);

/// <summary>Ergebnis des Dialogs: geänderte Eigenschaften übernehmen oder alle Metadaten entfernen.</summary>
public sealed record PropertiesChoice(DocumentInfo? Info, bool RemoveAll = false);

/// <summary>Dokumenteigenschaften anzeigen und bearbeiten (Titel, Autor, Betreff, Stichwörter) bzw. Metadaten entfernen.</summary>
public sealed partial class MainViewModel
{
    [RelayCommand]
    private async Task ShowProperties()
    {
        if (!HasDocument || Dialogs is null || await Session.GetInfoAsync() is not { } current) return;
        var (info, version) = current;
        bool canEdit = CanEdit && !IsEncrypted;
        var choice = await Dialogs.ShowPropertiesAsync(info, Facts(version), canEdit);
        if (choice is null || !canEdit || !HasDocument) return;

        if (choice.RemoveAll)
        {
            if (!await Dialogs.ConfirmAsync(Strings.Props_RemoveTitle, Strings.Props_RemoveConfirm, Strings.Props_RemoveButton)) return;
            await Session.Execute(new RemoveMetadataCommand());
            StatusText = Strings.Props_Removed;
            return;
        }
        if (choice.Info is not { } edited || SameEditable(edited, info)) return;
        // Beim Bearbeiten das Änderungsdatum setzen, wie es andere PDF-Programme auch tun.
        await Session.Execute(new SetInfoCommand(edited with { Modified = DateTimeOffset.Now }));
        StatusText = Strings.Props_Changed;
    }

    private static bool SameEditable(DocumentInfo a, DocumentInfo b) =>
        a.Title.Trim() == b.Title.Trim() && a.Author.Trim() == b.Author.Trim()
        && a.Subject.Trim() == b.Subject.Trim() && a.Keywords.Trim() == b.Keywords.Trim();

    private DocumentFacts Facts(int version)
    {
        string? folder = null, size = null;
        if (Session.FilePath is { } path)
        {
            folder = Path.GetDirectoryName(path);
            try
            {
                if (File.Exists(path)) size = FormatSize(new FileInfo(path).Length);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var pageSize = Session.Pages.Count > 0 ? PageSizeText(Session.Pages[CurrentPage < Session.Pages.Count ? CurrentPage : 0]) : "–";
        var pdfVersion = version > 0 ? string.Create(CultureInfo.InvariantCulture, $"{version / 10}.{version % 10}") : "–";
        return new DocumentFacts(Session.DisplayName, folder, size, Session.Pages.Count, pageSize, pdfVersion, IsEncrypted);
    }

    /// <summary>Seitenformat in mm (Punkte → mm), mit Namen bei gängigen Formaten (A4, A3, A5, Letter, Legal).</summary>
    public static string PageSizeText(PageInfo page)
    {
        double w = page.Width * 25.4 / 72, h = page.Height * 25.4 / 72;
        var culture = CultureInfo.CurrentUICulture;
        var mm = string.Format(culture, "{0:0} × {1:0} mm", w, h);
        double a = Math.Min(w, h), b = Math.Max(w, h);
        string? name = (a, b) switch
        {
            _ when Near(a, 210, b, 297) => "A4",
            _ when Near(a, 297, b, 420) => "A3",
            _ when Near(a, 148, b, 210) => "A5",
            _ when Near(a, 215.9, b, 279.4) => "Letter",
            _ when Near(a, 215.9, b, 355.6) => "Legal",
            _ => null,
        };
        if (name is null) return mm;
        var orientation = w > h ? Strings.Props_Landscape : Strings.Props_Portrait;
        return $"{name} {orientation} ({mm})";

        static bool Near(double x, double ex, double y, double ey) => Math.Abs(x - ex) < 2 && Math.Abs(y - ey) < 2;
    }

    /// <summary>Datum für die Anzeige (Ortszeit, kurzes Datum und Uhrzeit); „–“, wenn unbekannt.</summary>
    public static string FormatDate(DateTimeOffset? date) =>
        date is { } d ? d.ToLocalTime().ToString("g", CultureInfo.CurrentUICulture) : "–";
}
