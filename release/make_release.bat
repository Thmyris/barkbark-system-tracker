@echo off
REM ===================================================================
REM Makes a release of BarkBark System Tracker (double-click it):
REM   release\out\BBSystemTracker-Portable.zip
REM   release\out\BBSystemTracker-Setup.exe
REM then asks whether to publish them as GitHub release v<version>, which
REM running copies find and install with their updater. See
REM make_release.ps1 for the steps. Arguments go through:
REM   make_release.bat -NoPublish    build only
REM   make_release.bat -Publish      publish without asking
REM Before a new release: raise the version (with its CHANGELOG.md
REM section, as the global Changelogs rule says), commit and push.
REM ===================================================================
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0make_release.ps1" %*
if errorlevel 1 (
    echo.
    echo Release failed -- scroll up to see which step errored.
)
endlocal
pause
