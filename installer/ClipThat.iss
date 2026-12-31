; Made into ClipThat-Setup-<version>.exe by installer\build.ps1, with Inno Setup.
[Setup]
AppId={{7E0D5B0C-3C0B-4B52-9B57-6C1F0A5D2E41}
AppName=ClipThat
AppVersion={#Version}
AppVerName=ClipThat {#Version}
AppPublisher=ClipThat contributors
VersionInfoVersion={#Version}
DefaultDirName={autopf}\ClipThat
DisableProgramGroupPage=yes
DisableDirPage=auto
; Installs for one person, so Windows never asks for an administrator.
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
LicenseFile={#Root}\LICENSE
SetupIconFile={#Root}\assets\clipthat.ico
UninstallDisplayIcon={app}\ClipThat.exe
UninstallDisplayName=ClipThat
OutputDir={#Output}
OutputBaseFilename=ClipThat-Setup-{#Version}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: desktop; Description: "Create a desktop shortcut"; Flags: unchecked

[InstallDelete]
; Files an older version had and this one doesn't.
Type: files; Name: "{app}\*.dll"
Type: filesandordirs; Name: "{app}\voice"

[Files]
Source: "{#Files}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\ClipThat"; Filename: "{app}\ClipThat.exe"
Name: "{autodesktop}\ClipThat"; Filename: "{app}\ClipThat.exe"; Tasks: desktop

[Run]
Filename: "{app}\ClipThat.exe"; Description: "Open ClipThat"; Flags: nowait postinstall skipifsilent
; After an update.
Filename: "{app}\ClipThat.exe"; Flags: nowait; Check: WizardSilent

[Code]
function PostMessage(Window: HWND; Msg: UINT; W, L: Longint): BOOL; external 'PostMessageW@user32.dll stdcall';
function GetWindowThreadProcessId(Window: HWND; var Id: DWORD): DWORD; external 'GetWindowThreadProcessId@user32.dll stdcall';
function OpenProcess(Access: DWORD; Inherit: BOOL; Id: DWORD): THandle; external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: DWORD): DWORD; external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): BOOL; external 'CloseHandle@kernel32.dll stdcall';

// The same as choosing Quit in the tray. ClipThat finishes what it is saving first.
function CloseClipThat: Boolean;
var
  Window: HWND;
  Id: DWORD;
  Process: THandle;
begin
  Result := True;
  Window := FindWindowByClassName('ClipThatEngine');
  if Window = 0 then exit;
  GetWindowThreadProcessId(Window, Id);
  Process := OpenProcess($100000, False, Id);
  PostMessage(Window, $10, 0, 0);
  if Process <> 0 then
  begin
    Result := WaitForSingleObject(Process, 30000) = 0;
    CloseHandle(Process);
  end;
  Sleep(1500); // until its window has closed too
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if not CloseClipThat then
    Result := 'ClipThat is still saving. Quit it from the tray, then try again.';
end;

function InitializeUninstall: Boolean;
begin
  Result := CloseClipThat;
  if not Result then
    SuppressibleMsgBox('ClipThat is still saving. Quit it from the tray, then try again.', mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Data, Command: String;
begin
  if Step <> usPostUninstall then exit;
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ClipThat', Command) and (Pos(Lowercase(ExpandConstant('{app}')), Lowercase(Command)) > 0) then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ClipThat');
  Data := ExpandConstant('{localappdata}\ClipThat');
  if not DirExists(Data) then exit;
  if SuppressibleMsgBox('Remove your ClipThat settings too? Your clips are kept either way.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) <> IDYES then exit;
  // Named one by one, in case someone keeps clips in this folder.
  DeleteFile(Data + '\settings.json');
  DeleteFile(Data + '\settings.json.damaged');
  DeleteFile(Data + '\engine.log');
  DeleteFile(Data + '\engine.log.old');
  DeleteFile(Data + '\session.bmp');
  DeleteFile(Data + '\about.txt');
  DeleteFile(Data + '\lengths.txt');
  DeleteFile(Data + '\setup.txt');
  DeleteFile(Data + '\shared.txt');
  DeleteFile(Data + '\theme.txt');
  DeleteFile(Data + '\update.txt');
  DelTree(Data + '\copies', True, True, True);
  DelTree(Data + '\drafts', True, True, True);
  DelTree(Data + '\links', True, True, True);
  DelTree(Data + '\update', True, True, True);
  RemoveDir(Data); // only when nothing else is in it
end;
