using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Eine von PDFium vollständig geschriebene Datei (eine klassische Querverweistabelle, Objekte nicht komprimiert):
/// Objekte lesen, ersetzen und ergänzen und die Datei neu schreiben – dabei nur Objekte, die vom Trailer aus
/// erreichbar sind. Passt die Datei nicht zu diesem Aufbau, wird nichts geraten, sondern abgebrochen.
/// </summary>
internal sealed partial class PdfObjectFile
{
    [GeneratedRegex(@"(\d+)\s+(\d+)\s+R(?![A-Za-z])")]
    private static partial Regex Reference();

    [GeneratedRegex(@"(\d{10})\s(\d{5})\s([nf])")]
    private static partial Regex XrefEntry();

    [GeneratedRegex(@">>\s*stream\r?\n")]
    private static partial Regex StreamStart();

    [GeneratedRegex(@"/Length\s+(\d+)(?!\s+\d+\s+R)")]
    private static partial Regex DirectLength();

    [GeneratedRegex(@"^\s*\d+\s+\d+\s+obj\b")]
    private static partial Regex ObjectHeader();

    [GeneratedRegex(@"/Size\s+\d+")]
    private static partial Regex SizeEntry();

    private readonly byte[] _pdf;
    private readonly string _text;
    private readonly int _xrefOffset;
    private readonly List<(int Num, int Start)> _ordered;
    private readonly Dictionary<int, (int Start, int End, int Gen)> _spans = [];
    private readonly Func<Exception> _fail;

    /// <summary>Trailer-Wörterbuch („&lt;&lt; … &gt;&gt;“).</summary>
    public string Trailer { get; }
    /// <summary>Erste freie Objektnummer.</summary>
    public int Size { get; }

    private PdfObjectFile(byte[] pdf, Func<Exception> fail)
    {
        _pdf = pdf;
        _fail = fail;
        _text = Encoding.Latin1.GetString(pdf);
        int sx = _text.LastIndexOf("startxref", StringComparison.Ordinal);
        if (sx < 0) throw fail();
        _xrefOffset = int.Parse(Regex.Match(_text[(sx + 9)..], @"\d+").Value, CultureInfo.InvariantCulture);
        if (_xrefOffset <= 0 || _xrefOffset >= pdf.Length || !_text.AsSpan(_xrefOffset).StartsWith("xref")) throw fail();
        int trailer = _text.IndexOf("trailer", _xrefOffset, StringComparison.Ordinal);
        if (trailer < 0 || trailer > sx) throw fail();

        // Querverweistabelle: Abschnitte „erste Anzahl“, darunter je Objekt ein Eintrag
        var offsets = new Dictionary<int, (int Offset, int Gen)>();
        var lines = _text[(_xrefOffset + 4)..trailer].Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        int next = 0;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            var entry = XrefEntry().Match(line);
            if (entry.Success && line.Length >= 18)
            {
                if (entry.Groups[3].Value == "n")
                    offsets[next] = (int.Parse(entry.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(entry.Groups[2].Value, CultureInfo.InvariantCulture));
                next++;
            }
            else
            {
                var head = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (head.Length != 2) throw fail();
                next = int.Parse(head[0], CultureInfo.InvariantCulture);
            }
        }
        if (offsets.Count == 0) throw fail();

        // Objekt i reicht bis zum Beginn des nächsten Objekts bzw. der Tabelle.
        _ordered = offsets.OrderBy(kv => kv.Value.Offset).Select(kv => (kv.Key, kv.Value.Offset)).ToList();
        for (int k = 0; k < _ordered.Count; k++)
        {
            int end = k + 1 < _ordered.Count ? _ordered[k + 1].Start : _xrefOffset;
            if (_ordered[k].Start <= 0 || end <= _ordered[k].Start) throw fail();
            _spans[_ordered[k].Num] = (_ordered[k].Start, end, offsets[_ordered[k].Num].Gen);
        }

        Trailer = _text[(trailer + 7)..sx].Trim();
        // Weitere Abschnitte (inkrementelle Updates, Querverweis-Streams) kennt dieser Leser nicht.
        if (Trailer.Contains("/Prev", StringComparison.Ordinal) || Trailer.Contains("/XRefStm", StringComparison.Ordinal)) throw fail();
        Size = Math.Max(next, offsets.Keys.Max() + 1);
    }

    public static PdfObjectFile Parse(byte[] pdf, Func<Exception> fail)
    {
        try { return new PdfObjectFile(pdf, fail); }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentException) { throw fail(); }
    }

    public int Generation(int num) => _spans.TryGetValue(num, out var s) ? s.Gen : 0;

    /// <summary>Inhalt des Objekts zwischen „obj“ und „endobj“; null, wenn es das Objekt nicht gibt.</summary>
    public string? Body(int num)
    {
        if (!_spans.TryGetValue(num, out var span)) return null;
        var obj = _text[span.Start..span.End];
        var header = ObjectHeader().Match(obj);
        int end = obj.LastIndexOf("endobj", StringComparison.Ordinal);
        if (!header.Success || end < header.Length) throw _fail();
        return obj[header.Length..end].Trim();
    }

    /// <summary>
    /// Datei neu schreiben: <paramref name="bodies"/> ersetzt vorhandene bzw. ergänzt neue Objekte (Nummer → Inhalt).
    /// Nur vom Trailer aus erreichbare Objekte kommen in die neue Datei. <paramref name="trailer"/> ersetzt das
    /// Trailer-Wörterbuch (z. B. anderes /Info); /Size wird in jedem Fall angepasst.
    /// </summary>
    public byte[] Write(IReadOnlyDictionary<int, string>? bodies = null, string? trailer = null)
    {
        bodies ??= new Dictionary<int, string>();
        int size = Math.Max(Size, bodies.Count == 0 ? 0 : bodies.Keys.Max() + 1);
        trailer = SizeEntry().Replace(trailer ?? Trailer, $"/Size {size}", 1);

        var reachable = new HashSet<int>();
        var todo = new Stack<int>(References(trailer));
        while (todo.Count > 0)
        {
            int n = todo.Pop();
            if (!reachable.Add(n)) continue;
            string? content = bodies.TryGetValue(n, out var b) ? DictPart(b)
                : _spans.TryGetValue(n, out var span) ? WithoutStreamData(span.Start, span.End) : null;
            if (content is null) continue;
            foreach (var r in References(content)) todo.Push(r);
        }

        using var ms = new MemoryStream(_pdf.Length + 4096);
        ms.Write(_pdf, 0, _ordered[0].Start);
        var newOffsets = new Dictionary<int, (long Offset, int Gen)>();
        foreach (var (num, _) in _ordered)
        {
            if (!reachable.Contains(num)) continue;
            var span = _spans[num];
            newOffsets[num] = (ms.Position, span.Gen);
            if (bodies.TryGetValue(num, out var body)) WriteObject(ms, num, span.Gen, body);
            else ms.Write(_pdf, span.Start, span.End - span.Start);
        }
        foreach (var (num, body) in bodies.Where(kv => !_spans.ContainsKey(kv.Key)).OrderBy(kv => kv.Key))
        {
            if (!reachable.Contains(num)) continue;
            newOffsets[num] = (ms.Position, 0);
            WriteObject(ms, num, 0, body);
        }

        long xref = ms.Position;
        var sb = new StringBuilder();
        sb.Append("xref\r\n0 ").Append(size).Append("\r\n");
        for (int i = 0; i < size; i++)
        {
            if (newOffsets.TryGetValue(i, out var at))
                sb.Append(at.Offset.ToString("D10", CultureInfo.InvariantCulture)).Append(' ').Append(at.Gen.ToString("D5", CultureInfo.InvariantCulture)).Append(" n\r\n");
            else sb.Append(i == 0 ? "0000000000 65535 f\r\n" : "0000000000 00001 f\r\n");
        }
        sb.Append("trailer\r\n").Append(trailer).Append("\r\nstartxref\r\n").Append(xref).Append("\r\n%%EOF\r\n");
        ms.Write(Encoding.Latin1.GetBytes(sb.ToString()));
        return ms.ToArray();
    }

    /// <summary>Neue Objekte mit Stream: nur das Wörterbuch nach Verweisen durchsuchen (Binärdaten nicht).</summary>
    private static string DictPart(string body)
    {
        int i = body.IndexOf("stream\r\n", StringComparison.Ordinal);
        return i < 0 ? body : body[..i];
    }

    /// <summary>Nummern aller Objekte der Datei.</summary>
    public IEnumerable<int> Objects => _ordered.Select(o => o.Num);

    /// <summary>Wörterbuch und (noch kodierte) Daten eines Stream-Objekts; false, wenn es keins ist.</summary>
    public bool TryGetStream(int num, out string dict, out byte[] data)
    {
        dict = "";
        data = [];
        try
        {
            if (Body(num) is not { } body) return false;
            int start = 0;
            while (start < body.Length && char.IsWhiteSpace(body[start])) start++;
            if (!body.AsSpan(start).StartsWith("<<")) return false;
            int dictEnd = PdfSyntax.SkipValue(body, start);
            int k = dictEnd;
            while (k < body.Length && body[k] is ' ' or '\t' or '\r' or '\n') k++;
            if (!body.AsSpan(k).StartsWith("stream")) return false;
            k += 6;
            if (k < body.Length && body[k] == '\r') k++;
            if (k < body.Length && body[k] == '\n') k++;
            dict = body[start..dictEnd];
            var lengthValue = PdfSyntax.ParseDict(dict).FirstOrDefault(e => e.Key == "Length").Value;
            if (lengthValue is null) return false;
            if (PdfSyntax.TryReference(lengthValue, out int lenNum, out _)) lengthValue = Body(lenNum);
            if (!int.TryParse(lengthValue?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int length) || length < 0 || k + length > body.Length) return false;
            if (body.IndexOf("endstream", k + length, StringComparison.Ordinal) < 0) return false;
            data = Encoding.Latin1.GetBytes(body, k, length);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Inhalt eines Stream-Objekts für <see cref="Write"/>.</summary>
    public static string StreamBody(IEnumerable<(string Key, string Value)> dict, byte[] data) =>
        PdfSyntax.BuildDict(dict) + "\r\nstream\r\n" + Encoding.Latin1.GetString(data) + "\r\nendstream";

    private static void WriteObject(Stream s, int num, int gen, string body) =>
        s.Write(Encoding.Latin1.GetBytes($"{num} {gen} obj\r\n{body}\r\nendobj\r\n"));

    public static IEnumerable<int> References(string s) =>
        Reference().Matches(s).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));

    /// <summary>Verweise samt Generation („n g R“) in einem Wert, z. B. einem Array.</summary>
    public static IEnumerable<(int Num, int Gen)> ReferencesWithGen(string s) =>
        Reference().Matches(s).Select(m => (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)));

    /// <summary>Objekttext ohne Stream-Daten (Binärdaten könnten zufällig wie Verweise aussehen).</summary>
    private string WithoutStreamData(int start, int end)
    {
        var obj = _text[start..end];
        var stream = StreamStart().Match(obj);
        if (!stream.Success) return obj;
        var length = DirectLength().Match(obj, 0, stream.Index);
        if (!length.Success) return obj; // Länge indirekt: lieber zu viel behalten
        int dataEnd = Math.Min(obj.Length, stream.Index + stream.Length + int.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture));
        return obj[..(stream.Index + stream.Length)] + obj[dataEnd..];
    }
}

/// <summary>Minimaler Leser für PDF-Wörterbücher: Einträge als (Schlüssel, Rohtext des Werts).</summary>
internal static partial class PdfSyntax
{
    [GeneratedRegex(@"^\s*(\d+)\s+(\d+)\s+R\s*$")]
    private static partial Regex SingleReference();

    private static bool IsWhite(char c) => c is ' ' or '\t' or '\r' or '\n' or '\f' or '\0';
    private static bool IsDelimiter(char c) => IsWhite(c) || c is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';

    public static List<(string Key, string Value)> ParseDict(string s)
    {
        int i = SkipWhite(s, 0);
        if (!At(s, i, "<<")) throw new FormatException("Kein Wörterbuch");
        i += 2;
        var entries = new List<(string, string)>();
        while (true)
        {
            i = SkipWhite(s, i);
            if (i >= s.Length) throw new FormatException("Wörterbuch nicht beendet");
            if (At(s, i, ">>")) return entries;
            if (s[i] != '/') throw new FormatException("Schlüssel erwartet");
            int keyEnd = SkipValue(s, i);
            var key = s[(i + 1)..keyEnd];
            int v = SkipWhite(s, keyEnd);
            int vEnd = SkipValue(s, v);
            entries.Add((key, s[v..vEnd]));
            i = vEnd;
        }
    }

    /// <summary>Elemente eines Arrays als Rohtext (Verweise „n g R“ zählen als ein Element).</summary>
    public static List<string> ParseArray(string s)
    {
        int i = SkipWhite(s, 0);
        if (i >= s.Length || s[i] != '[') throw new FormatException("Kein Array");
        i++;
        var items = new List<string>();
        while (true)
        {
            i = SkipWhite(s, i);
            if (i >= s.Length) throw new FormatException("Array nicht beendet");
            if (s[i] == ']') return items;
            int end = SkipValue(s, i);
            items.Add(s[i..end]);
            i = end;
        }
    }

    /// <summary>
    /// Text einer PDF-Zeichenkette („(…)“ mit Escapes oder „&lt;…&gt;“ hex): UTF-16BE mit BOM, UTF-8 mit BOM,
    /// sonst PDFDocEncoding (hier vereinfacht als Latin-1).
    /// </summary>
    public static string DecodeString(string value)
    {
        var v = value.Trim();
        if (!(v.StartsWith('(') && v.EndsWith(')')) && !(v.StartsWith('<') && v.EndsWith('>'))) return v;
        var data = StringBytes(v);
        if (data is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        if (data is [0xEF, 0xBB, 0xBF, ..]) return Encoding.UTF8.GetString(data, 3, data.Length - 3);
        return Encoding.Latin1.GetString(data);
    }

    /// <summary>Rohe Bytes einer PDF-Zeichenkette („(…)“ mit Escapes oder „&lt;…&gt;“ hex), z. B. zum Verschlüsseln.</summary>
    public static byte[] StringBytes(string value)
    {
        var v = value.Trim();
        var bytes = new List<byte>();
        if (v.StartsWith('(') && v.EndsWith(')'))
        {
            for (int i = 1; i < v.Length - 1; i++)
            {
                char c = v[i];
                if (c != '\\') { bytes.Add((byte)c); continue; }
                if (++i >= v.Length - 1) break;
                c = v[i];
                switch (c)
                {
                    case 'n': bytes.Add((byte)'\n'); break;
                    case 'r': bytes.Add((byte)'\r'); break;
                    case 't': bytes.Add((byte)'\t'); break;
                    case 'b': bytes.Add((byte)'\b'); break;
                    case 'f': bytes.Add((byte)'\f'); break;
                    case '\r': if (i + 1 < v.Length - 1 && v[i + 1] == '\n') i++; break; // Zeilenfortsetzung
                    case '\n': break;
                    case >= '0' and <= '7':
                        int code = 0;
                        for (int k = 0; k < 3 && i < v.Length - 1 && v[i] is >= '0' and <= '7'; k++, i++) code = code * 8 + (v[i] - '0');
                        i--;
                        bytes.Add((byte)code);
                        break;
                    default: bytes.Add((byte)c); break;
                }
            }
        }
        else if (v.StartsWith('<') && v.EndsWith('>'))
        {
            var hex = string.Concat(v[1..^1].Where(Uri.IsHexDigit));
            if (hex.Length % 2 == 1) hex += "0";
            bytes.AddRange(Convert.FromHexString(hex));
        }
        else throw new FormatException("Keine Zeichenkette");
        return bytes.ToArray();
    }

    public static string BuildDict(IEnumerable<(string Key, string Value)> entries) =>
        "<<" + string.Concat(entries.Select(e => $" /{e.Key} {e.Value}")) + " >>";

    public static bool TryReference(string value, out int num, out int gen)
    {
        var m = SingleReference().Match(value);
        num = m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        gen = m.Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        return m.Success;
    }

    private static bool At(string s, int i, string token) => string.CompareOrdinal(s, i, token, 0, token.Length) == 0;

    private static int SkipWhite(string s, int i)
    {
        while (i < s.Length)
        {
            if (IsWhite(s[i])) i++;
            else if (s[i] == '%') { while (i < s.Length && s[i] is not ('\r' or '\n')) i++; }
            else break;
        }
        return i;
    }

    /// <summary>
    /// Größte Verschachtelungstiefe von Wörterbüchern und Arrays. PDFium selbst liest nur 64 Ebenen; ohne Grenze
    /// könnte eine präparierte Datei mit Tausenden „[[[[…“ den Stapel überlaufen lassen (Absturz ohne Fehlermeldung).
    /// </summary>
    internal const int MaxDepth = 100;

    /// <summary>Index direkt hinter dem Wert, der bei <paramref name="i"/> beginnt.</summary>
    public static int SkipValue(string s, int i) => SkipValue(s, i, 0);

    private static int SkipValue(string s, int i, int nesting)
    {
        if (i >= s.Length) throw new FormatException("Wert erwartet");
        if (nesting > MaxDepth) throw new FormatException("Zu tief verschachtelt");
        char c = s[i];
        if (At(s, i, "<<"))
        {
            i += 2;
            while (true)
            {
                i = SkipWhite(s, i);
                if (i >= s.Length) throw new FormatException("Wörterbuch nicht beendet");
                if (At(s, i, ">>")) return i + 2;
                i = SkipValue(s, i, nesting + 1);
            }
        }
        if (c == '[')
        {
            i++;
            while (true)
            {
                i = SkipWhite(s, i);
                if (i >= s.Length) throw new FormatException("Array nicht beendet");
                if (s[i] == ']') return i + 1;
                i = SkipValue(s, i, nesting + 1);
            }
        }
        if (c == '(')
        {
            int depth = 0;
            for (; i < s.Length; i++)
            {
                if (s[i] == '\\') { i++; continue; }
                if (s[i] == '(') depth++;
                else if (s[i] == ')' && --depth == 0) return i + 1;
            }
            throw new FormatException("Zeichenkette nicht beendet");
        }
        if (c == '<')
        {
            int end = s.IndexOf('>', i);
            return end < 0 ? throw new FormatException("Hex-Zeichenkette nicht beendet") : end + 1;
        }
        if (c == '/')
        {
            i++;
            while (i < s.Length && !IsDelimiter(s[i])) i++;
            return i;
        }
        if (char.IsDigit(c) || c is '+' or '-' or '.')
        {
            int j = Token(s, i);
            // Verweis „n g R“?
            int k = SkipWhite(s, j);
            if (k < s.Length && char.IsDigit(s[k]))
            {
                int k2 = Token(s, k);
                int r = SkipWhite(s, k2);
                if (r < s.Length && s[r] == 'R' && (r + 1 == s.Length || IsDelimiter(s[r + 1]))) return r + 1;
            }
            return j;
        }
        if (char.IsLetter(c)) return Token(s, i);   // true, false, null
        throw new FormatException($"Unerwartetes Zeichen „{c}“");
    }

    private static int Token(string s, int i)
    {
        while (i < s.Length && !IsDelimiter(s[i])) i++;
        return i;
    }
}
