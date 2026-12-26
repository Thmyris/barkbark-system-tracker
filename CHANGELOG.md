# Changelog

What changed in each release. Newest first. "Unreleased" is everything
since the last release; it becomes the next version's notes (which the
app's update box shows as "What's new").

## Unreleased (since v0.27)

## v0.27 (2026-12-27)

- **Ghost view and drop-below reordering on Overview:** Dragging a card now carries a semi-transparent preview under the cursor with a soft shadow, dims the original slot with a dashed outline, and shows an insertion line so you can drop cards above or below any card (including into another column or below the last card), instead of only swapping two cards. Existing saved layouts still load.

## v0.26 (2026-12-25)

- **Machine buttons stay visible in crowded headers.** When the window is narrow, zoomed in, or showing a debug build, the header now hides secondary text (build version, debug label, tracking time, admin status, and if needed uptime/title) before squeezing the other PCs out of sight.
- **Fixed inflated video memory readings by app.** Overview and Apps now cross-check Windows GPU counters before adding up each app's processes.

## v0.25 (2026-12-23)

- **Verified updates:** The installed tracker checks a signed installer before updating.
  Setup also verifies the optional PawnIO driver download.

- **Overview alignment:** Graphs and app rows stay inside their cards and line up with hover targets.

- **Rearrange Overview:** Drag one card's header onto another to swap their positions.
  Each "by app" breakdown follows its main card. The tracker remembers your layout.
  Choose Options > Reset overview layout to restore the original order.

## v0.24 (2026-12-23)

- **Clearer downloads:** Windows x64 installer and portable ZIP labels, plus a bundled setup guide for Windows sharing and Linux monitoring.
- **Remote Linux services (alive / dead):** Linux machines (such as Raspberry Pis) now list their
  systemd services (both custom user/system services and running system daemons) as alive or dead
  on dedicated Services cards, refreshing automatically every 5 seconds as services start, stop, or
  get added.
- **Sustained disk transfers stay "steady stream":** fixed a bug where a stall during the 10-second
  volume/adapter refresh or a single high-throughput cache spike made continuous file copies show as
  "short bursts · 1× 0.1 s". Volume and adapter refreshes now run off the 100 ms sampler loop,
  delayed samples are spread across elapsed ticks, and burst detection uses a byte-weighted median
  threshold instead of the raw peak.
- **Minimize to tray & live stat tray icons:** minimizing hides the tracker to the system tray
  (toggleable in Options or the tray menu). Right-click the tray icon to see live stats, manage
  network alerts, and turn on individual tray icons for CPU/GPU temperatures (°C), CPU/GPU/RAM/VRAM
  usage graphs or numbers, network traffic graphs/rates, and a network alert badge.
- **Internet health watchdog** (Options menu): checks YouTube, X and Netflix video CDNs every 15 minutes
  while you're away, compares them against Cloudflare and Google to tell site throttling apart
  from international transit slowdowns, and pops up an error box if one is throttled, blocked or
  dropping connections.
- **Containers apart from devices:** Tailscale-tagged machines (like Docker containers) sit in
  their own "containers" group in the header, and their cards say which PC they run on.
- **The header never hides the machine you picked:** buttons that don't fit go behind "+N",
  which you can click for the rest.

- **More on Raspberry Pis and other Linux machines:** the board's name, the CPU clock, and on a
  Pi its power state (under-voltage or throttling, now or earlier) and its VideoCore GPU's clock
  and memory.

## v0.23 (2026-12-14)

- **Point at a graph to see its details:** the value at that moment and how long ago; on the
  disk and network strips, what was read and written in that 100 ms; on the per-core bars,
  each core's load.

- **Your other computers on Tailscale, as buttons in the header.** Linux machines are read over
  SSH with your own keys, nothing installed on them: CPU, cores, temperature, memory, disks
  with burst/batch patterns, free space, network, NVIDIA GPU. A machine it can't read says why.
- **Share over Tailscale (Options):** your other PCs running the tracker show their whole
  Overview here. Only your own devices can see it.

- **Shows which apps make the bursts:** under each disk and network pattern, the apps that
  were busy in its busy seconds, with their share.
- **Overview fits your window:** it zooms to fill the window without scrolling, header and
  tabs included, and uses more columns on wide screens so the text gets bigger. Ctrl + mouse
  wheel or Ctrl +/- to zoom yourself, Ctrl+0 to fit again.
- **One font and more colour:** Inconsolata (or Consolas) everywhere, and a colour for each
  part: CPU, GPU, memory, disks, network, reads and writes, burst kinds.

## v0.22 (2026-12-13)

- **Set an app's bandwidth alert from the Overview:** click an app in any "by app" card. The network card shows each app's own limit next to its name.
- **Startup page:** lists the programs Windows starts when you sign in (Run keys and Startup folders), with publisher and on/off. Right-click one to turn it off or on (the same switch as Task Manager's Startup tab) or open its file location.
- **New overview look:** dense and nearly monochrome, in a monospace font, with one column each for system, graphics, storage and network, so everything fits on one screen.
- **Disk tracking:** each disk with its model, type and drive letters, read/write speed, operations per second, size per operation, response time, busy % and queue, plus a 60-second activity strip.
- **Burst or batch:** for each disk and network adapter, whether the last minute was idle, short bursts, big batches or a steady stream, with how many, how long, how big and how often.
- **Network per adapter:** speed, packets and packet size, totals and activity for each adapter. VPN and VM adapters are left out of the total so traffic isn't counted twice.
- **CPU and I/O per app:** new "CPU by app" and "I/O by app" cards, and CPU, I/O read and I/O write columns on the Apps page.
- **More CPU and memory detail:** load per core, process, thread and handle counts, committed memory, cache and kernel pools.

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
