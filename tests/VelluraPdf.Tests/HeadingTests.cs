using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Textzeilen mit Schriftgröße (Engine) und Überschriften-Erkennung (Core).</summary>
public sealed class HeadingTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();
    public void Dispose() => _tmp.Dispose();

    private string CreateReport() => TestPdf.CreateReport(_tmp.File("bericht.pdf"));

    [Fact]
    public void Text_lines_report_effective_font_size_and_bold()
    {
        var path = TestPdf.CreateWithContent(_tmp.File("p.pdf"),
            "BT /F2 1 Tf 24 0 0 24 72 760 Tm (Kapitel Eins) Tj ET BT /F1 11 Tf 72 720 Td (Fliesstext hier) Tj ET");
        using var doc = _engine.Open(path).Document;
        var lines = doc.GetTextLines(0);
        Assert.Equal(2, lines.Count);
        Assert.Equal(("Kapitel Eins", 24.0, true), (lines[0].Text, lines[0].FontSize, lines[0].Bold));
        Assert.Equal(("Fliesstext hier", 11.0, false), (lines[1].Text, lines[1].FontSize, lines[1].Bold));
        Assert.InRange(lines[0].Bounds.Y0, 50, 82);   // Anzeige-Koordinaten: oben = klein
        Assert.True(lines[1].Bounds.Y0 > lines[0].Bounds.Y1);
    }

    [Fact]
    public void Text_lines_split_at_column_gaps_but_not_after_numbers()
    {
        var path = TestPdf.CreateWithContent(_tmp.File("spalten.pdf"),
            "BT /F2 14 Tf 72 760 Td (2) Tj 40 0 Td (Ergebnisse) Tj ET "
            + "BT /F1 10 Tf 72 700 Td (Linke Spalte Text) Tj 240 0 Td (Rechte Spalte Text) Tj ET");
        using var doc = _engine.Open(path).Document;
        Assert.Equal(["2 Ergebnisse", "Linke Spalte Text", "Rechte Spalte Text"], doc.GetTextLines(0).Select(l => l.Text));
    }

    private IReadOnlyList<IReadOnlyList<TextLine>> Lines(string path)
    {
        using var doc = _engine.Open(path).Document;
        return Enumerable.Range(0, doc.PageCount).Select(doc.GetTextLines).ToList();
    }

    [Fact]
    public void Headings_get_levels_by_size_and_skip_headers_and_page_numbers()
    {
        var pages = Lines(CreateReport());
        Assert.Equal(11, HeadingPlanner.BodySize(pages));

        var headings = HeadingPlanner.Detect(pages, new HeadingOptions(MaxLevels: 3, IncludeBold: true));
        Assert.Equal(
        [
            (0, "1 Einleitung", 0), (1, "1.1 Ziele", 0), (1, "1.2 Vorgehen und Methoden fuer die Auswertung", 1),
            (2, "Hinweis zur Methode", 1), (0, "2 Ergebnisse", 2),
        ], headings.Select(h => (h.Level, h.Title, h.PageIndex)));

        // ohne Fettdruck in Textgröße und mit nur einer Ebene
        Assert.DoesNotContain(HeadingPlanner.Detect(pages, new HeadingOptions(3, IncludeBold: false)), h => h.Title.StartsWith("Hinweis"));
        Assert.Equal(["1 Einleitung", "2 Ergebnisse"], HeadingPlanner.Detect(pages, new HeadingOptions(1)).Select(h => h.Title));
    }

    [Fact]
    public void Outline_is_nested_and_points_at_the_heading()
    {
        var pages = Lines(CreateReport());
        var outline = HeadingPlanner.BuildOutline(HeadingPlanner.Detect(pages, new HeadingOptions()));
        Assert.Equal(["1 Einleitung", "2 Ergebnisse"], outline.Select(o => o.Title));
        Assert.Equal(["1.1 Ziele", "1.2 Vorgehen und Methoden fuer die Auswertung"], outline[0].Children.Select(o => o.Title));
        Assert.Equal("Hinweis zur Methode", Assert.Single(outline[0].Children[1].Children).Title);
        Assert.Equal(1, outline[0].Children[1].PageIndex);
        Assert.InRange(outline[0].Top!.Value, 50, 80);

        // Ebene ohne übergeordnete Überschrift rückt nach oben
        var loose = HeadingPlanner.BuildOutline([new Heading(1, "Vorwort", 0, 10), new Heading(0, "Teil A", 1, 10), new Heading(2, "Detail", 1, 50)]);
        Assert.Equal(["Vorwort", "Teil A"], loose.Select(o => o.Title));
        Assert.Equal("Detail", Assert.Single(loose[1].Children).Title);
    }

    [Fact]
    public void Undoable_set_outline_with_generated_bookmarks()
    {
        var path = CreateReport();
        var outline = HeadingPlanner.BuildOutline(HeadingPlanner.Detect(Lines(path), new HeadingOptions()));
        using var doc = _engine.Open(path).Document;
        var cmd = new SetOutlineCommand(outline, "x");
        cmd.Do(doc);
        var saved = _tmp.File("mit.pdf");
        doc.Save(saved);
        using var reopened = _engine.Open(saved).Document;
        var read = reopened.GetOutline();
        Assert.Equal(["1 Einleitung", "2 Ergebnisse"], read.Select(o => o.Title));
        Assert.Equal(2, read[1].PageIndex);
        cmd.Undo(doc);
        Assert.Empty(doc.GetOutline());
    }

    /// <summary>
    /// Aufbau wie ein Übungsheft: Anschreiben als fetter Absatz in 12 pt, Kapitel 14 pt fett, Übungstitel 9,5 pt fett (kleiner als der
    /// Fließtext) oft ganz oben an derselben Stelle, Kopfzeile mit Kapitelnummer und Fußzeile mit Seitenzahl.
    /// </summary>
    [Fact]
    public void Workbook_bold_paragraphs_are_skipped_and_small_bold_titles_found()
    {
        static string Page(int n, string content) =>
            $"BT /F1 9.5 Tf 72 792 Td (Looking for a job {n}) Tj ET BT /F1 8 Tf 72 40 Td (ETEST/H {n}) Tj ET " + content;
        static string Bold(double y, string text) => $"BT /F2 12 Tf 72 {y} Td ({text}) Tj ET ";
        static string Exercise(double y, string nr) =>
            $"BT /F2 9.5 Tf 72 {y} Td (Exercise {nr}:) Tj ET BT /F1 11.5 Tf 72 {y - 18} Td (Say if these statements are true or false, please.) Tj ET ";
        var path = TestPdf.CreateWithContent(_tmp.File("heft.pdf"),
            Bold(780, "Liebe Interessentin, lieber Interessent,")
                + Bold(750, "mit unserem kostenlosen Test hast du die Moeglichkeit, deine Kenntnisse")
                + Bold(735, "schon vor dem Start zu ueberpruefen und bei Bedarf aufzufrischen.")
                + Bold(720, "Plane fuer die Bearbeitung etwa 90 Minuten ein.") + Bold(690, "Dein Team"),
            Page(1, "BT /F2 14 Tf 72 750 Td (1 Looking for a job) Tj ET " + TestPdf.Body(720) + TestPdf.Body(706) + Exercise(670, "1.1")
                    + "BT /F2 11.5 Tf 72 600 Td (continuous.) Tj ET " + TestPdf.Body(580)),
            Page(2, Exercise(760, "1.2") + TestPdf.Body(720) + TestPdf.Body(706) + Exercise(650, "1.3") + TestPdf.Body(610)),
            Page(3, Exercise(760, "1.4") + TestPdf.Body(720) + TestPdf.Body(706)),
            Page(4, Exercise(760, "1.5") + TestPdf.Body(720) + "BT /F2 14 Tf 72 650 Td (2 A pleasant surprise) Tj ET " + TestPdf.Body(620)));
        var headings = HeadingPlanner.Detect(Lines(path), new HeadingOptions());
        Assert.Equal(
        [
            (0, "1 Looking for a job", 1), (1, "Exercise 1.1", 1), (1, "Exercise 1.2", 2), (1, "Exercise 1.3", 2),
            (1, "Exercise 1.4", 3), (1, "Exercise 1.5", 4), (0, "2 A pleasant surprise", 4),
        ], headings.Select(h => (h.Level, h.Title, h.PageIndex)));
        Assert.Equal(2, HeadingPlanner.Detect(Lines(path), new HeadingOptions(IncludeBold: false)).Count);
    }
}
