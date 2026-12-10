using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Verschlüsselt eine von PDFium unverschlüsselt geschriebene Datei mit dem Standard-Sicherheitsverfahren von PDF 2.0
/// (ISO 32000-2, V 5 / R 6, AES-256): Zufälliger 256-Bit-Dateischlüssel; je Zeichenkette und Stream ein zufälliger IV
/// und AES-256-CBC. /U, /UE, /O, /OE und /Perms nach Algorithmus 8–10 mit der Hash-Funktion 2.B.
/// </summary>
internal static class PdfEncryptor
{
    // Bits von /P (1-basiert): 3 Drucken, 4 Ändern, 5 Kopieren, 6 Anmerkungen, 9 Formulare ausfüllen,
    // 10 Barrierefreiheit (immer erlaubt), 11 Seiten zusammenstellen, 12 Drucken in hoher Qualität.
    // 7, 8 und 13–32 müssen 1 sein, 1–2 müssen 0 sein.
    private const uint Reserved = 0xFFFFF0C0;
    private const uint Accessibility = 1 << 9;
    private const uint PrintBits = (1 << 2) | (1 << 11);
    private const uint CopyBits = 1 << 4;
    private const uint ModifyBits = (1 << 3) | (1 << 5) | (1 << 8) | (1 << 10);
    /// <summary>Längstes Passwort in UTF-8-Bytes: Der Standard kürzt längere, PDFium nicht – also gar nicht erst zulassen.</summary>
    public const int MaxPasswordBytes = 127;

    public static int PermissionValue(PdfPermissions p) => unchecked((int)(Reserved | Accessibility
        | (p.HasFlag(PdfPermissions.Print) ? PrintBits : 0)
        | (p.HasFlag(PdfPermissions.Copy) ? CopyBits : 0)
        | (p.HasFlag(PdfPermissions.Modify) ? ModifyBits : 0)));

    public static byte[] Encrypt(byte[] pdf, PdfProtection protection, Func<Exception> fail)
    {
        var file = PdfObjectFile.Parse(pdf, fail);
        var trailer = PdfSyntax.ParseDict(file.Trailer);
        if (trailer.Any(e => e.Key == "Encrypt")) throw fail(); // muss unverschlüsselt vorliegen

        var key = RandomNumberGenerator.GetBytes(32);
        var bodies = new Dictionary<int, string>();
        foreach (int num in file.Objects)
        {
            if (file.TryGetStream(num, out var dict, out var data))
            {
                var entries = PdfSyntax.ParseDict(EncryptStrings(dict, key))
                    .Where(e => e.Key != "Length").ToList();
                var encrypted = Aes256(data, key);
                entries.Add(("Length", encrypted.Length.ToString(CultureInfo.InvariantCulture)));
                bodies[num] = PdfObjectFile.StreamBody(entries, encrypted);
            }
            else if (file.Body(num) is { } body)
            {
                if (body.Contains("endstream", StringComparison.Ordinal)) throw fail(); // Stream nicht lesbar
                bodies[num] = EncryptStrings(body, key);
            }
        }

        int encryptNum = Math.Max(file.Size, bodies.Count == 0 ? 0 : bodies.Keys.Max() + 1);
        bodies[encryptNum] = EncryptDictionary(protection, key);
        var newTrailer = trailer.Where(e => e.Key is not ("Encrypt" or "ID")).ToList();
        var id = trailer.FirstOrDefault(e => e.Key == "ID").Value ?? NewId();
        newTrailer.Add(("Encrypt", $"{encryptNum} 0 R"));
        newTrailer.Add(("ID", id));
        var result = file.Write(bodies, PdfSyntax.BuildDict(newTrailer));

        // AES-256 gibt es ab PDF 1.7 (Erweiterung 8) bzw. 2.0: Kopfzeile mindestens auf 1.7 setzen.
        if (result.Length > 8 && result.AsSpan(0, 7).SequenceEqual("%PDF-1."u8) && result[7] is >= (byte)'0' and < (byte)'7')
            result[7] = (byte)'7';
        return result;
    }

    /// <summary>/Encrypt-Wörterbuch mit /U, /UE, /O, /OE und /Perms.</summary>
    internal static string EncryptDictionary(PdfProtection protection, byte[] key)
    {
        var user = Password(protection.OpenPassword ?? "");
        var owner = Password(protection.OwnerPassword ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)));

        var userValidation = RandomNumberGenerator.GetBytes(8);
        var userKeySalt = RandomNumberGenerator.GetBytes(8);
        var u = Concat(Hash(user, userValidation, []), userValidation, userKeySalt);
        var ue = AesNoPadding(key, Hash(user, userKeySalt, []));

        var ownerValidation = RandomNumberGenerator.GetBytes(8);
        var ownerKeySalt = RandomNumberGenerator.GetBytes(8);
        var o = Concat(Hash(owner, ownerValidation, u), ownerValidation, ownerKeySalt);
        var oe = AesNoPadding(key, Hash(owner, ownerKeySalt, u));

        int p = PermissionValue(protection.Permissions);
        var perms = new byte[16];
        BitConverter.TryWriteBytes(perms.AsSpan(0, 4), p); // little endian
        perms[4] = perms[5] = perms[6] = perms[7] = 0xFF;
        perms[8] = (byte)'T';                              // Metadaten werden mitverschlüsselt
        "adb"u8.CopyTo(perms.AsSpan(9));
        RandomNumberGenerator.Fill(perms.AsSpan(12));
        using var aes = Aes.Create();
        aes.Key = key;
        var permsEnc = aes.EncryptEcb(perms, PaddingMode.None);

        return "<< /Filter /Standard /V 5 /R 6 /Length 256"
             + " /CF << /StdCF << /AuthEvent /DocOpen /CFM /AESV3 /Length 32 >> >> /StmF /StdCF /StrF /StdCF"
             + $" /O <{Hex(o)}> /U <{Hex(u)}> /OE <{Hex(oe)}> /UE <{Hex(ue)}> /P {p.ToString(CultureInfo.InvariantCulture)} /Perms <{Hex(permsEnc)}> >>";
    }

    /// <summary>Passwort als UTF-8 (so übergibt es VelluraPDF auch beim Öffnen an PDFium).</summary>
    internal static byte[] Password(string password)
    {
        var bytes = Encoding.UTF8.GetBytes(password);
        return bytes.Length <= MaxPasswordBytes ? bytes : throw new ArgumentException(Strings.Pdf_PasswordTooLong, nameof(password));
    }

    /// <summary>Hash-Funktion 2.B (ISO 32000-2, 7.6.4.3.4).</summary>
    internal static byte[] Hash(byte[] password, byte[] salt, byte[] userData)
    {
        var k = SHA256.HashData(Concat(password, salt, userData));
        using var aes = Aes.Create();
        byte[] e = [];
        for (int round = 0; round < 64 || e[^1] > round - 32; round++)
        {
            var block = Concat(password, k, userData);
            var k1 = new byte[block.Length * 64];
            for (int i = 0; i < 64; i++) block.CopyTo(k1, i * block.Length);
            aes.Key = k[..16];
            e = aes.EncryptCbc(k1, k.AsSpan(16, 16), PaddingMode.None);
            int mod = 0;
            for (int i = 0; i < 16; i++) mod += e[i];
            k = (mod % 3) switch
            {
                0 => SHA256.HashData(e),
                1 => SHA384.HashData(e),
                _ => SHA512.HashData(e),
            };
        }
        return k[..32];
    }

    /// <summary>Zeichenketten in einem Objekt (ohne Stream-Daten) verschlüsseln und als Hex-Zeichenkette schreiben.</summary>
    internal static string EncryptStrings(string s, byte[] key)
    {
        var sb = new StringBuilder(s.Length + 64);
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '<' && i + 1 < s.Length && s[i + 1] == '<') { sb.Append("<<"); i += 2; }
            else if (c == '>' && i + 1 < s.Length && s[i + 1] == '>') { sb.Append(">>"); i += 2; }
            else if (c is '(' or '<')
            {
                int end = PdfSyntax.SkipValue(s, i);
                sb.Append('<').Append(Hex(Aes256(PdfSyntax.StringBytes(s[i..end]), key))).Append('>');
                i = end;
            }
            else if (c == '/')
            {
                int end = PdfSyntax.SkipValue(s, i); // Name – kann „(“ oder „<“ nicht enthalten, aber Zeichen wie „#28“
                sb.Append(s, i, end - i);
                i = end;
            }
            else if (c == '%')
            {
                while (i < s.Length && s[i] is not ('\r' or '\n')) sb.Append(s[i++]);
            }
            else { sb.Append(c); i++; }
        }
        return sb.ToString();
    }

    /// <summary>AES-256-CBC mit zufälligem IV vorneweg und PKCS#7-Auffüllung (AESV3).</summary>
    private static byte[] Aes256(byte[] data, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var iv = RandomNumberGenerator.GetBytes(16);
        return Concat(iv, aes.EncryptCbc(data, iv, PaddingMode.PKCS7));
    }

    private static byte[] AesNoPadding(byte[] data, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(data, new byte[16], PaddingMode.None);
    }

    private static string NewId()
    {
        var id = Hex(RandomNumberGenerator.GetBytes(16));
        return $"[<{id}> <{id}>]";
    }

    private static string Hex(byte[] b) => Convert.ToHexString(b);

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        int at = 0;
        foreach (var p in parts) { p.CopyTo(result, at); at += p.Length; }
        return result;
    }
}
