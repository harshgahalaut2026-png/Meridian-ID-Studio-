; Inno Setup 6 script. Build after running scripts/publish.ps1.
#define AppName "Meridian"
#define AppVersion "1.2.0"

[Setup]
AppId={{B7D1F0A2-5C3E-4C7B-9E55-0A1D2C3B4E5F}
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
OutputDir=..\artifacts
OutputBaseFilename=Meridian-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequiredOverridesAllowed=dialog

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "..\publish\win-x64\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\Meridian.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\Meridian.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Meridian.exe"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent
