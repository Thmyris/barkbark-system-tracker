; Inno Setup script for BarkBark System Tracker (the BarkBark suite's standard: apps/README.md in the BarkBark suite
; assets). Builds release\out\BBSystemTracker-Setup.exe around release\out\stage\BBSystemTracker\, which
; make_release.ps1 fills from one build. Not run by itself: make_release.bat compiles it with
; ISCC /DMyAppVersion=<version>.
;
; Made by new_app_release.py. The app owns this file from now on: add its own [Registry],
; [Tasks] or [Code] below the marked line.

#define MyAppName "BarkBark System Tracker"
#ifndef MyAppVersion
  #error MyAppVersion is not set: build with make_release.bat
#endif
#define MyAppPublisher "Thmyris"
#define MyAppExeName "BBSystemTracker.exe"

[Setup]
; Fixed, so a new version installs over the old one: never change it.
AppId={{29C647F4-4FB0-4140-B1BA-F753E00CF59B}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
; "<Name> v1.2" in Add or Remove Programs and in Setup (Inno's default is "<Name> version 1.2").
AppVerName={#MyAppName} v{#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://github.com/Thmyris/barkbark-system-tracker
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
OutputDir=out
OutputBaseFilename=BBSystemTracker-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; lowest: a per-user install (%LOCALAPPDATA%\Programs), no UAC prompt, and the updater installs
; silently. admin: Program Files, for an app that writes to HKLM (BarkBark Better Volume Mixer).
PrivilegesRequired=lowest
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked
; Offered only when PawnIO is missing, and never in a silent (update) install.
Name: "pawnio"; Description: "Download and install the &PawnIO driver (needed for CPU temperatures, fans and disks)"; GroupDescription: "Sensor driver:"; Check: OfferPawnIo

[InstallDelete]
; Over an older version: a PyInstaller --onedir build's bundle is cleared first, so files the new
; build no longer has don't pile up (nothing to clear for a single exe).
Type: filesandordirs; Name: "{app}\_internal"

[Files]
; The exe by name, so a build without it fails here instead of making an empty installer (Inno
; Setup lets a wildcard match nothing); then everything else that was staged.
Source: "{#StageDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\*"; Excludes: "{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon


[Run]
; shellexec: the exe's manifest asks for administrator rights, which only ShellExecute can start
; (Windows then shows its UAC prompt). As the user who ran Setup (matters for an admin install: the app gets that user's settings).
Filename: "{app}\{#MyAppExeName}"; Description: "Start {#MyAppName}"; Flags: nowait postinstall skipifsilent runasoriginaluser shellexec
; The app's updater runs this installer with /VERYSILENT /RELAUNCH=1: the app starts again.
Filename: "{app}\{#MyAppExeName}"; Flags: nowait skipifnotsilent runasoriginaluser shellexec; Check: RelaunchAfterUpdate

[Code]
function RelaunchAfterUpdate: Boolean;
begin
  Result := ExpandConstant('{param:relaunch|0}') = '1';
end;

// ---- the app's own additions go below this line (Pascal here: comments are // or { }) ----

// ---- Start with Windows ----
// The app's "Start with Windows" is a Task Scheduler task that runs it as administrator. Deleting
// it needs admin rights, so when it exists (or the app's settings say it was on), the uninstaller
// asks Windows for them once to delete it.
const
  StartupTask = 'BarkBark System Tracker';

function StartupTaskMayExist: Boolean;
var
  Code: Integer;
  Lines: TArrayOfString;
  I: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\schtasks.exe'), '/Query /TN "' + StartupTask + '"', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
  if (not Result) and LoadStringsFromFile(ExpandConstant('{localappdata}\BBSystemTracker\settings.txt'), Lines) then
    for I := 0 to GetArrayLength(Lines) - 1 do
      if CompareText(Trim(Lines[I]), 'startup=on') = 0 then Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
begin
  if (CurUninstallStep = usUninstall) and StartupTaskMayExist then
    ShellExec('runas', ExpandConstant('{sys}\schtasks.exe'), '/Delete /TN "' + StartupTask + '" /F', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

// ---- PawnIO ----
// The sensor library reads the CPU, chipset and disks through the PawnIO driver (namazso). When it
// isn't installed, the Tasks page offers it: its official setup is downloaded from its GitHub
// release and run with -install (its own window; Windows asks for admin rights).
const
  PawnIoUrl = 'https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe';

var
  PawnIoPage: TDownloadWizardPage;
  PawnIoReady: Boolean;

function PawnIoInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO') or
            FileExists(ExpandConstant('{commonpf64}\PawnIO\PawnIOLib.dll'));
end;

function OfferPawnIo: Boolean;
begin
  Result := (not WizardSilent) and (not PawnIoInstalled);
end;

procedure InitializeWizard;
begin
  PawnIoPage := CreateDownloadPage('Downloading PawnIO', 'The sensor driver''s setup is being downloaded.', nil);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpReady) and WizardIsTaskSelected('pawnio') then
  begin
    PawnIoPage.Clear;
    PawnIoPage.Add(PawnIoUrl, 'PawnIO_setup.exe', '1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032');
    PawnIoPage.Show;
    try
      try
        PawnIoPage.Download;
        PawnIoReady := True;
      except
        if not PawnIoPage.AbortedByUser then
          SuppressibleMsgBox('PawnIO could not be downloaded:' + #13#10 + GetExceptionMessage + #13#10#13#10 +
            'The tracker installs anyway. Get PawnIO later from https://pawnio.eu', mbError, MB_OK, IDOK);
      end;
    finally
      PawnIoPage.Hide;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if (CurStep = ssPostInstall) and PawnIoReady then
    if not ShellExec('', ExpandConstant('{tmp}\PawnIO_setup.exe'), '-install', '', SW_SHOW, ewWaitUntilTerminated, Code) then
      SuppressibleMsgBox('PawnIO''s setup could not start (' + SysErrorMessage(Code) + ').', mbError, MB_OK, IDOK);
end;
