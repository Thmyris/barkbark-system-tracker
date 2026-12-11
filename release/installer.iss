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

[InstallDelete]
; Over an older version: a PyInstaller --onedir build's bundle is cleared first, so files the new
; build no longer has don't pile up (nothing to clear for a single exe).
Type: filesandordirs; Name: "{app}\_internal"

[Files]
; The exe by name, so a build without it fails here instead of making an empty installer (Inno
; Setup lets a wildcard match nothing); then everything else that was staged.
Source: "out\stage\BBSystemTracker\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "out\stage\BBSystemTracker\*"; Excludes: "{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist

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
