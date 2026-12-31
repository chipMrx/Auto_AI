; Inno Setup 6/7 Script for Auto Poster (Self-Contained .NET 8 x64 + Playwright)
#define MyAppName "Auto Poster"
#define MyAppVersion "1.0.4"
#define MyAppReleaseTitle "facebook-auto"
#define MyAppPublisher "Auto Poster"
#define MyAppExeName "FbAutoPoster.exe"
#define PublishDir "..\dist\publish\win-x64"

[Setup]
AppId={{8F5E3B4A-91D4-4C27-A6B8-4D9E2E51C7A1}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppReleaseTitle} v{#MyAppVersion} ({#MyAppName})
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist\installer
OutputBaseFilename={#MyAppReleaseTitle}_Setup_v{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\FbAutoPoster\Assets\app.ico
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut (Tao bieu tuong ngoai Desktop)"; GroupDescription: "Additional shortcuts:"; Flags: checkedonce

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "data\*,fb_profile\*,yt_profile\*,*.pdb"

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName} (Mo phan mem ngay)"; Flags: nowait postinstall skipifsilent
