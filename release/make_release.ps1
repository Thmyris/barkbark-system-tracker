# Makes a release of BarkBark System Tracker (the BarkBark suite's standard: apps/README.md in the BarkBark suite
# assets). From one build:
#   release\out\BBSystemTracker-Portable.zip   a BBSystemTracker folder with the app: unzip anywhere and run
#   release\out\BBSystemTracker-Setup.exe      the installer (Inno Setup 6, release\installer.iss)
# then, when asked (or with -Publish), publishes both as GitHub release v<version> of Thmyris/barkbark-system-tracker,
# which the app's updater finds. The release notes are the version's "## v<version> (date)"
# section (or "## <version>") in CHANGELOG.md. make_release.bat runs this by double-click.
#
# Made by new_app_release.py; edit the settings below when the app changes.
param([switch]$Publish, [switch]$NoPublish)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'sign.ps1')
if ($Publish -and $NoPublish) { throw 'Choose either -Publish or -NoPublish.' }

# ---- the app ----
$App = @{
    Name           = 'BarkBark System Tracker'
    # The file names: BBSystemTracker.exe, BBSystemTracker-Setup.exe, BBSystemTracker-Portable.zip.
    Short          = 'BBSystemTracker'
    Repo           = 'Thmyris/barkbark-system-tracker'
    # Where the version is written (relative to the project root), and a regex whose first group is it.
    VersionFile    = 'src\App.cs'
    VersionPattern = 'Version = "([^"]+)"'
    # Run in the project root by cmd; builds what Files names.
    Build          = 'powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1'
    # What ships, relative to the project root ("folder\*" for a folder's contents).
    Files          = @('bin\BBSystemTracker.exe', 'bin\*.dll', 'THIRD-PARTY-NOTICES.txt', 'SETUP.txt')
}

$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $PSScriptRoot 'out'
if ($NoPublish) { $out = Join-Path $out 'preview' }
$version = [regex]::Match((Get-Content (Join-Path $root $App.VersionFile) -Raw), $App.VersionPattern).Groups[1].Value
if (-not $version) { throw "No version found in $($App.VersionFile) with $($App.VersionPattern)." }
$tag = "v$version"
"Release $($App.Name) $tag"

"[1/4] Building..."
Push-Location $root
try {
    & cmd /c $App.Build
    if ($LASTEXITCODE -ne 0) { throw "The build failed (exit code $LASTEXITCODE)." }
} finally { Pop-Location }

$stage = Join-Path $out ("stage-" + [guid]::NewGuid().ToString('N') + "\$($App.Short)")
New-Item -ItemType Directory -Force $stage | Out-Null
foreach ($f in $App.Files) { Copy-Item -Path (Join-Path $root $f) -Destination $stage -Recurse -Force }
if (-not (Test-Path (Join-Path $stage "$($App.Short).exe"))) { throw "The build has no $($App.Short).exe among the Files to ship." }
Set-PublisherSignature (Join-Path $stage "$($App.Short).exe")

"[2/4] Portable: $($App.Short)-Portable.zip..."
Compress-Archive -Path $stage -DestinationPath (Join-Path $out "$($App.Short)-Portable.zip") -Force

"[3/4] Installer: $($App.Short)-Setup.exe..."
$iscc = @('C:\Program Files (x86)\Inno Setup 6\ISCC.exe', 'C:\Program Files\Inno Setup 6\ISCC.exe') | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found. Install it from https://jrsoftware.org/isinfo.php; the portable zip is made.' }
& $iscc /Q "/O$out" "/DMyAppVersion=$version" "/DStageDir=$stage" (Join-Path $PSScriptRoot 'installer.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed (exit code $LASTEXITCODE)." }
$installer = Join-Path $out "$($App.Short)-Setup.exe"
$portable = Join-Path $out "$($App.Short)-Portable.zip"
Set-PublisherSignature $installer
"Ready in $out"
Get-ChildItem $out | ForEach-Object { "  {0}  ({1:N0} KB)" -f $_.Name, ($_.Length / 1KB) }

"[4/4] Publishing..."
if ($NoPublish) { 'Local build only. No release signatures created.'; return }
$changelog = Get-Content (Join-Path $root 'CHANGELOG.md') -Raw -Encoding UTF8
$m = [regex]::Match($changelog, "(?ms)^## v?$([regex]::Escape($version))(?=[ \t\r\n])[^\r\n]*\r?\n(.*?)(?=^## |\z)")
if (-not $m.Success) { throw "CHANGELOG.md has no '## v$version' section for the release notes." }
$notes = Join-Path $out 'notes.md'
Set-Content -Path $notes -Value $m.Groups[1].Value.Trim() -Encoding UTF8
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { 'The GitHub CLI (gh) is not installed: upload the two files to a new release yourself.'; return }
# "release not found" on stderr is the expected answer: in PowerShell 5.1 with 'Stop' it would throw.
$ErrorActionPreference = 'Continue'
& gh release view $tag --repo $App.Repo *> $null
$ErrorActionPreference = 'Stop'
if ($LASTEXITCODE -eq 0) { throw "Release $tag already exists. Raise the version in $($App.VersionFile) (and add its CHANGELOG.md section) first." }
# The release's tag goes on the commit GitHub has: it must be this one.
$head = (& git -C $root rev-parse HEAD).Trim()
& git -C $root fetch --quiet origin
$branch = (& git -C $root rev-parse --abbrev-ref HEAD).Trim()
$remote = (& git -C $root rev-parse "origin/$branch" 2>$null)
if ($head -ne "$remote".Trim()) { throw "This commit ($($head.Substring(0, 7))) is not on GitHub yet: push it first (git push)." }
if (-not $Publish) {
    $answer = Read-Host "Publish $tag to GitHub ($($App.Repo)) now? (y/n)"
    if ($answer -notmatch '^(y|yes)$') { 'Not published.'; return }
}
if (git -C $root status --porcelain) { throw 'Commit changes before signing a release.' }
Write-UpdateSignature $installer $tag
Write-UpdateSignature $portable $tag
& gh release create $tag (Join-Path $out "$($App.Short)-Setup.exe#Windows x64 installer (recommended)") `
    (Join-Path $out "$($App.Short)-Portable.zip#Windows x64 portable ZIP") `
    "$installer.sig" "$portable.sig" `
    (Join-Path $root 'SETUP.txt#Windows and Linux - setup guide') `
    --repo $App.Repo --target $head --title "$tag" --notes-file $notes
if ($LASTEXITCODE -ne 0) { throw 'gh release create failed.' }
"Published $tag. Running copies find it within a day, or at once with Check for updates."
