using VelluraPdf.Core;

namespace VelluraPdf.Tests;

/// <summary>Text fürs Vorlesen aufbereiten.</summary>
public sealed class ReadAloudTextTests
{
    [Theory]
    [InlineData("Ein lan-\nges Wort", "Ein langes Wort")]
    [InlineData("Silben­trennung", "Silbentrennung")]
    [InlineData("Zeile eins\r\nZeile zwei", "Zeile eins Zeile zwei")]
    [InlineData("Absatz eins.\n\nAbsatz zwei.", "Absatz eins.\nAbsatz zwei.")]
    [InlineData("Bindestrich-\nWort bleibt", "Bindestrich- Wort bleibt")]
    [InlineData("  viel    Platz  \n ", "viel Platz")]
    [InlineData("   \n\n ", "")]
    public void Cleans_pdf_text(string input, string expected) => Assert.Equal(expected, ReadAloudText.Clean(input));
}
