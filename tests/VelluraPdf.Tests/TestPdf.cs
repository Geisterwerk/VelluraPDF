using System.Security.Cryptography;
using System.Text;

namespace VelluraPdf.Tests;

/// <summary>Erzeugt minimale, gültige Test-PDFs ohne externe Bibliothek (optional RC4-40-verschlüsselt).</summary>
internal static class TestPdf
{
    public static string Create(string path, int pages = 5, bool outline = true, string? password = null)
    {
        var objects = new List<string>(); // Index i -> Objekt i+1
        int fontId = 3;
        int firstPage = 4;
        int outlineRoot = firstPage + pages * 2;

        objects.Add($"<< /Type /Catalog /Pages 2 0 R{(outline && password == null ? $" /Outlines {outlineRoot} 0 R" : "")} >>");
        var kids = string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{firstPage + i * 2} 0 R"));
        objects.Add($"<< /Type /Pages /Kids [{kids}] /Count {pages} >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var streams = new Dictionary<int, string>();
        for (int i = 0; i < pages; i++)
        {
            int pageId = firstPage + i * 2, contentId = pageId + 1;
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 {fontId} 0 R >> >> /Contents {contentId} 0 R >>");
            var marker = i % 2 == 1 ? "SuchwortX" : "Suchwort";
            streams[contentId] = $"BT /F1 14 Tf 72 742 Td (Seite {i + 1} Inhalt {marker}) Tj ET";
            objects.Add("");
        }
        if (outline && password == null)
        {
            int a = outlineRoot + 1, b = outlineRoot + 2, c = outlineRoot + 3;
            objects.Add($"<< /Type /Outlines /First {a} 0 R /Last {c} 0 R /Count 3 >>");
            objects.Add($"<< /Title (Kapitel 1) /Parent {outlineRoot} 0 R /Next {c} 0 R /First {b} 0 R /Last {b} 0 R /Count 1 /Dest [{firstPage} 0 R /Fit] >>");
            objects.Add($"<< /Title (Abschnitt) /Parent {a} 0 R /Dest [{firstPage + 2} 0 R /Fit] >>");
            objects.Add($"<< /Title (Kapitel 2) /Parent {outlineRoot} 0 R /Prev {a} 0 R /Dest [{firstPage + Math.Min(2, pages - 1) * 2} 0 R /Fit] >>");
        }

        byte[] id = MD5.HashData(Encoding.ASCII.GetBytes(path));
        Encryption? enc = password != null ? new Encryption(password, id) : null;

        var ms = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); ms.Write(b); }
        W("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");
        var offsets = new List<long>();
        for (int i = 0; i < objects.Count; i++)
        {
            int num = i + 1;
            offsets.Add(ms.Position);
            W($"{num} 0 obj\n");
            if (streams.TryGetValue(num, out var content))
            {
                byte[] data = Encoding.Latin1.GetBytes(content);
                if (enc != null) data = enc.EncryptObject(num, data);
                W($"<< /Length {data.Length} >>\nstream\n");
                ms.Write(data);
                W("\nendstream");
            }
            else W(objects[i]);
            W("\nendobj\n");
        }
        int encId = 0;
        if (enc != null)
        {
            encId = objects.Count + 1;
            offsets.Add(ms.Position);
            W($"{encId} 0 obj\n<< /Filter /Standard /V 1 /R 2 /O <{Convert.ToHexString(enc.O)}> /U <{Convert.ToHexString(enc.U)}> /P {Encryption.P} >>\nendobj\n");
        }
        long xref = ms.Position;
        W($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W($"{o:D10} 00000 n \n");
        var idHex = Convert.ToHexString(id);
        W($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R /ID [<{idHex}> <{idHex}>]{(enc != null ? $" /Encrypt {encId} 0 R" : "")} >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    /// <summary>PDF Standard Security Handler, Revision 2 (RC4, 40 Bit) – nur für Tests.</summary>
    private sealed class Encryption
    {
        public const int P = -44;
        private static readonly byte[] Pad = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");
        public byte[] O { get; }
        public byte[] U { get; }
        private readonly byte[] _key;

        public Encryption(string password, byte[] id)
        {
            byte[] user = Padded(password), owner = Padded(password + "-owner");
            O = Rc4(MD5.HashData(owner)[..5], user);
            var buf = new List<byte>(user);
            buf.AddRange(O);
            buf.AddRange(BitConverter.GetBytes(P));
            buf.AddRange(id);
            _key = MD5.HashData(buf.ToArray())[..5];
            U = Rc4(_key, Pad);
        }

        public byte[] EncryptObject(int num, byte[] data)
        {
            var k = new byte[_key.Length + 5];
            _key.CopyTo(k, 0);
            k[5] = (byte)num; k[6] = (byte)(num >> 8); k[7] = (byte)(num >> 16); k[8] = 0; k[9] = 0;
            return Rc4(MD5.HashData(k)[..10], data);
        }

        private static byte[] Padded(string pw)
        {
            var b = Encoding.Latin1.GetBytes(pw);
            return b.Concat(Pad).Take(32).ToArray();
        }

        private static byte[] Rc4(byte[] key, byte[] data)
        {
            var s = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
            for (int i = 0, j = 0; i < 256; i++)
            {
                j = (j + s[i] + key[i % key.Length]) & 255;
                (s[i], s[j]) = (s[j], s[i]);
            }
            var outp = new byte[data.Length];
            for (int n = 0, i = 0, j = 0; n < data.Length; n++)
            {
                i = (i + 1) & 255;
                j = (j + s[i]) & 255;
                (s[i], s[j]) = (s[j], s[i]);
                outp[n] = (byte)(data[n] ^ s[(s[i] + s[j]) & 255]);
            }
            return outp;
        }
    }
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vellura-tests-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch { /* egal */ }
    }
}
