using System.Text;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Dokumenteigenschaften (/Info) lesen, ändern und Metadaten entfernen.</summary>
public sealed class DocumentInfoTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    private const string Xmp = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><dc:title>XMP-Titel-Alt</dc:title></x:xmpmeta>";

    /// <summary>
    /// Eine Seite mit /Info (inkl. eigenem Eintrag /Company), XMP-Metadaten im Katalog und Programmdaten (/PieceInfo) an der Seite.
    /// </summary>
    private string CreateWithInfo() => TestPdf.FromObjectsWithTrailer(_tmp.File("info.pdf"), "/Info 4 0 R ",
        "<< /Type /Catalog /Pages 2 0 R /Metadata 5 0 R >>",                                                   // 1
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",                                                            // 2
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /PieceInfo 6 0 R >>",                             // 3
        "<< /Title (Alter Titel) /Author <FEFF00C40072006E0065> /Subject (Betreff) /Keywords (a, b) /Creator (Word) " +
        "/Producer (Acrobat) /CreationDate (D:20240315103000+01'00') /ModDate (D:20240316) /Company (Firma GmbH) >>", // 4
        $"<< /Type /Metadata /Subtype /XML /Length {Xmp.Length} >>\nstream\n{Xmp}\nendstream",                   // 5
        "<< /Illustrator << /Private (Geheim-Illustrator) >> >>");                                                // 6

    private static string Raw(string path) => Encoding.Latin1.GetString(File.ReadAllBytes(path));

    [Fact]
    public void Properties_and_version_are_read()
    {
        using var doc = _engine.Open(CreateWithInfo()).Document;
        var info = doc.GetInfo();
        Assert.Equal("Alter Titel", info.Title);
        Assert.Equal("Ärne", info.Author);
        Assert.Equal("Betreff", info.Subject);
        Assert.Equal("a, b", info.Keywords);
        Assert.Equal("Word", info.Creator);
        Assert.Equal("Acrobat", info.Producer);
        Assert.Equal(new DateTimeOffset(2024, 3, 15, 10, 30, 0, TimeSpan.FromHours(1)), info.Created);
        Assert.Equal(new DateTimeOffset(2024, 3, 16, 0, 0, 0, TimeSpan.Zero), info.Modified);
        Assert.Equal(17, doc.PdfVersion);
    }

    [Fact]
    public void Changed_properties_are_saved_and_contradicting_xmp_is_dropped()
    {
        var path = CreateWithInfo();
        var modified = new DateTimeOffset(2026, 12, 10, 9, 5, 0, TimeSpan.FromHours(1));
        using (var doc = _engine.Open(path).Document)
        {
            var info = doc.GetInfo() with { Title = "Neuer Titel – „Größe“ 📐", Author = "", Keywords = "x; y", Modified = modified };
            doc.SetInfo(info);
            Assert.Equal("Neuer Titel – „Größe“ 📐", doc.GetInfo().Title);
            doc.Save(path);
            Assert.Equal("Neuer Titel – „Größe“ 📐", doc.GetInfo().Title); // nach dem Neuöffnen aus der Datei
        }
        PdfAssert.ValidXref(path, minObjects: 3);
        using (var doc = _engine.Open(path).Document)
        {
            var info = doc.GetInfo();
            Assert.Equal("Neuer Titel – „Größe“ 📐", info.Title);
            Assert.Equal("", info.Author);
            Assert.Equal("Betreff", info.Subject);
            Assert.Equal("x; y", info.Keywords);
            Assert.Equal("Word", info.Creator);
            Assert.Equal(new DateTimeOffset(2024, 3, 15, 10, 30, 0, TimeSpan.FromHours(1)), info.Created);
            Assert.Equal(modified, info.Modified);
        }
        var raw = Raw(path);
        Assert.DoesNotContain("XMP-Titel-Alt", raw);   // XMP würde sonst den alten Titel zeigen
        Assert.DoesNotContain("Alter Titel", raw);
        Assert.Contains("Firma GmbH", raw);             // eigene Einträge bleiben
        Assert.Contains("Geheim-Illustrator", raw);     // Programmdaten nur beim Entfernen
    }

    [Fact]
    public void Removing_metadata_drops_info_xmp_and_program_data()
    {
        var path = CreateWithInfo();
        using (var doc = _engine.Open(path).Document)
        {
            doc.RemoveMetadata();
            Assert.True(doc.GetInfo().IsEmpty);
            doc.Save(path);
        }
        PdfAssert.ValidXref(path, minObjects: 3);
        using (var doc = _engine.Open(path).Document)
        {
            Assert.True(doc.GetInfo().IsEmpty);
            Assert.Equal(1, doc.PageCount);
        }
        var raw = Raw(path);
        foreach (var gone in new[] { "Alter Titel", "Firma GmbH", "Acrobat", "XMP-Titel-Alt", "Geheim-Illustrator", "/Info", "/Metadata", "/PieceInfo" })
            Assert.DoesNotContain(gone, raw);
    }

    [Fact]
    public void Editing_after_removing_keeps_the_file_clean()
    {
        var path = CreateWithInfo();
        using (var doc = _engine.Open(path).Document)
        {
            doc.RemoveMetadata();
            doc.SetInfo(DocumentInfo.Empty with { Title = "Nur der Titel" });
            doc.Save(path);
        }
        using (var doc = _engine.Open(path).Document) Assert.Equal(DocumentInfo.Empty with { Title = "Nur der Titel" }, doc.GetInfo());
        var raw = Raw(path);
        Assert.DoesNotContain("Firma GmbH", raw);
        Assert.DoesNotContain("Geheim-Illustrator", raw);
    }

    [Fact]
    public void Restore_brings_back_the_previous_state_also_after_saving()
    {
        var path = CreateWithInfo();
        using var doc = _engine.Open(path).Document;
        var original = doc.GetInfo();
        var first = doc.SetInfo(original with { Title = "Eins" });
        var second = doc.RemoveMetadata();
        doc.RestoreInfo(second);
        Assert.Equal("Eins", doc.GetInfo().Title);
        doc.RestoreInfo(first);
        Assert.Equal(original, doc.GetInfo());

        // Ändern, speichern, dann rückgängig: die Fassung von vorher muss wieder geschrieben werden.
        var state = doc.SetInfo(original with { Title = "Gespeichert" });
        doc.Save(path);
        doc.RestoreInfo(state);
        Assert.Equal("Alter Titel", doc.GetInfo().Title);
        doc.Save(path);
        using var reopened = _engine.Open(path).Document;
        Assert.Equal("Alter Titel", reopened.GetInfo().Title);
    }

    [Fact]
    public void Encrypted_documents_show_but_do_not_change_properties()
    {
        var path = TestPdf.Create(_tmp.File("enc.pdf"), pages: 1, password: "geheim");
        using var doc = _engine.Open(path, "geheim").Document;
        _ = doc.GetInfo();
        Assert.Throws<PdfEditException>(() => doc.SetInfo(DocumentInfo.Empty with { Title = "x" }));
        Assert.Throws<PdfEditException>(() => doc.RemoveMetadata());
    }

    [Theory]
    [InlineData("D:20240315103000+01'00'", 2024, 3, 15, 10, 30, 0, 60)]
    [InlineData("D:20240315103000-05'30", 2024, 3, 15, 10, 30, 0, -330)]
    [InlineData("D:20240315103000Z", 2024, 3, 15, 10, 30, 0, 0)]
    [InlineData("D:2024", 2024, 1, 1, 0, 0, 0, 0)]
    [InlineData("20241231235959", 2024, 12, 31, 23, 59, 59, 0)]
    public void Pdf_dates_are_parsed(string s, int y, int mo, int d, int h, int mi, int se, int offsetMinutes) =>
        Assert.Equal(new DateTimeOffset(y, mo, d, h, mi, se, TimeSpan.FromMinutes(offsetMinutes)), PdfDate.Parse(s));

    [Theory]
    [InlineData("")]
    [InlineData("gestern")]
    [InlineData("D:")]
    public void Invalid_pdf_dates_are_null(string s) => Assert.Null(PdfDate.Parse(s));

    [Fact]
    public void Pdf_dates_round_trip()
    {
        var d = new DateTimeOffset(2026, 12, 10, 9, 5, 7, TimeSpan.FromMinutes(-150));
        Assert.Equal("D:20261210090507-02'30'", PdfDate.Format(d));
        Assert.Equal(d, PdfDate.Parse(PdfDate.Format(d)));
    }
}
