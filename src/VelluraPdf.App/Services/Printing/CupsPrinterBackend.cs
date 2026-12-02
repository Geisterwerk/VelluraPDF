using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services.Printing;

/// <summary>Aufrufe des CUPS-Drucksystems (Linux, macOS) – Ausgabe-Parser und Argumente sind ohne CUPS testbar.</summary>
public static partial class Cups
{
    /// <summary>Druckerziele aus <c>lpstat -e</c> (ein Name je Zeile) bzw. <c>lpstat -a</c> (Name am Zeilenanfang).</summary>
    public static IReadOnlyList<string> ParseDestinations(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split(' ', 2)[0])
            .Where(n => n.Length > 0)
            .Distinct()
            .ToArray();

    /// <summary>Standarddrucker aus <c>lpstat -d</c> („system default destination: NAME“), sonst null.</summary>
    public static string? ParseDefault(string output)
    {
        int colon = output.IndexOf(':');
        if (colon < 0 || output.Contains("no system default", StringComparison.OrdinalIgnoreCase)) return null;
        var name = output[(colon + 1)..].Trim();
        return name.Length > 0 ? name : null;
    }

    /// <summary>
    /// Papiergröße in Punkten (Hochformat) aus <c>lpoptions -p NAME -l</c>: der mit * markierte Wert der Zeile
    /// „PageSize“ bzw. „media“, z. B. <c>A4</c>, <c>Letter</c> oder <c>iso_a4_210x297mm</c>. Unbekannt: A4.
    /// </summary>
    public static (double Width, double Height) ParsePaperSize(string output)
    {
        var line = output.Split('\n').FirstOrDefault(l => l.StartsWith("PageSize", StringComparison.OrdinalIgnoreCase))
                   ?? output.Split('\n').FirstOrDefault(l => l.StartsWith("media", StringComparison.OrdinalIgnoreCase));
        var token = line?.Split(' ').FirstOrDefault(t => t.StartsWith('*'))?[1..].Trim().ToLowerInvariant();
        if (token is null) return A4;
        if (SizeInName().Match(token) is { Success: true } m)
        {
            double f = m.Groups[3].Value == "in" ? 72 : 72 / 25.4;
            double a = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * f, b = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * f;
            return (Math.Min(a, b), Math.Max(a, b));
        }
        return token switch
        {
            "letter" or "us-letter" => (612, 792),
            "legal" or "us-legal" => (612, 1008),
            "a3" => (842, 1191),
            "a5" => (420, 595),
            "b5" => (499, 709),
            _ => A4,
        };
    }

    private static readonly (double, double) A4 = (595, 842);

    [GeneratedRegex(@"(\d+(?:\.\d+)?)x(\d+(?:\.\d+)?)(mm|in)")]
    private static partial Regex SizeInName();

    /// <summary>Vorschau-Maße für CUPS: 144 dpi, 12 pt Rand (den genauen Rand kennt nur der Druckfilter).</summary>
    public static PaperMetrics Metrics((double Width, double Height) paper, bool landscape)
    {
        const double Dpi = 144, Margin = 12 * Dpi / 72;
        var (w, h) = landscape ? (paper.Height, paper.Width) : paper;
        int pw = (int)Math.Round(w * Dpi / 72), ph = (int)Math.Round(h * Dpi / 72), m = (int)Math.Round(Margin);
        return new PaperMetrics(pw, ph, m, m, pw - 2 * m, ph - 2 * m, Dpi, Dpi);
    }

    /// <summary>Argumente für <c>lp</c>: Drucker, Kopien (sortiert), Ausrichtung, auf Papier einpassen, Titel, Datei.</summary>
    public static IReadOnlyList<string> LpArguments(string printer, int copies, bool collate, bool landscape, string title, string file)
    {
        var args = new List<string> { "-d", printer, "-n", Math.Max(1, copies).ToString(CultureInfo.InvariantCulture) };
        if (copies > 1 && collate) args.AddRange(["-o", "collate=true"]);
        if (landscape) args.AddRange(["-o", "landscape"]);
        args.AddRange(["-o", "fit-to-page", "-t", title, "--", file]);
        return args;
    }

    /// <summary>Programm ausführen; liefert Exitcode und Ausgaben. Wirft <see cref="Win32Exception"/>, wenn es fehlt.</summary>
    internal static async Task<(int Exit, string Out, string Err)> RunAsync(string program, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["LC_ALL"] = "C"; // englische, parsbare Ausgaben
        using var p = Process.Start(psi) ?? throw new Win32Exception($"{program} konnte nicht gestartet werden.");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, await stdout, await stderr);
    }
}

/// <summary>Drucken unter Linux/macOS: die Druckfassung geht als PDF an <c>lp</c> (CUPS).</summary>
public sealed class CupsPrinterBackend : IPrinterBackend
{
    private readonly Dictionary<string, (double, double)> _paper = [];

    public bool HasPrinterSettings => false;

    public Task<bool?> ShowPrinterSettingsAsync(Window owner, string printer, bool landscape) => Task.FromResult<bool?>(null);

    public async Task<PrinterList> GetPrintersAsync()
    {
        try
        {
            var list = await Cups.RunAsync("lpstat", ["-e"]);
            if (list.Exit != 0) list = await Cups.RunAsync("lpstat", ["-a"]);
            return new PrinterList(Cups.ParseDestinations(list.Out), Cups.ParseDefault((await Cups.RunAsync("lpstat", ["-d"])).Out));
        }
        catch (Win32Exception)
        {
            throw new PrintException("Das Drucksystem CUPS wurde nicht gefunden (Programm „lpstat“ fehlt).\n\nUnter Linux z. B. das Paket „cups-client“ installieren.");
        }
    }

    public async Task<PaperMetrics> GetPaperAsync(string printer, bool landscape)
    {
        if (!_paper.TryGetValue(printer, out var size))
        {
            try
            {
                var (exit, output, _) = await Cups.RunAsync("lpoptions", ["-p", printer, "-l"]);
                size = exit == 0 ? Cups.ParsePaperSize(output) : (595, 842);
            }
            catch (Win32Exception)
            {
                size = (595, 842);
            }
            _paper[printer] = size;
        }
        return Cups.Metrics(size, landscape);
    }

    public async Task<PrintOutcome> PrintAsync(PrintJob job, IPrintDocument copy, string title, IProgress<string> status)
    {
        var file = Path.Combine(Path.GetTempPath(), $"VelluraPDF-Druck-{Guid.NewGuid():N}.pdf");
        try
        {
            status.Report("Druckfassung wird erstellt …");
            await Task.Run(() => copy.SaveAs(file, job.Pages));
            status.Report($"Sende an {job.Printer} …");
            var (exit, _, err) = await Cups.RunAsync("lp", Cups.LpArguments(job.Printer, job.Copies, job.Collate, job.Landscape, title, file));
            if (exit != 0) throw new PrintException($"Der Drucker „{job.Printer}“ hat den Auftrag abgelehnt:\n{err.Trim()}");
            return PrintOutcome.Printed;
        }
        catch (Win32Exception)
        {
            throw new PrintException("Das Programm „lp“ (CUPS) wurde nicht gefunden.");
        }
        finally
        {
            try { File.Delete(file); } catch { /* lp hat die Datei bereits übernommen */ }
        }
    }
}
