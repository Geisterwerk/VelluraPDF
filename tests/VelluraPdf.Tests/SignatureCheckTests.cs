using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Digitale Signaturen prüfen: Was nicht eindeutig stimmt, darf nie als unverändert gelten.</summary>
public sealed class SignatureCheckTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();
    private readonly byte[] _plain;

    public SignatureCheckTests() => _plain = File.ReadAllBytes(TestPdf.Create(_tmp.File("plain.pdf"), pages: 2));

    public void Dispose() => _tmp.Dispose();

    private string Write(byte[] pdf, string name = "s.pdf")
    {
        File.WriteAllBytes(_tmp.File(name), pdf);
        return _tmp.File(name);
    }

    private SignatureReport Report(byte[] pdf, params string[] trusted)
    {
        using var doc = _engine.Open(Write(pdf)).Document;
        return SignatureCheck.Run(doc.ReadSignatures()!, trusted.ToHashSet());
    }

    private SignatureResult Check(byte[] pdf, params string[] trusted) => Assert.Single(Report(pdf, trusted).Signatures);

    [Fact]
    public void An_untouched_document_is_intact_and_its_signer_unknown_until_trusted()
    {
        using var cert = TestSigner.Certificate("Erika Beispiel");
        var pdf = TestSigner.Sign(_plain, cert);
        var s = Check(pdf);
        Assert.Equal((SignatureIntegrity.Intact, SignerTrust.Unknown), (s.Integrity, s.Trust));
        Assert.Equal(("Erika Beispiel", "Freigabe"), (s.Signer, s.Reason));
        Assert.Equal(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.FromHours(1)), s.ClaimedTime);
        Assert.Null(s.StampedTime);
        Assert.Equal(SignerTrust.User, Check(pdf, s.Fingerprint).Trust);
        using var other = TestSigner.Certificate("Erika Beispiel"); // gleicher Name, anderes Zertifikat
        Assert.Equal(SignerTrust.Unknown, Check(TestSigner.Sign(_plain, other), s.Fingerprint).Trust);
    }

    public static TheoryData<string> Algorithms => ["rsa", "pss", "p256", "p384"];

    [Theory]
    [MemberData(nameof(Algorithms))]
    public void Common_algorithms_are_supported(string kind)
    {
        using var cert = TestSigner.Certificate("A", kind switch
        {
            "p256" => ECDsa.Create(ECCurve.NamedCurves.nistP256), "p384" => ECDsa.Create(ECCurve.NamedCurves.nistP384), _ => RSA.Create(3072),
        });
        var padding = kind == "pss" ? RSASignaturePadding.Pss : null;
        var pdf = TestSigner.Sign(_plain, d => TestSigner.Cms(d, cert, padding: padding));
        Assert.Equal(SignatureIntegrity.Intact, Check(pdf).Integrity);
        pdf[300] ^= 1;
        Assert.Equal(SignatureIntegrity.Broken, Check(pdf).Integrity);
    }

    [Fact]
    public void Every_changed_byte_outside_the_signature_breaks_it()
    {
        using var cert = TestSigner.Certificate("A");
        var pdf = TestSigner.Sign(_plain, cert);
        using var doc = _engine.Open(Write(pdf)).Document;
        var set = doc.ReadSignatures()!;
        var gap = set.Signatures[0].ByteRange;
        // Stichproben über die ganze Datei, unabhängig davon, ob PDFium sie noch öffnen könnte
        for (int i = 0; i < pdf.Length; i += 97)
        {
            if (i >= gap[1] && i < gap[2]) continue;
            var changed = (byte[])pdf.Clone();
            changed[i] ^= 0x20;
            Assert.Equal(SignatureIntegrity.Broken, SignatureCheck.Run(set with { File = changed }, new HashSet<string>()).Signatures[0].Integrity);
        }
    }

    [Fact]
    public void Later_additions_are_reported_and_the_signed_version_can_be_recovered()
    {
        using var cert = TestSigner.Certificate("A");
        var signed = TestSigner.Sign(_plain, cert);
        var report = Report(TestSigner.Append(signed));
        var s = Assert.Single(report.Signatures);
        Assert.Equal(SignatureIntegrity.Extended, s.Integrity);
        Assert.Equal(signed, report.SignedVersion(s));
        Assert.Equal(SignatureIntegrity.Extended, Check([.. signed, (byte)'\n']).Integrity);
    }

    [Fact]
    public void A_second_signature_leaves_the_first_one_valid()
    {
        using var a = TestSigner.Certificate("Anna");
        using var b = TestSigner.Certificate("Bert");
        var report = Report(TestSigner.Sign(TestSigner.Sign(_plain, a), b, "Signatur2"));
        Assert.Equal(SignatureIntegrity.Extended, report.Signatures.Single(s => s.Signer == "Anna").Integrity);
        Assert.Equal(SignatureIntegrity.Intact, report.Signatures.Single(s => s.Signer == "Bert").Integrity);
    }

    [Fact]
    public void Manipulated_byte_ranges_are_never_accepted()
    {
        using var cert = TestSigner.Certificate("A");
        var pdf = TestSigner.Sign(_plain, cert);
        using var doc = _engine.Open(Write(pdf)).Document;
        var set = doc.ReadSignatures()!;
        var sig = set.Signatures[0];
        int gap = sig.ByteRange[1], after = sig.ByteRange[2], rest = sig.ByteRange[3];
        int[][] ranges =
        [
            [], [0, gap], [0, gap, after], [1, gap - 1, after, rest], [0, gap - 5, after, rest], [0, gap + 1, after, rest], [0, gap, after + 5, rest - 5],
            [0, gap, after, rest + 1], [0, gap, after, 0], [0, gap, after, -1], [0, after, gap, rest], [0, gap, after, rest, 0, 0],
            [0, gap, int.MaxValue, int.MaxValue], [0, pdf.Length, pdf.Length, 1], [0, 0, 0, pdf.Length], [0, gap, gap, pdf.Length - gap],
        ];
        foreach (var range in ranges)
        {
            var r = SignatureCheck.Run(set with { Signatures = [sig with { ByteRange = range }] }, new HashSet<string>()).Signatures[0];
            Assert.True(r.Integrity == SignatureIntegrity.Unverifiable, $"[{string.Join(' ', range)}]: {r.Integrity}");
        }
    }

    [Fact]
    public void Hidden_data_embedded_content_and_foreign_certificates_are_rejected()
    {
        using var cert = TestSigner.Certificate("A");
        using var other = TestSigner.Certificate("B");
        SignatureResult With(Func<byte[], byte[]> sign, string filter = TestSigner.Pades) => Check(TestSigner.Sign(_plain, sign, subFilter: filter));

        // Etwas hinter der CMS-Struktur im reservierten Platz
        Assert.Equal(SignatureIntegrity.Unverifiable, With(d => [.. TestSigner.Cms(d, cert), 0, 0, 65]).Integrity);
        // Signatur bringt ihren eigenen Inhalt mit – passend signiert, aber nicht das Dokument
        Assert.Equal(SignatureIntegrity.Unverifiable, With(_ => TestSigner.Cms("anderes"u8.ToArray(), cert, detached: false)).Integrity);
        Assert.Equal(SignatureIntegrity.Unverifiable, With(d => TestSigner.Cms(d, cert, detached: false)).Integrity);
        // Signatur eines anderen Dokuments
        Assert.Equal(SignatureIntegrity.Broken, With(_ => TestSigner.Cms("anderes"u8.ToArray(), cert)).Integrity);
        // Attribut nennt ein anderes Zertifikat
        Assert.Equal(SignatureIntegrity.Broken, With(d => TestSigner.Cms(d, cert, claimed: other)).Integrity);
        // kein CMS, leer, unbekannte Art
        Assert.Equal(SignatureIntegrity.Unverifiable, With(_ => [1, 2, 3]).Integrity);
        Assert.Equal(SignatureIntegrity.Unverifiable, With(_ => []).Integrity);
        Assert.Equal(SignatureProblem.UnsupportedFormat, With(d => TestSigner.Cms(d, cert), "adbe.x509.rsa_sha1").Problem);
        Assert.Equal(SignatureIntegrity.Intact, With(d => TestSigner.Cms(d, cert), "adbe.pkcs7.detached").Integrity);
        Assert.Equal(SignatureProblem.FileTooLarge, SignatureCheck.Run(new PdfSignatureSet([new PdfSignature([1], [0, 1, 2, 3], TestSigner.Pades, "", "")], null), new HashSet<string>()).Signatures[0].Problem);
    }

    /// <summary>PDFium meldet nur Felder der obersten Ebene – übersehen hieße: keine Anzeige und Verlust beim Speichern ohne Rückfrage.</summary>
    [Fact]
    public async Task Signatures_in_nested_form_fields_are_found_and_removed_when_rewriting()
    {
        using var cert = TestSigner.Certificate("A");
        var pdf = TestSigner.Sign(_plain, d => TestSigner.Cms(d, cert), nested: true);
        var s = Check(pdf);
        Assert.Equal((SignatureIntegrity.Intact, "A", "Freigabe"), (s.Integrity, s.Signer, s.Reason));
        Assert.Equal(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.FromHours(1)), s.ClaimedTime);

        using var session = new DocumentSession<RasterImage>(new PdfiumEngine(), r => r);
        await session.OpenAsync(Write(pdf));
        Assert.True(session.IsSigned);
        await session.Execute(new RotatePagesCommand([0], 90));
        Assert.Null(await session.SaveAsync(_tmp.File("neu.pdf")));
        using (var saved = _engine.Open(_tmp.File("neu.pdf")).Document) Assert.False(saved.IsSigned);
        Assert.DoesNotContain("/ByteRange", Encoding.Latin1.GetString(File.ReadAllBytes(_tmp.File("neu.pdf"))));

        // oben und verschachtelt zugleich: beide genau einmal
        using var b = TestSigner.Certificate("B");
        Assert.Equal(["A", "B"], Report(TestSigner.Sign(TestSigner.Sign(_plain, b), d => TestSigner.Cms(d, cert), "Zweite", nested: true)).Signatures.Select(x => x.Signer).Order());
    }

    [Fact]
    public void Unknown_signature_algorithms_are_unverifiable_not_invalid()
    {
        using var cert = TestSigner.Certificate("A");
        // Verfahren in der CMS-Struktur gegen „RSA mit SHA3-256“ tauschen (gleich lang wie ein OID mit 9 Bytes)
        var s = Check(TestSigner.Sign(_plain, d =>
        {
            var cms = TestSigner.Cms(d, cert);
            byte[] rsa = [0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x01, 0x01], sha3 = [0x06, 0x09, 0x60, 0x86, 0x48, 0x01, 0x65, 0x03, 0x04, 0x03, 0x0E];
            sha3.CopyTo(cms, cms.AsSpan().LastIndexOf(rsa));
            return cms;
        }));
        Assert.Equal((SignatureIntegrity.Unverifiable, SignatureProblem.UnsupportedKey), (s.Integrity, s.Problem));
    }

    [Fact]
    public void Outdated_algorithms_are_not_accepted()
    {
        using var weak = TestSigner.Certificate("A", RSA.Create(1024));
        Assert.Equal(SignatureProblem.WeakAlgorithm, Check(TestSigner.Sign(_plain, weak)).Problem);
        using var cert = TestSigner.Certificate("A");
        var s = Check(TestSigner.Sign(_plain, d => TestSigner.Cms(d, cert, digest: "1.3.14.3.2.26")));
        Assert.Equal((SignatureIntegrity.Unverifiable, SignatureProblem.WeakAlgorithm), (s.Integrity, s.Problem));
    }

    [Fact]
    public void Expired_certificates_are_never_shown_as_trusted()
    {
        using var old = TestSigner.Certificate("A", from: DateTimeOffset.Now.AddYears(-2), to: DateTimeOffset.Now.AddYears(-1));
        var pdf = TestSigner.Sign(_plain, old);
        var s = Check(pdf, SignatureCheck.FingerprintOf(old));
        Assert.Equal((SignatureIntegrity.Intact, SignerTrust.Expired), (s.Integrity, s.Trust));
        Assert.False(Check(pdf).IsTrusted);
    }

    [Fact]
    public void Timestamps_are_read_only_when_they_belong_to_the_signature()
    {
        using var cert = TestSigner.Certificate("A");
        var s = Check(TestSigner.Sign(_plain, d => TestSigner.Cms(d, cert, stamps: 1)));
        Assert.Equal((TestSigner.StampTime, "Test-Zeitstempeldienst"), (s.StampedTime, s.StampedBy));
        s = Check(TestSigner.Sign(_plain, d => TestSigner.Cms(d, cert, stamps: 2))); // mehrere sind erlaubt
        Assert.Equal((SignatureIntegrity.Intact, (DateTimeOffset?)TestSigner.StampTime), (s.Integrity, s.StampedTime));

        // Dokument-Zeitstempel
        var doc = TestSigner.Sign(_plain, d => TestSigner.Timestamp(SHA256.HashData(d)), subFilter: "ETSI.RFC3161");
        s = Check(doc);
        Assert.True(s.IsTimestamp);
        Assert.Equal((SignatureIntegrity.Intact, (DateTimeOffset?)TestSigner.StampTime), (s.Integrity, s.StampedTime));
        doc[300] ^= 1;
        Assert.Equal(SignatureIntegrity.Broken, Check(doc).Integrity);
    }

    [Fact]
    public void Misleading_characters_are_removed_from_names()
    {
        Assert.Equal("Anna  Beispiel", SignatureCheck.Clean("\u202EAnna\r\nBeispiel\u200B"));
        Assert.Equal(121, SignatureCheck.Clean(new string('x', 500)).Length);
        Assert.Null(SignatureCheck.ParseDate(""));
        Assert.Null(SignatureCheck.ParseDate("D:20269999"));
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero), SignatureCheck.ParseDate("D:20260102"));
        Assert.Equal(new TimeSpan(-3, -30, 0), SignatureCheck.ParseDate("D:20260102030405-03'30'")!.Value.Offset);
    }

    [Fact]
    public async Task Saving_elsewhere_keeps_the_signature_and_rewriting_removes_it()
    {
        using var cert = TestSigner.Certificate("A");
        var pdf = TestSigner.Sign(_plain, cert);
        using var session = new DocumentSession<RasterImage>(new PdfiumEngine(), r => r);
        await session.OpenAsync(Write(pdf));

        // Unverändert an anderem Ort: Byte für Byte dieselbe Datei, Signatur gültig
        Assert.Null(await session.SaveAsync(_tmp.File("kopie.pdf")));
        Assert.Equal(pdf, File.ReadAllBytes(_tmp.File("kopie.pdf")));
        Assert.True(session.IsSigned);
        Assert.Equal(_tmp.File("kopie.pdf"), session.FilePath);
        Assert.Equal(SignatureIntegrity.Intact, (await session.CheckSignaturesAsync(new HashSet<string>()))!.Signatures[0].Integrity);

        // Geändert: neu geschrieben, ohne ungültige Signatur; das Unterschriftfeld bleibt
        await session.Execute(new RotatePagesCommand([0], 90));
        Assert.Null(await session.SaveAsync(_tmp.File("neu.pdf")));
        Assert.False(session.IsSigned);
        Assert.Null(await session.CheckSignaturesAsync(new HashSet<string>()));
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(_tmp.File("neu.pdf")));
        Assert.DoesNotContain("/ByteRange", text);
        Assert.Contains("(Signatur1)", text);
        using var saved = _engine.Open(_tmp.File("neu.pdf")).Document;
        Assert.False(saved.IsSigned);
        Assert.Equal((2, 90), (saved.PageCount, saved.GetPageInfos()[0].Rotation));
        Assert.Equal(pdf, File.ReadAllBytes(_tmp.File("s.pdf")));
    }

    [Fact]
    public void Trusted_certificates_are_remembered_and_a_damaged_file_trusts_nobody()
    {
        var path = _tmp.File("trusted.json");
        var print = new string('A', 64);
        var store = new TrustedSigners(path);
        store.Add(print, "Anna");
        store.Add("zu kurz", "X");
        Assert.Equal([print], new TrustedSigners(path).Fingerprints);
        store.Remove(print);
        Assert.Empty(new TrustedSigners(path).Fingerprints);
        File.WriteAllText(path, "[null, {}, {\"Fingerprint\": 1}]");
        Assert.Empty(new TrustedSigners(path).Fingerprints);
    }
}
