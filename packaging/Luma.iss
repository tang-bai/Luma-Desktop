[Setup]
AppId={{52F0F699-B48A-404E-B8C9-83312F34405B}
AppName=Luma Desktop
AppVerName=Luma Desktop {#AppVersion}
AppVersion={#AppVersion}
AppPublisher=Luma Desktop
UninstallDisplayName=Luma Desktop
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName=Luma Desktop
VersionInfoCompany=Luma Desktop
VersionInfoDescription=Luma Desktop Windows Installer
LicenseFile=..\LICENSE
DefaultDirName={localappdata}\Programs\Luma Desktop
DefaultGroupName=Luma Desktop
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputBaseFilename=Luma-{#AppVersion}-win-x64-Setup
SetupIconFile=..\src\luma.ico
UninstallDisplayIcon={app}\Luma.exe
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "zh"; MessagesFile: "ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#AppFiles}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Luma Desktop"; Filename: "{app}\Luma.exe"
Name: "{autodesktop}\Luma Desktop"; Filename: "{app}\Luma.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Luma.exe"; Description: "{cm:LaunchProgram,Luma Desktop}"; Flags: nowait postinstall skipifsilent
