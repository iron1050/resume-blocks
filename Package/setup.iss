; Compiled by setup.ps1, which passes Version, Arch (x64 or arm64) and Source.
[Setup]
AppId=ResumeBlocks
AppName=Resume Blocks
AppVersion={#Version}
AppVerName=Resume Blocks
AppPublisher=iron1050
AppPublisherURL=https://github.com/iron1050/resume-blocks
VersionInfoVersion={#Version}
DefaultDirName={autopf}\Resume Blocks
; Installs for the current user, so there is no administrator prompt.
PrivilegesRequired=lowest
MinVersion=10.0.17763
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
WizardStyle=modern dynamic
SetupIconFile=..\ResumeBlocks\app.ico
UninstallDisplayIcon={app}\Resume Blocks.exe
Compression=lzma2/max
SolidCompression=yes
OutputDir=..\dist
OutputBaseFilename=ResumeBlocks-Setup-{#Arch}

[InstallDelete]
; Clears the previous version's files, so none are left behind by an update.
Type: filesandordirs; Name: "{app}\*"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\Resume Blocks"; Filename: "{app}\Resume Blocks.exe"

[Run]
Filename: "{app}\Resume Blocks.exe"; Description: "Open Resume Blocks"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Settings and the OpenRouter key go. The library in Documents stays.
Type: files; Name: "{userdocs}\Resume Blocks\settings.json"
Type: files; Name: "{userdocs}\Resume Blocks\openrouter-key.bin"
Type: dirifempty; Name: "{app}"
