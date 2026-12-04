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

    /// <summary>Werte einer Option aus <c>lpoptions -p NAME -l</c> („Name/Text: A *B C“); Voreinstellung mit *.</summary>
    private static (IReadOnlyList<string> Values, string? Default) Option(string output, params string[] names)
    {
        foreach (var name in names)
        {
            var line = output.Split('\n').FirstOrDefault(l => l.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase) || l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase));
            if (line is null) continue;
            int colon = line.IndexOf(':');
            var tokens = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var values = tokens.Select(t => t.TrimStart('*')).ToArray();
            var def = tokens.FirstOrDefault(t => t.StartsWith('*'))?[1..];
            return (values, def);
        }
        return ([], null);
    }

    /// <summary>Papierformate, Farbe und Duplex aus <c>lpoptions -p NAME -l</c>.</summary>
    public static PrinterCapabilities ParseCapabilities(string output)
    {
        var (papers, defPaper) = Option(output, "PageSize", "media");
        var (colors, defColor) = Option(output, "ColorModel", "print-color-mode");
        var (duplex, _) = Option(output, "Duplex", "sides");
        bool color = colors.Any(c => !IsGray(c));
        bool mono = !color || (defColor is not null && IsGray(defColor));
        bool canDuplex = duplex.Any(d => d.Contains("NoTumble", StringComparison.OrdinalIgnoreCase) || d.Contains("two-sided", StringComparison.OrdinalIgnoreCase));
        return new PrinterCapabilities(
            papers.Select(p => new PaperInfo(p, PaperName(p))).DistinctBy(p => p.Id).ToArray(),
            defPaper, color || colors.Count == 0, mono && colors.Count > 0, canDuplex);
    }

    private static bool IsGray(string value) =>
        value.Contains("gray", StringComparison.OrdinalIgnoreCase) || value.Contains("grey", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("mono", StringComparison.OrdinalIgnoreCase) || value.Equals("KGray", StringComparison.OrdinalIgnoreCase);

    /// <summary>Lesbarer Name eines Formats, z. B. <c>iso_a4_210x297mm</c> → „A4“.</summary>
    public static string PaperName(string id)
    {
        var parts = id.Split('_');
        if (parts.Length >= 3) return parts[1].ToUpperInvariant() is var n && n.Length <= 3 ? n : char.ToUpper(parts[1][0]) + parts[1][1..];
        return id;
    }

    /// <summary>Größe eines Papierformats in Punkten (Hochformat), z. B. <c>A4</c>, <c>Letter</c>, <c>iso_a4_210x297mm</c>. Unbekannt: A4.</summary>
    public static (double Width, double Height) PaperSize(string? id)
    {
        var token = id?.Trim().ToLowerInvariant();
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
            "a6" => (298, 420),
            "b5" => (499, 709),
            _ => A4,
        };
    }

    /// <summary>Voreingestelltes Papierformat aus <c>lpoptions -p NAME -l</c>.</summary>
    public static (double Width, double Height) ParsePaperSize(string output) => PaperSize(Option(output, "PageSize", "media").Default);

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

    /// <summary>Argumente für <c>lp</c>: Drucker, Kopien, Papier, Farbe, Duplex, Seiten pro Blatt, Skalierung, Titel, Datei.</summary>
    public static IReadOnlyList<string> LpArguments(PrintJob job, string title, string file)
    {
        var s = job.Settings;
        var args = new List<string> { "-d", s.Printer, "-n", Math.Max(1, job.Copies).ToString(CultureInfo.InvariantCulture) };
        void O(string option) => args.AddRange(["-o", option]);
        if (job.Copies > 1 && (job.Collate || s.Duplex != DuplexMode.Off)) O("collate=true");
        if (s.Landscape) O("landscape");
        if (s.Paper is not null) O($"media={s.Paper}");
        if (s.Monochrome) O("print-color-mode=monochrome");
        O(s.Duplex switch { DuplexMode.LongEdge => "sides=two-sided-long-edge", DuplexMode.ShortEdge => "sides=two-sided-short-edge", _ => "sides=one-sided" });
        if (job.Layout.PagesPerSheet > 1) O($"number-up={job.Layout.PagesPerSheet}");
        else switch (job.Layout.Scaling)
        {
            case PrintScaling.Fit: O("print-scaling=fit"); break;
            case PrintScaling.Custom: O("print-scaling=none"); O($"natural-scaling={job.Layout.CustomPercent}"); break;
            default: O("fit-to-page"); break;
        }
        args.AddRange(["-t", title, "--", file]);
        return args;
    }

    /// <summary>Zeitlimit für Abfragen an CUPS – ein hängender Druckdienst darf den Dialog nicht blockieren.</summary>
    public static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Programm ausführen; liefert Exitcode und Ausgaben. Wirft <see cref="Win32Exception"/>, wenn es fehlt, und
    /// <see cref="PrintException"/>, wenn es nicht innerhalb von <paramref name="timeout"/> fertig wird (es wird dann beendet).
    /// </summary>
    public static async Task<(int Exit, string Out, string Err)> RunAsync(string program, IEnumerable<string> args, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["LC_ALL"] = "C"; // englische, parsbare Ausgaben
        using var p = Process.Start(psi) ?? throw new Win32Exception($"{program} konnte nicht gestartet werden.");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeout ?? QueryTimeout);
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* schon beendet */ }
            throw new PrintException($"Das Drucksystem antwortet nicht („{program}“ wurde nach {(int)(timeout ?? QueryTimeout).TotalSeconds} s abgebrochen).");
        }
        return (p.ExitCode, await stdout, await stderr);
    }

    /// <summary>
    /// Eigener Ordner für die Druckfassung, nur für den aktuellen Benutzer zugänglich (unter Linux/macOS Rechte 700) –
    /// im gemeinsamen <c>/tmp</c> wäre die Datei sonst je nach umask für andere Benutzer lesbar.
    /// </summary>
    public static DirectoryInfo PrivateTempDirectory() => Directory.CreateTempSubdirectory("VelluraPDF-Druck-");
}

/// <summary>Drucken unter Linux/macOS: die Druckfassung geht als PDF an <c>lp</c> (CUPS).</summary>
public sealed class CupsPrinterBackend : IPrinterBackend
{
    private readonly Dictionary<string, PrinterCapabilities> _caps = [];

    public bool HasPrinterSettings => false;

    public Task<PrinterSettings?> ShowPrinterSettingsAsync(Window owner, PrinterSettings settings) => Task.FromResult<PrinterSettings?>(null);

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

    public async Task<PrinterCapabilities> GetCapabilitiesAsync(string printer)
    {
        if (_caps.TryGetValue(printer, out var caps)) return caps;
        try
        {
            var (exit, output, _) = await Cups.RunAsync("lpoptions", ["-p", printer, "-l"]);
            caps = exit == 0 ? Cups.ParseCapabilities(output) : Cups.ParseCapabilities("");
        }
        catch (Win32Exception)
        {
            caps = Cups.ParseCapabilities("");
        }
        return _caps[printer] = caps;
    }

    public async Task<PaperMetrics> GetPaperAsync(PrinterSettings settings)
    {
        var caps = await GetCapabilitiesAsync(settings.Printer);
        return Cups.Metrics(Cups.PaperSize(settings.Paper ?? caps.DefaultPaper), settings.Landscape);
    }

    public async Task<PrintOutcome> PrintAsync(PrintJob job, IPrintDocument copy, string title, IProgress<string> status)
    {
        var folder = Cups.PrivateTempDirectory();
        var file = Path.Combine(folder.FullName, "Druckfassung.pdf");
        try
        {
            status.Report("Druckfassung wird erstellt …");
            await Task.Run(() => copy.SaveAs(file, job.Pages));
            status.Report($"Sende an {job.Settings.Printer} …");
            var (exit, _, err) = await Cups.RunAsync("lp", Cups.LpArguments(job, title, file), TimeSpan.FromMinutes(2));
            if (exit != 0) throw new PrintException($"Der Drucker „{job.Settings.Printer}“ hat den Auftrag abgelehnt:\n{err.Trim()}");
            return PrintOutcome.Printed;
        }
        catch (Win32Exception)
        {
            throw new PrintException("Das Programm „lp“ (CUPS) wurde nicht gefunden.");
        }
        finally
        {
            try { folder.Delete(recursive: true); } catch { /* lp hat die Datei bereits übernommen */ }
        }
    }
}
