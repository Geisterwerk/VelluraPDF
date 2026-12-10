using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

public sealed class ProtectionTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Protects_with_open_password()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 3);
        var target = _tmp.File("geschützt.pdf");
        using (var doc = _engine.Open(path).Document)
        {
            doc.SaveWithProtection(target, new PdfProtection("geheim", "chef"));
            // Danach ist die geschützte Datei offen
            Assert.Equal(target, doc.Path);
            Assert.True(doc.IsEncrypted);
            Assert.Single(doc.Search(2, "Seite 3 Inhalt"));
        }
        Assert.StartsWith("%PDF-1.7", File.ReadAllText(target)[..8]);
        Assert.DoesNotContain("Seite 1 Inhalt", File.ReadAllText(target)); // Inhalt verschlüsselt
        Assert.Throws<PdfPasswordRequiredException>(() => _engine.Open(target));
        Assert.Throws<PdfWrongPasswordException>(() => _engine.Open(target, "falsch"));
        var res = _engine.Open(target, "geheim");
        using (res.Document)
        {
            Assert.Equal(3, res.Pages.Count);
            Assert.Equal(["Kapitel 1", "Kapitel 2"], res.Outline.Select(o => o.Title));
            Assert.Single(res.Document.Search(1, "Seite 2 Inhalt"));
        }
        using (var owner = _engine.Open(target, "chef").Document) Assert.Equal(3, owner.PageCount);
    }

    [Fact]
    public void Restrictions_without_open_password()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 2);
        using (var doc = _engine.Open(path).Document)
        {
            Assert.Equal(PdfPermissions.All, doc.Permissions);
            doc.SaveWithProtection(path, new PdfProtection(null, "chef", PdfPermissions.Print));
            Assert.Equal(PdfPermissions.Print, doc.Permissions);
        }
        using var reopened = _engine.Open(path).Document; // öffnet ohne Passwort
        Assert.True(reopened.IsEncrypted);
        Assert.Equal(PdfPermissions.Print, reopened.Permissions);
        Assert.Single(reopened.Search(1, "Seite 2 Inhalt"));
    }

    [Fact]
    public void Removes_and_changes_protection()
    {
        var path = TestPdf.Create(_tmp.File("alt.pdf"), pages: 2, password: "alt");
        using (var doc = _engine.Open(path, "alt").Document)
        {
            // Die Testdatei schränkt das Ändern ein: erst das Berechtigungspasswort, dann neuer Schutz
            Assert.False(doc.HasFullAccess);
            Assert.True(doc.UnlockWithOwnerPassword("alt-owner"));
            doc.SaveWithProtection(path, new PdfProtection("neu", null));
            Assert.Single(doc.Search(1, "Seite 2 Inhalt"));
        }
        Assert.Throws<PdfWrongPasswordException>(() => _engine.Open(path, "alt"));
        using (var doc = _engine.Open(path, "neu").Document)
        {
            // Normales Speichern behält den Schutz
            doc.Save(path);
        }
        using (var doc = _engine.Open(path, "neu").Document)
            doc.SaveWithProtection(path, null);
        using var open = _engine.Open(path).Document;
        Assert.False(open.IsEncrypted);
        Assert.Single(open.Search(1, "Seite 2 Inhalt"));
    }

    [Fact]
    public void Keeps_unicode_strings_forms_and_annotations()
    {
        var path = TestPdf.CreateForm(_tmp.File("form.pdf"));
        using (var doc = _engine.Open(path).Document)
            doc.SaveWithProtection(path, new PdfProtection("Pässwört€", null));
        using var reopened = _engine.Open(path, "Pässwört€").Document;
        Assert.True(reopened.IsEncrypted);
        Assert.NotEmpty(reopened.GetFormFields(0));
    }

    [Fact]
    public void Long_passwords_are_refused_before_writing()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        var before = File.ReadAllBytes(path);
        using (var doc = _engine.Open(path).Document)
        {
            var max = new string('x', PdfEncryptor.MaxPasswordBytes);
            Assert.Throws<ArgumentException>(() => doc.SaveWithProtection(path, new PdfProtection(max + "ä", null)));
            Assert.Equal(before, File.ReadAllBytes(path));
            doc.SaveWithProtection(path, new PdfProtection(max, null));
        }
        using var reopened = _engine.Open(path, new string('x', PdfEncryptor.MaxPasswordBytes)).Document;
        Assert.Equal(1, reopened.PageCount);
    }

    [Fact]
    public void Restrictions_need_the_owner_password()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        using (var doc = _engine.Open(path).Document)
        {
            Assert.True(doc.HasFullAccess);
            doc.SaveWithProtection(path, new PdfProtection(null, "chef", PdfPermissions.Print));
            Assert.True(doc.HasFullAccess); // selbst festgelegt
        }
        using (var doc = _engine.Open(path).Document)
        {
            Assert.False(doc.HasFullAccess);
            Assert.Throws<PdfSaveException>(() => doc.SaveWithProtection(path, null));
            Assert.False(doc.UnlockWithOwnerPassword("falsch"));
            Assert.False(doc.UnlockWithOwnerPassword(""));
            Assert.True(doc.UnlockWithOwnerPassword("chef"));
            doc.SaveWithProtection(path, null);
        }
        using var open = _engine.Open(path).Document;
        Assert.False(open.IsEncrypted);
        Assert.Equal(PdfPermissions.All, open.Permissions);
    }

    [Fact]
    public void Owner_password_on_opening_gives_full_access()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        using (var doc = _engine.Open(path).Document)
            doc.SaveWithProtection(path, new PdfProtection("leser", "chef", PdfPermissions.None));
        using (var reader = _engine.Open(path, "leser").Document) Assert.False(reader.HasFullAccess);
        using var owner = _engine.Open(path, "chef").Document;
        Assert.True(owner.HasFullAccess);
    }
}
