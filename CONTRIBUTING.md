# Contributing to BarkBark System Tracker

Thanks for your interest in contributing.

## Requirements

- 64-bit Windows 10 or newer with .NET Framework 4.8 (ships with Windows — no .NET SDK needed)
- Python 3 (standard library only) for the first build to fetch NuGet libraries into `lib/`
- Inno Setup 6 (only needed if you build local installer previews)

## Build

From the repository root:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1
bin\BBSystemTracker.exe
```

Useful build switches:

- `build.ps1 -Tests` — also compiles `bin\TrackerTests.exe` and the hardware probe utilities.
- `build.ps1 -Debug` — builds `debug\BBSystemTrackerDebug.exe` with an isolated data folder (`%LOCALAPPDATA%\BBSystemTrackerDebug`) so you can run it beside an installed copy.

## Tests

Run the full hidden local test suite (windows stay off-screen/transparent and never take focus):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tests\run_tests.ps1
```

Run only the hardware-independent offline suite (same checks as GitHub Actions CI):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tests\run_tests.ps1 -Offline
```

Results are written to `tests\out\results.txt` (or `tests\out\offline\results.txt`).

## Coding conventions

- **C# 5 syntax only:** the app compiles directly with Windows' built-in `.NET Framework 4.x` `csc.exe` (C# 5). Avoid C# 6+ syntax such as `$"..."` string interpolation, `?.` null-conditional operators, expression-bodied members, or `nameof(...)`.
- **No machine-specific paths or secrets:** never hardcode local paths, private IPs, hostnames, credentials, or signing keys in tracked files.
- **Changelog:** add user-visible changes under `## Unreleased` in `CHANGELOG.md` in the same commit or pull request.

## Releases and signing

Release builds and detached update signatures are created locally by the maintainer (see [release/README.md](release/README.md)). Pull requests run offline CI checks only and never receive signing keys or release permissions.
