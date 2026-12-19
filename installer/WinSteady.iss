#ifndef Arch
#define Arch "x64"
#endif
#define Product "WinSteady"
#ifndef AppVersion
#error Build with scripts/package.ps1, which reads the version from Directory.Build.props
#endif
#ifndef ManifestHash
#error Build with scripts/package.ps1 to bind the payload digest
#endif
[Setup]
AppId={{BB6FB310-F5DE-458C-A395-4EA003BBF348}
AppName=WinSteady
AppPublisher=Luiz Bizzio
AppPublisherURL=https://github.com/luizbizzio/winsteady
AppSupportURL=https://github.com/luizbizzio/winsteady/issues
AppUpdatesURL=https://github.com/luizbizzio/winsteady/releases
AppReadmeFile=https://github.com/luizbizzio/winsteady#readme
AppContact=contact@luizbizzio.com
AppComments=Keeps Windows healthy, stable and reliable on its own.
AppCopyright=Copyright (C) 2026 Luiz Bizzio
; Installed apps shows the version in its own column.
UninstallDisplayName=WinSteady
VersionInfoCompany=Luiz Bizzio
VersionInfoDescription=WinSteady installer
VersionInfoProductName=WinSteady
AppVersion={#AppVersion}
VersionInfoVersion={#FileVersion}
VersionInfoProductTextVersion={#AppVersion}
DefaultDirName={autopf}\WinSteady
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=admin
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
#endif
MinVersion=10.0.19041
OutputDir=..\artifacts
OutputBaseFilename=WinSteady-Setup-{#Arch}
Compression=lzma2/fast
SolidCompression=yes
CloseApplications=no
RestartApplications=no
AlwaysRestart=no
RestartIfNeededByRun=no
UninstallDisplayIcon={app}\app\WinSteady.exe
SetupIconFile=..\src\WinSteady.App\Assets\WinSteady.ico
SetupLogging=no
InfoBeforeFile={#Payload}\preview.txt
[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
[Run]
; Checked by default. Silent installs (winget, the in-app updater) skip it: the updater reopens the app itself.
Filename: "{app}\app\WinSteady.exe"; WorkingDir: "{app}\app"; Description: "Open WinSteady"; Flags: postinstall nowait skipifsilent runasoriginaluser
; Opens the project page in the desktop user's browser, never an elevated one.
Filename: "https://github.com/luizbizzio/winsteady"; Description: "Visit WinSteady on GitHub"; Flags: postinstall shellexec nowait skipifsilent runasoriginaluser
[Icons]
Name: "{autoprograms}\WinSteady"; Filename: "{app}\app\WinSteady.exe"; WorkingDir: "{app}\app"; IconFilename: "{app}\app\WinSteady.exe"
[UninstallDelete]
; Runs after the logged files are removed, so no empty folder keeps the program folder alive.
Type: filesandordirs; Name: "{app}\app"
Type: filesandordirs; Name: "{app}\cli"
Type: filesandordirs; Name: "{app}\licenses"
[Registry]
Root: HKLM; Subkey: "Software\WinSteady"; ValueType: string; ValueName: "Owner"; ValueData: "BB6FB310-F5DE-458C-A395-4EA003BBF348"; Flags: uninsdeletevalue uninsdeletekeyifempty
[Code]
var
  OldHash, OldCli: String;
  HeldLock: Integer;
  Failed: Boolean;

function PrepareArguments(): String;
begin
  Result := 'lifecycle prepare';
end;

function CreateFileW(Name: String; Access, Share, Security, Disposition, Flags, Template: Integer): Integer;
  external 'CreateFileW@kernel32.dll stdcall';
function CloseHandle(Handle: Integer): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';
function WinAttributes(Path: String): Integer;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function PlainPath(Path: String): Boolean;
var Attributes: Integer;
begin
  Result := False;
  while Length(Path)>3 do begin
    Attributes := WinAttributes(Path);
    if (Attributes=-1) or ((Attributes and $400)<>0) then exit;
    Path := ExtractFileDir(Path);
  end;
  Result := True;
end;

// True when Folder holds nothing but empty folders and, at the top, an old uninstaller.
function OnlyLeftovers(Folder: String; Top: Boolean): Boolean;
var Item: TFindRec;
begin
  Result := True;
  if not FindFirst(Folder+'\*',Item) then exit;
  try
    repeat
      if (Item.Name='.') or (Item.Name='..') then continue;
      if (Item.Attributes and $400)<>0 then Result := False
      else if (Item.Attributes and $10)<>0 then Result := OnlyLeftovers(Folder+'\'+Item.Name,False)
      else Result := Top and (CompareText(Copy(Item.Name,1,5),'unins')=0);
    until not Result or not FindNext(Item);
  finally
    FindClose(Item);
  end;
end;

// What an interrupted removal leaves: no installation record, and no program file in the folder.
function Leftover(): Boolean;
begin
  Result := not RegKeyExists(HKLM,'Software\WinSteady') and
    not RegKeyExists(HKLM,'Software\Microsoft\Windows\CurrentVersion\Uninstall\{BB6FB310-F5DE-458C-A395-4EA003BBF348}_is1') and
    PlainPath(ExpandConstant('{app}')) and OnlyLeftovers(ExpandConstant('{app}'),True);
end;

function HoldLock(): Boolean;
begin
  if (HeldLock=0) or (HeldLock=-1) then
    HeldLock := CreateFileW(ExpandConstant('{commonappdata}\WinSteady\Machine\execution.lock'), $80000000, 0, 0, 3, $00200000, 0);
  Result := (HeldLock<>-1) and (HeldLock<>0) and
    not FileExists(ExpandConstant('{commonappdata}\WinSteady\Machine\operation.json'));
end;

procedure ReleaseLock();
begin
  if (HeldLock<>0) and (HeldLock<>-1) then CloseHandle(HeldLock);
  HeldLock := 0;
end;

function VerifyFiles(Digest: String): Boolean;
var
  Manifest, Path, Relative: String;
  Lines: TArrayOfString;
  I: Integer;
  HasCli, HasApp: Boolean;
begin
  Result := False;
  HasCli := False;
  HasApp := False;
  Manifest := ExpandConstant('{app}\manifest.sha256');
  if not FileExists(Manifest) or not PlainPath(Manifest) then exit;
  if CompareText(GetSHA256OfFile(Manifest), Digest)<>0 then exit;
  if not LoadStringsFromFile(Manifest,Lines) then exit;
  for I := 0 to GetArrayLength(Lines)-1 do begin
    Relative := Copy(Lines[I],67,Length(Lines[I]));
    if (Relative='') or (Pos('..',Relative)>0) or (Pos(':',Relative)>0) or (Pos('\',Relative)=1) then exit;
    Path := ExpandConstant('{app}\')+Relative;
    if not FileExists(Path) or not PlainPath(Path) then exit;
    if CompareText(GetSHA256OfFile(Path),Copy(Lines[I],1,64))<>0 then exit;
    if CompareText(Relative,'cli\WinSteady.Cli.exe')=0 then HasCli := True;
    if CompareText(Relative,'app\WinSteady.exe')=0 then HasApp := True;
  end;
  Result := HasCli and HasApp;
end;

function OwnsInstallation(): Boolean;
var Owner, Digest, FileName: String;
begin
  FileName := ExpandConstant('{app}\cli\WinSteady.Cli.exe');
  Result := (CompareText(ExpandConstant('{app}'),ExpandConstant('{autopf}\WinSteady'))=0) and
    PlainPath(FileName) and RegQueryStringValue(HKLM,'Software\WinSteady','Owner',Owner) and
    (Owner='BB6FB310-F5DE-458C-A395-4EA003BBF348') and
    RegQueryStringValue(HKLM,'Software\WinSteady','CliHash',Digest) and
    FileExists(FileName) and (CompareText(GetSHA256OfFile(FileName),Digest)=0) and
    RegQueryStringValue(HKLM,'Software\WinSteady','ManifestHash',OldHash) and VerifyFiles(OldHash);
  OldCli := Digest;
end;
// This installation's own record, whatever state its files are in. Used only to decide whether setup may repair or
// remove it, never to run anything from it.
function OurRecord(): Boolean;
var Owner: String;
begin
  Result := RegQueryStringValue(HKLM,'Software\WinSteady','Owner',Owner) and (Owner='BB6FB310-F5DE-458C-A395-4EA003BBF348');
end;
// The installation is ours but a file no longer matches (an antivirus quarantine, a disk error). Its program is not run,
// since it cannot be trusted, but setup may put verified files over it or remove it.
function Damaged(): Boolean;
begin
  Result := (CompareText(ExpandConstant('{app}'),ExpandConstant('{autopf}\WinSteady'))=0) and
    PlainPath(ExpandConstant('{app}')) and OurRecord() and not OwnsInstallation();
end;
// No maintenance is running: its lock is free, or it was never created. A journal left by a step cut off by a shutdown
// does not count here: the old program cannot be run to settle it, and the new one settles it once installed.
function Quiet(): Boolean;
var Lock: String;
begin
  Lock := ExpandConstant('{commonappdata}\WinSteady\Machine\execution.lock');
  if not FileExists(Lock) then begin Result := True; exit; end;
  if (HeldLock=0) or (HeldLock=-1) then HeldLock := CreateFileW(Lock, $80000000, 0, 0, 3, $00200000, 0);
  Result := (HeldLock<>-1) and (HeldLock<>0);
end;
// Setup removes both hashes when initialization fails. Such a copy can be installed over or removed.
function Incomplete(): Boolean;
var Owner: String;
begin
  Result := (CompareText(ExpandConstant('{app}'),ExpandConstant('{autopf}\WinSteady'))=0) and
    PlainPath(ExpandConstant('{app}')) and RegQueryStringValue(HKLM,'Software\WinSteady','Owner',Owner) and
    (Owner='BB6FB310-F5DE-458C-A395-4EA003BBF348') and
    not RegValueExists(HKLM,'Software\WinSteady','CliHash') and
    not RegValueExists(HKLM,'Software\WinSteady','ManifestHash');
end;
procedure RemoveTasks();
var Code: Integer;
    Name: String;
    I: Integer;
begin
  for I := 0 to 2 do begin
    case I of 0: Name := 'Maintenance'; 1: Name := 'RestartEvaluation'; else Name := 'Apply'; end;
    Exec(ExpandConstant('{sys}\schtasks.exe'),'/Delete /TN "\WinSteady\'+Name+'" /F','',SW_HIDE,ewWaitUntilTerminated,Code);
  end;
end;
function Lifecycle(Args: String): Boolean;
var Code: Integer;
begin
  Result := Exec(ExpandConstant('{app}\cli\WinSteady.Cli.exe'),Args,ExpandConstant('{app}\cli'),
    SW_HIDE,ewWaitUntilTerminated,Code) and (Code=0);
end;
// Close the dashboard of this installation, including one hidden in the tray, so its files can be replaced.
// Only called once the execution lock is held, so no maintenance operation is cut off.
procedure CloseDashboard();
var Code: Integer;
begin
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -Command "Get-Process WinSteady -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq ''' +
    ExpandConstant('{app}\app\WinSteady.exe') + ''' } | Stop-Process -Force; Start-Sleep -Milliseconds 500"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
end;
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  ReleaseLock();
  if DirExists(ExpandConstant('{app}')) and Leftover() then DelTree(ExpandConstant('{app}'),True,True,True);
  if CompareText(ExpandConstant('{app}'),ExpandConstant('{autopf}\WinSteady'))<>0 then
    Result := 'WinSteady requires the protected default installation path.'
  else if DirExists(ExpandConstant('{app}')) and not Incomplete() then begin
    if OwnsInstallation() then begin
      if not Lifecycle('lifecycle upgrade') or not HoldLock() then Result := 'WinSteady may be running maintenance. Wait for it to finish and run setup again.';
    end else if Damaged() then begin
      // Verified files go over the damaged ones. The new program then registers the tasks again.
      if not Quiet() then Result := 'WinSteady may be running maintenance. Wait for it to finish and run setup again.';
    end else Result := 'Existing objects do not match this installation.';
  end else if not PlainPath(ExpandConstant('{autopf}')) then
    Result := 'Unrelated or damaged installation record or shortcut.'
  // The folder was deleted by hand but this installation's record remains: install again over it.
  else if not Incomplete() and not OurRecord() and (RegKeyExists(HKLM,'Software\WinSteady') or
    RegKeyExists(HKLM,'Software\Microsoft\Windows\CurrentVersion\Uninstall\{BB6FB310-F5DE-458C-A395-4EA003BBF348}_is1') or
    (WinAttributes(ExpandConstant('{app}'))<>-1) or
    (WinAttributes(ExpandConstant('{autoprograms}\WinSteady.lnk'))<>-1)) then
    Result := 'Unrelated or damaged installation record or shortcut.';
  if (Result='') and DirExists(ExpandConstant('{app}')) then CloseDashboard();
end;
procedure CurStepChanged(Step: TSetupStep);
begin
  if Step=ssPostInstall then begin
    if not VerifyFiles('{#ManifestHash}') then RaiseException('Package verification failed.');
    try
      if not RegWriteStringValue(HKLM,'Software\WinSteady','ManifestHash','{#ManifestHash}') or
         not RegWriteStringValue(HKLM,'Software\WinSteady','CliHash',GetSHA256OfFile(ExpandConstant('{app}\cli\WinSteady.Cli.exe'))) then
        RaiseException('Unable to verify installation.');
      if not Lifecycle('initialize') then RaiseException('Protected state initialization failed. No maintenance was started.');
    except
      // The new files are already in place, so the old hashes would no longer match them.
      // Without hashes the copy counts as incomplete, and running setup again repairs it.
      RegDeleteValue(HKLM,'Software\WinSteady','CliHash');
      RegDeleteValue(HKLM,'Software\WinSteady','ManifestHash');
      Failed := True;
      RaiseException(GetExceptionMessage());
    end;
    // Registering the maintenance task needs the execution lock that setup holds until now.
    ReleaseLock();
    if not Lifecycle(PrepareArguments()) then begin
      Failed := True;
      RaiseException('Could not verify WinSteady permissions and tasks. Run setup again before using maintenance.');
    end;
  end;
end;
// Without this a failed initialization still ends with exit code 0 and winget reports success.
function GetCustomSetupExitCode(): Integer;
begin
  Result := 0;
  if Failed then Result := 1;
end;
procedure CurUninstallStepChanged(Step:TUninstallStep);
begin
  // InitializeUninstall runs before the user answers the confirmation dialog.
  if Step=usUninstall then begin
    if Damaged() then begin
      // Its program cannot be trusted, so its tasks are removed with the Windows tool instead.
      if not Quiet() then RaiseException('WinSteady cannot be removed right now. Wait for maintenance to finish and try again.');
      RemoveTasks();
    end else if not Incomplete() and not (OwnsInstallation() and Lifecycle('lifecycle uninstall') and HoldLock()) then
      RaiseException('WinSteady cannot be removed right now. Wait for maintenance to finish and try again.');
    CloseDashboard();
  end;
  if Step=usPostUninstall then begin
    RegDeleteValue(HKLM,'Software\WinSteady','CliHash');
    RegDeleteValue(HKLM,'Software\WinSteady','ManifestHash');
    RegDeleteKeyIfEmpty(HKLM,'Software\WinSteady');
  end;
end;
procedure DeinitializeSetup();
begin
  ReleaseLock();
end;
procedure DeinitializeUninstall();
begin
  ReleaseLock();
end;
