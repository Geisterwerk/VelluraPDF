using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Dokumenteigenschaften (/Info). PDFium liest sie nur – geänderte hält das Dokument selbst und
/// <see cref="PdfInfoWriter"/> schreibt sie beim Speichern in die Datei (wie die Lesezeichen).
/// </summary>
internal sealed unsafe partial class PdfiumDocument
{
    /// <summary>Geänderte Eigenschaften; <c>Strip</c> = alle Metadaten entfernen. null = die der Datei gelten.</summary>
    internal sealed record InfoChange(DocumentInfo Info, bool Strip);

    private InfoChange? _info;

    private sealed record InfoState(InfoChange? Changed, int FileVersion, DocumentInfo Copy);

    private static readonly string[] InfoTags = ["Title", "Author", "Subject", "Keywords", "Creator", "Producer", "CreationDate", "ModDate"];

    public DocumentInfo GetInfo()
    {
        lock (Pdfium.Sync) return _info?.Info ?? ReadInfo();
    }

    public int PdfVersion
    {
        get
        {
            lock (Pdfium.Sync)
            {
                int v;
                return Native.FPDF_GetFileVersion(Doc, &v) != 0 ? v : 0;
            }
        }
    }

    public object SetInfo(DocumentInfo info)
    {
        lock (Pdfium.Sync)
        {
            var previous = Snapshot();
            _info = new InfoChange(info, _info?.Strip ?? false);
            return previous;
        }
    }

    public object RemoveMetadata()
    {
        lock (Pdfium.Sync)
        {
            var previous = Snapshot();
            _info = new InfoChange(DocumentInfo.Empty, Strip: true);
            return previous;
        }
    }

    public void RestoreInfo(object state)
    {
        if (state is not InfoState s) throw new ArgumentException("Fremder Stand", nameof(state));
        lock (Pdfium.Sync) _info = s.Changed ?? (s.FileVersion == _fileVersion ? null : new InfoChange(s.Copy, false));
    }

    private InfoState Snapshot()
    {
        if (IsEncrypted) throw new PdfEditException(Strings.Info_Encrypted);
        return new InfoState(_info, _fileVersion, _info?.Info ?? ReadInfo());
    }

    private DocumentInfo ReadInfo()
    {
        var t = InfoTags.Select(Meta).ToArray();
        return new DocumentInfo(t[0], t[1], t[2], t[3], t[4], t[5], PdfDate.Parse(t[6]), PdfDate.Parse(t[7]));
    }

    private string Meta(string tag)
    {
        int len = (int)Native.FPDF_GetMetaText(Doc, tag, null, new CULong(0)).Value;
        if (len <= 2 || len > 1 << 20) return "";
        var buf = new byte[len];
        fixed (byte* p = buf) Native.FPDF_GetMetaText(Doc, tag, p, new CULong((nuint)len));
        return Clean(Encoding.Unicode.GetString(buf, 0, len - 2));
    }

    /// <summary>Steuerzeichen (außer Zeilenumbrüchen in Stichwörtern o. Ä.) entfernen, Ränder trimmen.</summary>
    internal static string Clean(string s) =>
        new string(s.Where(c => !char.IsControl(c) || c is '\n' or '\t').ToArray()).Trim();
}

/// <summary>PDF-Datumsangaben („D:JJJJMMTTHHmmSS+HH'mm'“, hinten beliebig gekürzt).</summary>
internal static class PdfDate
{
    public static DateTimeOffset? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var v = s.Trim();
        if (v.StartsWith("D:", StringComparison.Ordinal)) v = v[2..];
        int i = 0;
        int Take(int n, int fallback)
        {
            if (i + n > v.Length || !int.TryParse(v.AsSpan(i, n), NumberStyles.None, CultureInfo.InvariantCulture, out int x)) return fallback;
            i += n;
            return x;
        }
        int year = Take(4, -1);
        if (year < 1) return null;
        int month = Take(2, 1), day = Take(2, 1), hour = Take(2, 0), minute = Take(2, 0), second = Take(2, 0);
        var offset = TimeSpan.Zero;
        if (i < v.Length && v[i] is '+' or '-')
        {
            int sign = v[i] == '-' ? -1 : 1;
            i++;
            int oh = Take(2, 0);
            if (i < v.Length && v[i] == '\'') i++;
            int om = Take(2, 0);
            if (oh <= 14 && om < 60) offset = new TimeSpan(sign * oh, sign * om, 0);
        }
        try
        {
            return new DateTimeOffset(year, Math.Clamp(month, 1, 12), Math.Clamp(day, 1, DateTime.DaysInMonth(year, Math.Clamp(month, 1, 12))),
                Math.Min(hour, 23), Math.Min(minute, 59), Math.Min(second, 59), offset);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    public static string Format(DateTimeOffset d)
    {
        var o = d.Offset;
        var sign = o < TimeSpan.Zero ? '-' : '+';
        o = o.Duration();
        return string.Create(CultureInfo.InvariantCulture, $"D:{d:yyyyMMddHHmmss}{sign}{o.Hours:00}'{o.Minutes:00}'");
    }
}

/// <summary>
/// Schreibt geänderte Dokumenteigenschaften in eine von PDFium geschriebene Datei: neues /Info im Trailer, XMP-Metadaten
/// des Katalogs entfallen (sonst zeigen andere Programme die alten Angaben). Beim Entfernen fallen zusätzlich /Info ganz
/// sowie /Metadata und /PieceInfo aller Objekte weg; nicht mehr erreichbare Objekte schreibt <see cref="PdfObjectFile"/> nicht.
/// </summary>
internal static class PdfInfoWriter
{
    private static readonly string[] StandardKeys = ["Title", "Author", "Subject", "Keywords", "Creator", "Producer", "CreationDate", "ModDate"];
    private static readonly string[] StripKeys = ["Metadata", "PieceInfo"];

    public static byte[] Apply(byte[] pdf, PdfiumDocument.InfoChange change)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, Fail);
            var trailer = PdfSyntax.ParseDict(file.Trailer);
            if (trailer.Any(e => e.Key == "Encrypt")) throw Fail();
            if (!PdfSyntax.TryReference(trailer.FirstOrDefault(e => e.Key == "Root").Value ?? "", out int root, out _)) throw Fail();
            var bodies = new Dictionary<int, string>();
            int next = file.Size;

            var catalog = PdfSyntax.ParseDict(file.Body(root) ?? throw Fail());
            string[] catalogDrop = change.Strip ? StripKeys : ["Metadata"];
            if (catalog.Any(e => catalogDrop.Contains(e.Key)))
                bodies[root] = PdfSyntax.BuildDict(catalog.Where(e => !catalogDrop.Contains(e.Key)));

            if (change.Strip)
                foreach (int num in file.Objects)
                {
                    if (num == root) continue;
                    if (file.TryGetStream(num, out var streamDict, out var data))
                    {
                        var d = PdfSyntax.ParseDict(streamDict);
                        if (d.Any(e => StripKeys.Contains(e.Key)))
                            bodies[num] = PdfObjectFile.StreamBody(d.Where(e => !StripKeys.Contains(e.Key)), data);
                    }
                    else if (file.Body(num) is { } body && body.TrimStart().StartsWith("<<", StringComparison.Ordinal))
                    {
                        var d = PdfSyntax.ParseDict(body);
                        if (d.Any(e => StripKeys.Contains(e.Key)))
                            bodies[num] = PdfSyntax.BuildDict(d.Where(e => !StripKeys.Contains(e.Key)));
                    }
                }

            var info = new List<(string Key, string Value)>();
            // Eigene Einträge anderer Programme (z. B. /Company) bleiben beim Bearbeiten erhalten, nicht beim Entfernen.
            if (!change.Strip && OldInfo(file, trailer) is { } old) info.AddRange(old.Where(e => !StandardKeys.Contains(e.Key)));
            var i = change.Info;
            void Text(string key, string value)
            {
                value = PdfiumDocument.Clean(value);
                if (value.Length > 0) info.Add((key, PdfOutlineWriter.Utf16Hex(value)));
            }
            Text("Title", i.Title);
            Text("Author", i.Author);
            Text("Subject", i.Subject);
            Text("Keywords", i.Keywords);
            Text("Creator", i.Creator);
            Text("Producer", i.Producer);
            if (i.Created is { } c) info.Add(("CreationDate", $"({PdfDate.Format(c)})"));
            if (i.Modified is { } m) info.Add(("ModDate", $"({PdfDate.Format(m)})"));
            var newTrailer = trailer.Where(e => e.Key != "Info").ToList();
            if (info.Count > 0)
            {
                int num = next++;
                bodies[num] = PdfSyntax.BuildDict(info);
                newTrailer.Add(("Info", $"{num} 0 R"));
            }
            return file.Write(bodies, PdfSyntax.BuildDict(newTrailer));
        }
        catch (FormatException) { throw Fail(); }
    }

    private static List<(string Key, string Value)>? OldInfo(PdfObjectFile file, List<(string Key, string Value)> trailer)
    {
        var value = trailer.FirstOrDefault(e => e.Key == "Info").Value;
        if (value is null) return null;
        if (PdfSyntax.TryReference(value, out int num, out _)) value = file.Body(num);
        return value is not null && value.TrimStart().StartsWith("<<", StringComparison.Ordinal) ? PdfSyntax.ParseDict(value) : null;
    }

    private static PdfSaveException Fail() => new(Strings.Info_WriteFailed);
}
