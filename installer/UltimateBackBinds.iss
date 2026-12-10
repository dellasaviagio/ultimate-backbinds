; Ultimate BackBinds — Windows installer (Inno Setup 6). Built by scripts\publish.ps1, which passes
; AppVersion, SourceDir (the folder build: exe + native WPF libraries side by side) and OutputDir.
;
; Installing per machine in Program Files matters for administrator mode: only there are the app's
; files writable by administrators alone, so the app may start elevated at sign-in through its logon
; task without a UAC prompt (spec §2 Administrator mode). The user's settings in
; %APPDATA%\UltimateBackBinds are never touched by install, upgrade or uninstall.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\win-x64-installer-files"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "Ultimate BackBinds"
#define AppExe "UltimateBackBinds.exe"

[Setup]
AppId={{420508B8-1955-42EE-882A-378F4213AF3A}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
DefaultDirName={autopf}\{#AppName}
; Fixed location: the installer exists for the Program Files layout (administrators-only folder),
; which is what lets the app start elevated at sign-in without a prompt.
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename=UltimateBackBinds-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
; The running app is closed through its own exit signal ([Code]), not by Restart Manager.
CloseApplications=no

[Languages]
Name: "pt"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
; Removes this copy's "Iniciar com o Windows" (the uninstalling user's Run entry and every account's
; administrator logon task that starts this exe); a portable copy elsewhere keeps its own. Runs the
; installed exe elevated, so only when it sits in Program Files (writable by administrators only);
; elsewhere (an install forced with /DIR) the [Code] section removes the Run entry instead.
Filename: "{app}\{#AppExe}"; Parameters: "--remove-autostart"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveAutostart"; Check: InstalledInProgramFiles

[UninstallDelete]
; Installers downloaded by the app's one-click update while it ran as administrator (it downloads
; into this administrators-only folder then; spec §3 Updates). Listed before {app} so it can go.
Type: filesandordirs; Name: "{app}\updates"
Type: dirifempty; Name: "{app}"

[Code]
const
  AppMutex = 'UltimateBackBinds.SingleInstance';
  ExitEvent = 'UltimateBackBinds.Exit';
  EVENT_MODIFY_STATE = $0002;

function OpenEventW(dwDesiredAccess: DWORD; bInheritHandle: BOOL; lpName: string): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(hEvent: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';
function GetCurrentProcessId(): DWORD;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
function ProcessIdToSessionId(dwProcessId: DWORD; var pSessionId: DWORD): BOOL;
  external 'ProcessIdToSessionId@kernel32.dll stdcall';

var
  AppWasRunning: Boolean;

function InstalledInProgramFiles(): Boolean;
var
  Dir: String;
begin
  Dir := AddBackslash(Lowercase(ExpandConstant('{app}')));
  Result := (Pos(AddBackslash(Lowercase(ExpandConstant('{commonpf64}'))), Dir) = 1) or
            (Pos(AddBackslash(Lowercase(ExpandConstant('{commonpf32}'))), Dir) = 1);
end;

{ Asks a running Ultimate BackBinds (this session) to exit through its normal exit path (held input
  released, a controller write finishes first) and waits up to 15 s; only then ends the process, and
  only in this session. A copy without the exit signal is an older portable one: it does not use the
  installed files, so it is left running. }
procedure CloseRunningApp();
var
  Handle: THandle;
  Waited, ResultCode: Integer;
  Session: DWORD;
begin
  if not CheckForMutexes(AppMutex) then Exit;
  Handle := OpenEventW(EVENT_MODIFY_STATE, False, ExitEvent);
  if Handle = 0 then
  begin
    Log('A running Ultimate BackBinds has no exit signal (older portable copy); left running.');
    Exit;
  end;
  AppWasRunning := True;
  SetEvent(Handle);
  CloseHandle(Handle);
  Waited := 0;
  while CheckForMutexes(AppMutex) and (Waited < 15000) do
  begin
    Sleep(250);
    Waited := Waited + 250;
  end;
  if CheckForMutexes(AppMutex) then
  begin
    Log('Ultimate BackBinds did not exit in time; ending the process in this session.');
    if ProcessIdToSessionId(GetCurrentProcessId(), Session) then
      Exec(ExpandConstant('{sys}\taskkill.exe'),
        '/F /FI "IMAGENAME eq {#AppExe}" /FI "SESSION eq ' + IntToStr(Session) + '"',
        '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(500);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningApp();
  Result := '';
end;

{ A silent upgrade (no finish page) reopens the app in the tray if it was running before. }
procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if (CurStep = ssPostInstall) and WizardSilent and AppWasRunning then
    ExecAsOriginalUser(ExpandConstant('{app}\{#AppExe}'), '--minimized', '', SW_SHOWNORMAL, ewNoWait, ResultCode);
end;

{ After the user confirms the uninstall (not before), and before [UninstallRun]. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunValue: String;
begin
  if CurUninstallStep <> usUninstall then Exit;
  CloseRunningApp();
  if not InstalledInProgramFiles() and
     RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'UltimateBackBinds', RunValue) and
     (Pos(Lowercase('"' + ExpandConstant('{app}\{#AppExe}') + '"'), Lowercase(RunValue)) = 1) then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'UltimateBackBinds');
end;
