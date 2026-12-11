<img src="docs/logo.png" width="96" align="right">

# BarkBark System Tracker

Part of the BarkBark suite (`C:\work\barkbark suite assets`): its app standard (`apps\README.md`)
and hidden-test rules (`apps\testing\README.md`) apply here.

A Windows app that shows what the PC is doing, in one window:

- **Overview:** CPU load, temperature, clock and power; every graphics card's load, temperatures
  (core, hot spot, memory), clock, power, fan and video memory; memory; network; disks; the
  batteries of peripherals. Each with a two-minute graph.
- **Sensors:** every sensor the hardware has, with its lowest and highest value since the start.
- **Devices:** USB devices and the port they're on, Bluetooth devices (connected or only paired)
  with their battery, monitors, and since when each one is there.
- **Log:** plugged in, unplugged, connected, disconnected, battery low.

It runs as administrator (UAC asks at each start): CPU temperatures, fans, voltages and disks
are read through a kernel driver, which needs it.

## How it reads the hardware

| What | From |
|---|---|
| CPU, GPU, memory, disks, motherboard, network | [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) 0.9.6 (MPL 2.0), the open-source library behind LibreHardwareMonitor. NVIDIA through NVAPI, AMD through ADL, CPU and chipset through the **PawnIO** driver (must be installed: <https://github.com/namazso/PawnIO>) |
| USB, Bluetooth, monitors | Windows' Plug and Play tree (SetupAPI): `LocationInfo` for the port, `LastArrivalDate` for since when, `DN_DEVICE_DISCONNECTED` for Bluetooth connection state, the EDID for monitor names |
| Peripheral batteries | `DEVPKEY_Bluetooth_Battery`, which Windows fills for Bluetooth devices that report a battery |
| Uptime | `GetTickCount64` |

MSI Afterburner is closed source, so nothing comes from it; LibreHardwareMonitorLib reads the
same sensors the same way.

## Build and run

Needs only Windows 10 (the .NET Framework compiler ships with it) and Python 3 for the first
build, which fetches the libraries from nuget.org into `lib\`.

```
powershell -ExecutionPolicy Bypass -File build.ps1
bin\BBSystemTracker.exe
```

Settings and the error log: `%LOCALAPPDATA%\BBSystemTracker`.

## Tests

```
powershell -ExecutionPolicy Bypass -File tests\run_tests.ps1
```

Builds with `-Tests` and runs `bin\TrackerTests.exe` hidden (transparent, never focused); results in
`tests\out\results.txt`, pictures of each page in `tests\out\*.png`. The tests run without admin
rights, so CPU temperatures, fans and disks are only checked when run elevated.
Probes: `bin\SensorProbe.exe` lists every sensor; `bin\DumpKeys.exe <id part>` lists a device's
Plug and Play properties.

## Releases

`release\make_release.bat` builds `BBSystemTracker-Setup.exe` and `BBSystemTracker-Portable.zip`
and publishes them as a GitHub release (see the suite's `apps\README.md`). A portable copy can't
swap its own files yet (the exe and its libraries), so its update offer opens the release page.
