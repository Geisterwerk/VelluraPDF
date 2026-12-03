using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Entfernt aus einer von PDFium geschriebenen Datei alle Objekte, die vom Trailer aus nicht mehr erreichbar sind.
/// PDFium schreibt beim Speichern auch verwaiste Objekte (z. B. gelöschte Anmerkungen oder alte Seitenbilder) –
/// nach dem Schwärzen dürfen die nicht in der Datei bleiben.
/// </summary>
internal static partial class PdfGarbage
{
    [GeneratedRegex(@"(\d+)\s+(\d+)\s+R(?![A-Za-z])")]
    private static partial Regex Reference();

    [GeneratedRegex(@"(\d{10})\s(\d{5})\s([nf])")]
    private static partial Regex XrefEntry();

    [GeneratedRegex(@">>\s*stream\r?\n")]
    private static partial Regex StreamStart();

    [GeneratedRegex(@"/Length\s+(\d+)(?!\s+\d+\s+R)")]
    private static partial Regex DirectLength();

    public static byte[] Collect(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        int sx = text.LastIndexOf("startxref", StringComparison.Ordinal);
        if (sx < 0) throw Fail();
        var xrefOffset = int.Parse(Regex.Match(text[(sx + 9)..], @"\d+").Value, CultureInfo.InvariantCulture);
        if (xrefOffset <= 0 || xrefOffset >= pdf.Length || !text.AsSpan(xrefOffset).StartsWith("xref")) throw Fail();
        int trailer = text.IndexOf("trailer", xrefOffset, StringComparison.Ordinal);
        if (trailer < 0 || trailer > sx) throw Fail();

        // Querverweistabelle: Abschnitte „erste Anzahl“, darunter je Objekt ein Eintrag
        var offsets = new Dictionary<int, int>();
        var lines = text[(xrefOffset + 4)..trailer].Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        int next = 0;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            var entry = XrefEntry().Match(line);
            if (entry.Success && line.Length >= 18)
            {
                if (entry.Groups[3].Value == "n") offsets[next] = int.Parse(entry.Groups[1].Value, CultureInfo.InvariantCulture);
                next++;
            }
            else
            {
                var head = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (head.Length != 2) throw Fail();
                next = int.Parse(head[0], CultureInfo.InvariantCulture);
            }
        }
        if (offsets.Count == 0) throw Fail();

        // Objekt i reicht bis zum Beginn des nächsten Objekts bzw. der Tabelle.
        var ordered = offsets.OrderBy(kv => kv.Value).ToList();
        var spans = new Dictionary<int, (int Start, int End)>();
        for (int k = 0; k < ordered.Count; k++)
        {
            int end = k + 1 < ordered.Count ? ordered[k + 1].Value : xrefOffset;
            if (ordered[k].Value <= 0 || end <= ordered[k].Value) throw Fail();
            spans[ordered[k].Key] = (ordered[k].Value, end);
        }

        var trailerDict = text[(trailer + 7)..sx].Trim();
        var reachable = new HashSet<int>();
        var todo = new Stack<int>(References(trailerDict));
        while (todo.Count > 0)
        {
            int n = todo.Pop();
            if (!reachable.Add(n) || !spans.TryGetValue(n, out var span)) continue;
            foreach (var r in References(WithoutStreamData(text, span.Start, span.End))) todo.Push(r);
        }

        using var ms = new MemoryStream(pdf.Length);
        int first = ordered[0].Value;
        ms.Write(pdf, 0, first);
        var newOffsets = new Dictionary<int, long>();
        foreach (var (num, _) in ordered)
        {
            if (!reachable.Contains(num)) continue;
            var span = spans[num];
            newOffsets[num] = ms.Position;
            ms.Write(pdf, span.Start, span.End - span.Start);
        }
        int size = Math.Max(next, offsets.Keys.Max() + 1);
        long xref = ms.Position;
        var sb = new StringBuilder();
        sb.Append("xref\r\n0 ").Append(size).Append("\r\n");
        for (int i = 0; i < size; i++)
        {
            if (newOffsets.TryGetValue(i, out var at)) sb.Append(at.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n\r\n");
            else sb.Append(i == 0 ? "0000000000 65535 f\r\n" : "0000000000 00001 f\r\n");
        }
        sb.Append("trailer\r\n").Append(trailerDict).Append("\r\nstartxref\r\n").Append(xref).Append("\r\n%%EOF\r\n");
        ms.Write(Encoding.Latin1.GetBytes(sb.ToString()));
        return ms.ToArray();
    }

    private static IEnumerable<int> References(string s) =>
        Reference().Matches(s).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));

    /// <summary>Objekttext ohne Stream-Daten (Binärdaten könnten zufällig wie Verweise aussehen).</summary>
    private static string WithoutStreamData(string text, int start, int end)
    {
        var obj = text[start..end];
        var stream = StreamStart().Match(obj);
        if (!stream.Success) return obj;
        var length = DirectLength().Match(obj, 0, stream.Index);
        if (!length.Success) return obj; // Länge indirekt: lieber zu viel behalten
        int dataEnd = Math.Min(obj.Length, stream.Index + stream.Length + int.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture));
        return obj[..(stream.Index + stream.Length)] + obj[dataEnd..];
    }

    private static PdfSaveException Fail() =>
        new("Das geschwärzte Dokument konnte nicht sicher bereinigt werden. Es wurde nicht gespeichert.");
}
