using System.Runtime.CompilerServices;

namespace VelluraPdf.Tests;

/// <summary>Die Tests prüfen die deutschen Texte – unabhängig von der Sprache des Rechners, auf dem sie laufen.</summary>
internal static class TestCulture
{
#pragma warning disable CA2255 // Modulinitialisierer in Testassembly ist gewollt
    [ModuleInitializer]
    internal static void UseGerman() => VelluraPdf.Core.Language.Apply(VelluraPdf.Core.Language.German);
#pragma warning restore CA2255
}
