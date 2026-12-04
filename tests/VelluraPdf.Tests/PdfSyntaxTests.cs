using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Eigener Wörterbuch-Leser (Lesezeichen, Bereinigen nach dem Schwärzen) gegen präparierte Eingaben.</summary>
public sealed class PdfSyntaxTests
{
    [Fact]
    public void Reads_nested_values()
    {
        var d = PdfSyntax.ParseDict("<< /A [1 [2 (x)] << /B /C >>] /D (a\\)b) /E <00ff> >>");
        Assert.Equal(["A", "D", "E"], d.Select(e => e.Key));
        Assert.Equal("[1 [2 (x)] << /B /C >>]", d[0].Value);
    }

    [Fact]
    public void Decodes_pdf_strings()
    {
        Assert.Equal("Name", PdfSyntax.DecodeString("(Name)"));
        Assert.Equal("a(b)\nc\u00e4", PdfSyntax.DecodeString("(a\\(b\\)\\nc\\344)"));
        Assert.Equal("Straße", PdfSyntax.DecodeString("<FEFF0053007400720061\n00DF0065>"));
        Assert.Equal("Ü", PdfSyntax.DecodeString("<EFBBBFC39C>"));
    }

    [Fact]
    public void Deep_nesting_is_rejected_instead_of_overflowing_the_stack()
    {
        // Ohne Grenze würde die Rekursion bei so vielen Ebenen den Prozess mit StackOverflow beenden.
        var deep = "<< /A " + new string('[', 100_000) + new string(']', 100_000) + " >>";
        Assert.Throws<FormatException>(() => PdfSyntax.ParseDict(deep));

        var ok = "<< /A " + new string('[', PdfSyntax.MaxDepth) + new string(']', PdfSyntax.MaxDepth) + " >>";
        Assert.Single(PdfSyntax.ParseDict(ok));
    }
}
