#define AppName "LoginLineup"
#define AppExe "LoginLineup.exe"
#define PublishedExe PublishDir + "\" + AppExe
#define AppVersion GetStringFileInfo(PublishedExe, "ProductVersion")
#define AppFileVersion GetVersionNumbersString(PublishedExe)

[Setup]
AppId={{50A08562-7B2C-407C-A311-FAF989C032CA}
AppName={#AppName}
AppVersion={#AppVersion}
VersionInfoVersion={#AppFileVersion}
VersionInfoProductTextVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\{#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
MinVersion=10.0.19045
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=LoginLineup-Setup-{#AppVersion}
SetupIconFile=..\Assets\LoginLineup.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Run {#AppName} now"; WorkingDir: "{app}"; Flags: postinstall nowait skipifsilent unchecked
