using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace VelluraPdf.Tests;

/// <summary>Signiert Test-PDFs mit hier erzeugten Zertifikaten; im Repository liegen keine Schlüssel.</summary>
public static class TestSigner
{
    private const string Sha256 = "2.16.840.1.101.3.4.2.1";
    public const string Pades = "ETSI.CAdES.detached";

    public static X509Certificate2 Certificate(string name, AsymmetricAlgorithm? key = null, DateTimeOffset? from = null, DateTimeOffset? to = null, string? purpose = null)
    {
        key ??= RSA.Create(2048);
        var subject = new X500DistinguishedName("CN=\"" + name + "\"");
        var request = key is RSA rsa ? new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            : new CertificateRequest(subject, (ECDsa)key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        if (purpose is not null) request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(purpose)], true));
        return request.CreateSelfSigned(from ?? DateTimeOffset.Now.AddDays(-1), to ?? DateTimeOffset.Now.AddYears(1));
    }

    /// <summary>Attribut „signing-certificate-v2“ (SHA-256 des Zertifikats).</summary>
    private static AsnEncodedData SigningCertificate(X509Certificate2 cert)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence()) using (w.PushSequence()) using (w.PushSequence()) w.WriteOctetString(SHA256.HashData(cert.RawData));
        return new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.47"), w.Encode());
    }

    public static byte[] Cms(byte[] data, X509Certificate2 cert, bool detached = true, string digest = Sha256, X509Certificate2? claimed = null, int stamps = 0, RSASignaturePadding? padding = null)
    {
        var cms = new SignedCms(new ContentInfo(data), detached);
        var signer = padding is null ? new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, cert)
            : new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, cert, null, padding);
        signer.DigestAlgorithm = new Oid(digest);
        signer.IncludeOption = X509IncludeOption.EndCertOnly;
        signer.SignedAttributes.Add(SigningCertificate(claimed ?? cert));
        cms.ComputeSignature(signer, silent: true);
        for (int i = 0; i < stamps; i++)
            cms.SignerInfos[0].AddUnsignedAttribute(new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.14"), Timestamp(SHA256.HashData(cms.SignerInfos[0].GetSignature()))));
        return cms.Encode();
    }

    public static readonly DateTimeOffset StampTime = new(2026, 11, 5, 9, 30, 0, TimeSpan.Zero);

    /// <summary>Zeitstempel nach RFC 3161 über einen SHA-256-Hash.</summary>
    public static byte[] Timestamp(byte[] hash)
    {
        using var tsa = Certificate("Test-Zeitstempeldienst", from: StampTime.AddMonths(-1), purpose: "1.3.6.1.5.5.7.3.8");
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())
        {
            w.WriteInteger(1);
            w.WriteObjectIdentifier("1.2.3.4");
            using (w.PushSequence())
            {
                using (w.PushSequence()) w.WriteObjectIdentifier(Sha256);
                w.WriteOctetString(hash);
            }
            w.WriteInteger(4711);
            w.WriteGeneralizedTime(StampTime, omitFractionalSeconds: true);
        }
        var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), w.Encode()));
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, tsa) { DigestAlgorithm = new Oid(Sha256), IncludeOption = X509IncludeOption.EndCertOnly };
        signer.SignedAttributes.Add(SigningCertificate(tsa));
        cms.ComputeSignature(signer, silent: true);
        return cms.Encode();
    }

    /// <summary>
    /// Signatur als Ergänzung anhängen – für Dateien aus <see cref="TestPdf"/> (Objekt 1 = Katalog, klassische Querverweise), auch mehrmals.
    /// <paramref name="sign"/> liefert zu den signierten Bytes den Wert für /Contents.
    /// </summary>
    public static byte[] Sign(byte[] pdf, Func<byte[], byte[]> sign, string field = "Signatur1", string subFilter = Pades, int room = 8192, bool nested = false)
    {
        var latin = Encoding.Latin1;
        var text = latin.GetString(pdf);
        string Last(int num) => Regex.Matches(text, $@"(?m)^{num} 0 obj\s*(.*?)\s*endobj", RegexOptions.Singleline)[^1].Groups[1].Value;
        int size = Regex.Matches(text, @"/Size (\d+)").Max(m => int.Parse(m.Groups[1].Value));
        var previous = Regex.Matches(text, @"startxref\s+(\d+)")[^1].Groups[1].Value;
        int pages = int.Parse(Regex.Match(Last(1), @"/Pages (\d+) 0 R").Groups[1].Value);
        int page = int.Parse(Regex.Match(Last(pages), @"/Kids \[\s*(\d+) 0 R").Groups[1].Value), widget = size + 1;
        var catalog = Last(1);
        var first = Last(page);
        catalog = catalog.Contains("/Fields [") ? catalog.Replace("/Fields [", $"/Fields [{widget} 0 R ") : catalog[..^2] + $"/AcroForm << /SigFlags 3 /Fields [{widget} 0 R] >> >>";
        first = first.Contains("/Annots [") ? first.Replace("/Annots [", $"/Annots [{widget} 0 R ") : first[..^2] + $"/Annots [{widget} 0 R] >>";
        if (nested)
        {
            // Feldname „Antrag.Seite1.<field>“: Im Formular steht nur das oberste Feld
            catalog = catalog.Replace($"/Fields [{widget} 0 R", $"/Fields [{widget + 1} 0 R");
        }
        const string range = "[0 ********** ********** **********]";
        var objects = new SortedDictionary<int, string>
        {
            [1] = catalog, [page] = first,
            [size] = $"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /{subFilter} /M (D:20261104120000+01'00') /Reason (Freigabe) /ByteRange {range} /Contents <{new string('0', room * 2)}> >>",
            [widget] = $"<< /Type /Annot /Subtype /Widget /FT /Sig /T ({field}) /F 132 /Rect [0 0 0 0] /P {page} 0 R /V {size} 0 R >>",
        };
        if (nested)
        {
            objects[widget] = objects[widget].Replace("/FT /Sig", $"/FT /Sig /Parent {widget + 2} 0 R");
            objects[widget + 1] = $"<< /T (Antrag) /Kids [{widget + 2} 0 R] >>";
            objects[widget + 2] = $"<< /T (Seite1) /Parent {widget + 1} 0 R /Kids [{widget} 0 R] >>";
        }
        var added = new StringBuilder("\n");
        var xref = new StringBuilder("xref\n");
        foreach (var (num, body) in objects)
        {
            xref.Append($"{num} 1\n{pdf.Length + added.Length:D10} 00000 n \n");
            added.Append($"{num} 0 obj\n{body}\nendobj\n");
        }
        int at = pdf.Length + added.Length;
        added.Append(xref).Append($"trailer\n<< /Size {size + (nested ? 4 : 2)} /Root 1 0 R /Prev {previous} >>\nstartxref\n{at}\n%%EOF\n");
        var tail = added.ToString();
        int gap = pdf.Length + tail.IndexOf("/Contents <", StringComparison.Ordinal) + 10, after = gap + room * 2 + 2, total = pdf.Length + tail.Length;
        byte[] all = [.. pdf, .. latin.GetBytes(tail.Replace(range, $"[0 {gap} {after} {total - after}]".PadRight(range.Length)))];
        latin.GetBytes(Convert.ToHexString(sign([.. all[..gap], .. all[after..]]))).CopyTo(all, gap + 1);
        return all;
    }

    public static byte[] Sign(byte[] pdf, X509Certificate2 cert, string field = "Signatur1") => Sign(pdf, d => Cms(d, cert), field);

    /// <summary>Etwas anhängen, ohne den signierten Teil zu berühren (Seite 1 wird gedreht).</summary>
    public static byte[] Append(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var kids = Regex.Match(text, @"/Kids \[\s*(\d+) 0 R").Groups[1].Value;
        var body = Regex.Matches(text, $@"(?m)^{kids} 0 obj\s*(.*?)\s*endobj", RegexOptions.Singleline)[^1].Groups[1].Value;
        var added = $"\n{kids} 0 obj\n{body[..^2]}/Rotate 90 >>\nendobj\n";
        int size = Regex.Matches(text, @"/Size (\d+)").Max(m => int.Parse(m.Groups[1].Value));
        var previous = Regex.Matches(text, @"startxref\s+(\d+)")[^1].Groups[1].Value;
        return [.. pdf, .. Encoding.Latin1.GetBytes(added + $"xref\n{kids} 1\n{pdf.Length + 1:D10} 00000 n \ntrailer\n<< /Size {size} /Root 1 0 R /Prev {previous} >>\nstartxref\n{pdf.Length + added.Length}\n%%EOF\n")];
    }
}
