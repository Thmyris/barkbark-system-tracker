<img src="docs/logo.png" width="96" align="right">

# BarkBark System Tracker

Part of the BarkBark suite. Monitor Windows hardware, see which apps are using resources,
and check other machines over Tailscale.

![Overview with CPU, GPU, memory and network graphs and their per-app breakdowns](docs/overview.png)

*Overview with sample readings. On the current branch, drag a header to swap cards.
Each per-app breakdown moves with its card. This feature is newer than v0.24.*

## Which download do I need?

| Goal | Download or setup |
|---|---|
| View this PC or monitor other machines | [Windows x64 installer](https://github.com/Thmyris/barkbark-system-tracker/releases/latest/download/BBSystemTracker-Setup.exe) (recommended). Accept the PawnIO option for additional sensors. |
| Run the same Windows app without installing it | [Windows x64 portable ZIP](https://github.com/Thmyris/barkbark-system-tracker/releases/latest/download/BBSystemTracker-Portable.zip). Extract the entire folder and run `BBSystemTracker.exe`. |
| Share a Windows PC in the background | Use either Windows download. Enable **Options > Share over Tailscale** on that PC. There is no standalone Windows service. |
| Monitor Linux or Raspberry Pi OS | No BarkBark download. The Windows app reads the machine over SSH. There is no Linux desktop app or daemon. |

Both Windows packages require administrator rights at runtime. Local monitoring works without Tailscale.
See the [setup guide](SETUP.txt) for connection checks and how to run in the tray.

## Network alerts

| Bandwidth alerts | Internet health watchdog |
| --- | --- |
| ![Set download and upload thresholds and per-app rules](docs/bandwidth-alerts.png) | ![Configure idle checks for YouTube, X and Netflix](docs/internet-watchdog.png) |
| Flag apps that exceed a rate for a set duration. | Check video download speeds while the PC is idle. |

## How remote monitoring works

Each Windows viewer discovers peers through its local Tailscale client and polls them directly.
No central BarkBark server collects readings. Each viewer makes its own connections, including
to online peers you have not selected yet.

- **Windows** shares only its Overview, by request, on its Tailscale IP (TCP 47561).
  Sharing starts off. The sender checks the requesting device's Tailscale user ID against
  its own. Being on the same tailnet alone is insufficient. Enable sharing on both PCs
  only if each should see the other. Exiting the sender stops sharing.
- **Linux** uses the viewer's SSH access instead. The viewer runs a temporary shell loop
  over SSH to read hardware counters about once a second and systemd states about every
  five seconds. Service state alone cannot tell you if an application is responding correctly.
  The Internet health watchdog runs on Windows.

## Features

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

Needs 64-bit Windows 10 or newer with .NET Framework 4.8 and Python 3 for the first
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
and publishes them as a GitHub release after confirmation.

The build uses the checked-in icon. Regenerating it requires Pillow and the separate
BarkBark suite assets directory specified by `BARKBARK_ASSETS`.

## Licensing

The tracker has no open-source license for its original code yet. See
[third-party notices](THIRD-PARTY-NOTICES.txt) for the System Informer adaptations
and the bundled libraries, including their licenses and source locations.
