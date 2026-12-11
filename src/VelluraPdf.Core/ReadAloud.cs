using System.Text;
using System.Text.RegularExpressions;

namespace VelluraPdf.Core;

/// <summary>Sprachausgabe des Systems. <see cref="SpeakAsync"/> endet, wenn der Text gesprochen ist oder abgebrochen wurde.</summary>
public interface ISpeechOutput
{
    /// <summary>Bezeichnung zum Anzeigen, z. B. die Stimme.</summary>
    string Name { get; }
    /// <summary>Spricht den Text; Abbrechen hält die Ausgabe sofort an (wirft dann <see cref="OperationCanceledException"/>).</summary>
    Task SpeakAsync(string text, CancellationToken cancel);
}

/// <summary>Bereitet PDF-Text zum Vorlesen auf: Silbentrennung am Zeilenende auflösen, Zeilenumbrüche glätten.</summary>
public static partial class ReadAloudText
{
    [GeneratedRegex(@"(\p{Ll})[-­]\s*\n\s*(\p{Ll})")]
    private static partial Regex Hyphenation();

    [GeneratedRegex(@"[ \t ]*\n[ \t ]*")]
    private static partial Regex LineBreak();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    public static string Clean(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var s = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("­", "");
        s = Hyphenation().Replace(s, "$1$2");
        // Absatz (Leerzeile) bleibt eine Pause, einfache Zeilenumbrüche werden zu Leerzeichen
        s = LineBreak().Replace(s, "\n");
        var sb = new StringBuilder();
        foreach (var para in s.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var line = Spaces().Replace(para.Replace('\n', ' '), " ").Trim();
            if (line.Length == 0) continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(line);
        }
        return sb.ToString();
    }
}
