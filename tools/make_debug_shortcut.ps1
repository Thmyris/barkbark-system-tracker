# Puts "BarkBark System Tracker (debug)" in your Start menu, pointing at the debug copy
# (debug\BBSystemTrackerDebug.exe, rebuilt after every commit). Run once; safe to run again.
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'debug\BBSystemTrackerDebug.exe'
if (-not (Test-Path $exe)) { & (Join-Path $root 'build.ps1') -Debug }
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'BarkBark System Tracker (debug).lnk'
$shell = New-Object -ComObject WScript.Shell
$s = $shell.CreateShortcut($lnk)
$s.TargetPath = $exe
$s.WorkingDirectory = Split-Path $exe
$s.IconLocation = "$exe,0"
$s.Description = 'BarkBark System Tracker, debug copy: always the latest code'
$s.Save()
"Shortcut: $lnk"
