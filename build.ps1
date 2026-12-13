# Compiles bin\BBSystemTracker.exe with the .NET Framework compiler that ships with Windows 10
# (no SDK). LibreHardwareMonitorLib and the packages it needs come from nuget.org into lib\
# (tools\fetch_libs.py, run once) and are copied next to the exe.
# -Tests also builds the test programs (tests\), which run without asking for admin rights.
param([switch]$Tests)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$bin = Join-Path $root 'bin'
$lib = Join-Path $root 'lib'
New-Item -ItemType Directory -Force $bin | Out-Null

if (-not (Test-Path (Join-Path $lib 'LibreHardwareMonitorLib.dll'))) {
    & python (Join-Path $root 'tools\fetch_libs.py')
    if ($LASTEXITCODE -ne 0) { throw 'fetch_libs.py failed' }
}
# Only changed DLLs are copied: a running copy of the app keeps its DLLs locked.
Get-ChildItem $lib -Filter '*.dll' | ForEach-Object {
    $dest = Join-Path $bin $_.Name
    $old = Get-Item $dest -ErrorAction SilentlyContinue
    if ($null -eq $old -or $old.Length -ne $_.Length -or $old.LastWriteTimeUtc -ne $_.LastWriteTimeUtc) { Copy-Item $_.FullName $dest -Force }
}
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.txt') $bin -Force

$app = @('App.cs', 'Program.cs', 'Native.cs', 'Theme.cs', 'Settings.cs', 'Sensors.cs', 'Devices.cs', 'Dashboard.cs',
         'MainForm.cs', 'UpdateDialog.cs', 'Startup.cs', 'Logitech.cs', 'Processes.cs', 'Alerts.cs', 'StartupApps.cs', 'Activity.cs', 'BarkBarkUpdater.cs') | ForEach-Object { Join-Path $root "src\$_" }
$refs = @('/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll',
          '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll', "/r:$lib\LibreHardwareMonitorLib.dll")
$icon = Join-Path $root 'assets\app.ico'
$iconArg = @()
if (Test-Path $icon) { $iconArg = @("/win32icon:$icon") }

# A running copy keeps its exe locked, but a locked file can still be renamed: move it aside.
Get-ChildItem $bin -Filter 'BBSystemTracker.old-*.exe' | ForEach-Object { Remove-Item $_.FullName -ErrorAction SilentlyContinue }
$main = Join-Path $bin 'BBSystemTracker.exe'
if (Test-Path $main) {
    try { [IO.File]::Open($main, 'Open', 'ReadWrite', 'None').Dispose() }
    catch { Move-Item $main (Join-Path $bin ('BBSystemTracker.old-{0}.exe' -f (Get-Date -Format 'yyyyMMdd-HHmmss'))) }
}

# x64: the library ships separate x64 and x86 builds; this app takes the x64 one.
& $csc /nologo /optimize+ /target:winexe /platform:x64 $refs $iconArg "/win32manifest:$root\src\app.manifest" "/out:$main" $app
if ($LASTEXITCODE -ne 0) { throw 'csc failed building BBSystemTracker.exe' }

if ($Tests) {
    $t = Join-Path $root 'tests'
    & $csc /nologo /target:winexe /platform:x64 $refs "/win32manifest:$t\test.manifest" "/out:$bin\TrackerTests.exe" /main:TrackerTests $app "$t\QuietWindows.cs" "$t\FakeGitHub.cs" "$t\TrackerTests.cs"
    if ($LASTEXITCODE -ne 0) { throw 'csc failed building TrackerTests.exe' }
    & $csc /nologo /target:exe /platform:x64 "/r:$lib\LibreHardwareMonitorLib.dll" "/out:$bin\SensorProbe.exe" "$t\SensorProbe.cs"
    if ($LASTEXITCODE -ne 0) { throw 'csc failed building SensorProbe.exe' }
    & $csc /nologo /target:exe /platform:x64 $refs "/out:$bin\LogiProbe.exe" /main:LogiProbe $app "$t\LogiProbe.cs"
    if ($LASTEXITCODE -ne 0) { throw 'csc failed building LogiProbe.exe' }
    & $csc /nologo /target:exe "/out:$bin\DumpKeys.exe" "$root\src\Native.cs" "$t\DumpKeys.cs"
    if ($LASTEXITCODE -ne 0) { throw 'csc failed building DumpKeys.exe' }
}
