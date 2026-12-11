using System.Text;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Dateianhänge lesen, anhängen, entfernen, speichern.</summary>
public sealed class AttachmentTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Reads_embedded_files()
    {
        using var doc = _engine.Open(TestPdf.CreateHidden(_tmp.File("h.pdf"))).Document;
        var a = Assert.Single(doc.GetAttachments());
        Assert.Equal(("geheim.txt", 20L), (a.Name, a.Size));
        Assert.Equal("Vertraulicher Anhang", Encoding.Latin1.GetString(doc.GetAttachmentData("geheim.txt")));
        Assert.Throws<PdfEditException>(() => doc.GetAttachmentData("gibt-es-nicht.txt"));

        using var plain = _engine.Open(TestPdf.Create(_tmp.File("p.pdf"), pages: 1)).Document;
        Assert.Empty(plain.GetAttachments());
    }

    [Fact]
    public void Adds_with_unique_names_saves_and_removes()
    {
        var path = TestPdf.Create(_tmp.File("p.pdf"), pages: 2);
        var data = Enumerable.Range(0, 70_000).Select(i => (byte)(i * 7)).ToArray();
        using (var doc = _engine.Open(path).Document)
        {
            Assert.Equal("daten.bin", doc.AddAttachment("daten.bin", data));
            Assert.Equal("daten (2).bin", doc.AddAttachment("daten.bin", [1, 2, 3]));
            Assert.Equal("evil.exe", doc.AddAttachment(@"..\..\Windows\evil.exe", [0x4D, 0x5A]));
            Assert.Equal("leer.txt", doc.AddAttachment("leer.txt", []));
            doc.Save(path);
        }
        using (var doc = _engine.Open(path).Document)
        {
            var list = doc.GetAttachments();
            // Reihenfolge wie im (sortierten) Namensbaum der Datei
            Assert.Equal(["daten (2).bin", "daten.bin", "evil.exe", "leer.txt"], list.Select(a => a.Name));
            Assert.Equal(70_000, list.Single(a => a.Name == "daten.bin").Size);
            Assert.Equal(data, doc.GetAttachmentData("daten.bin"));
            Assert.Empty(doc.GetAttachmentData("leer.txt"));
            Assert.Equal(0, list.Single(a => a.Name == "leer.txt").Size);
            Assert.Equal(2, doc.PageCount);
            doc.RemoveAttachment("daten (2).bin");
            doc.Save(path);
        }
        using (var doc = _engine.Open(path).Document)
            Assert.Equal(["daten.bin", "evil.exe", "leer.txt"], doc.GetAttachments().Select(a => a.Name));
    }

    [Fact]
    public void Commands_undo_and_redo()
    {
        using var doc = _engine.Open(TestPdf.CreateHidden(_tmp.File("h.pdf"))).Document;
        var add = new AddAttachmentCommand("geheim.txt", Encoding.UTF8.GetBytes("neu"));
        add.Do(doc);
        Assert.Equal("geheim (2).txt", add.Name);
        add.Undo(doc);
        Assert.Single(doc.GetAttachments());

        var remove = new RemoveAttachmentCommand("geheim.txt");
        remove.Do(doc);
        Assert.Empty(doc.GetAttachments());
        remove.Undo(doc);
        Assert.Equal("Vertraulicher Anhang", Encoding.Latin1.GetString(doc.GetAttachmentData("geheim.txt")));
        remove.Do(doc); // Wiederholen
        Assert.Empty(doc.GetAttachments());
    }

    [Theory]
    [InlineData("bericht.pdf", "bericht.pdf")]
    [InlineData("/tmp/../a/b.txt", "b.txt")]
    [InlineData(@"C:\Users\x\rechnung.xml", "rechnung.xml")]
    [InlineData("a:b?c*.txt", "a_b_c_.txt")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("com1", "_com1")]
    [InlineData("..", "Anhang")]
    [InlineData("name. . ", "name")]
    [InlineData("zeile\nzwei.txt", "zeile_zwei.txt")]
    public void Safe_file_names(string name, string expected) =>
        Assert.Equal(expected, PdfAttachment.SafeFileName(name));
}
