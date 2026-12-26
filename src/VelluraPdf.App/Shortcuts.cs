using System.Reflection;
using System.Resources;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia.Input;

namespace VelluraPdf.App;

/// <summary>
/// Tastenkürzel je System: Im Code und in den Texten stehen überall Strg-Kürzel; auf dem Mac gilt stattdessen ⌘.
/// </summary>
public static partial class Shortcuts
{
    /// <summary>Mac-Belegung verwenden (in Tests umschaltbar).</summary>
    public static bool IsMac { get; set; } = OperatingSystem.IsMacOS();

    /// <summary>Kürzel wie „Ctrl+Shift+S“ lesen, auf dem Mac mit ⌘ statt Strg.</summary>
    public static KeyGesture Parse(string gesture)
    {
        var g = KeyGesture.Parse(gesture);
        return new KeyGesture(g.Key, Normalize(g.KeyModifiers));
    }

    /// <summary>
    /// Vertauscht auf dem Mac ⌘ und Ctrl: Gedrückte Tasten lassen sich danach überall mit
    /// <see cref="KeyModifiers.Control"/> vergleichen. Auf anderen Systemen unverändert.
    /// </summary>
    public static KeyModifiers Normalize(KeyModifiers m)
    {
        if (!IsMac) return m;
        var rest = m & ~(KeyModifiers.Control | KeyModifiers.Meta);
        if (m.HasFlag(KeyModifiers.Control)) rest |= KeyModifiers.Meta;
        if (m.HasFlag(KeyModifiers.Meta)) rest |= KeyModifiers.Control;
        return rest;
    }

    [GeneratedRegex(@"(?:Strg|Ctrl)\+(Umschalt\+|Shift\+)?(Bild↓|PgDn|Bild↑|PgUp)?")]
    private static partial Regex CtrlText();

    /// <summary>„Speichern unter … (Strg+Umschalt+S)“ → „Speichern unter … (⇧⌘S)“.</summary>
    public static string MacText(string text) => CtrlText().Replace(text, m =>
        (m.Groups[1].Success ? "⇧⌘" : "⌘") + m.Groups[2].Value switch
        {
            "Bild↓" or "PgDn" => "⇟",
            "Bild↑" or "PgUp" => "⇞",
            _ => "",
        });

    /// <summary>Auf dem Mac alle Oberflächentexte mit ⌘ anzeigen. Vor dem ersten Text aufrufen.</summary>
    public static void UseMacTexts()
    {
        if (IsMac) StringsManager(null) = new MacResourceManager("VelluraPdf.App.Strings", typeof(Strings).Assembly);
    }

    // Die erzeugte Klasse Strings bietet keinen Weg, ihren ResourceManager zu ersetzen.
    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "resourceMan")]
    private static extern ref ResourceManager? StringsManager(Strings? _);

    public sealed class MacResourceManager(string baseName, Assembly assembly) : ResourceManager(baseName, assembly)
    {
        public override string? GetString(string name, System.Globalization.CultureInfo? culture) =>
            base.GetString(name, culture) is { } text ? MacText(text) : null;
    }
}

/// <summary>XAML: <c>Gesture="{l:Shortcut Ctrl+O}"</c> – auf dem Mac ⌘O.</summary>
public sealed class ShortcutExtension(string gesture)
{
    public KeyGesture ProvideValue() => Shortcuts.Parse(gesture);
}
