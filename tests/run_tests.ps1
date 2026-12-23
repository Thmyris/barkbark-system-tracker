# Builds the app and its tests, then runs TrackerTests.exe hidden (QuietWindows: no window shows,
# nothing takes the focus, nothing plays). Results: tests\out\results.txt; pictures: tests\out\*.png.
param([switch]$Offline)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $PSScriptRoot 'out'
if ($Offline) { $out = Join-Path $out 'offline' }
& (Join-Path $root 'build.ps1') -Tests
New-Item -ItemType Directory -Force $out | Out-Null

$psi = New-Object Diagnostics.ProcessStartInfo (Join-Path $root 'bin\TrackerTests.exe'), "`"$out`""
$psi.UseShellExecute = $false
if ($Offline) { $psi.Arguments += ' --offline' }
$psi.CreateNoWindow = $true
$p = [Diagnostics.Process]::Start($psi)
if (-not $p.WaitForExit(200000)) { throw "TrackerTests.exe timed out (pid $($p.Id))" }
Get-Content (Join-Path $out 'results.txt')
exit $p.ExitCode
