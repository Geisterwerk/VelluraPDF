using System.Globalization;

namespace VelluraPdf.Core;

/// <summary>
/// Sprache der Oberfläche. Die Texte stehen in Localization/Strings.resx (Deutsch, neutral) und Strings.en.resx
/// je Projekt; welche gilt, entscheidet <see cref="CultureInfo.CurrentUICulture"/>. Die App setzt sie einmal beim
/// Start – ein Wechsel in den Einstellungen gilt erst nach einem Neustart.
/// </summary>
public static class Language
{
    public static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    public static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    /// <summary>Kultur zur Einstellung; „wie System“ heißt Deutsch bei deutschem System, sonst Englisch.</summary>
    public static CultureInfo Resolve(UiLanguage choice, CultureInfo system) => choice switch
    {
        UiLanguage.German => German,
        UiLanguage.English => English,
        _ => system.TwoLetterISOLanguageName == "de" ? German : English,
    };

    /// <summary>Oberflächensprache für alle Threads setzen (Zahlen- und Datumsformate bleiben wie im System).</summary>
    public static void Apply(CultureInfo culture)
    {
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    /// <summary>Ist gerade Englisch eingestellt?</summary>
    public static bool IsEnglish => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";
}
