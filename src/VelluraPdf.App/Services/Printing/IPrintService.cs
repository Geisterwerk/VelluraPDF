using Avalonia.Controls;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services.Printing;

public enum PrintOutcome { Printed, Cancelled }

/// <summary>Druckdialog zeigen und drucken. Fehler kommen als <see cref="PrintException"/> mit Meldung für Nutzer.</summary>
public interface IPrintService
{
    Task<PrintOutcome> PrintAsync(PrintRequest request);
}

public sealed class PrintException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Papierformat eines Druckers; <see cref="Id"/> versteht nur das jeweilige Drucksystem.</summary>
public sealed record PaperInfo(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Was der Drucker kann, und seine Voreinstellungen.</summary>
public sealed record PrinterCapabilities(IReadOnlyList<PaperInfo> Papers, string? DefaultPaper, bool Color, bool DefaultMonochrome, bool Duplex);

/// <summary>Einstellungen, die das Drucksystem betreffen (Papier, Ausrichtung, Farbe, Duplex). Paper null = Voreinstellung.</summary>
public sealed record PrinterSettings(string Printer, bool Landscape, string? Paper = null, bool Monochrome = false, DuplexMode Duplex = DuplexMode.Off);

/// <summary>Auswahl im Druckdialog. Seiten 0-basiert und aufsteigend.</summary>
public sealed record PrintJob(PrinterSettings Settings, IReadOnlyList<int> Pages, int Copies, bool Collate, SheetLayout Layout);

/// <summary>Verfügbare Drucker; <see cref="Default"/> ist der Standarddrucker des Systems, falls bekannt.</summary>
public sealed record PrinterList(IReadOnlyList<string> Names, string? Default);

/// <summary>Anbindung an das Drucksystem (Windows: GDI, Linux/macOS: CUPS) – ohne eigene Oberfläche.</summary>
public interface IPrinterBackend
{
    /// <summary>Drucker ermitteln. Wirft <see cref="PrintException"/>, wenn das Drucksystem fehlt.</summary>
    Task<PrinterList> GetPrintersAsync();

    /// <summary>Papierformate, Farbe, Duplex des Druckers.</summary>
    Task<PrinterCapabilities> GetCapabilitiesAsync(string printer);

    /// <summary>Papiermaße für diese Einstellungen (für die Vorschau).</summary>
    Task<PaperMetrics> GetPaperAsync(PrinterSettings settings);

    /// <summary>Gibt es einen Einstellungsdialog des Druckertreibers?</summary>
    bool HasPrinterSettings { get; }

    /// <summary>Einstellungsdialog des Treibers zeigen; liefert die danach geltenden Einstellungen oder null bei Abbruch.</summary>
    Task<PrinterSettings?> ShowPrinterSettingsAsync(Window owner, PrinterSettings settings);

    /// <summary>Drucken; <see cref="PrintOutcome.Cancelled"/>, wenn z. B. ein Speichern-Dialog des Treibers abgebrochen wurde.</summary>
    Task<PrintOutcome> PrintAsync(PrintJob job, IPrintDocument copy, string title, IProgress<string> status);
}

public static class PrintServices
{
    /// <summary>Eigener Druckdialog mit Vorschau; Windows druckt über GDI, Linux/macOS über CUPS (<c>lp</c>).</summary>
    public static IPrintService Create(Window owner) =>
        new PrintDialogService(owner, OperatingSystem.IsWindows() ? new WindowsPrinterBackend() : new CupsPrinterBackend());
}

/// <summary>Druckablauf: Drucker ermitteln, Druckfassung erzeugen, Dialog mit Vorschau zeigen, drucken.</summary>
public sealed class PrintDialogService(Window owner, IPrinterBackend backend) : IPrintService
{
    /// <summary>Für Tests: der Dialog wurde geöffnet.</summary>
    public event Action<PrintDialog>? DialogOpened;

    public async Task<PrintOutcome> PrintAsync(PrintRequest request)
    {
        var printers = await backend.GetPrintersAsync();
        if (printers.Names.Count == 0)
            throw new PrintException("Es ist kein Drucker eingerichtet.\n\nBitte zuerst in den Systemeinstellungen einen Drucker hinzufügen.");

        request.Status.Report("Druckvorschau wird vorbereitet …");
        IPrintDocument copy;
        try { copy = await request.CreateCopy(); }
        catch (PdfException e) { throw new PrintException(e.Message, e); }
        request.Status.Report("Drucken …");
        try
        {
            var dialog = new PrintDialog(request, copy, backend, printers);
            dialog.Window.Opened += (_, _) => DialogOpened?.Invoke(dialog);
            var job = await dialog.ShowAsync(owner);
            if (job is null) return PrintOutcome.Cancelled;
            try
            {
                return await backend.PrintAsync(job, copy, request.Title, request.Status);
            }
            catch (Exception e) when (e is not PrintException)
            {
                throw new PrintException($"Drucken fehlgeschlagen:\n{e.Message}", e);
            }
        }
        finally
        {
            copy.Dispose();
        }
    }
}
