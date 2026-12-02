using Avalonia.Controls;
using VelluraPdf.Core;

namespace VelluraPdf.App.Services.Printing;

public enum PrintOutcome { Printed, Cancelled }

/// <summary>Druckdialog zeigen und drucken. Fehler kommen als <see cref="PrintException"/> mit Meldung für Nutzer.</summary>
public interface IPrintService
{
    Task<PrintOutcome> PrintAsync(PrintRequest request);
}

public sealed class PrintException(string message, Exception? inner = null) : Exception(message, inner);

public static class PrintServices
{
    /// <summary>Windows: nativer Druckdialog und GDI. Linux/macOS: eigener Dialog und CUPS (<c>lp</c>).</summary>
    public static IPrintService Create(Window owner) =>
        OperatingSystem.IsWindows() ? new WindowsPrintService(owner) : new CupsPrintService(owner);
}
