using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace VelluraPdf.App.Services;

/// <summary>VelluraPDF als Standardprogramm für PDF-Dateien anbieten.</summary>
public interface IDefaultAppService
{
    /// <summary>Ist VelluraPDF das Standardprogramm für .pdf?</summary>
    bool IsDefault();
    /// <summary>Pfad der Programmdatei, die registriert wird.</summary>
    string ExePath { get; }
    /// <summary>VelluraPDF für den aktuellen Benutzer als PDF-Programm registrieren (Öffnen mit, Standard-Apps).</summary>
    void Register();
    /// <summary>Windows-Einstellungen „Standard-Apps“ für VelluraPDF öffnen – die Wahl trifft der Benutzer dort.</summary>
    void OpenSettings();
}

/// <summary>
/// Windows erlaubt Programmen seit Windows 10 nicht mehr, sich selbst zum Standard zu machen. VelluraPDF registriert
/// sich daher (ohne Administratorrechte, unter HKCU) als PDF-Programm und öffnet die passende Einstellungsseite.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsDefaultApp(string exePath, RegistryKey? root = null) : IDefaultAppService
{
    public const string ProgId = "VelluraPDF.Document";
    public const string AppName = "VelluraPDF";
    public const string CapabilitiesPath = @"Software\Geisterwerk\VelluraPDF\Capabilities";
    private const string UserChoicePath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.pdf\UserChoice";

    public string ExePath { get; } = exePath;
    private RegistryKey Root => root ?? Registry.CurrentUser;

    public bool IsDefault()
    {
        using var key = Root.OpenSubKey(UserChoicePath);
        return key?.GetValue("ProgId") is string id &&
               (id.Equals(ProgId, StringComparison.OrdinalIgnoreCase) || id.Equals(@"Applications\VelluraPDF.exe", StringComparison.OrdinalIgnoreCase));
    }

    public void Register()
    {
        string command = $"\"{ExePath}\" \"%1\"", icon = $"{ExePath},0";
        Set(@"Software\Classes\" + ProgId, "", Strings.DefaultAppSvc_FileTypeName);
        Set(@"Software\Classes\" + ProgId + @"\DefaultIcon", "", icon);
        Set(@"Software\Classes\" + ProgId + @"\shell\open\command", "", command);
        Set(@"Software\Classes\.pdf\OpenWithProgids", ProgId, "");
        Set(@"Software\Classes\Applications\VelluraPDF.exe\shell\open\command", "", command);
        Set(@"Software\Classes\Applications\VelluraPDF.exe\SupportedTypes", ".pdf", "");
        Set(CapabilitiesPath, "ApplicationName", AppName);
        Set(CapabilitiesPath, "ApplicationDescription", Strings.DefaultAppSvc_Description);
        Set(CapabilitiesPath, "ApplicationIcon", icon);
        Set(CapabilitiesPath + @"\FileAssociations", ".pdf", ProgId);
        Set(@"Software\RegisteredApplications", AppName, CapabilitiesPath);
        if (root is null) SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, 0, 0);
    }

    public void OpenSettings()
    {
        // Windows 11: Seite der App unter „Standard-Apps“; ältere Versionen landen in der Übersicht.
        foreach (var uri in new[] { $"ms-settings:defaultapps?registeredAppUser={AppName}", "ms-settings:defaultapps" })
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
                return;
            }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }

    private void Set(string path, string name, string value)
    {
        using var key = Root.CreateSubKey(path, writable: true);
        key.SetValue(name, value, RegistryValueKind.String);
    }

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
