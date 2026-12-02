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
AppPublisher=VelluraPDF contributors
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
Name: "openwith"; Description: "VelluraPDF unter „Öffnen mit“ für PDF-Dateien anbieten"; GroupDescription: "Dateizuordnung:"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb"

[Icons]
Name: "{autoprograms}\VelluraPDF"; Filename: "{app}\VelluraPDF.exe"
Name: "{autodesktop}\VelluraPDF"; Filename: "{app}\VelluraPDF.exe"; Tasks: desktopicon

[Registry]
; „Öffnen mit“ – ändert nicht das Standardprogramm, bietet VelluraPDF nur zur Auswahl an.
Root: HKA; Subkey: "Software\Classes\VelluraPDF.Document"; ValueType: string; ValueData: "PDF-Dokument"; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\VelluraPDF.Document\DefaultIcon"; ValueType: string; ValueData: "{app}\VelluraPDF.exe,0"; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\VelluraPDF.Document\shell\open\command"; ValueType: string; ValueData: """{app}\VelluraPDF.exe"" ""%1"""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "VelluraPDF.Document"; ValueData: ""; Flags: uninsdeletevalue; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\VelluraPDF.exe\SupportedTypes"; ValueType: string; ValueName: ".pdf"; ValueData: ""; Flags: uninsdeletekey; Tasks: openwith

[Run]
Filename: "{app}\VelluraPDF.exe"; Description: "{cm:LaunchProgram,VelluraPDF}"; Flags: nowait postinstall skipifsilent
