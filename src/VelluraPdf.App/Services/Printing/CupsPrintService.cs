using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.Core;

namespace VelluraPdf.App.Services.Printing;

/// <summary>Druckauswahl des eigenen Dialogs (Seiten 0-basiert, aufsteigend).</summary>
public sealed record CupsChoice(string Printer, IReadOnlyList<int> Pages, int Copies);

/// <summary>Aufrufe des CUPS-Drucksystems (Linux, macOS) – Ausgabe-Parser und Argumente sind ohne CUPS testbar.</summary>
public static class Cups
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

    /// <summary>Argumente für <c>lp</c>: Drucker, Kopien (sortiert), auf Papier einpassen, Titel, Datei.</summary>
    public static IReadOnlyList<string> LpArguments(string printer, int copies, string title, string file)
    {
        var args = new List<string> { "-d", printer, "-n", Math.Max(1, copies).ToString(System.Globalization.CultureInfo.InvariantCulture) };
        if (copies > 1) args.AddRange(["-o", "collate=true"]);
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

/// <summary>Drucken unter Linux/macOS: eigener Dialog, die Druckfassung geht als PDF an <c>lp</c> (CUPS).</summary>
public sealed class CupsPrintService(Window owner) : IPrintService
{
    public async Task<PrintOutcome> PrintAsync(PrintRequest request)
    {
        IReadOnlyList<string> printers;
        string? preferred;
        try
        {
            var list = await Cups.RunAsync("lpstat", ["-e"]);
            if (list.Exit != 0) list = await Cups.RunAsync("lpstat", ["-a"]);
            printers = Cups.ParseDestinations(list.Out);
            preferred = Cups.ParseDefault((await Cups.RunAsync("lpstat", ["-d"])).Out);
        }
        catch (Win32Exception)
        {
            throw new PrintException("Das Drucksystem CUPS wurde nicht gefunden (Programm „lpstat“ fehlt).\n\nUnter Linux z. B. das Paket „cups-client“ installieren.");
        }
        if (printers.Count == 0) throw new PrintException("Es ist kein Drucker eingerichtet.\n\nBitte zuerst in den Systemeinstellungen einen Drucker hinzufügen.");

        var choice = await new CupsPrintDialog(request.PageCount, request.CurrentPage, printers, preferred).ShowAsync(owner);
        if (choice is null) return PrintOutcome.Cancelled;

        var file = Path.Combine(Path.GetTempPath(), $"VelluraPDF-Druck-{Guid.NewGuid():N}.pdf");
        try
        {
            request.Status.Report("Druckfassung wird erstellt …");
            await request.WithPrintCopy(choice.Pages, copy => copy.SaveAs(file));
            request.Status.Report($"Sende an {choice.Printer} …");
            var (exit, _, err) = await Cups.RunAsync("lp", Cups.LpArguments(choice.Printer, choice.Copies, request.Title, file));
            if (exit != 0) throw new PrintException($"Der Drucker „{choice.Printer}“ hat den Auftrag abgelehnt:\n{err.Trim()}");
            return PrintOutcome.Printed;
        }
        catch (Win32Exception)
        {
            throw new PrintException("Das Programm „lp“ (CUPS) wurde nicht gefunden.");
        }
        catch (Exception e) when (e is not PrintException)
        {
            throw new PrintException($"Drucken fehlgeschlagen:\n{e.Message}", e);
        }
        finally
        {
            try { File.Delete(file); } catch { /* lp hat die Datei bereits übernommen */ }
        }
    }
}

/// <summary>Druckdialog für CUPS: Drucker, Seiten (alle / aktuelle / Bereich), Kopien.</summary>
public sealed class CupsPrintDialog
{
    private readonly Window _window;
    private readonly ComboBox _printer;
    private readonly RadioButton _all, _current, _range;
    private readonly TextBox _ranges;
    private readonly NumericUpDown _copies;
    private readonly TextBlock _hint;
    private readonly Button _ok;
    private readonly int _pageCount, _currentPage;
    private CupsChoice? _result;

    public CupsPrintDialog(int pageCount, int currentPage, IReadOnlyList<string> printers, string? preferred)
    {
        _pageCount = pageCount;
        _currentPage = currentPage;
        _window = DialogService.CreateDialogWindow("Drucken", 440);

        var body = new StackPanel { Margin = new Thickness(24, 22, 24, 20), Spacing = 12 };
        body.Children.Add(new TextBlock { Text = "Drucken", FontSize = 17, FontWeight = FontWeight.SemiBold });

        _printer = new ComboBox { ItemsSource = printers, HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 13.5 };
        _printer.SelectedItem = preferred is not null && printers.Contains(preferred) ? preferred : printers[0];
        body.Children.Add(new StackPanel { Spacing = 6, Children = { Label("Drucker"), _printer } });

        _all = new RadioButton { Content = $"Alle Seiten ({pageCount})", GroupName = "printPages", IsChecked = true, FontSize = 13.5 };
        _current = new RadioButton { Content = $"Aktuelle Seite ({currentPage + 1})", GroupName = "printPages", FontSize = 13.5 };
        _range = new RadioButton { Content = "Seiten:", GroupName = "printPages", FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        _ranges = new TextBox { PlaceholderText = "z. B. 1-3, 5, 8-", FontSize = 13.5, Width = 220, Margin = new Thickness(8, 0, 0, 0) };
        _ranges.GotFocus += (_, _) => _range.IsChecked = true;
        _ranges.TextChanged += (_, _) => Update();
        foreach (var rb in new[] { _all, _current, _range }) rb.IsCheckedChanged += (_, _) => Update();
        var rangeRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { _range, _ranges } };
        _hint = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        body.Children.Add(new StackPanel { Spacing = 4, Children = { Label("Seiten"), _all, _current, rangeRow, _hint } });

        _copies = new NumericUpDown { Minimum = 1, Maximum = 999, Increment = 1, Value = 1, FormatString = "0", Width = 140, HorizontalAlignment = HorizontalAlignment.Left, FontSize = 13.5 };
        body.Children.Add(new StackPanel { Spacing = 6, Children = { Label("Kopien"), _copies } });

        _ok = new Button { Content = "Drucken", MinWidth = 110, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8), IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { _result = Build(); if (_result is not null) _window.Close(); };
        var cancel = new Button { Content = "Abbrechen", MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8), IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => _window.Close();
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), Children = { _ok, cancel } });

        _window.Content = body;
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        Update();
    }

    public async Task<CupsChoice?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }

    private IReadOnlyList<int> Pages()
    {
        if (_current.IsChecked == true) return [_currentPage];
        if (_range.IsChecked == true) return PageRanges.ParseFlat(_ranges.Text, _pageCount).Distinct().Order().ToArray();
        return Enumerable.Range(0, _pageCount).ToArray();
    }

    private CupsChoice? Build()
    {
        try { return new CupsChoice((string)_printer.SelectedItem!, Pages(), (int)(_copies.Value ?? 1)); }
        catch (FormatException) { return null; }
    }

    private void Update()
    {
        string? error = null;
        int count = 0;
        try { count = Pages().Count; if (count == 0) error = "Bitte mindestens eine Seite angeben."; }
        catch (FormatException e) { error = e.Message; }
        _hint.Text = error ?? $"{count} {(count == 1 ? "Seite wird" : "Seiten werden")} gedruckt, passend aufs Papier verkleinert.";
        if (error != null) _hint.Foreground = new SolidColorBrush(Color.Parse("#D13438"));
        else _hint.ClearValue(TextBlock.ForegroundProperty);
        _ok.IsEnabled = error is null;
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12.5, FontWeight = FontWeight.SemiBold };
}
