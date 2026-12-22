using System.Runtime.InteropServices;
using System.Text;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>Digitale Signaturen auslesen (PDFium prüft sie nicht, das übernimmt <c>SignatureCheck</c> in Core).</summary>
internal sealed unsafe partial class PdfiumDocument
{
    /// <summary>Größere Dateien werden nicht geprüft: Die Prüfung braucht die ganze Datei im Speicher.</summary>
    private const long MaxSignedFile = 512L << 20;

    public PdfSignatureSet? ReadSignatures()
    {
        lock (Pdfium.Sync)
        {
            var list = new List<PdfSignature>();
            for (int i = 0, n = Native.FPDF_GetSignatureCount(Doc); i < n; i++)
            {
                if (Native.FPDF_GetSignatureObject(Doc, i) is not (var signature and not 0)) continue;
                var contents = ReadBytes((buffer, size) => Native.FPDFSignatureObj_GetContents(signature, (void*)buffer, size));
                if (contents.Length == 0) continue; // leeres Unterschriftfeld
                int count = (int)Native.FPDFSignatureObj_GetByteRange(signature, null, new CULong(0)).Value;
                var range = new int[count];
                fixed (int* p = range) if (count > 0) Native.FPDFSignatureObj_GetByteRange(signature, p, new CULong((nuint)count));
                list.Add(new PdfSignature(contents, range,
                    Text(ReadBytes((buffer, size) => Native.FPDFSignatureObj_GetSubFilter(signature, (void*)buffer, size)), Encoding.ASCII),
                    Text(ReadBytes((buffer, size) => Native.FPDFSignatureObj_GetReason(signature, (void*)buffer, size)), Encoding.Unicode),
                    Text(ReadBytes((buffer, size) => Native.FPDFSignatureObj_GetTime(signature, (void*)buffer, size)), Encoding.ASCII)));
            }
            list.AddRange(NestedSignatures().Where(n => !list.Any(s => n.Contents.Length > 0 && s.Contents.AsSpan().SequenceEqual(n.Contents))));
            // Dieselben Bytes, aus denen PDFium liest – nicht die Datei erneut öffnen, sie könnte inzwischen eine andere sein.
            return list.Count == 0 ? null : new PdfSignatureSet(list, _source is { Length: <= MaxSignedFile } s ? s.ReadAll() : null);
        }
    }

    private (StreamSource Source, IReadOnlyList<PdfSignature> Found)? _nestedSignatures;

    /// <summary>
    /// PDFium kennt nur Signaturen in Feldern der obersten Ebene. Formulare mit verschachtelten Feldnamen
    /// („Antrag.Seite1.Unterschrift“) würden sonst als nicht signiert gelten. Der Feldbaum wird nur gelesen, wenn in der Datei mehr
    /// Signaturen stehen, als PDFium meldet; das Ergebnis gilt, bis eine andere Datei geöffnet wird.
    /// </summary>
    private IReadOnlyList<PdfSignature> NestedSignatures()
    {
        if (_source is not { } source) return [];
        if (_nestedSignatures is { } known && known.Source == source) return known.Found;
        IReadOnlyList<PdfSignature> found = [];
        if (Native.FPDF_GetFormType(Doc) != 0 && source.Count("/ByteRange"u8) > Native.FPDF_GetSignatureCount(Doc))
        {
            try { found = PdfSignatureFields.Read(PlainBytes()); }
            // Nicht lesbar, aber vorhanden: als nicht prüfbar melden statt zu verschweigen
            catch (Exception e) when (e is FormatException or PdfException) { found = [new PdfSignature([], [], "", "", "")]; }
        }
        _nestedSignatures = (source, found);
        return found;
    }

    private static byte[] ReadBytes(Func<nint, CULong, CULong> read)
    {
        var size = (int)read(0, new CULong(0)).Value;
        if (size <= 0) return [];
        var data = new byte[size];
        fixed (byte* p = data) read((nint)p, new CULong((nuint)size));
        return data;
    }

    private static string Text(byte[] data, Encoding encoding) => encoding.GetString(data).TrimEnd('\0');

    /// <summary>
    /// Unverändertes Dokument Byte für Byte an einen anderen Ort kopieren: Nur so bleibt eine digitale Signatur gültig.
    /// </summary>
    public void SaveUnchanged(string path)
    {
        var target = System.IO.Path.GetFullPath(path);
        lock (Pdfium.Sync)
        {
            if (_source is not { } source || IsSameFile(target, Path)) return;
            var temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(target) ?? ".", $".vellura-{Guid.NewGuid():N}.pdf.tmp");
            try
            {
                using var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                source.CopyTo(fs);
                fs.Flush(flushToDisk: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                TryDelete(temp);
                throw new PdfSaveException(string.Format(Strings.Pdf_WriteFailed, e.Message), e);
            }
            MoveIntoPlace(temp, target);
            Path = target;
        }
    }
}

/// <summary>Signaturen über den ganzen Feldbaum eines (unverschlüsselten, von PDFium geschriebenen) PDFs suchen.</summary>
internal static class PdfSignatureFields
{
    public static IReadOnlyList<PdfSignature> Read(byte[] pdf)
    {
        var file = PdfObjectFile.Parse(pdf, () => new FormatException());
        string? Resolve(string? value) => value is not null && PdfSyntax.TryReference(value, out int n, out _) ? file.Body(n) : value;
        static string? Value(string dict, string key) => PdfSyntax.ParseDict(dict).FirstOrDefault(e => e.Key == key).Value;
        static bool IsDict(string? s) => s is not null && s.TrimStart().StartsWith("<<", StringComparison.Ordinal);

        var result = new List<PdfSignature>();
        var visited = new HashSet<int>();
        void Walk(int num, int depth)
        {
            if (depth > 64 || !visited.Add(num) || file.Body(num) is not { } field || !IsDict(field)) return;
            if (Resolve(Value(field, "V")) is { } value && IsDict(value) && Value(value, "ByteRange") is { } range && Resolve(Value(value, "Contents")) is { } contents)
            {
                var numbers = (Resolve(range) ?? "").Trim().Trim('[', ']').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                string Decode(string key) => Resolve(Value(value, key)) is { } s ? PdfSyntax.DecodeString(s) : "";
                result.Add(new PdfSignature(PdfSyntax.StringBytes(contents), numbers.Select(n => int.TryParse(n, out int i) ? i : -1).ToArray(),
                    (Resolve(Value(value, "SubFilter")) ?? "").Trim().TrimStart('/'), Decode("Reason"), Decode("M")));
            }
            if (Resolve(Value(field, "Kids")) is { } kids)
                foreach (int kid in PdfObjectFile.References(kids)) Walk(kid, depth + 1);
        }

        if (Resolve(Value(file.Trailer, "Root")) is { } catalog && Resolve(Value(catalog, "AcroForm")) is { } form && Resolve(Value(form, "Fields")) is { } fields)
            foreach (int num in PdfObjectFile.References(fields)) Walk(num, 0);
        return result;
    }
}

/// <summary>
/// Entfernt Signaturen, die durch das Neuschreiben ungültig geworden sind. Sonst melden andere Programme eine defekte
/// Signatur. Das Unterschriftfeld und sein Aussehen auf der Seite bleiben.
/// </summary>
internal static class PdfSignatureRemover
{
    public static byte[] Apply(byte[] pdf)
    {
        try
        {
            var file = PdfObjectFile.Parse(pdf, () => new FormatException());
            var bodies = new Dictionary<int, string>();
            string Current(int num) => bodies.TryGetValue(num, out var b) ? b : file.Body(num) ?? "";
            void Drop(int num, params string[] keys)
            {
                var dict = PdfSyntax.ParseDict(Current(num));
                if (dict.Any(e => keys.Contains(e.Key))) bodies[num] = PdfSyntax.BuildDict(dict.Where(e => !keys.Contains(e.Key)));
            }
            static string? Value(string dict, string key) => PdfSyntax.ParseDict(dict).FirstOrDefault(e => e.Key == key).Value;
            static bool IsDict(string s) => s.StartsWith("<<", StringComparison.Ordinal) && !s.Contains("stream", StringComparison.Ordinal);
            bool IsSignature(string? value)
            {
                if (value is null) return false;
                if (PdfSyntax.TryReference(value, out int n, out _)) value = file.Body(n) ?? "";
                value = value.TrimStart();
                return IsDict(value) && Value(value, "ByteRange") is not null && Value(value, "Contents") is not null;
            }

            foreach (int num in file.Objects)
                if (file.Body(num) is { } body && IsDict(body) && body.Contains("/V", StringComparison.Ordinal) && IsSignature(Value(body, "V")))
                    Drop(num, "V");

            // Rechte und Prüfdaten, die zu den Signaturen gehören
            if (Value(file.Trailer, "Root") is { } root && PdfSyntax.TryReference(root, out int catalog, out _))
            {
                Drop(catalog, "Perms", "DSS");
                if (Value(Current(catalog), "AcroForm") is { } form)
                {
                    if (PdfSyntax.TryReference(form, out int formNum, out _)) Drop(formNum, "SigFlags");
                    else
                        bodies[catalog] = PdfSyntax.BuildDict(PdfSyntax.ParseDict(Current(catalog)).Select(e => e.Key != "AcroForm" ? e
                            : (e.Key, PdfSyntax.BuildDict(PdfSyntax.ParseDict(e.Value).Where(f => f.Key != "SigFlags")))));
                }
            }
            return bodies.Count == 0 ? pdf : file.Write(bodies);
        }
        catch (Exception e) when (e is FormatException or PdfException)
        {
            return pdf; // Speichern geht vor: Die ungültige Signatur bleibt dann stehen wie bisher.
        }
    }
}
