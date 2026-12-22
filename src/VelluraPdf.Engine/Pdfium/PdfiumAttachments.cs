using System.Runtime.InteropServices;
using System.Text;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>Dateianhänge (Namensbaum <c>/EmbeddedFiles</c>) über die Anhang-Funktionen von PDFium.</summary>
internal sealed unsafe partial class PdfiumDocument
{
    /// <summary>Größte Datei, die angehängt oder gelesen wird (PDFium arbeitet mit 32-Bit-Längen).</summary>
    public const long MaxAttachmentBytes = 1L << 30;

    private static readonly byte[] EmptyFlate = [0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01];

    public IReadOnlyList<PdfAttachment> GetAttachments()
    {
        lock (Pdfium.Sync)
        {
            var result = new List<PdfAttachment>();
            foreach (var (i, name) in AttachmentNames())
            {
                var att = Native.FPDFDoc_GetAttachment(Doc, i);
                CULong length;
                long size = Native.FPDFAttachment_GetFile(att, null, new CULong(0), &length) != 0 ? (long)length.Value : -1;
                if (size == EmptyFlate.Length && IsEmptyFlate(att)) size = 0;
                var modified = PdfDate.Parse(AttachmentString(att, "ModDate")) ?? PdfDate.Parse(AttachmentString(att, "CreationDate"));
                result.Add(new PdfAttachment(i, name, size, modified));
            }
            return result;
        }
    }

    public byte[] GetAttachmentData(string name)
    {
        lock (Pdfium.Sync)
        {
            var att = FindAttachment(name, out _);
            CULong length;
            if (Native.FPDFAttachment_GetFile(att, null, new CULong(0), &length) == 0 || (long)length.Value > MaxAttachmentBytes)
                throw new PdfEditException(string.Format(Strings.Attachment_ReadFailed, name));
            var data = new byte[(int)length.Value];
            fixed (byte* d = data)
                if (data.Length > 0 && Native.FPDFAttachment_GetFile(att, d, new CULong((nuint)data.Length), &length) == 0)
                    throw new PdfEditException(string.Format(Strings.Attachment_ReadFailed, name));
            // Leere Datei: PDFium liefert dann den unentpackten Flate-Stream (zlib-Kopf, leerer Block, Prüfsumme 1).
            return data.AsSpan().SequenceEqual(EmptyFlate) ? [] : data;
        }
    }

    public string AddAttachment(string name, byte[] data)
    {
        name = PdfAttachment.SafeFileName(name);
        if (data.LongLength > MaxAttachmentBytes) throw new PdfEditException(string.Format(Strings.Attachment_TooLarge, name));
        lock (Pdfium.Sync)
        {
            var existing = GetAttachments().Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
            var unique = name;
            for (int k = 2; existing.Contains(unique); k++)
                unique = System.IO.Path.GetFileNameWithoutExtension(name) + $" ({k})" + System.IO.Path.GetExtension(name);
            nint att;
            fixed (char* n = unique + "\0") att = Native.FPDFDoc_AddAttachment(Doc, n);
            if (att == 0) throw new PdfEditException(string.Format(Strings.Attachment_AddFailed, unique));
            bool ok;
            fixed (byte* d = data.Length == 0 ? [0] : data) ok = Native.FPDFAttachment_SetFile(att, Doc, d, new CULong((nuint)data.Length)) != 0;
            if (!ok)
            {
                FindAttachment(unique, out int index);
                Native.FPDFDoc_DeleteAttachment(Doc, index);
                throw new PdfEditException(string.Format(Strings.Attachment_AddFailed, unique));
            }
            return unique;
        }
    }

    public void RemoveAttachment(string name)
    {
        lock (Pdfium.Sync)
        {
            FindAttachment(name, out int index);
            if (Native.FPDFDoc_DeleteAttachment(Doc, index) == 0)
                throw new PdfEditException(string.Format(Strings.Attachment_RemoveFailed, name));
        }
    }

    private static bool IsEmptyFlate(nint att)
    {
        var buf = new byte[EmptyFlate.Length];
        CULong length;
        fixed (byte* b = buf)
            return Native.FPDFAttachment_GetFile(att, b, new CULong((nuint)buf.Length), &length) != 0 && buf.AsSpan().SequenceEqual(EmptyFlate);
    }

    private nint FindAttachment(string name, out int index)
    {
        foreach (var (i, unique) in AttachmentNames())
            if (unique == name) return Native.FPDFDoc_GetAttachment(Doc, index = i);
        throw new PdfEditException(string.Format(Strings.Attachment_NotFound, name));
    }

    /// <summary>
    /// Anhänge mit eindeutigem Namen. Ein PDF darf mehrere Dateien gleichen Namens enthalten; der Name ist hier aber ihr
    /// Kennzeichen, deshalb heißt die zweite „Name (2).ext“ usw.
    /// </summary>
    private List<(int Index, string Name)> AttachmentNames()
    {
        var all = new List<(int Index, string Name)>();
        for (int i = 0, n = Native.FPDFDoc_GetAttachmentCount(Doc); i < n; i++)
            if (Native.FPDFDoc_GetAttachment(Doc, i) is var att and not 0 && AttachmentName(att) is { Length: > 0 } name) all.Add((i, name));
        var taken = all.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int a = 0; a < all.Count; a++)
        {
            var name = all[a].Name;
            if (seen.Add(name)) continue;
            var unique = name;
            for (int k = 2; !taken.Add(unique); k++)
                unique = System.IO.Path.GetFileNameWithoutExtension(name) + $" ({k})" + System.IO.Path.GetExtension(name);
            all[a] = (all[a].Index, unique);
        }
        return all;
    }

    private static string AttachmentName(nint att)
    {
        var len = (int)Native.FPDFAttachment_GetName(att, null, new CULong(0)).Value;
        if (len <= 2) return "";
        var buf = new char[len / 2];
        fixed (char* b = buf) Native.FPDFAttachment_GetName(att, b, new CULong((nuint)len));
        return new string(buf, 0, buf.Length - 1);
    }

    private static string AttachmentString(nint att, string key)
    {
        var k = Encoding.ASCII.GetBytes(key + "\0");
        fixed (byte* kp = k)
        {
            var len = (int)Native.FPDFAttachment_GetStringValue(att, kp, null, new CULong(0)).Value;
            if (len <= 2) return "";
            var buf = new char[len / 2];
            fixed (char* b = buf) Native.FPDFAttachment_GetStringValue(att, kp, b, new CULong((nuint)len));
            return new string(buf, 0, buf.Length - 1);
        }
    }
}
