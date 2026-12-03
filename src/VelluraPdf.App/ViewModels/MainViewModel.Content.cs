using VelluraPdf.App.Services;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>Bilder und Text als festen Seiteninhalt einfügen.</summary>
public sealed partial class MainViewModel
{
    /// <summary>
    /// Bild wählen und einfügen. Mit aufgezogenem Bereich wird es seitenverhältnistreu hineingesetzt, sonst in
    /// natürlicher Größe (96 dpi) an <paramref name="area"/>.X0/Y0 – höchstens halb so groß wie die Seite.
    /// </summary>
    public async Task InsertImageAsync(int page, PdfRect area, bool sized)
    {
        if (Dialogs is null || !CanEdit || page >= Session.Pages.Count) return;
        if (await Dialogs.PickImageFileAsync() is not { } path) return;

        RasterImage image;
        try
        {
            image = await Task.Run(() => ImageLoader.Load(path));
        }
        catch (Exception e)
        {
            // InvalidDataException bringt eine verständliche Meldung mit; sonst z. B. Speichermangel beim Skalieren
            await Dialogs.ShowErrorAsync("Bild kann nicht eingefügt werden",
                e is InvalidDataException ? e.Message : $"„{Path.GetFileName(path)}“ konnte nicht gelesen werden: {e.Message}");
            return;
        }

        var info = Session.Pages[page];
        double aspect = (double)image.Width / image.Height, w, h;
        if (sized)
        {
            (w, h) = area.Width / area.Height > aspect ? (area.Height * aspect, area.Height) : (area.Width, area.Width / aspect);
        }
        else
        {
            (w, h) = (image.Width * 0.75, image.Height * 0.75); // 96 dpi -> Punkte
            double f = Math.Min(1, Math.Min(info.Width * 0.5 / w, info.Height * 0.5 / h));
            (w, h) = (w * f, h * f);
        }
        double x = Math.Clamp(area.X0, 0, Math.Max(0, info.Width - w)), y = Math.Clamp(area.Y0, 0, Math.Max(0, info.Height - h));
        _keepPageAfterEdit = CurrentPage;
        await Session.Execute(new InsertImageCommand(page, image, new PdfRect(x, y, x + w, y + h)));
        StatusText = "Bild eingefügt – es ist jetzt fester Bestandteil der Seite (Strg+Z macht das rückgängig)";
    }

    /// <summary>Text als festen Seiteninhalt in der aktuellen Farbe und Schriftgröße einfügen.</summary>
    public async Task InsertTextAsync(int page, PdfPoint at)
    {
        if (Dialogs is null || !CanEdit) return;
        var text = await Dialogs.AskTextAsync("Text einfügen", "Dieser Text wird fester Bestandteil der Seite (wie gedruckt):", "", "Einfügen");
        if (string.IsNullOrWhiteSpace(text) || !await CheckStandardFontAsync(text)) return;
        _keepPageAfterEdit = CurrentPage;
        await Session.Execute(new InsertTextCommand(page, text.TrimEnd(), at, FontSize, PdfColor.FromHex(PenColor), StandardFont.Helvetica));
        StatusText = "Text eingefügt – Strg+Z macht das rückgängig";
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void SetFontSize(string size) => FontSize = double.Parse(size, System.Globalization.CultureInfo.InvariantCulture);
}
