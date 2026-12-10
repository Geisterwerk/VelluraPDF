using System.Runtime.InteropServices;
using System.Text;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>Textzeilen mit Schriftgröße und Fettdruck – Grundlage für „Lesezeichen aus Überschriften“.</summary>
internal sealed unsafe partial class PdfiumDocument
{
    private const int ForceBoldFlag = 1 << 18; // Schriftbeschreibung: ForceBold

    public IReadOnlyList<TextLine> GetTextLines(int pageIndex) =>
        WithTextPage<IReadOnlyList<TextLine>>(pageIndex, [], (text, geo) =>
        {
            int n = Native.FPDFText_CountChars(text);
            if (n <= 0) return [];
            var buf = new char[n + 1];
            fixed (char* b = buf) Native.FPDFText_GetText(text, 0, n, b);

            var lines = new List<TextLine>();
            var sb = new StringBuilder();
            var sizes = new Dictionary<double, int>();
            var fontBold = new Dictionary<string, bool>();
            int chars = 0, bold = 0;
            double x0 = 0, y0 = 0, x1 = 0, y1 = 0;

            void Flush()
            {
                var line = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
                if (line.Length > 0 && chars > 0)
                {
                    double size = sizes.MaxBy(kv => (kv.Value, kv.Key)).Key;
                    lines.Add(new TextLine(line, new PdfRect(x0, y0, x1, y1), size, bold * 10 >= chars * 6));
                }
                sb.Clear(); sizes.Clear(); chars = 0; bold = 0;
            }

            for (int i = 0; i < n; i++)
            {
                char c = buf[i];
                if (c is '\r' or '\n') { Flush(); continue; }
                if (char.IsWhiteSpace(c) || char.IsControl(c) || c is '￾' or '￿')
                {
                    if (sb.Length > 0) sb.Append(' ');
                    continue;
                }
                double l, r, bo, t;
                if (Native.FPDFText_GetCharBox(text, i, &l, &r, &bo, &t) == 0) continue;
                var box = geo.ToDisplay((float)l, (float)t, (float)r, (float)bo);
                // Ohne erzeugten Zeilenumbruch: senkrechter Sprung oder große Lücke (nächste Spalte) beginnt trotzdem eine neue Zeile –
                // außer nach einer kurzen Nummer („1“, „2.3“, „A.“), auf die oft ein Tabulator folgt.
                bool gap = box.X0 - x1 > Math.Max(6, (y1 - y0) * 2.5) && !IsNumbering(sb);
                if (chars > 0 && ((box.Y0 + box.Y1) / 2 > y1 || (box.Y0 + box.Y1) / 2 < y0 || gap)) Flush();
                if (chars == 0) { x0 = box.X0; y0 = box.Y0; x1 = box.X1; y1 = box.Y1; }
                else { x0 = Math.Min(x0, box.X0); y0 = Math.Min(y0, box.Y0); x1 = Math.Max(x1, box.X1); y1 = Math.Max(y1, box.Y1); }
                sb.Append(c);

                double size = Math.Round(EffectiveFontSize(text, i) * 2) / 2;
                if (size > 0) sizes[size] = sizes.GetValueOrDefault(size) + 1;
                chars++;
                if (IsBold(text, i, fontBold)) bold++;
            }
            Flush();
            return lines.Where(l => l.FontSize > 0).ToList();
        });

    private static bool IsNumbering(StringBuilder sb)
    {
        var t = sb.ToString().Trim();
        return t.Length is > 0 and <= 6 && !t.Contains(' ');
    }

    /// <summary>Schriftgröße wie dargestellt: Größe aus dem Textzustand × Skalierung der Zeichenmatrix.</summary>
    private static double EffectiveFontSize(nint text, int index)
    {
        double size = Native.FPDFText_GetFontSize(text, index);
        FS_MATRIX m;
        if (Native.FPDFText_GetMatrix(text, index, &m) == 0) return size;
        double scale = Math.Sqrt(Math.Abs((double)m.A * m.D - (double)m.B * m.C));
        return scale > 0.01 ? size * scale : size;
    }

    private static bool IsBold(nint text, int index, Dictionary<string, bool> cache)
    {
        int weight = Native.FPDFText_GetFontWeight(text, index);
        if (weight >= 600) return true;
        int flags;
        ulong len = Native.FPDFText_GetFontInfo(text, index, null, new CULong(0), &flags).Value;
        if (len == 0) return false;
        var name = new byte[len];
        fixed (byte* p = name) Native.FPDFText_GetFontInfo(text, index, p, new CULong((nuint)len), &flags);
        var key = Encoding.UTF8.GetString(name, 0, (int)len - 1);
        if (cache.TryGetValue(key, out var known)) return known;
        // Name nach dem Teilmengen-Präfix „ABCDEF+“, z. B. „Arial-BoldMT“, „Calibri,Bold“, „SegoeUI-Semibold“
        var font = key[(key.IndexOf('+') + 1)..];
        bool bold = (flags & ForceBoldFlag) != 0 || weight >= 600
                    || font.Contains("Bold", StringComparison.OrdinalIgnoreCase) || font.Contains("Black", StringComparison.OrdinalIgnoreCase)
                    || font.Contains("Heavy", StringComparison.OrdinalIgnoreCase) || font.Contains("Semibold", StringComparison.OrdinalIgnoreCase)
                    || font.Contains("Demi", StringComparison.OrdinalIgnoreCase);
        cache[key] = bold;
        return bold;
    }
}
