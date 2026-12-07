using System.Reflection;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.App.Services;
using VelluraPdf.Core;

namespace VelluraPdf.App.ViewModels;

/// <summary>Inhalt des Dialogs „Über VelluraPDF“: Version, Laufzeit, Copyright, Projektseite und Lizenzhinweise.</summary>
public sealed partial class AboutViewModel(IDialogService? dialogs)
{
    public const string ProjectPage = $"https://github.com/{UpdateCheck.Repository}";

    /// <summary>Version dieser App, z. B. „1.1.0“.</summary>
    public string Version { get; } = UpdateCheck.Format(UpdateCheck.Current);

    public string VersionText => string.Format(Strings.About_Version, Version);

    /// <summary>Laufzeit und Oberfläche, z. B. „.NET 10.0.1 · Avalonia 12.2.1“.</summary>
    public string Platform { get; } = $".NET {Environment.Version.ToString(3)} · Avalonia {ProductVersion(typeof(Avalonia.Application).Assembly)}";

    /// <summary>„© 2026 Geisterwerk“ (aus den Assembly-Angaben).</summary>
    public string Copyright { get; } =
        (typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "").Replace("Copyright (c)", "©");

    /// <summary>Hinweis auf eine neuere Version, falls die Update-Suche eine gefunden hat.</summary>
    public string? UpdateText => MainViewModel.Updates.HasHint ? MainViewModel.Updates.HintText : null;

    /// <summary>Angaben zum Kopieren, z. B. für eine Fehlermeldung.</summary>
    public string Details =>
        $"VelluraPDF {Version}\n{Platform}\n{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})";

    /// <summary>Ordner mit LICENSE, THIRD-PARTY-NOTICES.md und „licenses“ (liegen neben dem Programm).</summary>
    public static string LicenseFolder => AppContext.BaseDirectory;

    [RelayCommand]
    private void OpenProjectPage() => MainViewModel.Updates.OpenUrl(ProjectPage);

    [RelayCommand]
    private void OpenLicenses() => MainViewModel.Updates.OpenUrl(LicenseFolder);

    [RelayCommand]
    private Task CopyDetails() => dialogs?.SetClipboardTextAsync(Details) ?? Task.CompletedTask;

    /// <summary>Produktversion ohne Build-Kennung („12.2.1“ statt „12.2.1+abc…“).</summary>
    private static string ProductVersion(Assembly assembly) =>
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? assembly.GetName().Version?.ToString(3) ?? "?";
}
