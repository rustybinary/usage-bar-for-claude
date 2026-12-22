; Windows installer for Usage Bar for Claude (Inno Setup 6).
; Built by .github/workflows/windows.yml; to build it yourself:
;   ISCC.exe /DAppVersion=1.0.0 /DPublishDir=<folder with UsageBarForClaude.exe> windows\installer.iss
;
; Installs for the current user only (no admin prompt) to
; %LOCALAPPDATA%\Programs\UsageBarForClaude, the same place build.cmd uses.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "publish"
#endif

[Setup]
AppId={{6F1E2C4B-9A57-4D3E-8B21-5C0F7E9A2D14}
AppName=Usage Bar for Claude
AppVersion={#AppVersion}
AppVerName=Usage Bar for Claude {#AppVersion}
AppPublisher=rustybinary
AppPublisherURL=https://github.com/rustybinary/usage-bar-for-claude
AppSupportURL=https://github.com/rustybinary/usage-bar-for-claude/issues
AppComments=Shows your Claude session and weekly usage in the taskbar. Unofficial; not affiliated with Anthropic.
DefaultDirName={localappdata}\Programs\UsageBarForClaude
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
MinVersion=10.0.17763
OutputBaseFilename=UsageBarForClaude-Setup
SetupIconFile=app.ico
UninstallDisplayIcon={app}\UsageBarForClaude.exe
UninstallDisplayName=Usage Bar for Claude
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=force
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "startup"; Description: "Start automatically when I sign in to Windows"; GroupDescription: "Options:"

[Files]
Source: "{#PublishDir}\UsageBarForClaude.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Usage Bar for Claude"; Filename: "{app}\UsageBarForClaude.exe"

[Registry]
; Same entry the app's own "Start with Windows" menu item writes, so the two stay in step.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "UsageBarForClaude"; ValueData: """{app}\UsageBarForClaude.exe"""; Tasks: startup; Flags: uninsdeletevalue

[Run]
Filename: "{app}\UsageBarForClaude.exe"; Description: "Start Usage Bar for Claude now"; Flags: postinstall nowait skipifsilent

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/im UsageBarForClaude.exe /f"; Flags: runhidden; RunOnceId: "StopApp"

[UninstallDelete]
; Settings and the app's own sign-in data. Your Claude account is not affected.
Type: filesandordirs; Name: "{localappdata}\UsageBarForClaude"

[Code]
// If "Start with Windows" was turned on from the app's menu, remove it on uninstall too.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'UsageBarForClaude');
end;
