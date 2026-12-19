using System.Globalization;
using System.Text.RegularExpressions;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Links beim Reduzieren erhalten: PDFium entfernt mit <c>FPDFPage_Flatten</c> alle Anmerkungen der Seite, auch
/// Links (selbst versteckte). Vorher nimmt <see cref="Detach"/> die Link-Verweise aus den <c>/Annots</c> der Seiten und
/// parkt sie im Katalog unter <c>/VelluraKeptLinks</c> (damit die Objekte erreichbar bleiben); danach hängt
/// <see cref="Reattach"/> genau diese Objekte wieder an und entfernt den Schlüssel.
/// </summary>
internal static class PdfFlattenLinks
{
    private const string Key = "VelluraKeptLinks";

    public static byte[] Detach(byte[] pdf, int pageCount, IReadOnlyCollection<int> pages)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            var (root, catalog) = Catalog(file);
            var pageRefs = PdfOutlineWriter.PageRefs(file, pageCount, Fail);
            var bodies = new Dictionary<int, string>();
            var held = new List<string>();
            foreach (int index in pages.Order())
            {
                if (!PdfSyntax.TryReference(pageRefs[index], out int pageNum, out _)) continue;
                var page = PdfSyntax.ParseDict(file.Body(pageNum) ?? throw Fail());
                int i = page.FindIndex(e => e.Key == "Annots");
                if (i < 0) continue;
                bool indirect = PdfSyntax.TryReference(page[i].Value, out int arrNum, out _);
                var array = indirect ? file.Body(arrNum) ?? "[]" : page[i].Value;
                var links = PdfObjectFile.ReferencesWithGen(array).Where(r => IsLink(file, r.Num)).ToList();
                if (links.Count == 0) continue;
                foreach (var (num, gen) in links) array = WithoutReference(array, num, gen);
                if (indirect) bodies[arrNum] = array;
                else
                {
                    page[i] = ("Annots", array);
                    bodies[pageNum] = PdfSyntax.BuildDict(page);
                }
                held.Add(string.Create(CultureInfo.InvariantCulture, $"/P{index} [{string.Join(' ', links.Select(r => $"{r.Num} {r.Gen} R"))}]"));
            }
            if (held.Count == 0) return pdf;
            catalog.RemoveAll(e => e.Key == Key);
            catalog.Add((Key, "<< " + string.Join(' ', held) + " >>"));
            bodies[root] = PdfSyntax.BuildDict(catalog);
            return file.Write(bodies);
        }
        catch (FormatException) { throw Fail(); }
    }

    public static byte[] Reattach(byte[] pdf, int pageCount)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            var (root, catalog) = Catalog(file);
            if (catalog.FirstOrDefault(e => e.Key == Key).Value is not { } heldValue) return pdf;
            var pageRefs = PdfOutlineWriter.PageRefs(file, pageCount, Fail);
            var bodies = new Dictionary<int, string>();
            foreach (var (pageKey, refs) in PdfSyntax.ParseDict(heldValue))
            {
                if (!pageKey.StartsWith('P') || !int.TryParse(pageKey[1..], NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                    || index >= pageRefs.Count || !PdfSyntax.TryReference(pageRefs[index], out int pageNum, out _)) throw Fail();
                var links = string.Join(' ', PdfObjectFile.ReferencesWithGen(refs).Select(r => $"{r.Num} {r.Gen} R"));
                var page = PdfSyntax.ParseDict(bodies.TryGetValue(pageNum, out var b) ? b : file.Body(pageNum) ?? throw Fail());
                int i = page.FindIndex(e => e.Key == "Annots");
                if (i < 0) page.Add(("Annots", "[" + links + "]"));
                else if (PdfSyntax.TryReference(page[i].Value, out int arrNum, out _))
                {
                    bodies[arrNum] = Append(file.Body(arrNum) ?? "[]", links);
                    continue;
                }
                else page[i] = ("Annots", Append(page[i].Value, links));
                bodies[pageNum] = PdfSyntax.BuildDict(page);
            }
            catalog.RemoveAll(e => e.Key == Key);
            bodies[root] = PdfSyntax.BuildDict(catalog);
            return file.Write(bodies);
        }
        catch (FormatException) { throw Fail(); }
    }

    private static (int Root, List<(string Key, string Value)> Catalog) Catalog(PdfObjectFile file)
    {
        var trailer = PdfSyntax.ParseDict(file.Trailer);
        if (!PdfSyntax.TryReference(trailer.FirstOrDefault(e => e.Key == "Root").Value ?? "", out int root, out _)) throw Fail();
        return (root, PdfSyntax.ParseDict(file.Body(root) ?? throw Fail()));
    }

    private static bool IsLink(PdfObjectFile file, int num) =>
        file.Body(num) is { } body && body.TrimStart().StartsWith("<<", StringComparison.Ordinal)
        && PdfSyntax.ParseDict(body).FirstOrDefault(e => e.Key == "Subtype").Value?.Trim() == "/Link";

    /// <summary>Verweis aus einem Array streichen, ohne andere Einträge (auch direkte Wörterbücher) anzufassen.</summary>
    private static string WithoutReference(string array, int num, int gen) =>
        Regex.Replace(array, $@"(?<![\d.]){num}\s+{gen}\s+R(?![A-Za-z])", "");

    private static string Append(string array, string refs)
    {
        var a = array.Trim();
        return a.EndsWith(']') ? a[..^1].TrimEnd() + " " + refs + "]" : "[" + refs + "]";
    }

    private static PdfEditException Fail() => new(Strings.Flatten_LinksLost);
}
