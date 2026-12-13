# Changelog

What changed in each release. Newest first. "Unreleased" is everything
since the last release; it becomes the next version's notes (which the
app's update box shows as "What's new").

## Unreleased (since v0.21)

- **Set an app's bandwidth alert from the Overview:** click an app in any "by app" card. The network card shows each app's own limit next to its name.
- **Startup page:** lists the programs Windows starts when you sign in (Run keys and Startup folders), with publisher and on/off. Right-click one to turn it off or on (the same switch as Task Manager's Startup tab) or open its file location.

## v0.21 (2026-12-12)

- **Video memory by app:** a card under the graphics card, and a column on the Apps page.
- **"By app" cards sit right under their counterparts** (network, memory, video memory) and show the top 3, ranked by the last 3 minutes with the most recent counting most.

## v0.2 (2026-12-12)

- **Apps page:** which apps use the network (download, upload, totals) and the most memory, sortable by any column, with the top five of each on the overview. Network per app needs administrator.
- **Bandwidth alerts** (Options menu): an error box pops up when any app downloads or uploads more than your limit for a few seconds. Right-click an app on the Apps page to give it its own limit, or never alert for it.
- **CPU fan speed** on the overview (and the pump, if there is one), read from the board's fan chip.

## v0.1 (2026-12-12)

- **Live overview of the PC:** CPU, each graphics card, memory, network and disks, with a two-minute graph, temperatures, clocks, power, fans and video memory.
- **Every sensor in one list** (Sensors page), with its lowest and highest value since the start.
- **Peripherals:** USB devices with the port they're plugged into, Bluetooth devices (connected or only paired), monitors by their model name, and since when each one is there.
- **Battery levels** of Bluetooth devices that report them, on the overview and the Devices page.
- **A log** of what was plugged in, unplugged, connected or disconnected, and batteries going low.
- **PC uptime** in the header.
- **Runs as administrator,** so CPU temperatures, fans and disks can be read.
- **Updates itself** from GitHub releases (Help > Check for updates).
- **Logitech mice and keyboards show their battery**, also behind a Lightspeed, Unifying or Bolt receiver ("Wireless receivers" group in Devices).
- **Start with Windows** (Options menu): starts minimized when you sign in, as administrator, with no UAC prompt.
- **The installer offers to install the PawnIO driver** when it's missing (needed for CPU temperatures, fans and disks).
