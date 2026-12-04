; Windows-Installer für VelluraPDF (Inno Setup 6).
; Aufruf: ISCC.exe /DAppVersion=0.2.0 /DSourceDir=..\publish\win-x64 /DOutputDir=..\artifacts build\installer.iss
; Installiert ohne Administratorrechte nach %LOCALAPPDATA%\Programs (oder systemweit, wenn gewählt).

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

[Setup]
AppId={{FC19C845-FD46-44C8-A7A3-9C16EF464743}
AppName=VelluraPDF
AppVersion={#AppVersion}
AppVerName=VelluraPDF {#AppVersion}
AppPublisher=Geisterwerk
AppPublisherURL=https://github.com/Geisterwerk/VelluraPDF
AppSupportURL=https://github.com/Geisterwerk/VelluraPDF/issues
DefaultDirName={autopf}\VelluraPDF
DefaultGroupName=VelluraPDF
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
LicenseFile=..\LICENSE
SetupIconFile=..\src\VelluraPdf.App\Assets\vellura.ico
UninstallDisplayIcon={app}\VelluraPDF.exe
OutputDir={#OutputDir}
OutputBaseFilename=VelluraPDF-{#AppVersion}-win-x64-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ChangesAssociations=yes
CloseApplications=yes

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "openwith"; Description: "VelluraPDF als PDF-Programm registrieren („Öffnen mit“ und Windows-Standard-Apps)"; GroupDescription: "Dateizuordnung:"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb"

[Icons]
Name: "{autoprograms}\VelluraPDF"; Filename: "{app}\VelluraPDF.exe"
Name: "{autodesktop}\VelluraPDF"; Filename: "{app}\VelluraPDF.exe"; Tasks: desktopicon

[Registry]
; „Öffnen mit“ und „Standard-Apps“ – ändert nicht selbst das Standardprogramm (das lässt Windows nur den Benutzer
; in den Einstellungen tun), sondern bietet VelluraPDF dort zur Auswahl an.
Root: HKA; Subkey: "Software\Classes\VelluraPDF.Document"; ValueType: string; ValueData: "PDF-Dokument"; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\VelluraPDF.Document\DefaultIcon"; ValueType: string; ValueData: "{app}\VelluraPDF.exe,0"; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\VelluraPDF.Document\shell\open\command"; ValueType: string; ValueData: """{app}\VelluraPDF.exe"" ""%1"""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "VelluraPDF.Document"; ValueData: ""; Flags: uninsdeletevalue; Tasks: openwith
; Ganzer Schlüssel (samt shell\open\command) wird bei der Deinstallation entfernt
Root: HKA; Subkey: "Software\Classes\Applications\VelluraPDF.exe"; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\VelluraPDF.exe\SupportedTypes"; ValueType: string; ValueName: ".pdf"; ValueData: ""; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\VelluraPDF.exe\shell\open\command"; ValueType: string; ValueData: """{app}\VelluraPDF.exe"" ""%1"""; Tasks: openwith
Root: HKA; Subkey: "Software\Geisterwerk\VelluraPDF"; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Geisterwerk\VelluraPDF\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "VelluraPDF"; Tasks: openwith
Root: HKA; Subkey: "Software\Geisterwerk\VelluraPDF\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "PDF-Dokumente ansehen, kommentieren und bearbeiten"; Tasks: openwith
Root: HKA; Subkey: "Software\Geisterwerk\VelluraPDF\Capabilities"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: "{app}\VelluraPDF.exe,0"; Tasks: openwith
Root: HKA; Subkey: "Software\Geisterwerk\VelluraPDF\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pdf"; ValueData: "VelluraPDF.Document"; Tasks: openwith
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "VelluraPDF"; ValueData: "Software\Geisterwerk\VelluraPDF\Capabilities"; Flags: uninsdeletevalue; Tasks: openwith

[Run]
Filename: "{app}\VelluraPDF.exe"; Description: "{cm:LaunchProgram,VelluraPDF}"; Flags: nowait postinstall skipifsilent
; Standardprogramm: Windows öffnet die Seite von VelluraPDF unter „Standard-Apps“, die Wahl trifft der Benutzer dort.
Filename: "ms-settings:defaultapps?registeredAppUser=VelluraPDF"; Description: "VelluraPDF als Standard-PDF-Programm festlegen (öffnet die Windows-Einstellungen)"; Flags: shellexec nowait postinstall skipifsilent unchecked; Tasks: openwith; Check: not IsAdminInstallMode
Filename: "ms-settings:defaultapps?registeredAppMachine=VelluraPDF"; Description: "VelluraPDF als Standard-PDF-Programm festlegen (öffnet die Windows-Einstellungen)"; Flags: shellexec nowait postinstall skipifsilent unchecked; Tasks: openwith; Check: IsAdminInstallMode
