; Per-user installer and updater for WattLens. Publish the app to .\publish first, then run:
;   ISCC installer\WattLens.iss
; Pass /DMyAppVersion=1.2.3 to override the version read from the executable.

#define MyAppName "WattLens"
#define MyAppExe "WattLens.exe"
#ifndef MyPublishDir
  #define MyPublishDir AddBackslash(SourcePath) + "..\publish"
#endif
#define MySourceExe MyPublishDir + "\" + MyAppExe
#if !FileExists(MySourceExe)
  #error Publish WattLens to the publish folder before building the installer.
#endif
#ifndef MyAppVersion
  #define MyFullVersion GetVersionNumbersString(MySourceExe)
  #define MyAppVersion Copy(MyFullVersion, 1, RPos(".", MyFullVersion) - 1)
#endif

[Setup]
; Never change AppId: it is how a new installer finds and updates an existing install.
AppId={{F9EAABD9-CD4E-44C5-9A09-5600360E2A4F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=Yogpod
AppPublisherURL=https://github.com/Yogpod/WattLens
AppSupportURL=https://github.com/Yogpod/WattLens/issues
AppUpdatesURL=https://github.com/Yogpod/WattLens/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; The [Code] section closes the app itself so its tray icon and files are released cleanly.
CloseApplications=no
RestartApplications=no
OutputDir=..\artifacts\installer
OutputBaseFilename={#MyAppName}-{#MyAppVersion}-win-x64-setup
SetupIconFile=..\src\WattLens\Assets\wattlens.ico
UninstallDisplayIcon={app}\{#MyAppExe}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#MySourceExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExe}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#MyAppExe}"; Parameters: "--tray"; Check: ShouldRestartSilently; Flags: nowait

[Code]
const
  EVENT_MODIFY_STATE = 2;
  AppMutexName = 'WattLens.SingleInstance';
  ExitEventName = 'WattLens.Exit';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RuntimeFolder = 'shared\Microsoft.WindowsDesktop.App\11.*';
  RuntimeUrl = 'https://dotnet.microsoft.com/download/dotnet/11.0';
  StillRunningMessage = 'WattLens is still running. Right-click its tray icon, choose Exit, and try again.';

var
  WasRunning: Boolean;

function OpenEvent(dwDesiredAccess: DWORD; bInheritHandle: BOOL; lpName: string): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(hEvent: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

function RuntimeExists(const Pattern: string): Boolean;
var
  Rec: TFindRec;
begin
  Result := FindFirst(ExpandConstant(Pattern), Rec);
  if Result then
    FindClose(Rec);
end;

function HasDesktopRuntime: Boolean;
begin
  { Arm64 Windows keeps the x64 runtime in a dotnet\x64 subfolder. }
  Result := RuntimeExists('{commonpf64}\dotnet\' + RuntimeFolder)
    or RuntimeExists('{commonpf64}\dotnet\x64\' + RuntimeFolder);
end;

{ Versions before the installer have no exit event, so they fall through to the message. }
function CloseRunningApp: Boolean;
var
  Handle: THandle;
  I: Integer;
begin
  Result := True;
  if not CheckForMutexes(AppMutexName) then
    Exit;
  Handle := OpenEvent(EVENT_MODIFY_STATE, False, ExitEventName);
  if Handle <> 0 then
  begin
    SetEvent(Handle);
    CloseHandle(Handle);
  end;
  for I := 1 to 50 do
  begin
    if not CheckForMutexes(AppMutexName) then
      Exit;
    Sleep(100);
  end;
  Result := False;
end;

function InitializeSetup: Boolean;
var
  ErrorCode: Integer;
begin
  Result := HasDesktopRuntime;
  if not Result then
    if SuppressibleMsgBox('WattLens needs the .NET 11 Desktop Runtime (x64), which is not installed.' + #13#10#13#10 +
      'Open the download page now? Run this setup again after installing it.',
      mbConfirmation, MB_YESNO, IDNO) = IDYES then
      ShellExec('open', RuntimeUrl, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  WasRunning := CheckForMutexes(AppMutexName);
  if not CloseRunningApp then
    Result := StillRunningMessage;
end;

{ A silent update puts a running app back in the tray. Interactive setup offers a launch checkbox. }
function ShouldRestartSilently: Boolean;
begin
  Result := WasRunning and WizardSilent;
end;

function InitializeUninstall: Boolean;
begin
  Result := CloseRunningApp;
  if not Result then
    SuppressibleMsgBox(StillRunningMessage, mbError, MB_OK, IDOK);
end;

{ Remove the startup entry only if it points at this install. Settings and history are kept. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Value: String;
begin
  if CurUninstallStep = usUninstall then
    if RegQueryStringValue(HKCU, RunKey, 'WattLens', Value) then
      if Pos(Lowercase(ExpandConstant('{app}\{#MyAppExe}')), Lowercase(Value)) > 0 then
        RegDeleteValue(HKCU, RunKey, 'WattLens');
end;
