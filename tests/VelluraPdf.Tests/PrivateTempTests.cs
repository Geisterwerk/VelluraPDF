using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Zwischenstände im Temp-Ordner darf unter Linux/macOS nur der eigene Benutzer lesen (unter Windows ist der Ordner privat).</summary>
public sealed class PrivateTempTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    [Fact]
    public void Temporary_copies_are_private_and_saved_files_keep_normal_permissions()
    {
        var engine = new PdfiumEngine();
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        var plain = _tmp.File("normal.txt");
        File.WriteAllText(plain, "");
        var reopened = new List<string>();
        PdfiumDocument.BeforeReopenForTests = reopened.Add;
        try
        {
            var doc = engine.Open(path).Document;
            doc.AddFormField(new FormFieldDefinition("Feld", FormFieldKind.Text, 0, new PdfRect(72, 100, 272, 124)));
            var temp = Assert.Single(reopened);
            Assert.True(File.Exists(temp));
            if (!OperatingSystem.IsWindows()) Assert.Equal(Private, File.GetUnixFileMode(temp));

            var saved = _tmp.File("neu.pdf");
            doc.Save(saved);
            if (!OperatingSystem.IsWindows()) Assert.Equal(File.GetUnixFileMode(plain), File.GetUnixFileMode(saved));
            doc.Dispose(); // „Speichern unter“ arbeitet mit der Kopie weiter, erst das Schließen löscht sie
            Assert.False(File.Exists(temp));
        }
        finally { PdfiumDocument.BeforeReopenForTests = null; }

        var copy = PrivateTemp.NewPath();
        using (PrivateTemp.Create(copy)) { }
        if (!OperatingSystem.IsWindows()) Assert.Equal(Private, File.GetUnixFileMode(copy));
        Assert.Throws<IOException>(() => PrivateTemp.Create(copy)); // nie in eine vorhandene (untergeschobene) Datei
        File.Delete(copy);
    }
}
