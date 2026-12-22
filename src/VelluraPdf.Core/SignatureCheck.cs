using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using VelluraPdf.Engine;

namespace VelluraPdf.Core;

/// <summary>Ist das Dokument noch so, wie es signiert wurde?</summary>
public enum SignatureIntegrity
{
    /// <summary>Unverändert; die Signatur umfasst die ganze Datei.</summary>
    Intact,
    /// <summary>Der signierte Stand ist unverändert, danach wurde aber etwas angehängt.</summary>
    Extended,
    /// <summary>Dokument oder Signatur wurde verändert.</summary>
    Broken,
    /// <summary>Lässt sich nicht beurteilen (Aufbau, Verfahren, Dateigröße). Gilt nie als gültig.</summary>
    Unverifiable,
}

/// <summary>Ist belegt, wem das Zertifikat gehört?</summary>
public enum SignerTrust
{
    Unknown,
    /// <summary>Der Aussteller ist dem Betriebssystem bekannt.</summary>
    System,
    /// <summary>Der Nutzer vertraut genau diesem Zertifikat.</summary>
    User,
    /// <summary>Abgelaufen oder noch nicht gültig.</summary>
    Expired,
}

/// <summary>Warum eine Signatur nicht prüfbar ist.</summary>
public enum SignatureProblem { None, Structure, UnsupportedFormat, WeakAlgorithm, UnsupportedKey, FileTooLarge }

/// <summary>Geprüfte Signatur. Namen sind nur belegt, wenn <see cref="Trust"/> das sagt.</summary>
public sealed record SignatureResult(SignatureIntegrity Integrity, SignerTrust Trust, SignatureProblem Problem = SignatureProblem.None)
{
    public string Signer { get; init; } = "";
    public string Issuer { get; init; } = "";
    public string Reason { get; init; } = "";
    /// <summary>Vom Unterzeichner angegebene Zeit (nicht belegt).</summary>
    public DateTimeOffset? ClaimedTime { get; init; }
    /// <summary>Zeitpunkt aus einem Zeitstempel, der zu dieser Signatur passt.</summary>
    public DateTimeOffset? StampedTime { get; init; }
    public string StampedBy { get; init; } = "";
    /// <summary>Dokument-Zeitstempel: belegt einen Zeitpunkt, keine Unterschrift.</summary>
    public bool IsTimestamp { get; init; }
    public DateTimeOffset? ValidFrom { get; init; }
    public DateTimeOffset? ValidTo { get; init; }
    /// <summary>SHA-256 des Zertifikats (Hex); leer, wenn es fehlt.</summary>
    public string Fingerprint { get; init; } = "";
    /// <summary>Länge des signierten Stands in Bytes.</summary>
    public int SignedLength { get; init; }

    public bool IsTrusted => Trust is SignerTrust.System or SignerTrust.User;
}

/// <summary>Alle Signaturen eines Dokuments; <paramref name="File"/> ist die geprüfte Datei.</summary>
public sealed record SignatureReport(IReadOnlyList<SignatureResult> Signatures, byte[]? File)
{
    /// <summary>Der Stand, der unterschrieben wurde – ohne spätere Ergänzungen.</summary>
    public byte[]? SignedVersion(SignatureResult s) =>
        File is not null && s.Integrity == SignatureIntegrity.Extended ? File[..s.SignedLength] : null;
}

/// <summary>
/// Prüft digitale Signaturen in PDFs, ohne Netzzugriff. Grundsatz: Was nicht eindeutig stimmt, ist „nicht prüfbar“ oder
/// „ungültig“, nie „gültig“. Ob ein Zertifikat gesperrt wurde, wird nicht abgefragt.
/// </summary>
public static class SignatureCheck
{
    private const string OidDigest = "1.2.840.113549.1.9.4", OidSigningCert = "1.2.840.113549.1.9.16.2.12",
        OidSigningCertV2 = "1.2.840.113549.1.9.16.2.47", OidTimestamp = "1.2.840.113549.1.9.16.2.14";

    private static readonly Dictionary<string, HashAlgorithmName> Digests = new()
    {
        ["2.16.840.1.101.3.4.2.1"] = HashAlgorithmName.SHA256,
        ["2.16.840.1.101.3.4.2.2"] = HashAlgorithmName.SHA384,
        ["2.16.840.1.101.3.4.2.3"] = HashAlgorithmName.SHA512,
        ["1.3.14.3.2.26"] = HashAlgorithmName.SHA1,
        ["1.2.840.113549.2.5"] = HashAlgorithmName.MD5,
    };

    /// <summary>Signaturverfahren, die .NET prüft. Andere (SHA-3, Plain-ECDSA nach BSI …) sind „nicht prüfbar“, nicht „ungültig“.</summary>
    private static readonly HashSet<string> SignatureAlgorithms =
    [
        "1.2.840.113549.1.1.1", "1.2.840.113549.1.1.4", "1.2.840.113549.1.1.5", "1.2.840.113549.1.1.10",   // RSA, mit MD5/SHA-1, PSS
        "1.2.840.113549.1.1.11", "1.2.840.113549.1.1.12", "1.2.840.113549.1.1.13",                          // RSA mit SHA-256/384/512
        "1.2.840.10045.2.1", "1.2.840.10045.4.1", "1.2.840.10045.4.3.2", "1.2.840.10045.4.3.3", "1.2.840.10045.4.3.4", // ECDSA
    ];

    /// <summary>Verwendungszwecke, die zum Unterschreiben passen. Ein Webserver-Zertifikat gehört nicht dazu, obwohl sein Aussteller bekannt ist.</summary>
    private static readonly HashSet<string> SigningPurposes =
    [
        "2.5.29.37.0",              // beliebig
        "1.3.6.1.5.5.7.3.4",        // E-Mail
        "1.3.6.1.5.5.7.3.36",       // Dokumente signieren (RFC 9336)
        "1.3.6.1.4.1.311.10.3.12",  // Dokumente signieren (Microsoft)
        "1.2.840.113583.1.1.5",     // PDF signieren (Adobe)
    ];

    /// <param name="trusted">Fingerabdrücke (SHA-256, Hex) der Zertifikate, denen der Nutzer vertraut.</param>
    public static SignatureReport Run(PdfSignatureSet set, IReadOnlySet<string> trusted) =>
        new(set.Signatures.Select(s => Check(s, set.File, trusted)).ToList(), set.File);

    private static SignatureResult Check(PdfSignature s, byte[]? file, IReadOnlySet<string> trusted)
    {
        var basis = new SignatureResult(SignatureIntegrity.Unverifiable, SignerTrust.Unknown)
        {
            Reason = Clean(s.Reason), ClaimedTime = ParseDate(s.Time), IsTimestamp = s.SubFilter == "ETSI.RFC3161",
        };
        SignatureResult Fail(SignatureProblem p) => basis with { Problem = p };

        if (s.SubFilter is not ("adbe.pkcs7.detached" or "ETSI.CAdES.detached" or "ETSI.RFC3161")) return Fail(SignatureProblem.UnsupportedFormat);
        if (file is null) return Fail(SignatureProblem.FileTooLarge);
        if (SignedParts(s, file) is not { } parts) return Fail(SignatureProblem.Structure);
        basis = basis with { SignedLength = parts.End };
        try
        {
            var der = TrimPadding(s.Contents);
            if (der is null) return Fail(SignatureProblem.Structure);
            var data = new byte[parts.GapStart + parts.End - parts.GapEnd];
            file.AsSpan(0, parts.GapStart).CopyTo(data);
            file.AsSpan(parts.GapEnd, parts.End - parts.GapEnd).CopyTo(data.AsSpan(parts.GapStart));
            var intact = parts.End == file.Length ? SignatureIntegrity.Intact : SignatureIntegrity.Extended;
            return basis.IsTimestamp ? CheckTimestamp(basis, der, data, intact, trusted) : CheckCms(basis, der, data, intact, trusted);
        }
        catch (Exception e) when (e is CryptographicException or AsnContentException or PlatformNotSupportedException or NotSupportedException or ArgumentException or FormatException or InvalidOperationException)
        {
            return Fail(SignatureProblem.Structure);
        }
    }

    /// <summary>
    /// Signierte Bereiche streng prüfen: vom Dateianfang bis zur Lücke und von dort bis zum Ende des signierten Stands. Die Lücke
    /// darf nichts enthalten als genau den Signaturwert – sonst ließe sich dort unbemerkt Inhalt unterbringen.
    /// </summary>
    private static (int GapStart, int GapEnd, int End)? SignedParts(PdfSignature s, byte[] file)
    {
        if (s.ByteRange is not [0, > 0 and var gapStart, var gapEnd, > 0 and var rest]) return null;
        long end = (long)gapEnd + rest;
        if (gapEnd <= gapStart + 2 || end > file.Length) return null;
        if (file[gapStart] != '<' || file[gapEnd - 1] != '>') return null;
        var hex = file.AsSpan(gapStart + 1, gapEnd - gapStart - 2);
        if (hex.Length != s.Contents.Length * 2) return null; // auch keine Leerzeichen: Kein übliches Programm schreibt sie
        for (int i = 0; i < s.Contents.Length; i++)
        {
            int hi = HexValue(hex[2 * i]), lo = HexValue(hex[2 * i + 1]);
            if (hi < 0 || lo < 0 || (hi << 4 | lo) != s.Contents[i]) return null;
        }
        return (gapStart, gapEnd, (int)end);
    }

    private static int HexValue(byte c) => c switch
    {
        >= (byte)'0' and <= (byte)'9' => c - '0',
        >= (byte)'A' and <= (byte)'F' => c - 'A' + 10,
        >= (byte)'a' and <= (byte)'f' => c - 'a' + 10,
        _ => -1,
    };

    /// <summary>CMS-Struktur ohne Füllbytes; null, wenn dahinter etwas anderes als Nullen steht.</summary>
    private static byte[]? TrimPadding(byte[] contents)
    {
        AsnDecoder.ReadEncodedValue(contents, AsnEncodingRules.BER, out _, out _, out int used);
        return contents.AsSpan(used).ContainsAnyExcept((byte)0) ? null : contents[..used];
    }

    private static SignatureResult CheckCms(SignatureResult basis, byte[] der, byte[] data, SignatureIntegrity intact, IReadOnlySet<string> trusted)
    {
        var cms = new SignedCms(new ContentInfo(data), detached: true);
        cms.Decode(der);
        // Die Struktur darf keinen eigenen Inhalt mitbringen: Signiert sein muss das Dokument, nicht etwas anderes.
        // (SignedCms.Detached gibt nur den Wert aus dem Konstruktor zurück.)
        if (HasContent(der) || cms.SignerInfos.Count != 1) return basis with { Problem = SignatureProblem.Structure };
        var signer = cms.SignerInfos[0];
        if (signer.Certificate is not { } cert) return basis with { Problem = SignatureProblem.Structure };
        basis = Describe(basis, cert);

        if (signer.DigestAlgorithm.Value is not { } oid || !Digests.TryGetValue(oid, out var hash)) return basis with { Problem = SignatureProblem.UnsupportedKey };
        if (Attribute(signer.SignedAttributes, OidDigest) is { } digest)
        {
            var expected = AsnDecoder.ReadOctetString(digest, AsnEncodingRules.BER, out _);
            if (!CryptographicOperations.HashData(hash, data).AsSpan().SequenceEqual(expected)) return basis with { Integrity = SignatureIntegrity.Broken };
        }
        else if (signer.SignedAttributes.Count > 0) return basis with { Integrity = SignatureIntegrity.Broken };

        if (KeySize(cert) is not { } key || !SignatureAlgorithms.Contains(signer.SignatureAlgorithm.Value ?? "")) return basis with { Problem = SignatureProblem.UnsupportedKey };
        try { signer.CheckSignature(verifySignatureOnly: true); }
        catch (CryptographicException) { return basis with { Integrity = SignatureIntegrity.Broken }; }
        if (!MatchesSigningCertificate(signer, cert)) return basis with { Integrity = SignatureIntegrity.Broken };
        if (hash == HashAlgorithmName.SHA1 || hash == HashAlgorithmName.MD5 || key.Weak) return basis with { Problem = SignatureProblem.WeakAlgorithm };

        // Mehrere Zeitstempel sind erlaubt; es zählt der früheste, der zu dieser Signatur passt.
        foreach (var token in Values(signer.UnsignedAttributes, OidTimestamp))
            if (Rfc3161TimestampToken.TryDecode(token, out var stamp, out _) && stamp.VerifySignatureForSignerInfo(signer, out var tsa)
                && (basis.StampedTime is null || stamp.TokenInfo.Timestamp < basis.StampedTime))
                basis = basis with { StampedTime = stamp.TokenInfo.Timestamp, StampedBy = tsa is null ? "" : Name(tsa, issuer: false) };
        return basis with { Integrity = intact, Trust = TrustOf(cert, cms.Certificates, trusted, checkPurpose: true) };
    }

    /// <summary>Bringt die CMS-Struktur einen Inhalt mit, und sei er leer? (ContentInfo → SignedData → encapContentInfo → eContent)</summary>
    private static bool HasContent(byte[] der)
    {
        var info = new AsnReader(der, AsnEncodingRules.BER).ReadSequence();
        info.ReadObjectIdentifier();
        var signed = info.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
        signed.ReadInteger();
        signed.ReadSetOf();
        var content = signed.ReadSequence();
        content.ReadObjectIdentifier();
        return content.HasData;
    }

    private static SignatureResult CheckTimestamp(SignatureResult basis, byte[] der, byte[] data, SignatureIntegrity intact, IReadOnlySet<string> trusted)
    {
        if (!Rfc3161TimestampToken.TryDecode(der, out var token, out _)) return basis with { Problem = SignatureProblem.Structure };
        basis = basis with { StampedTime = token.TokenInfo.Timestamp };
        if (!token.VerifySignatureForData(data, out var tsa) || tsa is null) return basis with { Integrity = SignatureIntegrity.Broken };
        basis = Describe(basis, tsa) with { StampedBy = Name(tsa, issuer: false) };
        if (token.TokenInfo.HashAlgorithmId.Value is not { } oid || !Digests.TryGetValue(oid, out var hash) || hash == HashAlgorithmName.SHA1 || hash == HashAlgorithmName.MD5
            || KeySize(tsa) is not { Weak: false })
            return basis with { Problem = SignatureProblem.WeakAlgorithm };
        return basis with { Integrity = intact, Trust = TrustOf(tsa, token.AsSignedCms().Certificates, trusted, checkPurpose: false) };
    }

    /// <summary>null = Schlüsselart hier nicht unterstützt (z. B. Brainpool-Kurven unter macOS).</summary>
    private static (int Bits, bool Weak)? KeySize(X509Certificate2 cert)
    {
        try
        {
            using var rsa = cert.GetRSAPublicKey();
            if (rsa is not null) return (rsa.KeySize, rsa.KeySize < 2048);
            using var ec = cert.GetECDsaPublicKey();
            return ec is null ? null : (ec.KeySize, ec.KeySize < 224);
        }
        catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException or NotSupportedException) { return null; }
    }

    /// <summary>Nennt die Signatur ihr Zertifikat (PAdES), muss es das verwendete sein – sonst wurde es ausgetauscht. Sind beide Fassungen des Attributs da, müssen beide passen.</summary>
    private static bool MatchesSigningCertificate(SignerInfo signer, X509Certificate2 cert)
    {
        if (Attribute(signer.SignedAttributes, OidSigningCertV2) is { } v2)
        {
            var id = new AsnReader(v2, AsnEncodingRules.BER).ReadSequence().ReadSequence().ReadSequence();
            var hash = HashAlgorithmName.SHA256;
            if (id.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
            {
                if (!Digests.TryGetValue(id.ReadSequence().ReadObjectIdentifier(), out hash)) return false;
            }
            if (!id.ReadOctetString().AsSpan().SequenceEqual(CryptographicOperations.HashData(hash, cert.RawData))) return false;
        }
        if (Attribute(signer.SignedAttributes, OidSigningCert) is { } v1)
            return new AsnReader(v1, AsnEncodingRules.BER).ReadSequence().ReadSequence().ReadSequence().ReadOctetString()
                .AsSpan().SequenceEqual(SHA1.HashData(cert.RawData));
        return true;
    }

    /// <summary>Genau ein Wert des Attributs; mehrfache Attribute sind unzulässig und gelten als Fehler.</summary>
    private static byte[]? Attribute(CryptographicAttributeObjectCollection attributes, string oid)
    {
        var values = Values(attributes, oid);
        return values.Count > 1 ? throw new CryptographicException() : values.FirstOrDefault();
    }

    private static List<byte[]> Values(CryptographicAttributeObjectCollection attributes, string oid) =>
        attributes.Cast<CryptographicAttributeObject>().Where(a => a.Oid?.Value == oid).SelectMany(a => a.Values.Cast<AsnEncodedData>()).Select(v => v.RawData).ToList();

    private static SignerTrust TrustOf(X509Certificate2 cert, X509Certificate2Collection others, IReadOnlySet<string> trusted, bool checkPurpose)
    {
        var now = DateTime.Now;
        bool timely = now >= cert.NotBefore && now <= cert.NotAfter;
        if (trusted.Contains(FingerprintOf(cert))) return timely ? SignerTrust.User : SignerTrust.Expired;

        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;      // kein Netzzugriff
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ExtraStore.AddRange(others);
        bool built;
        try { built = chain.Build(cert); }
        catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException) { return SignerTrust.Unknown; }
        if (built) return timely && (!checkPurpose || IsForSigning(cert)) ? SignerTrust.System : SignerTrust.Unknown;
        return chain.ChainStatus.All(s => s.Status is X509ChainStatusFlags.NotTimeValid or X509ChainStatusFlags.NoError) && (!checkPurpose || IsForSigning(cert))
            ? SignerTrust.Expired : SignerTrust.Unknown;
    }

    private static bool IsForSigning(X509Certificate2 cert)
    {
        foreach (var ext in cert.Extensions)
        {
            if (ext is X509KeyUsageExtension usage && (usage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == 0) return false;
            if (ext is X509EnhancedKeyUsageExtension purposes && !purposes.EnhancedKeyUsages.Cast<Oid>().Any(o => SigningPurposes.Contains(o.Value ?? ""))) return false;
        }
        return true;
    }

    public static string FingerprintOf(X509Certificate2 cert) => Convert.ToHexString(SHA256.HashData(cert.RawData));

    private static SignatureResult Describe(SignatureResult r, X509Certificate2 cert) => r with
    {
        Signer = Name(cert, issuer: false), Issuer = Name(cert, issuer: true), Fingerprint = FingerprintOf(cert),
        ValidFrom = cert.NotBefore, ValidTo = cert.NotAfter,
    };

    private static string Name(X509Certificate2 cert, bool issuer)
    {
        try { return Clean(cert.GetNameInfo(X509NameType.SimpleName, issuer)); }
        catch (CryptographicException) { return ""; }
    }

    /// <summary>Text aus der Datei für die Anzeige: ohne Steuer- und Richtungszeichen, die etwas anderes vortäuschen könnten.</summary>
    internal static string Clean(string s)
    {
        var text = string.Concat(s.Select(c => char.IsControl(c) ? ' ' : c)
            .Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))).Trim();
        return text.Length > 120 ? text[..120] + "…" : text;
    }

    /// <summary>PDF-Datum „D:JJJJMMTTHHmmSS+hh'mm'“; ohne Zeitzone gilt UTC.</summary>
    internal static DateTimeOffset? ParseDate(string s)
    {
        var t = s.StartsWith("D:", StringComparison.Ordinal) ? s[2..] : s;
        int digits = t.TakeWhile(char.IsAsciiDigit).Count();
        if (digits < 8) return null;
        var full = (t[..Math.Min(digits, 14)] + "000000")[..14];
        if (!DateTime.TryParseExact(full, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return null;
        var zone = t[digits..].Replace("'", "");
        var offset = TimeSpan.Zero;
        if (zone.Length >= 3 && zone[0] is '+' or '-' && int.TryParse(zone[1..3], out int h))
        {
            int m = zone.Length >= 5 && int.TryParse(zone[3..5], out int mm) ? mm : 0;
            offset = new TimeSpan(h, m, 0) * (zone[0] == '-' ? -1 : 1);
        }
        try { return new DateTimeOffset(time, offset); }
        catch (ArgumentException) { return null; }
    }
}
