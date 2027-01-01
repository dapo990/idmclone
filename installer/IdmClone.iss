#ifndef MyAppVersion
  #define MyAppVersion "1.3.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\portable"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{D9D9E8E4-4F1D-4B58-9D2B-8C43A3B891F2}
AppName=IDM Clone
AppVersion={#MyAppVersion}
AppVerName=IDM Clone v{#MyAppVersion}
AppPublisher=IDM Clone
DefaultDirName={autopf}\IDM Clone
DefaultGroupName=IDM Clone
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\src\IdmClone.App\Assets\idmclone.ico
UninstallDisplayIcon={app}\IdmClone.App.exe
OutputDir={#OutputDir}
OutputBaseFilename=IdmClone-v{#MyAppVersion}-win-x64-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startup"; Description: "Start IDM Clone automatically with Windows (minimized to tray)"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\IDM Clone"; Filename: "{app}\IdmClone.App.exe"
Name: "{group}\{cm:UninstallProgram,IDM Clone}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\IDM Clone"; Filename: "{app}\IdmClone.App.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "IdmClone"; ValueData: """{app}\IdmClone.App.exe"" --minimized"; Tasks: startup; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Google\Chrome\NativeMessagingHosts\com.idmclone.host"; ValueType: string; ValueName: ""; ValueData: "{app}\com.idmclone.host.json"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Microsoft\Edge\NativeMessagingHosts\com.idmclone.host"; ValueType: string; ValueName: ""; ValueData: "{app}\com.idmclone.host.json"; Flags: uninsdeletekey

[Run]
Filename: "{app}\IdmClone.NativeHost.exe"; Parameters: "--register kgakekdkkigdnfpdmdpmiieocibgpocn"; Flags: runhidden waituntilterminated
Filename: "{app}\IdmClone.App.exe"; Description: "{cm:LaunchProgram,IDM Clone}"; Flags: nowait postinstall skipifsilent
