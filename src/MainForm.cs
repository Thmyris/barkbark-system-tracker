// The window: a header (uptime, admin state, Help), six pages (Overview, Sensors, Devices, Apps, Startup, Log).
// Sensors arrive once a second from the Sensors thread; the device list is scanned every few
// seconds and at once when Windows says a device came or went.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using BarkBark;

namespace BarkBarkTracker
{
    public sealed class MainForm : Form
    {
        // ---- for the tests ----
        internal static bool TestMode = false;                    // no update check, no device timer
        internal static bool StartMinimized;                      // /minimized: started by Start with Windows
        internal static bool ShowQuietly;                         // /behind: a debug restart while you were in another window
        internal static IntPtr ShowBehind;                        // ...and the window it was under

        protected override bool ShowWithoutActivation { get { return ShowQuietly; } }
        internal static Func<List<Device>> ScanDevices = Devices.Scan;

        readonly DateTime started = DateTime.Now;
        internal static Func<bool> IsAdmin = Native.IsAdmin;   // tests pretend
        readonly bool admin = IsAdmin();
        readonly bool pawnIo = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "PawnIOLib.dll"));

        Sensors sensors;
        Snapshot last;
        List<Device> devices = new List<Device>();
        bool devicesScanned, scanBusy, scanAgain;
        readonly Dictionary<string, DateTime> connectedAt = new Dictionary<string, DateTime>();

        // histories for the graphs, by card key
        readonly History cpuLoad = new History(), ramUsed = new History(), netDown = new History(), netUp = new History();
        readonly Dictionary<string, History> gpuLoad = new Dictionary<string, History>();

        internal readonly Header header;
        readonly TabBar tabs;
        internal int HeaderHeightForTests { get { return header.Height + tabs.Height; } }
        readonly Panel overviewPage;
        internal Panel overviewPageForTests { get { return overviewPage; } }
        internal readonly Dashboard Dash;
        internal readonly DataGridView SensorGrid, DeviceGrid, AppGrid, StartupGrid, LogGrid;
        readonly Control[] pages;
        readonly Timer deviceTimer = new Timer(), logiTimer = new Timer(), devChangeTimer = new Timer(), clockTimer = new Timer(), updateTimer = new Timer(), watchdogTimer = new Timer();
        readonly ContextMenuStrip helpMenu = new ContextMenuStrip(), optionsMenu = new ContextMenuStrip();
        ToolStripMenuItem updateItem;
        internal ToolStripMenuItem MinimizeToTrayItem;
        internal TrayManager Tray;
        internal bool InTray;
        FormWindowState lastNormalState = FormWindowState.Normal;
        bool startHiddenInTray;

        public MainForm()
        {
            using (Graphics g = CreateGraphics()) Theme.Scale = g.DpiX / 96f;
            Text = App.Title;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            Font = Theme.Ui(9.5f);
            AutoScaleMode = AutoScaleMode.None;
            MinimumSize = new Size(Theme.Px(760), Theme.Px(520));
            StartPosition = FormStartPosition.Manual;
            RestoreBounds_();
            lastNormalState = WindowState == FormWindowState.Maximized ? FormWindowState.Maximized : FormWindowState.Normal;
            if (StartMinimized)
            {
                if (Settings.Get("tray.minimize") != "off")
                {
                    startHiddenInTray = true;
                    InTray = true;
                    ShowInTaskbar = false;
                    if (!TestMode) Opacity = 0;
                    WindowState = FormWindowState.Minimized;
                }
                else WindowState = FormWindowState.Minimized;
            }

            header = new Header(this) { Dock = DockStyle.Top, Height = Theme.Px(64) };
            tabs = new TabBar { Dock = DockStyle.Top, Height = Theme.Px(40) };
            tabs.Items.AddRange(new[] { "Overview", "Sensors", "Devices", "Apps", "Startup", "Log" });
            // the machine buttons sit in the header, between the title and the admin state
            machineBar = new MachineBar { Height = Theme.Px(MachineBar.BaseHeight), Visible = false, Underline = false };
            header.Controls.Add(machineBar);
            header.Machines = machineBar;
            machineBar.Picked += SelectMachine;

            Dash = new Dashboard { Location = Point.Empty, OverviewOrder = Settings.Get("overview.order") ?? "" };
            Dash.OrderChanged += delegate(string order)
            {
                Settings.Set("overview.order", order);
                FitDashboard();
            };
            overviewPage = new DoubleBufferedPanel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Back };
            overviewPage.Controls.Add(Dash);
            overviewPage.Resize += delegate { FitDashboard(); };
            // after the layout pass the change may come from: inside it, the new heights would be undone
            Dash.ZoomChanged += delegate
            {
                if (IsHandleCreated) BeginInvoke((MethodInvoker)delegate { header.Zoom = Dash.Zoom; tabs.Zoom = Dash.Zoom; machineBar.Zoom = Dash.Zoom; FitMachines(); });
                else { header.Zoom = Dash.Zoom; tabs.Zoom = Dash.Zoom; machineBar.Zoom = Dash.Zoom; }
            };
            LoadZoom();
            Dash.MouseWheel += OnOverviewWheel;
            overviewPage.MouseWheel += OnOverviewWheel;

            MachinesDash = new Dashboard { Location = Point.Empty };
            machinesPage = new DoubleBufferedPanel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Back, Visible = false };
            machinesPage.Controls.Add(MachinesDash);
            machinesPage.Resize += delegate { FitMachines(); };
            MachinesDash.MouseWheel += OnOverviewWheel;
            machinesPage.MouseWheel += OnOverviewWheel;

            SensorGrid = MakeGrid(new[] { "Sensor", "Type", "Value", "Min", "Max" }, new[] { 46, 16, 14, 12, 12 });
            DeviceGrid = MakeGrid(new[] { "Device", "Type", "Plugged into / via", "Battery", "Since" }, new[] { 30, 12, 27, 12, 19 });
            LogGrid = MakeGrid(new[] { "Time", "What", "Device", "Where" }, new[] { 14, 18, 36, 32 });
            DeviceGrid.CellPainting += PaintBatteryCell;
            DeviceGrid.ShowCellToolTips = true;
            AppGrid = MakeGrid(new[] { "App", "Processes", "CPU", "Download", "Upload", "I/O read", "I/O write", "Memory", "Video memory", "Received", "Sent" },
                               new[] { 22, 8, 7, 9, 9, 9, 9, 9, 10, 9, 9 });
            foreach (DataGridViewColumn c in AppGrid.Columns) c.SortMode = DataGridViewColumnSortMode.Programmatic;   // the arrow; sorting is ours
            AppGrid.ColumnHeaderMouseClick += delegate(object o, DataGridViewCellMouseEventArgs e) { SortApps(e.ColumnIndex); };

            StartupGrid = MakeGrid(new[] { "Name", "Status", "Publisher", "Command", "Where" }, new[] { 18, 8, 16, 40, 18 });
            StartupGrid.ShowCellToolTips = true;

            pages = new Control[] { overviewPage, Wrap(SensorGrid), Wrap(DeviceGrid), Wrap(AppGrid), Wrap(StartupGrid), Wrap(LogGrid) };
            foreach (Control p in pages) { p.Visible = false; Controls.Add(p); }
            Controls.Add(machinesPage);
            Controls.Add(tabs);
            Controls.Add(header);
            tabs.Changed += ShowPage;
            string tab = Settings.Get("tab");
            int ti = tab != null ? tabs.Items.IndexOf(tab) : 0;
            tabs.Selected = ti >= 0 ? ti : 0;
            ShowPage();

            BuildMenus();
            BuildTray();
            BuildOverview();
            if (!TestMode) StartMachines();
            if (!TestMode && ShareOn) SetShare(true, false);

            if (App.IsDebug && !TestMode) StartWatchingBuilds();
            deviceTimer.Interval = 5000;
            deviceTimer.Tick += delegate { ScanDevicesAsync(); };
            devChangeTimer.Interval = 700;
            devChangeTimer.Tick += delegate { devChangeTimer.Stop(); ScanDevicesAsync(); ScanLogitechAsync(); };
            logiTimer.Interval = 60 * 1000;
            logiTimer.Tick += delegate { ScanLogitechAsync(); };
            clockTimer.Interval = 1000;
            clockTimer.Tick += delegate { header.Invalidate(); };
            clockTimer.Start();

            AddLog("Started", App.Name + " v" + App.Version + (App.IsDebug ? " debug " + App.Build : ""), admin ? "Running as administrator" : "Not running as administrator");
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (ShowQuietly && ShowBehind != IntPtr.Zero)   // back where the old copy was in the window stack
                SetWindowPos(Handle, ShowBehind, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);   // no size, no move, no activate
            if (startHiddenInTray && !TestMode)
            {
                startHiddenInTray = false;
                Hide();
            }
            sensors = new Sensors();
            sensors.Updated += delegate(Snapshot s) { Post(delegate { OnSnapshot(s); }); };
            sensors.Failed += delegate(Exception ex) { Post(delegate { AddLog("Error", "Sensors could not start", ex.Message); }); };
            sensors.Start();
            foreach (Control p in pages) DarkScrollBars(p);
            ScanDevicesAsync();
            ScanLogitechAsync();
            if (!App.IsDebug) LoadStartupState();
            StartProcessMonitor();
            StartActivity();
            if (!TestMode)
            {
                deviceTimer.Start();
                logiTimer.Start();
                updateTimer.Interval = 15 * 1000;   // the first look a little after starting, then hourly
                updateTimer.Tick += delegate { updateTimer.Interval = 60 * 60 * 1000; AutoCheckForUpdate(); };
                updateTimer.Start();
                watchdogTimer.Interval = 60 * 1000;   // checks every minute whether we're AFK & due
                watchdogTimer.Tick += delegate { RunWatchdogAsync(false); };
                watchdogTimer.Start();
            }
        }

        void Post(MethodInvoker m)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(m); } catch (InvalidOperationException) { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveBounds();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            deviceTimer.Stop();
            clockTimer.Stop();
            updateTimer.Stop();
            watchdogTimer.Stop();
            if (sensors != null) sensors.Dispose();
            if (processMonitor != null) processMonitor.Dispose();   // stops the network session
            if (activity != null) activity.Dispose();
            foreach (RemoteHost h in Remotes.Values) h.Stop();   // their ssh sessions
            foreach (TrackerClient t in Trackers.Values) t.Stop();
            if (share != null) share.Dispose();
            if (Tray != null) Tray.Dispose();
            base.OnFormClosed(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized)
            {
                if (Tray != null && Tray.MinimizeToTray && !InTray) HideToTray();
            }
            else if (Visible && !InTray)
            {
                lastNormalState = WindowState;
            }
        }

        internal void HideToTray()
        {
            InTray = true;
            if (!TestMode) ShowInTaskbar = false;
            Hide();
        }

        internal void RestoreFromTray()
        {
            InTray = false;
            if (!TestMode)
            {
                ShowInTaskbar = true;
                if (Opacity < 1) Opacity = 1;
            }
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = lastNormalState;
            if (!TestMode) Activate();
        }

        internal void ToggleFromTray()
        {
            if (InTray || !Visible || WindowState == FormWindowState.Minimized) RestoreFromTray();
            else HideToTray();
        }

        // Windows says a device arrived or left: scan soon (several messages come at once).
        protected override void WndProc(ref Message m)
        {
            const int WM_DEVICECHANGE = 0x219;
            if (m.Msg == WM_DEVICECHANGE) { devChangeTimer.Stop(); devChangeTimer.Start(); }
            if ((m.Msg == WM_SHOW_RUNNING && m.WParam == (IntPtr)WM_SHOW_RUNNING_KEY) || (showRunningMsg != 0 && m.Msg == showRunningMsg))
            {
                RestoreFromTray();   // the user started a second copy: bring this one up instead
            }
            base.WndProc(ref m);
        }

        // ---- the debug copy: restart into each new build ----
        // build.ps1 -Debug runs after every commit and replaces the exe (the running one is renamed
        // aside). When the new exe is in place and the build has finished, this copy starts it and
        // closes. The new one opens where this one was: minimized if it was, and behind the window
        // you are using unless this was it.

        public const string BuildMutex = "BBSystemTrackerDebugBuild";   // held by build.ps1 -Debug while it builds
        readonly Timer buildTimer = new Timer();
        DateTime builtStamp;
        bool restartFailed;

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

        static string DebugExe { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, App.Short + ".exe"); } }

        void StartWatchingBuilds()
        {
            builtStamp = File.GetLastWriteTimeUtc(DebugExe);
            buildTimer.Interval = 2000;
            buildTimer.Tick += delegate
            {
                bool building;
                System.Threading.Mutex m;
                building = System.Threading.Mutex.TryOpenExisting(BuildMutex, out m);
                if (m != null) m.Dispose();
                if (!restartFailed && NewBuildReady(DebugExe, builtStamp, DateTime.UtcNow, building)) RestartIntoNewBuild();
            };
            buildTimer.Start();
        }

        // A newer exe than the one running, not written in the last 2 s, and no build still going.
        internal static bool NewBuildReady(string exe, DateTime runningStamp, DateTime nowUtc, bool building)
        {
            if (building || !File.Exists(exe)) return false;
            DateTime t = File.GetLastWriteTimeUtc(exe);
            return t > runningStamp && nowUtc - t > TimeSpan.FromSeconds(2);
        }

        void RestartIntoNewBuild()
        {
            buildTimer.Stop();
            bool front = GetForegroundWindow() == Handle;
            string args = "/after " + Process.GetCurrentProcess().Id + (InTray || WindowState == FormWindowState.Minimized ? " " + Startup.Argument : "");
            if (!front) args += " /behind " + GetWindow(Handle, 3 /* GW_HWNDPREV: the window above this one */).ToInt64();
            try
            {
                Process.Start(new ProcessStartInfo(DebugExe, args) { UseShellExecute = false });   // already elevated: no prompt
            }
            catch (Exception ex)
            {
                restartFailed = true;
                Log.Write(ex);
                AddLog("Debug", "New build ready", "Restart the app to load it");
                return;
            }
            Close();
        }

        // ---- a second copy shows the first ----
        const int WM_SHOW_RUNNING = 0x8000 + 0x51, WM_SHOW_RUNNING_KEY = 0x5B5B;
        static readonly int showRunningMsg = RegisterWindowMessage(App.IsDebug ? "BarkBarkSystemTracker.Debug.ShowRunning" : "BarkBarkSystemTracker.ShowRunning");
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);

        public static void ShowRunningCopy()
        {
            if (showRunningMsg != 0)
                PostMessage(new IntPtr(0xFFFF), showRunningMsg, IntPtr.Zero, IntPtr.Zero);
            int me = Process.GetCurrentProcess().Id;
            foreach (Process p in Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName))
                if (p.Id != me && p.MainWindowHandle != IntPtr.Zero)
                    PostMessage(p.MainWindowHandle, WM_SHOW_RUNNING, (IntPtr)WM_SHOW_RUNNING_KEY, IntPtr.Zero);
        }

        // ---- pages ----

        void ShowPage()
        {
            if (SelectedMachine.Length > 0) return;
            for (int i = 0; i < pages.Length; i++) pages[i].Visible = i == tabs.Selected;
            pages[tabs.Selected].BringToFront();
            Settings.Set("tab", tabs.Items[tabs.Selected]);
            if (tabs.Selected == 0) FitDashboard();
            if (tabs.Selected == 1) FillSensors();
            if (tabs.Selected == 3) FillApps();
            if (tabs.Selected == 4) FillStartup();
            DarkScrollBars(pages[tabs.Selected]);
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        // Windows 10 draws scroll bars dark for windows given its dark Explorer theme.
        static void DarkScrollBars(Control c)
        {
            if (c.IsHandleCreated && (c is ScrollableControl || c is ScrollBar || c is DataGridView)) SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
            foreach (Control k in c.Controls) DarkScrollBars(k);
        }

        void FitDashboard()
        {
            Dash.FitHeight = overviewPage.ClientSize.Height;
            if (ZoomFits) FitZoom(true);
            int w = overviewPage.ClientSize.Width;
            if (w > 0 && Dash.Width != w) Dash.Width = w;
            // a vertical scroll bar appearing narrows the client: fit again
            if (overviewPage.ClientSize.Width != Dash.Width && overviewPage.ClientSize.Width > 0) Dash.Width = overviewPage.ClientSize.Width;
        }

        // ---- overview zoom: fit to the window (default), or set with Ctrl + wheel, Ctrl +/-; Ctrl+0 fits again ----

        internal bool ZoomFits { get { string z = Settings.Get("zoom"); return z == null || z == "fit"; } }
        internal ToolStripMenuItem ZoomFitItem;

        // force: on a resize. Otherwise (every few seconds, as panels grow and shrink) only when it
        // no longer fits, or could be 6% larger, so the text doesn't keep changing size.
        internal void FitZoom(bool force)
        {
            int w = overviewPage.ClientSize.Width, h = overviewPage.ClientSize.Height;
            if (w <= 0 || h <= 0) return;
            if (overviewPage.VerticalScroll.Visible) w += SystemInformation.VerticalScrollBarWidth;   // it goes away once it fits
            // the header and tabs grow with the zoom as well: fit them all in the window
            h += header.Height + tabs.Height;
            float z = Dash.FitZoom(w, h, Theme.Scale * (Header.BaseHeight + TabBar.BaseHeight));
            if (force || z < Dash.Zoom - 0.001f || z > Dash.Zoom * 1.06f) Dash.Zoom = z;
        }

        internal void SetZoom(float? z)   // null: fit to the window
        {
            if (z.HasValue)
            {
                // saved first: the new height resizes the page, and a resize while "fit" is on would fit again
                float want = Math.Max(Dashboard.MinZoom, Math.Min(Dashboard.MaxZoom, z.Value));
                Settings.Set("zoom", want.ToString("0.00", CultureInfo.InvariantCulture));
                Dash.Zoom = want;
            }
            else Settings.Set("zoom", "fit");
            if (ZoomFitItem != null) ZoomFitItem.Checked = ZoomFits;
            FitDashboard();
        }

        void ZoomStep(int dir) { SetZoom(Dash.Zoom * (dir > 0 ? 1.1f : 1 / 1.1f)); }

        void LoadZoom()
        {
            float z;
            string s = Settings.Get("zoom");
            if (s != null && s != "fit" && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out z)) Dash.Zoom = z;
        }

        void OnOverviewWheel(object sender, MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) == 0) return;
            ZoomStep(e.Delta > 0 ? 1 : -1);
            HandledMouseEventArgs h = e as HandledMouseEventArgs;
            if (h != null) h.Handled = true;   // not a scroll
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if ((tabs.Selected == 0 || SelectedMachine.Length > 0) && (keyData & Keys.Control) != 0)
            {
                Keys k = keyData & Keys.KeyCode;
                if (k == Keys.Oemplus || k == Keys.Add) { ZoomStep(1); return true; }
                if (k == Keys.OemMinus || k == Keys.Subtract) { ZoomStep(-1); return true; }
                if (k == Keys.D0 || k == Keys.NumPad0) { SetZoom(null); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        static Control Wrap(DataGridView grid)
        {
            Panel p = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back, Padding = new Padding(Theme.Px(14), Theme.Px(8), Theme.Px(14), Theme.Px(14)) };
            p.Controls.Add(grid);
            return p;
        }

        static DataGridView MakeGrid(string[] cols, int[] weights)
        {
            DataGridView g = new DoubleBufferedGrid
            {
                Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, RowHeadersVisible = false, BorderStyle = BorderStyle.None,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
                BackgroundColor = Theme.Back, GridColor = Theme.Line, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None, EnableHeadersVisualStyles = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ColumnHeadersHeight = Theme.Px(32), StandardTab = true
            };
            g.RowTemplate.Height = Theme.Px(22);
            g.DefaultCellStyle.BackColor = Theme.Card;
            g.DefaultCellStyle.Font = Theme.Mono(9f);
            g.DefaultCellStyle.ForeColor = Theme.Text;
            g.DefaultCellStyle.SelectionBackColor = Theme.CardHover;
            g.DefaultCellStyle.SelectionForeColor = Theme.Text;
            g.DefaultCellStyle.Padding = new Padding(Theme.Px(6), 0, Theme.Px(6), 0);
            g.ColumnHeadersDefaultCellStyle.BackColor = Theme.Bar;
            g.ColumnHeadersDefaultCellStyle.ForeColor = Theme.SubText;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Bar;
            g.ColumnHeadersDefaultCellStyle.Font = Theme.Ui(9f, FontStyle.Bold);
            g.ColumnHeadersDefaultCellStyle.Padding = new Padding(Theme.Px(6), 0, Theme.Px(6), 0);
            for (int i = 0; i < cols.Length; i++)
            {
                DataGridViewTextBoxColumn c = new DataGridViewTextBoxColumn { HeaderText = cols[i], FillWeight = weights[i], SortMode = DataGridViewColumnSortMode.NotSortable };
                g.Columns.Add(c);
            }
            return g;
        }

        // ---- overview ----
        // Four columns, one per subject: system (CPU, memory), graphics (GPUs, peripherals),
        // storage (disks), network. Each by-app card sits under what it breaks down.

        const int GroupSystem = 0, GroupGraphics = 1, GroupStorage = 2, GroupNetwork = 3;
        Card cpuCard, ramCard, netCard, diskCard, batteryCard;
        readonly List<Card> gpuCards = new List<Card>();
        static readonly Color T = Theme.Text, S = Theme.SubText, D = Theme.Dim;

        void BuildOverview()
        {
            cpuCard = new Card { Key = "cpu", Title = "CPU", Graph = cpuLoad, Big = "–", BigNote = "load", Group = GroupSystem, Accent = Theme.Cpu };
            cpuAppsCard = new Card { Key = "cpuapps", Title = "CPU by app", Subtitle = "top 3 · 3 min", Empty = "Starting...", Group = GroupSystem, Accent = Theme.Cpu };
            ramCard = new Card { Key = "ram", Title = "Memory", Graph = ramUsed, Big = "–", BigNote = "used", Group = GroupSystem, Accent = Theme.Ram };
            memAppsCard = new Card { Key = "memapps", Title = "Memory by app", Subtitle = "top 3 · 3 min", Empty = "Starting...", Group = GroupSystem, Accent = Theme.Ram };
            vramAppsCard = new Card { Key = "vramapps", Title = "Video memory by app", Subtitle = "top 3 · 3 min", Empty = "Starting...", Group = GroupGraphics, Accent = Theme.Gpu };
            batteryCard = new Card { Key = "battery", Title = "Peripherals", Subtitle = "battery", Empty = "Looking for devices...", Group = GroupGraphics, Accent = Theme.Peripheral };
            diskCard = new Card { Key = "disk", Title = "Disks", Subtitle = "60 s at 100 ms", Empty = "Reading disks...", Big = "–", BigNote = "r+w", Group = GroupStorage, Accent = Theme.Disk };
            ioAppsCard = new Card { Key = "ioapps", Title = "I/O by app", Subtitle = "top 3 · files, disks, cache", Empty = "Starting...", Group = GroupStorage, Accent = Theme.Disk };
            netCard = new Card { Key = "net", Title = "Network", Subtitle = "real adapters", Graph = netDown, Graph2 = netUp, GraphScale = 0, Big = "–", BigNote = "↓", Empty = "Reading adapters...", Group = GroupNetwork, Accent = Theme.Net, GraphColor = Theme.Read, GraphLabel = "↓", Graph2Label = "↑" };
            netAppsCard = new Card { Key = "netapps", Title = "Network by app", Subtitle = "top 3 · click: alerts", Empty = "Starting...", Group = GroupNetwork, Accent = Theme.Net };
            LayoutCards();
        }

        void LayoutCards()
        {
            List<Card> list = new List<Card> { cpuCard, cpuAppsCard, ramCard, memAppsCard };
            if (gpuCards.Count > 0) list.Add(gpuCards[0]);      // the main graphics card, then its by-app card
            list.Add(vramAppsCard);
            for (int i = 1; i < gpuCards.Count; i++) list.Add(gpuCards[i]);
            list.Add(batteryCard);
            list.Add(diskCard);
            list.Add(ioAppsCard);
            list.Add(netCard);
            list.Add(netAppsCard);
            Dash.SetCards(list);
            FitDashboard();
        }

        internal Snapshot LastSnapshot { get { return last; } }

        static string NeedsWhy(bool admin, bool pawnIo) { return !admin ? "needs admin" : !pawnIo ? "needs PawnIO" : "–"; }

        internal void OnSnapshot(Snapshot s)
        {
            last = s;
            if (processMonitor != null) processMonitor.StartVideoMemory();   // after the first reading: see there
            bool relayout = false;
            PerfInfo pi = s.Perf;

            // CPU
            cpuLoad.Add(s.CpuLoad);
            cpuCard.Subtitle = s.CpuName;
            cpuCard.Big = s.CpuLoad.HasValue ? s.CpuLoad.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%" : "–";
            cpuCard.BigColor = Theme.LoadColor(s.CpuLoad, Theme.Text);
            cpuCard.Facts.Clear();
            cpuCard.Facts.Add(new Fact("temp", s.CpuTemp.HasValue ? Fmt.Temp(s.CpuTemp) : NeedsWhy(admin, pawnIo), Theme.TempColor(s.CpuTemp)));
            cpuCard.Facts.Add(new Fact("clock", Fmt.Mhz(s.CpuClock), T));
            cpuCard.Facts.Add(new Fact("power", Fmt.Watts(s.CpuPower), T));
            cpuCard.Facts.Add(new Fact("fan", s.CpuFan.HasValue ? Fmt.Rpm(s.CpuFan) + (s.CpuFanPercent.HasValue ? " " + Fmt.Pct(s.CpuFanPercent) : "") : NeedsWhy(admin, pawnIo), T));
            if (s.CpuPump.HasValue) cpuCard.Facts.Add(new Fact("pump", Fmt.Rpm(s.CpuPump), T));
            if (pi != null)
            {
                cpuCard.Facts.Add(new Fact("processes", pi.Processes.ToString(CultureInfo.InvariantCulture), T));
                cpuCard.Facts.Add(new Fact("threads", pi.Threads.ToString(CultureInfo.InvariantCulture), T));
                cpuCard.Facts.Add(new Fact("handles", pi.Handles.ToString("N0", CultureInfo.InvariantCulture), T));
            }
            cpuCard.Lines.Clear();
            if (s.CoreLoads.Length > 0)
            {
                int busiest = 0;
                float sum = 0;
                for (int i = 0; i < s.CoreLoads.Length; i++) { sum += s.CoreLoads[i]; if (s.CoreLoads[i] > s.CoreLoads[busiest]) busiest = i; }
                cpuCard.Lines.Add(Line.Text(new Span("per core ", S), new Span(s.CoreLoads.Length.ToString(), T), new Span(" · busiest ", S),
                                            new Span("#" + (busiest + 1) + " " + s.CoreLoads[busiest].ToString("0") + "%", T, true),
                                            new Span(" · idle <5%: ", S), new Span(Array.FindAll(s.CoreLoads, delegate(float v) { return v < 5; }).Length.ToString(), T)));
                cpuCard.Lines.Add(Line.Of(s.CoreLoads));
            }

            // GPUs: one card each
            if (gpuCards.Count != s.Gpus.Count) { gpuCards.Clear(); relayout = true; }
            for (int i = 0; i < s.Gpus.Count; i++)
            {
                GpuFigures gf = s.Gpus[i];
                if (gpuCards.Count <= i)
                {
                    History h;
                    if (!gpuLoad.TryGetValue(gf.Name, out h)) gpuLoad[gf.Name] = h = new History();
                    gpuCards.Add(new Card { Key = "gpu" + i, Title = "GPU", Graph = h, BigNote = "load", Group = GroupGraphics, Accent = Theme.Gpu });
                }
                Card c = gpuCards[i];
                c.Title = s.Gpus.Count > 1 ? (gf.Discrete ? "GPU" : "iGPU") : "GPU";
                c.Subtitle = gf.Name;
                c.Graph.Add(gf.Load);
                c.Big = gf.Load.HasValue ? gf.Load.Value.ToString("0", CultureInfo.InvariantCulture) + "%" : "–";
                c.BigColor = Theme.LoadColor(gf.Load, Theme.Text);
                c.Facts.Clear();
                c.Facts.Add(new Fact("temp", Fmt.Temp(gf.Temp), Theme.TempColor(gf.Temp)));
                if (gf.HotSpot.HasValue) c.Facts.Add(new Fact("hot spot", Fmt.Temp(gf.HotSpot), Theme.TempColor(gf.HotSpot - 10)));
                if (gf.MemTemp.HasValue) c.Facts.Add(new Fact("mem temp", Fmt.Temp(gf.MemTemp), Theme.TempColor(gf.MemTemp - 10)));
                c.Facts.Add(new Fact("clock", Fmt.Mhz(gf.Clock), T));
                c.Facts.Add(new Fact("power", Fmt.Watts(gf.Power), T));
                if (gf.Fan.HasValue) c.Facts.Add(new Fact("fan", Fmt.Rpm(gf.Fan) + (gf.FanPercent.HasValue ? " " + Fmt.Pct(gf.FanPercent) : ""), T));
                c.Meters.Clear();
                if (gf.VramUsedMb.HasValue && gf.VramTotalMb.HasValue && gf.VramTotalMb.Value > 0)
                    c.Meters.Add(new Meter("video memory", gf.VramUsedMb.Value / gf.VramTotalMb.Value,
                                           Fmt.Mb(gf.VramUsedMb) + " / " + Fmt.Mb(gf.VramTotalMb) + "  " + (gf.VramUsedMb.Value / gf.VramTotalMb.Value * 100).ToString("0") + "%", Theme.Gpu));
            }

            // Memory
            float? ramPct = s.RamUsedGb.HasValue && s.RamTotalGb.HasValue && s.RamTotalGb.Value > 0 ? s.RamUsedGb / s.RamTotalGb * 100 : null;
            ramUsed.Add(ramPct);
            ramCard.Big = ramPct.HasValue ? ramPct.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%" : "–";
            ramCard.BigColor = Theme.LoadColor(ramPct, Theme.Text);
            ramCard.Subtitle = s.RamTotalGb.HasValue ? s.RamTotalGb.Value.ToString("0.0", CultureInfo.InvariantCulture) + " GB usable" : "";
            ramCard.Facts.Clear();
            ramCard.Facts.Add(new Fact("in use", Fmt.Gb(s.RamUsedGb), T));
            ramCard.Facts.Add(new Fact("available", Fmt.Gb(s.RamTotalGb - s.RamUsedGb), T));
            if (pi != null)
            {
                ramCard.Facts.Add(new Fact("cached", Fmt.Bytes(pi.CacheBytes), T));
                ramCard.Facts.Add(new Fact("commit", (pi.CommitBytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + "/" + Fmt.Bytes(pi.CommitLimitBytes), pi.CommitBytes > pi.CommitLimitBytes * 0.9 ? Theme.Warn : T));
                ramCard.Facts.Add(new Fact("paged pool", Fmt.Bytes(pi.PagedBytes), T));
                ramCard.Facts.Add(new Fact("non-paged", Fmt.Bytes(pi.NonPagedBytes), T));
            }

            if (lastActivity != null) FillDisks(lastActivity);   // temperatures come from here
            if (relayout) LayoutCards(); else { Dash.Relayout(); Dash.Invalidate(); }
            header.ReadMs = sensors != null ? sensors.LastUpdateMs : 0;
            if (tabs.Selected == 1) FillSensors();
            if (Tray != null) Tray.UpdateSnapshot(s);
        }

        // ---- disks and network, from the 10-per-second sampler ----

        ActivityMonitor activity;
        ActivitySnapshot lastActivity;
        int activityTicks;
        internal ActivitySnapshot LastActivity { get { return lastActivity; } }

        void StartActivity()
        {
            activity = new ActivityMonitor();
            activity.Updated += delegate(ActivitySnapshot a) { Post(delegate { OnActivity(a); }); };
            activity.Start();
        }

        internal void OnActivity(ActivitySnapshot a)
        {
            lastActivity = a;
            FillDisks(a);
            FillNetwork(a);
            if (Tray != null) Tray.UpdateNetwork(a.DownBps, a.UpBps);
            if (ZoomFits && ++activityTicks % 5 == 0) FitZoom(false);
            Dash.Relayout();
            Dash.Invalidate();
        }

        static string Pad(string s, int n) { return s.Length >= n ? s : s.PadLeft(n); }
        static string Rate(double bps) { return Fmt.Rate((float)bps); }
        static string Size_(double b) { return b <= 0 ? "–" : Fmt.Bytes((long)b); }

        // "R  12.4 MB/s  310 io/s  40 KB/io  0.21 ms"
        static Line IoLine(string dir, double bps, double ops, double perOp, double ms, string unit, Color color)
        {
            bool idle = bps <= 0 && ops <= 0;
            return Line.Text(new Span(dir + " ", idle ? S : color, true), new Span(Pad(Rate(bps), 9), idle ? D : color, !idle),
                             new Span(Pad(ops.ToString("0", CultureInfo.InvariantCulture), 5) + " " + unit + "/s", idle ? D : T),
                             new Span(Pad(Size_(perOp), 7) + "/" + unit, idle ? D : T),
                             new Span(ms >= 0 ? Pad(ms.ToString(ms < 10 ? "0.00" : "0.0", CultureInfo.InvariantCulture), 6) + "ms" : "", idle ? D : T));
        }

        internal readonly AppTimeline Timeline = new AppTimeline();

        static Line PatternLine(string dir, Pattern p)
        {
            return Line.Text(new Span(dir + " ", S), new Span(p.Describe(), Theme.PatternColor(p.Kind)));
        }

        // The pattern, then the apps that moved the most in its busy seconds:
        // "   ← TradingView.exe 62% · claude.exe 21%"
        void AddPattern(Card c, string dir, Pattern p, DateTime end, int field)
        {
            c.Lines.Add(PatternLine(dir, p));
            if (p.Kind == "idle") return;
            bool net = field == AppTimeline.Down || field == AppTimeline.Up;
            if (net && (lastApps == null || !lastApps.NetworkAvailable)) { c.Lines.Add(Line.Text(new Span("   ← apps: needs admin", D))); return; }
            List<KeyValuePair<string, double>> who = Timeline.Who(p.Active, end, Ticks.TickMs, field, 3);
            List<Span> spans = new List<Span> { new Span("   ← ", S) };
            if (who.Count == 0) spans.Add(new Span("no app matched", D));
            for (int i = 0; i < who.Count; i++)
            {
                if (i > 0) spans.Add(new Span(" · ", D));
                string app = who[i].Key.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? who[i].Key.Substring(0, who[i].Key.Length - 4) : who[i].Key;
                spans.Add(new Span(app + " ", T, true));
                spans.Add(new Span((who[i].Value * 100).ToString("0", CultureInfo.InvariantCulture) + "%", S));
            }
            c.Lines.Add(Line.Text(spans.ToArray()));
        }

        void FillDisks(ActivitySnapshot a)
        {
            diskCard.Lines.Clear();
            double total = 0;
            foreach (DiskActivity d in a.Disks)
            {
                total += d.ReadBps + d.WriteBps;
                string kind = d.Bus + (d.Ssd.HasValue ? (d.Ssd.Value ? " SSD" : " HDD") : "") + (d.Size > 0 ? " " + Fmt.Bytes(d.Size) : "");
                float? temp = DiskTemp(d.Model);
                List<Span> head = new List<Span> { new Span("#" + d.Number + " " + (d.Letters.Length > 0 ? d.Letters : "-") + " ", d.IdleMinute ? S : T, true),
                                                   new Span(d.Model + "  ", d.IdleMinute ? S : T), new Span(kind, D) };
                if (temp.HasValue) head.Add(new Span("  " + Fmt.Temp(temp), Theme.TempColor(temp)));
                if (d.IdleMinute) { head.Add(new Span("  idle", D)); diskCard.Lines.Add(Line.Text(head.ToArray())); continue; }
                diskCard.Lines.Add(Line.Text(head.ToArray()));
                diskCard.Lines.Add(IoLine(" R", d.ReadBps, d.ReadIops, d.ReadBytesPerOp, d.ReadIops > 0 ? d.ReadMs : -1, "io", Theme.Read));
                diskCard.Lines.Add(IoLine(" W", d.WriteBps, d.WriteIops, d.WriteBytesPerOp, d.WriteIops > 0 ? d.WriteMs : -1, "io", Theme.Write));
                List<Span> busy = new List<Span> { new Span("   busy ", S), new Span(Pad(d.ActivePct.ToString("0", CultureInfo.InvariantCulture), 3) + "%", d.ActivePct >= 90 ? Theme.Warn : T, true),
                                                   new Span("  queue ", S), new Span(d.Queue.ToString(), d.Queue >= 4 ? Theme.Warn : T) };
                foreach (VolumeInfo v in d.Volumes)
                    if (v.Total > 0) busy.Add(new Span("  " + v.Letter + " " + Fmt.Bytes(v.Free) + " free", v.Free < v.Total / 20 ? Theme.Warn : S));
                diskCard.Lines.Add(Line.Text(busy.ToArray()));
                AddPattern(diskCard, " R", d.Read, a.Time, AppTimeline.IoRead);
                AddPattern(diskCard, " W", d.Write, a.Time, AppTimeline.IoWrite);
                diskCard.Lines.Add(Line.Strip(d.ReadTicks, d.WriteTicks));   // labels R / W
            }
            diskCard.Big = a.Disks.Count > 0 ? Rate(total) : "–";
            diskCard.Empty = "No disk answered.";
        }

        // LibreHardwareMonitor's disk temperature (admin), matched by model name.
        float? DiskTemp(string model)
        {
            if (last == null) return null;
            foreach (DiskFigures f in last.Disks)
                if (f.Temp.HasValue && (f.Name.IndexOf(model, StringComparison.OrdinalIgnoreCase) >= 0 || model.IndexOf(f.Name, StringComparison.OrdinalIgnoreCase) >= 0))
                    return f.Temp;
            return null;
        }

        void FillNetwork(ActivitySnapshot a)
        {
            netDown.Add((float)a.DownBps);
            netUp.Add((float)a.UpBps);
            netCard.Big = Rate(a.DownBps);
            netCard.BigNote = "↓  " + Rate(a.UpBps) + " ↑";
            netCard.Facts.Clear();
            netCard.Lines.Clear();
            long peakD = 0, peakU = 0;
            foreach (long v in a.DownTicks) peakD = Math.Max(peakD, v);
            foreach (long v in a.UpTicks) peakU = Math.Max(peakU, v);
            netCard.Facts.Add(new Fact("peak ↓ 60 s", Rate(peakD * 10.0), T));
            netCard.Facts.Add(new Fact("peak ↑ 60 s", Rate(peakU * 10.0), T));
            foreach (NetActivity n in a.Adapters)
            {
                bool quiet = n.IdleMinute;
                string speed = n.Speed >= 1000000000 ? (n.Speed / 1e9).ToString("0.#", CultureInfo.InvariantCulture) + " Gb/s" : n.Speed > 0 ? (n.Speed / 1e6).ToString("0", CultureInfo.InvariantCulture) + " Mb/s" : "";
                List<Span> head = new List<Span> { new Span(n.Name + " ", quiet ? S : T, true), new Span(n.Type + (n.Virtual ? " (virtual, not in total)" : "") + "  " + speed + "  " + n.Address, D) };
                if (quiet)
                {
                    if (n.Virtual) continue;   // a quiet VPN or VM adapter: nothing to show
                    head.Add(new Span("  idle", D));
                    netCard.Lines.Add(Line.Text(head.ToArray()));
                    continue;
                }
                netCard.Lines.Add(Line.Text(head.ToArray()));
                netCard.Lines.Add(IoLine(" ↓", n.DownBps, n.DownPps, n.DownPps > 0 ? n.DownBps / n.DownPps : 0, -1, "pk", Theme.Read));
                netCard.Lines.Add(IoLine(" ↑", n.UpBps, n.UpPps, n.UpPps > 0 ? n.UpBps / n.UpPps : 0, -1, "pk", Theme.Write));
                netCard.Lines.Add(Line.Text(new Span("   since up ", S), new Span("↓ " + Fmt.Bytes(n.TotalDown) + "  ↑ " + Fmt.Bytes(n.TotalUp), T)));
                AddPattern(netCard, " ↓", n.Down, a.Time, AppTimeline.Down);
                AddPattern(netCard, " ↑", n.Up, a.Time, AppTimeline.Up);
                Line strip = Line.Strip(n.DownTicks, n.UpTicks);
                strip.UpLabel = "↓"; strip.DownLabel = "↑";
                netCard.Lines.Add(strip);
            }
        }

        // ---- sensors page ----

        string sensorShape = "";
        readonly Dictionary<string, DataGridViewRow> sensorRows = new Dictionary<string, DataGridViewRow>();
        static readonly string[] TypeOrder = { "Temperature", "Load", "Clock", "Power", "Fan", "Control", "Voltage", "Current", "Level", "SmallData", "Data", "Throughput" };

        static int TypeRank(string t)
        {
            int i = Array.IndexOf(TypeOrder, t);
            return i >= 0 ? i : TypeOrder.Length;
        }

        static string TypeName(string t)
        {
            switch (t)
            {
                case "Load": return "Usage";
                case "Control": return "Fan speed";
                case "SmallData": case "Data": return "Memory";
                case "Throughput": return "Rate";
                default: return t;
            }
        }

        internal void FillSensors()
        {
            if (last == null) return;
            List<KeyValuePair<HardwareValues, List<SensorValue>>> groups = new List<KeyValuePair<HardwareValues, List<SensorValue>>>();
            System.Text.StringBuilder shape = new System.Text.StringBuilder();
            foreach (HardwareValues h in last.Hardware)
            {
                List<SensorValue> list = new List<SensorValue>(h.All());
                if (list.Count == 0) continue;
                list.Sort(delegate(SensorValue a, SensorValue b)
                {
                    int r = TypeRank(a.Type).CompareTo(TypeRank(b.Type));
                    return r != 0 ? r : NaturalCompare(a.Name, b.Name);
                });
                groups.Add(new KeyValuePair<HardwareValues, List<SensorValue>>(h, list));
                shape.Append(h.Id).Append('|');
                foreach (SensorValue s in list) shape.Append(s.Id).Append(',');
            }
            if (shape.ToString() != sensorShape)
            {
                sensorShape = shape.ToString();
                int first = SensorGrid.FirstDisplayedScrollingRowIndex;
                SensorGrid.Rows.Clear();
                sensorRows.Clear();
                foreach (KeyValuePair<HardwareValues, List<SensorValue>> g in groups)
                {
                    int hi = SensorGrid.Rows.Add(g.Key.Name, "", "", "", "");
                    StyleGroupRow(SensorGrid.Rows[hi], AccentOf(g.Key.Kind));
                    foreach (SensorValue s in g.Value)
                    {
                        int ri = SensorGrid.Rows.Add(s.Name, TypeName(s.Type), "", "", "");
                        sensorRows[s.Id] = SensorGrid.Rows[ri];
                    }
                }
                if (first >= 0 && first < SensorGrid.Rows.Count) SensorGrid.FirstDisplayedScrollingRowIndex = first;
            }
            foreach (KeyValuePair<HardwareValues, List<SensorValue>> g in groups)
                foreach (SensorValue s in g.Value)
                {
                    DataGridViewRow row;
                    if (!sensorRows.TryGetValue(s.Id, out row)) continue;
                    SetCell(row.Cells[2], Fmt.Sensor(s.Type, s.Value));
                    SetCell(row.Cells[3], Fmt.Sensor(s.Type, s.Min));
                    SetCell(row.Cells[4], Fmt.Sensor(s.Type, s.Max));
                    if (s.Type == "Temperature") row.Cells[2].Style.ForeColor = Theme.TempColor(s.Value);
                }
        }

        static void SetCell(DataGridViewCell c, string v)
        {
            if (!(c.Value is string) || (string)c.Value != v) c.Value = v;
        }

        static Color AccentOf(string kind)
        {
            if (kind == "Cpu") return Theme.Cpu;
            if (kind.StartsWith("Gpu")) return Theme.Gpu;
            if (kind == "Memory") return Theme.Ram;
            if (kind == "Network") return Theme.Net;
            if (kind == "Storage") return Theme.Disk;
            return Theme.Text;
        }

        static void StyleGroupRow(DataGridViewRow r, Color accent)
        {
            r.DefaultCellStyle.BackColor = Theme.Bar;
            r.DefaultCellStyle.SelectionBackColor = Theme.Bar;
            r.DefaultCellStyle.ForeColor = accent;
            r.DefaultCellStyle.SelectionForeColor = accent;
            r.DefaultCellStyle.Font = Theme.Ui(9.5f, FontStyle.Bold);
            r.Height = Theme.Px(32);
            r.Tag = "group";
        }

        // "Core #2" before "Core #10"
        static int NaturalCompare(string a, string b)
        {
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsDigit(a[i])) i++;
                    while (j < b.Length && char.IsDigit(b[j])) j++;
                    long x, y;
                    long.TryParse(a.Substring(si, Math.Min(18, i - si)), out x);
                    long.TryParse(b.Substring(sj, Math.Min(18, j - sj)), out y);
                    if (x != y) return x.CompareTo(y);
                }
                else
                {
                    int c = char.ToLowerInvariant(a[i]).CompareTo(char.ToLowerInvariant(b[j]));
                    if (c != 0) return c;
                    i++; j++;
                }
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }

        // ---- devices ----

        internal void ScanDevicesAsync()
        {
            if (scanBusy) { scanAgain = true; return; }
            scanBusy = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                List<Device> list = null;
                try { list = ScanDevices(); }
                catch (Exception ex) { Log.Write(ex); }
                Post(delegate
                {
                    scanBusy = false;
                    if (list != null) { windowsDevices = list; OnDevices(Logitech.Merge(list, logi)); }
                    if (scanAgain) { scanAgain = false; ScanDevicesAsync(); }
                });
            });
        }

        // ---- apps: network and memory per app, bandwidth alerts ----

        // tests: no real error box
        internal static Action<BandwidthAlert> ShowAlert = ShowErrorBox;
        internal static Func<AlertsDialog, IWin32Window, DialogResult> ShowAlertsDialog = delegate(AlertsDialog d, IWin32Window owner) { return d.ShowDialog(owner); };
        internal readonly BandwidthAlerts Alerts = new BandwidthAlerts();
        ProcessMonitor processMonitor;
        ProcessSnapshot lastApps;
        int appSort = -1;            // column; -1: by network, then memory
        bool appSortAsc;
        Card netAppsCard, memAppsCard, vramAppsCard, cpuAppsCard, ioAppsCard;

        internal ProcessSnapshot LastApps { get { return lastApps; } }

        void StartProcessMonitor()
        {
            processMonitor = new ProcessMonitor();
            processMonitor.Updated += delegate(ProcessSnapshot s) { Post(delegate { OnApps(s); }); };
            processMonitor.Start();
        }

        internal void OnApps(ProcessSnapshot s)
        {
            lastApps = s;
            Timeline.Add(s);
            if (tabs.Selected == 3) FillApps();
            FillAppCards();
            if (Alerts.On && s.NetworkAvailable)
                foreach (BandwidthAlert a in Alerts.Check(s, DateTime.Now))
                {
                    AddLog("Bandwidth alert", a.App, (a.Upload ? "Upload " : "Download ") + Fmt.Rate(a.Bps));
                    if (Tray != null) Tray.RecordAlert("Bandwidth", a.App + " " + (a.Upload ? "↑ " : "↓ ") + Fmt.Rate(a.Bps));
                    ShowAlert(a);
                }
        }

        // The cards show the top 3 by the last three minutes (recent seconds weigh most), with
        // each app's figure right now.
        internal readonly RecentRank NetRank = new RecentRank(), MemRank = new RecentRank(), VramRank = new RecentRank(), CpuRank = new RecentRank(), IoRank = new RecentRank();
        const int TopApps = 3;

        // newSample: a new reading to rank; false only redraws (an app's rule changed)
        void FillAppCards(bool newSample = true)
        {
            if (netAppsCard == null || lastApps == null) return;
            DateTime now = lastApps.Time == default(DateTime) ? DateTime.Now : lastApps.Time;
            Dictionary<string, AppUsage> byName = new Dictionary<string, AppUsage>(StringComparer.OrdinalIgnoreCase);
            foreach (AppUsage a in lastApps.Apps)
            {
                byName[a.Name] = a;
                if (!newSample) continue;
                if (lastApps.NetworkAvailable && a.NetBps > 0) NetRank.Add(a.Name, a.NetBps, now);
                if (a.MemBytes > 0) MemRank.Add(a.Name, a.MemBytes, now);
                if (a.VramBytes > 0) VramRank.Add(a.Name, a.VramBytes, now);
                if (a.CpuPct > 0) CpuRank.Add(a.Name, a.CpuPct, now);
                if (a.IoBps > 0) IoRank.Add(a.Name, a.IoBps, now);
            }
            NetRank.Prune(now); MemRank.Prune(now); VramRank.Prune(now); CpuRank.Prune(now); IoRank.Prune(now);

            netAppsCard.Meters.Clear();
            if (lastApps.NetworkAvailable)
            {
                List<AppUsage> top = Pick(NetRank.Top(TopApps, now), byName);
                float most = 1;
                foreach (AppUsage a in top) most = Math.Max(most, a.NetBps);
                foreach (AppUsage a in top)
                    netAppsCard.Meters.Add(new Meter(a.Name + RuleMark(a.Name), a.NetBps / most, "↓ " + Fmt.Rate(a.DownBps) + "   ↑ " + Fmt.Rate(a.UpBps), Theme.Net) { Tag = a.Name });
                netAppsCard.Empty = "No app used the network in the last 3 minutes.";
            }
            else netAppsCard.Empty = "Per-app network use " + (lastApps.NetworkError.Length > 0 ? lastApps.NetworkError : "is not available") + ".";

            memAppsCard.Meters.Clear();
            double ram = last != null && last.RamTotalGb.HasValue ? last.RamTotalGb.Value * 1024.0 * 1024 * 1024 : 0;
            foreach (AppUsage a in Pick(MemRank.Top(TopApps, now), byName))
                memAppsCard.Meters.Add(new Meter(Counted(a), ram > 0 ? (float)(a.MemBytes / ram) : (float?)null, Fmt.Bytes(a.MemBytes), Theme.Ram) { Tag = a.Name });

            vramAppsCard.Meters.Clear();
            double vram = last != null && last.Gpus.Count > 0 && last.Gpus[0].VramTotalMb.HasValue ? last.Gpus[0].VramTotalMb.Value * 1024.0 * 1024 : 0;
            foreach (AppUsage a in Pick(VramRank.Top(TopApps, now), byName))
                vramAppsCard.Meters.Add(new Meter(Counted(a), vram > 0 ? (float)Math.Min(1, a.VramBytes / vram) : (float?)null, Fmt.Bytes(a.VramBytes), Theme.Gpu) { Tag = a.Name });
            vramAppsCard.Empty = "No app used video memory in the last 3 minutes.";

            cpuAppsCard.Meters.Clear();
            foreach (AppUsage a in Pick(CpuRank.Top(TopApps, now), byName))
                cpuAppsCard.Meters.Add(new Meter(Counted(a), a.CpuPct / 100f, a.CpuPct.ToString("0.0", CultureInfo.InvariantCulture) + "%", Theme.Cpu) { Tag = a.Name });
            cpuAppsCard.Empty = "No app used the CPU in the last 3 minutes.";

            ioAppsCard.Meters.Clear();
            List<AppUsage> io = Pick(IoRank.Top(TopApps, now), byName);
            float ioMost = 1;
            foreach (AppUsage a in io) ioMost = Math.Max(ioMost, a.IoBps);
            foreach (AppUsage a in io)
                ioAppsCard.Meters.Add(new Meter(Counted(a), a.IoBps / ioMost, "R " + Fmt.Rate(a.IoReadBps) + "  W " + Fmt.Rate(a.IoWriteBps), Theme.Disk) { Tag = a.Name });
            ioAppsCard.Empty = "No app read or wrote in the last 3 minutes.";
            Dash.Relayout();
            Dash.Invalidate();
        }

        // The ranked apps with their figures now; an app that has ended shows as nothing now.
        static List<AppUsage> Pick(List<string> names, Dictionary<string, AppUsage> byName)
        {
            List<AppUsage> list = new List<AppUsage>();
            foreach (string n in names)
            {
                AppUsage a;
                list.Add(byName.TryGetValue(n, out a) ? a : new AppUsage { Name = n });
            }
            return list;
        }

        static string Counted(AppUsage a) { return a.Name + (a.Count > 1 ? "  ×" + a.Count : ""); }

        // On the network card: the app's own rule, so a click's result shows.
        string RuleMark(string app)
        {
            AppRule r;
            if (!Alerts.PerApp.TryGetValue(app, out r)) return "";
            return r.Never ? "  · no alerts" : "  · alert " + r.Short();
        }

        void SortApps(int column)
        {
            if (appSort == column) appSortAsc = !appSortAsc;
            else { appSort = column; appSortAsc = column == 0; }   // names A-Z, figures largest first
            FillApps();
        }

        internal void FillApps()
        {
            if (lastApps == null) return;
            List<AppUsage> apps = new List<AppUsage>(lastApps.Apps);
            int col = appSort;
            bool asc = appSortAsc;
            apps.Sort(delegate(AppUsage a, AppUsage b)
            {
                int r;
                switch (col)
                {
                    case 0: r = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); break;
                    case 1: r = a.Count.CompareTo(b.Count); break;
                    case 2: r = a.CpuPct.CompareTo(b.CpuPct); break;
                    case 3: r = a.DownBps.CompareTo(b.DownBps); break;
                    case 4: r = a.UpBps.CompareTo(b.UpBps); break;
                    case 5: r = a.IoReadBps.CompareTo(b.IoReadBps); break;
                    case 6: r = a.IoWriteBps.CompareTo(b.IoWriteBps); break;
                    case 7: r = a.MemBytes.CompareTo(b.MemBytes); break;
                    case 8: r = a.VramBytes.CompareTo(b.VramBytes); break;
                    case 9: r = a.TotalDown.CompareTo(b.TotalDown); break;
                    case 10: r = a.TotalUp.CompareTo(b.TotalUp); break;
                    default:
                        r = a.NetBps.CompareTo(b.NetBps);
                        if (r == 0) r = a.MemBytes.CompareTo(b.MemBytes);
                        return -r;
                }
                if (r == 0) r = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) * (asc ? 1 : -1);
                return asc ? r : -r;
            });
            for (int i = 0; i < AppGrid.Columns.Count; i++)
                AppGrid.Columns[i].HeaderCell.SortGlyphDirection = i == col ? (asc ? SortOrder.Ascending : SortOrder.Descending) : SortOrder.None;

            // rows are reused, so the scroll position and selection stay put
            string selected = AppGrid.CurrentRow != null ? AppGrid.CurrentRow.Tag as string : null;
            bool net = lastApps.NetworkAvailable;
            while (AppGrid.Rows.Count > apps.Count) AppGrid.Rows.RemoveAt(AppGrid.Rows.Count - 1);
            for (int i = 0; i < apps.Count; i++)
            {
                AppUsage a = apps[i];
                object[] cells =
                {
                    a.Name, a.Count, a.CpuPct.ToString("0.0", CultureInfo.InvariantCulture) + " %", net ? Fmt.Rate(a.DownBps) : "–", net ? Fmt.Rate(a.UpBps) : "–",
                    Fmt.Rate(a.IoReadBps), Fmt.Rate(a.IoWriteBps), Fmt.Bytes(a.MemBytes),
                    a.VramBytes > 0 ? Fmt.Bytes(a.VramBytes) : "–", net ? Fmt.Bytes(a.TotalDown) : "–", net ? Fmt.Bytes(a.TotalUp) : "–"
                };
                if (i >= AppGrid.Rows.Count) AppGrid.Rows.Add(cells);
                DataGridViewRow row = AppGrid.Rows[i];
                for (int c = 0; c < cells.Length; c++) if (!Equals(row.Cells[c].Value, cells[c])) row.Cells[c].Value = cells[c];
                row.Tag = a.Name;
                bool busy = net && a.NetBps >= 1024 * 1024;
                Color fc = busy ? Theme.Net : Theme.Text;
                if (row.DefaultCellStyle.ForeColor != fc) row.DefaultCellStyle.ForeColor = row.DefaultCellStyle.SelectionForeColor = fc;
                if (selected != null && a.Name == selected && !row.Selected) row.Selected = true;
            }
        }

        // Like a Windows error box: its icon and sound, on top, without stopping the tracker.
        // One box per app at a time.
        static readonly HashSet<string> openAlerts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);

        static void ShowErrorBox(BandwidthAlert a)
        {
            lock (openAlerts) { if (!openAlerts.Add(a.App)) return; }
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                try { MessageBoxW(IntPtr.Zero, a.Text, "Bandwidth alert - " + App.Name, 0x10 | 0x40000 | 0x10000); }   // error icon, topmost, foreground
                finally { lock (openAlerts) openAlerts.Remove(a.App); }
            }) { IsBackground = true, Name = "alert" };
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
        }

        internal void EditAlerts()
        {
            using (AlertsDialog d = new AlertsDialog(Alerts))
            {
                if (ShowAlertsDialog(d, this) != DialogResult.OK) return;
                d.ApplyTo(Alerts);
                Alerts.Save();
                AddLog("Settings", "Bandwidth alerts", AlertSummary());
                SyncTrayAlerts();
            }
            FillAppCards(false);
        }

        // ---- internet health watchdog ----

        internal static Action<InternetAlertBatch> ShowInternetAlert = ShowInternetErrorBox;
        internal static Func<InternetWatchdogDialog, IWin32Window, DialogResult> ShowInternetWatchdogDialog =
            delegate(InternetWatchdogDialog d, IWin32Window owner) { return d.ShowDialog(owner); };
        internal readonly InternetWatchdog Watchdog = new InternetWatchdog();
        int watchdogRunning;

        static void ShowInternetErrorBox(InternetAlertBatch b)
        {
            const string key = "__internet_watchdog__";
            lock (openAlerts) { if (!openAlerts.Add(key)) return; }
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                try { MessageBoxW(IntPtr.Zero, b.Text, b.Caption, 0x10 | 0x40000 | 0x10000); }   // error icon, topmost, foreground
                finally { lock (openAlerts) openAlerts.Remove(key); }
            }) { IsBackground = true, Name = "internet-alert" };
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
        }

        internal void EditInternetWatchdog()
        {
            bool runNow = false;
            using (InternetWatchdogDialog d = new InternetWatchdogDialog(Watchdog))
            {
                if (ShowInternetWatchdogDialog(d, this) != DialogResult.OK) return;
                d.ApplyTo(Watchdog);
                Watchdog.Save();
                runNow = d.CheckNowRequested;
                AddLog("Settings", "Internet health watchdog", Watchdog.Summary());
                SyncTrayAlerts();
            }
            if (runNow) RunWatchdogAsync(true);
        }

        internal void RunWatchdogAsync(bool force)
        {
            double idle = Native.GetIdleSeconds();
            if (!force && !Watchdog.ShouldRunNow(DateTime.Now, idle)) return;
            if (System.Threading.Interlocked.CompareExchange(ref watchdogRunning, 1, 0) != 0) return;
            if (force) AddLog("Internet", "Health check started", "Checking Cloudflare, Google, YouTube, X and Netflix...");
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    WatchdogRun run = Watchdog.RunProbes(idle);
                    Post(delegate { OnWatchdogRun(run, force); });
                }
                catch (Exception ex)
                {
                    Log.Write(ex);
                    Post(delegate { AddLog("Internet", "Health check failed", ex.Message); });
                }
                finally { System.Threading.Interlocked.Exchange(ref watchdogRunning, 0); }
            });
        }

        internal void OnWatchdogRun(WatchdogRun run, bool force)
        {
            if (run == null) return;
            if (run.Alerts.Count == 0)
            {
                if (force) AddLog("Internet", "Health check OK", run.OneLineSummary());
                return;
            }
            foreach (InternetAlert a in run.Alerts)
            {
                AddLog("Internet", a.Kind + " (" + a.Scope + ")", a.Summary);
                if (Tray != null) Tray.RecordAlert("Internet", a.Kind + ": " + a.Scope);
            }
            List<InternetAlert> fresh = force ? run.Alerts : Watchdog.FilterCooldown(run.Alerts, DateTime.Now);
            if (fresh.Count > 0)
                ShowInternetAlert(new InternetAlertBatch { Timestamp = run.Timestamp, Alerts = fresh });
        }

        // Apps page, right-click an app: its own limit, never alert, or back to the rule for every app.
        readonly ContextMenuStrip appMenu = new ContextMenuStrip();
        internal ToolStripMenuItem AppTitleItem, AppOwnItem, AppNeverItem, AppGeneralItem;
        string menuApp;

        void BuildAppMenu()
        {
            appMenu.Renderer = new ToolStripProfessionalRenderer(new DarkColors());
            appMenu.BackColor = Theme.Card;
            appMenu.Font = Theme.Ui(9.5f);
            AppTitleItem = new ToolStripMenuItem("") { Enabled = false };
            AppOwnItem = new ToolStripMenuItem("Own alert limit...", null, delegate { EditAppAlert(menuApp); });
            AppNeverItem = new ToolStripMenuItem("Never alert for this app", null, delegate { SetAppRule(menuApp, new AppRule { Never = true }); });
            AppGeneralItem = new ToolStripMenuItem("Use the rule for every app", null, delegate { SetAppRule(menuApp, null); });
            appMenu.Items.AddRange(new ToolStripItem[] { AppTitleItem, new ToolStripSeparator(), AppOwnItem, AppNeverItem, AppGeneralItem });
            foreach (ToolStripItem i in appMenu.Items) i.ForeColor = Theme.Text;
            // the overview's top 3: click an app (either button) for the same menu
            Dash.MouseUp += delegate(object o, MouseEventArgs e)
            {
                Meter m = Dash.MeterAt(e.Location);
                if (m == null || m.Tag == null || (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right)) return;
                PrepareAppMenu(m.Tag);
                appMenu.Show(Dash, e.Location);
            };
            AppGrid.CellMouseDown += delegate(object o, DataGridViewCellMouseEventArgs e)
            {
                if (e.Button != MouseButtons.Right || e.RowIndex < 0) return;
                AppGrid.CurrentCell = AppGrid.Rows[e.RowIndex].Cells[Math.Max(0, e.ColumnIndex)];
                string app = AppGrid.Rows[e.RowIndex].Tag as string;
                if (app == null) return;
                PrepareAppMenu(app);
                appMenu.Show(AppGrid, AppGrid.PointToClient(Cursor.Position));
            };
        }

        internal void PrepareAppMenu(string app)
        {
            menuApp = app;
            AppTitleItem.Text = app + " · bandwidth alert";
            AppRule r;
            bool has = Alerts.PerApp.TryGetValue(app, out r);
            AppOwnItem.Checked = has && !r.Never;
            AppOwnItem.Text = has && !r.Never ? "Own alert limit: " + r.Describe() + "..." : "Own alert limit...";
            AppNeverItem.Checked = has && r.Never;
            AppGeneralItem.Checked = !has;
        }

        internal void EditAppAlert(string app)
        {
            if (app == null) return;
            using (AlertsDialog d = new AlertsDialog(Alerts, app))
            {
                if (ShowAlertsDialog(d, this) != DialogResult.OK) return;
                d.ApplyTo(Alerts);
                Alerts.Save();
                AddLog("Settings", "Bandwidth alert for " + app, Alerts.PerApp[app].Describe());
            }
            FillAppCards(false);
        }

        internal void SetAppRule(string app, AppRule rule)
        {
            if (app == null) return;
            if (rule == null) Alerts.PerApp.Remove(app); else Alerts.PerApp[app] = rule;
            Alerts.Save();
            AddLog("Settings", "Bandwidth alert for " + app, rule == null ? "The rule for every app" : rule.Describe());
            FillAppCards(false);
        }

        // ---- Startup page: what Windows starts at sign-in; right-click to turn one on or off ----

        internal List<StartupEntry> StartupEntries = new List<StartupEntry>();
        readonly ContextMenuStrip startupMenu = new ContextMenuStrip();
        internal ToolStripMenuItem StartupToggleItem, StartupFolderItem;
        StartupEntry menuEntry;
        internal static Action<string> ShowFile = delegate(string path) { Process.Start("explorer.exe", "/select,\"" + path + "\""); };

        void BuildStartupMenu()
        {
            startupMenu.Renderer = new ToolStripProfessionalRenderer(new DarkColors());
            startupMenu.BackColor = Theme.Card;
            startupMenu.Font = Theme.Ui(9.5f);
            StartupToggleItem = new ToolStripMenuItem("Turn off", null, delegate { if (menuEntry != null) SetStartupOn(menuEntry, !menuEntry.On); });
            StartupFolderItem = new ToolStripMenuItem("Open file location", null, delegate { if (menuEntry != null) ShowFile(menuEntry.File); });
            startupMenu.Items.AddRange(new ToolStripItem[] { StartupToggleItem, StartupFolderItem });
            foreach (ToolStripItem i in startupMenu.Items) i.ForeColor = Theme.Text;
            StartupGrid.CellMouseDown += delegate(object o, DataGridViewCellMouseEventArgs e)
            {
                if (e.Button != MouseButtons.Right || e.RowIndex < 0) return;
                StartupGrid.CurrentCell = StartupGrid.Rows[e.RowIndex].Cells[Math.Max(0, e.ColumnIndex)];
                StartupEntry en = StartupGrid.Rows[e.RowIndex].Tag as StartupEntry;
                if (en == null) return;
                PrepareStartupMenu(en);
                startupMenu.Show(StartupGrid, StartupGrid.PointToClient(Cursor.Position));
            };
        }

        internal void PrepareStartupMenu(StartupEntry e)
        {
            menuEntry = e;
            StartupToggleItem.Text = e.On ? "Turn off" : "Turn on";
            StartupFolderItem.Enabled = !e.Missing && File.Exists(e.File);
        }

        internal void FillStartup()
        {
            StartupEntries = StartupApps.Read();
            string selected = StartupGrid.CurrentRow != null && StartupGrid.CurrentRow.Tag is StartupEntry ? ((StartupEntry)StartupGrid.CurrentRow.Tag).Source.Where + "|" + ((StartupEntry)StartupGrid.CurrentRow.Tag).ValueName : null;
            StartupGrid.Rows.Clear();
            foreach (StartupEntry e in StartupEntries)
            {
                int i = StartupGrid.Rows.Add(e.Name, e.On ? "On" : "Off", e.Missing ? "File not found" : e.Publisher, e.Command, e.Source.Where);
                DataGridViewRow row = StartupGrid.Rows[i];
                row.Tag = e;
                row.Cells[3].ToolTipText = e.Command;
                Color fc = e.On ? Theme.Text : Theme.Dim;
                row.DefaultCellStyle.ForeColor = row.DefaultCellStyle.SelectionForeColor = fc;
                row.Cells[1].Style.ForeColor = row.Cells[1].Style.SelectionForeColor = e.On ? Theme.Good : Theme.Dim;
                if (e.Missing) row.Cells[2].Style.ForeColor = row.Cells[2].Style.SelectionForeColor = Theme.Warn;
                if (selected != null && selected == e.Source.Where + "|" + e.ValueName) row.Selected = true;
            }
        }

        internal void SetStartupOn(StartupEntry e, bool on)
        {
            try { StartupApps.SetOn(e, on); }
            catch (Exception ex)
            {
                Log.Write(ex);
                Tell(ex is UnauthorizedAccessException || ex is System.Security.SecurityException
                     ? "Turning " + e.Name + " " + (on ? "on" : "off") + " needs administrator rights."
                     : "Could not turn " + e.Name + " " + (on ? "on" : "off") + ": " + ex.Message);
                return;
            }
            AddLog("Startup", e.Name, on ? "Turned on" : "Turned off");
            FillStartup();
        }

        string AlertSummary()
        {
            if (!Alerts.On) return "Off";
            List<string> parts = new List<string>();
            if (Alerts.DownMBps > 0) parts.Add("download over " + Alerts.DownMBps.ToString("0.#", CultureInfo.InvariantCulture) + " MB/s");
            if (Alerts.UpMBps > 0) parts.Add("upload over " + Alerts.UpMBps.ToString("0.#", CultureInfo.InvariantCulture) + " MB/s");
            string every = parts.Count > 0 ? "Any app: " + string.Join(" or ", parts.ToArray()) + " for " + Alerts.Seconds + " s" : "Every app: off";
            return every + (Alerts.PerApp.Count > 0 ? "; " + Alerts.PerApp.Count + " with their own rule" : "");
        }

        // ---- Logitech devices over HID++: every minute, and after a device change ----
        // A device that stops answering (asleep, off) stays, greyed out, until its receiver goes.

        internal static Func<List<LogiDevice>> ScanLogitech = Logitech.Scan;
        List<Device> windowsDevices;
        List<LogiDevice> logi = new List<LogiDevice>();
        bool logiBusy, logiAgain;
        internal int LogiScans;

        internal void ScanLogitechAsync()
        {
            if (logiBusy) { logiAgain = true; return; }
            logiBusy = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                List<LogiDevice> found = null;
                try { found = ScanLogitech(); }
                catch (Exception ex) { Log.Write(ex); }
                Post(delegate
                {
                    logiBusy = false;
                    LogiScans++;
                    if (found != null) OnLogitech(found);
                    if (logiAgain) { logiAgain = false; ScanLogitechAsync(); }
                });
            });
        }

        internal void OnLogitech(List<LogiDevice> found)
        {
            Dictionary<string, LogiDevice> now = new Dictionary<string, LogiDevice>();
            foreach (LogiDevice d in found) now[d.Key] = d;
            foreach (LogiDevice old in logi)
                if (!now.ContainsKey(old.Key) && old.OnReceiver) now[old.Key] = old.Answering ? old.Silent() : old;
            logi = new List<LogiDevice>(now.Values);
            if (windowsDevices != null) OnDevices(Logitech.Merge(windowsDevices, logi));
        }

        internal List<Device> CurrentDevices { get { return devices; } }

        internal void OnDevices(List<Device> now)
        {
            Dictionary<string, Device> old = new Dictionary<string, Device>();
            foreach (Device d in devices) old[d.Key] = d;
            Dictionary<string, Device> fresh = new Dictionary<string, Device>();
            foreach (Device d in now) fresh[d.Key] = d;

            foreach (Device d in now)
            {
                Device o;
                bool had = old.TryGetValue(d.Key, out o);
                if (d.Kind == "Bluetooth" || d.Kind == "Wireless")
                {
                    // Windows keeps no "connected at" for Bluetooth: the tracker notes it when it sees it.
                    bool wasConnected = had && o.Connected;
                    if (d.Connected && !wasConnected) connectedAt[d.Key] = devicesScanned ? DateTime.Now : started;
                    if (!d.Connected) connectedAt.Remove(d.Key);
                    DateTime at;
                    d.Since = connectedAt.TryGetValue(d.Key, out at) ? at : (DateTime?)null;
                    if (devicesScanned && had && d.Connected != o.Connected)
                        AddLog(d.Connected ? "Connected" : d.Kind == "Wireless" ? "Not answering" : "Disconnected", d.Name, d.Kind == "Wireless" ? d.Where : "Bluetooth");
                    else if (devicesScanned && !had && d.Kind == "Wireless" && d.Connected)
                        AddLog("Connected", d.Name, d.Where);
                }
                else if (devicesScanned && !had)
                    AddLog(d.Kind == "Monitor" ? "Monitor on" : "Plugged in", d.Name, d.Where);
                if (devicesScanned && had && d.Battery.HasValue && o.Battery.HasValue && d.Battery.Value <= 15 && o.Battery.Value > 15)
                    AddLog("Battery low", d.Name, d.Battery.Value + " %");
            }
            if (devicesScanned)
                foreach (Device o in devices)
                    if (!fresh.ContainsKey(o.Key))
                        AddLog(o.Kind == "Monitor" ? "Monitor off" : o.Kind == "Bluetooth" ? "Removed" : o.Kind == "Wireless" ? "Gone" : "Unplugged", o.Name, o.Where);
            devices = now;
            devicesScanned = true;
            FillDevices();
            FillBatteries();
        }

        void FillBatteries()
        {
            batteryCard.Meters.Clear();
            List<Device> withBattery = devices.FindAll(delegate(Device d) { return d.Battery.HasValue; });
            withBattery.Sort(delegate(Device a, Device b)
            {
                if (a.Connected != b.Connected) return a.Connected ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            foreach (Device d in withBattery)
            {
                Meter m = new Meter(d.Name + (d.Connected ? "" : "  (last seen)"), d.Battery.Value / 100f, d.Battery.Value + " %", Theme.BatteryColor(d.Battery));
                m.Dim = !d.Connected;
                batteryCard.Meters.Add(m);
            }
            batteryCard.Empty = "No device reports its battery to Windows.";
            Dash.Relayout();
            Dash.Invalidate();
        }

        static readonly string[] KindOrder = { "USB", "Wireless", "Bluetooth", "Monitor" };
        static readonly string[] KindTitle = { "USB", "Wireless receivers", "Bluetooth", "Monitors" };
        static readonly Color[] KindColor = { Theme.Cpu, Theme.Good, Theme.Ram, Theme.Gpu };

        void FillDevices()
        {
            int first = DeviceGrid.FirstDisplayedScrollingRowIndex;
            string selected = DeviceGrid.CurrentRow != null ? DeviceGrid.CurrentRow.Tag as string : null;
            DeviceGrid.Rows.Clear();
            for (int k = 0; k < KindOrder.Length; k++)
            {
                List<Device> list = devices.FindAll(delegate(Device d) { return d.Kind == KindOrder[k]; });
                if (list.Count == 0) continue;
                list.Sort(delegate(Device a, Device b)
                {
                    if (a.Connected != b.Connected) return a.Connected ? -1 : 1;
                    int r = string.Compare(a.Where, b.Where, StringComparison.OrdinalIgnoreCase);
                    return r != 0 && a.Kind == "USB" ? r : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });
                int connected = list.FindAll(delegate(Device d) { return d.Connected; }).Count;
                string title = KindTitle[k] + "  ·  " + (connected == list.Count ? list.Count.ToString() : connected + " connected, " + (list.Count - connected) + (KindOrder[k] == "Wireless" ? " not answering" : " paired"));
                int gi = DeviceGrid.Rows.Add(title, "", "", "", "");
                StyleGroupRow(DeviceGrid.Rows[gi], KindColor[k]);
                foreach (Device d in list)
                {
                    string since = d.Since.HasValue ? Fmt.When(d.Since) + "  ·  " + Fmt.Span(DateTime.Now - d.Since.Value) : (d.Connected ? "" : "–");
                    if ((d.Kind == "Bluetooth" || d.Kind == "Wireless") && d.Connected && d.Since.HasValue && d.Since.Value == started) since = "before " + Fmt.When(started);
                    int ri = DeviceGrid.Rows.Add(d.Name, d.Type, d.Where, d.Battery.HasValue ? d.Battery.Value + " %" : "", since);
                    DataGridViewRow row = DeviceGrid.Rows[ri];
                    row.Tag = d.Key;
                    if (!d.Connected) row.DefaultCellStyle.ForeColor = row.DefaultCellStyle.SelectionForeColor = Theme.Dim;
                    row.Cells[0].ToolTipText = d.Detail;
                    row.Cells[3].Tag = d;
                    if (selected != null && d.Key == selected) row.Selected = true;
                }
            }
            if (first >= 0 && first < DeviceGrid.Rows.Count) DeviceGrid.FirstDisplayedScrollingRowIndex = first;
        }

        // A small bar under the battery figure.
        void PaintBatteryCell(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 3) return;
            Device d = DeviceGrid.Rows[e.RowIndex].Cells[3].Tag as Device;
            if (d == null || !d.Battery.HasValue) return;
            e.PaintBackground(e.CellBounds, (e.State & DataGridViewElementStates.Selected) != 0);
            Rectangle r = e.CellBounds;
            int pad = Theme.Px(8), bw = Math.Min(Theme.Px(46), r.Width - Theme.Px(60));
            Color c = d.Connected ? Theme.BatteryColor(d.Battery) : Theme.Dim;
            if (bw > Theme.Px(14))
            {
                Rectangle track = new Rectangle(r.X + pad, r.Y + (r.Height - Theme.Px(8)) / 2, bw, Theme.Px(8));
                using (SolidBrush b = new SolidBrush(Theme.Track)) e.Graphics.FillRectangle(b, track);
                using (SolidBrush b = new SolidBrush(c)) e.Graphics.FillRectangle(b, track.X, track.Y, Math.Max(1, track.Width * d.Battery.Value / 100), track.Height);
            }
            Rectangle tr = new Rectangle(r.X + pad + (bw > Theme.Px(14) ? bw + Theme.Px(8) : 0), r.Y, r.Width, r.Height);
            TextRenderer.DrawText(e.Graphics, d.Battery.Value + " %", e.CellStyle.Font ?? DeviceGrid.Font, tr, c, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            e.Handled = true;
        }

        // ---- log ----

        internal void AddLog(string what, string device, string where)
        {
            LogGrid.Rows.Insert(0, DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), what, device, where);
            Color c = what == "Unplugged" || what == "Disconnected" || what == "Removed" || what == "Error" ? Theme.Warn :
                      what == "Battery low" ? Theme.Bad : what == "Plugged in" || what == "Connected" ? Theme.Good : Theme.Text;
            LogGrid.Rows[0].Cells[1].Style.ForeColor = c;
            while (LogGrid.Rows.Count > 2000) LogGrid.Rows.RemoveAt(LogGrid.Rows.Count - 1);
        }

        // ---- Machines: the other computers on the Tailscale network, picked with the buttons at the top ----

        internal Dashboard MachinesDash;
        internal Panel machinesPage;
        internal MachineBar machineBar;
        internal readonly Dictionary<string, RemoteHost> Remotes = new Dictionary<string, RemoteHost>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, TrackerClient> Trackers = new Dictionary<string, TrackerClient>(StringComparer.OrdinalIgnoreCase);
        internal string TailnetProblem = "Looking for machines...";
        internal string SelectedMachine = "";   // "": this PC
        bool machinesStarted, machinesDirty;
        readonly System.Windows.Forms.Timer machinesTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        int peerCheck;

        void FitMachines()
        {
            if (MachinesDash == null || !machinesPage.Visible) return;
            int w = machinesPage.ClientSize.Width, h = machinesPage.ClientSize.Height;
            if (w <= 0 || h <= 0) return;
            MachinesDash.FitHeight = h;
            if (ZoomFits)
            {
                if (machinesPage.VerticalScroll.Visible) w += SystemInformation.VerticalScrollBarWidth;
                float z = Math.Min(Dash.Zoom, MachinesDash.FitZoom(w, h));   // the Overview's size, smaller only when it must
                // only when it no longer fits or can grow 6%: the text shouldn't keep changing size
                if (z < MachinesDash.Zoom - 0.001f || z > MachinesDash.Zoom * 1.06f || machineFitFor != SelectedMachine) MachinesDash.Zoom = z;
                machineFitFor = SelectedMachine;
            }
            else MachinesDash.Zoom = Dash.Zoom;
            w = machinesPage.ClientSize.Width;
            if (MachinesDash.Width != w) MachinesDash.Width = w;
            if (machinesPage.ClientSize.Width != MachinesDash.Width && machinesPage.ClientSize.Width > 0) MachinesDash.Width = machinesPage.ClientSize.Width;
        }
        string machineFitFor;

        // From the start (not in tests): the buttons need to know which machines answer.
        internal void StartMachines()
        {
            if (machinesStarted) return;
            machinesStarted = true;
            machinesTimer.Tick += delegate
            {
                if (++peerCheck % 60 == 0) RefreshPeers();
                if (machinesDirty) { machinesDirty = false; FillMachineBar(); if (SelectedMachine.Length > 0) FillMachines(); }
            };
            machinesTimer.Start();
            RefreshPeers();
        }

        void RefreshPeers()
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                List<Peer> peers = null;
                try { peers = Tailnet.Peers(); } catch (Exception ex) { Log.Write(ex); }
                Post(delegate { SetPeers(peers); });
            });
        }

        // Linux machines are read over SSH; others ask the tracker running there.
        internal void SetPeers(List<Peer> peers)
        {
            if (peers == null)
            {
                TailnetProblem = Tailnet.Exe() == null ? "Tailscale isn't installed." : "Tailscale isn't running or didn't answer.";
                machinesDirty = true;
                FillMachineBar();
                return;
            }
            TailnetProblem = peers.Count == 0 ? "No other machines on your tailnet." : "";
            foreach (Peer p in peers)
            {
                bool linux = string.Equals(p.Os, "linux", StringComparison.OrdinalIgnoreCase);
                Peer known = null;
                RemoteHost h;
                TrackerClient t;
                if (linux)
                {
                    if (!Remotes.TryGetValue(p.Name, out h)) { h = new RemoteHost(p); h.Updated += delegate { machinesDirty = true; }; Remotes[p.Name] = h; }
                    known = h.Peer;
                }
                else
                {
                    if (!Trackers.TryGetValue(p.Name, out t)) { t = new TrackerClient(p); t.Updated += delegate { machinesDirty = true; }; Trackers[p.Name] = t; }
                    known = t.Peer;
                }
                bool cameOnline = p.Online && !known.Online;
                known.Online = p.Online;
                known.Ip = p.Ip;
                known.LastSeen = p.LastSeen;
                if (p.Online)
                {
                    if (linux) { h = Remotes[p.Name]; if (cameOnline || !h.Running) h.Start(); }
                    else if (!string.Equals(p.Os, "android", StringComparison.OrdinalIgnoreCase) && !string.Equals(p.Os, "ios", StringComparison.OrdinalIgnoreCase))
                    { t = Trackers[p.Name]; if (cameOnline || !t.Running) t.Start(); }
                }
            }
            machinesDirty = true;
            FillMachineBar();
            if (SelectedMachine.Length > 0) FillMachines();
        }

        // The buttons: this PC, then the online machines A-Z, then the offline ones. The order stays put
        // while data comes and goes; the dot says which can be read (green), not (yellow), offline (grey).
        internal void FillMachineBar()
        {
            List<MachineBar.Item> items = new List<MachineBar.Item> { new MachineBar.Item { Name = "", Label = "This PC", Dot = Theme.Good } };
            // devices first, then containers; each online A-Z, then offline
            List<MachineBar.Item> online = new List<MachineBar.Item>(), offline = new List<MachineBar.Item>(),
                                  cOnline = new List<MachineBar.Item>(), cOffline = new List<MachineBar.Item>();
            Action<Peer, bool> add = delegate(Peer p, bool data)
            {
                MachineBar.Item it = new MachineBar.Item { Name = p.Name, Label = p.Name, Dot = data ? Theme.Good : p.Online ? Theme.Warn : Theme.Dim, Dim = !p.Online, Container = p.Container };
                (p.Container ? (p.Online ? cOnline : cOffline) : (p.Online ? online : offline)).Add(it);
            };
            foreach (RemoteHost h in Remotes.Values)
            {
                bool data;
                lock (h) data = h.Last != null;
                add(h.Peer, data);
            }
            foreach (TrackerClient t in Trackers.Values)
            {
                bool data;
                lock (t) data = t.Cards != null && t.Status == "";
                add(t.Peer, data);
            }
            Comparison<MachineBar.Item> byName = delegate(MachineBar.Item a, MachineBar.Item b) { return string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase); };
            foreach (List<MachineBar.Item> l in new[] { online, offline, cOnline, cOffline }) { l.Sort(byName); items.AddRange(l); }
            machineBar.SetItems(items, SelectedMachine);
            bool show = items.Count > 1;
            if (machineBar.Visible != show) machineBar.Visible = show;
            header.Invalidate();
        }

        // Shows a machine ("" = this PC, with its tabs).
        internal void SelectMachine(string name)
        {
            SelectedMachine = name ?? "";
            FillMachineBar();
            bool here = SelectedMachine.Length == 0;
            tabs.Visible = here;
            if (here)
            {
                machinesPage.Visible = false;
                ShowPage();
            }
            else
            {
                foreach (Control p in pages) p.Visible = false;
                machinesPage.Visible = true;
                machinesPage.BringToFront();
                FillMachines();
                DarkScrollBars(machinesPage);
            }
        }

        internal void FillMachines()
        {
            if (MachinesDash == null || SelectedMachine.Length == 0) return;
            List<Card> cards = new List<Card>();
            RemoteHost h;
            TrackerClient t;
            if (Remotes.TryGetValue(SelectedMachine, out h))
            {
                bool data;
                lock (h) data = h.Last != null;
                if (data && h.Peer.Online) cards.AddRange(MachineCards(h, 0));
                else cards.Add(new Card { Key = "m.none", Title = h.Peer.Name, Subtitle = OsName(h.Peer.Os) + "  " + h.Peer.Ip, Accent = Theme.SubText,
                                          Empty = !h.Peer.Online ? "Offline" + LastSeen(h.Peer) + "." : MachineHint(h) });
            }
            else if (Trackers.TryGetValue(SelectedMachine, out t))
            {
                List<Card> remote;
                lock (t) remote = t.Cards;
                if (remote != null && t.Peer.Online) cards.AddRange(remote);
                if (remote == null || t.Status.Length > 0 || !t.Peer.Online)
                {
                    string why = !t.Peer.Online ? "Offline" + LastSeen(t.Peer) + "." :
                                 t.Status == "no tracker sharing there" ? "No tracker shares this machine. Install BarkBark System Tracker there and turn on Options → Share over Tailscale." :
                                 t.Status.Length > 0 ? t.Status : "Connecting...";
                    if (remote == null) cards.Add(new Card { Key = "m.none", Title = t.Peer.Name, Subtitle = OsName(t.Peer.Os) + "  " + t.Peer.Ip, Accent = Theme.SubText, Empty = why });
                    else cards.Insert(0, new Card { Key = "m.status", Title = t.Peer.Name, Subtitle = "last reading", Accent = Theme.Warn, Empty = why });
                }
            }
            else cards.Add(new Card { Key = "m.none", Title = SelectedMachine, Empty = TailnetProblem.Length > 0 ? TailnetProblem : "Not on your tailnet any more.", Accent = Theme.SubText });
            MachinesDash.SetCards(cards);
            FitMachines();
        }

        // ---- sharing this PC's Overview over Tailscale ----

        internal ToolStripMenuItem ShareItem;
        ShareServer share;
        internal bool ShareOn { get { return Settings.Get("share") == "on"; } }

        // This PC's Overview as JSON (asked from the share server's threads).
        internal string OverviewJson()
        {
            string json = null;
            using (System.Threading.ManualResetEvent done = new System.Threading.ManualResetEvent(false))
            {
                Post(delegate
                {
                    try { json = CardJson.Write(Environment.MachineName.ToLowerInvariant(), Dash.Cards); }
                    catch (Exception ex) { Log.Write(ex); }
                    done.Set();
                });
                done.WaitOne(3000);
            }
            return json ?? "{\"cards\":[]}";
        }

        // Starts or stops sharing; the firewall rule needs admin. Runs the slow parts off the UI thread.
        internal void SetShare(bool on, bool fromMenu)
        {
            if (on && !admin)
            {
                if (fromMenu) Tell("Sharing over Tailscale needs the tracker to run as administrator.");
                ShowShare();
                return;
            }
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                string problem = null;
                ShareServer started = null;
                try
                {
                    if (on)
                    {
                        System.Net.IPAddress ip = ShareServer.TailscaleAddress();
                        if (ip == null) problem = "Tailscale isn't running, so there is nothing to share on.";
                        else
                        {
                            problem = ShareServer.AllowInFirewall(true);
                            if (problem == null) started = new ShareServer(ip, ShareServer.Port, OverviewJson, true);
                        }
                    }
                    else ShareServer.AllowInFirewall(false);
                }
                catch (Exception ex) { problem = ex.Message; Log.Write(ex); }
                Post(delegate
                {
                    if (share != null) { share.Dispose(); share = null; }
                    share = started;
                    if (fromMenu) Settings.Set("share", on && problem == null ? "on" : "off");
                    if (problem != null && fromMenu) Tell("Could not share over Tailscale:\n" + problem);
                    ShowShare();
                });
            });
        }

        void ShowShare()
        {
            if (ShareItem == null) return;
            ShareItem.Checked = share != null;
            ShareItem.Text = share != null ? "Share over Tailscale (on)" : "Share over Tailscale";
        }

        static string OsName(string os)
        {
            switch ((os ?? "").ToLowerInvariant())
            {
                case "linux": return "Linux";
                case "windows": return "Windows";
                case "macos": return "macOS";
                case "android": return "Android";
                case "ios": return "iOS";
                default: return os ?? "";
            }
        }

        static string LastSeen(Peer p)
        {
            DateTime t;
            if (string.IsNullOrEmpty(p.LastSeen) || !DateTime.TryParse(p.LastSeen, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t) || t.Year < 2000) return "";
            return "  · seen " + Fmt.Span(DateTime.UtcNow - t) + " ago";
        }

        // A Linux machine: the system card, then disks and network.
        List<Card> MachineCards(RemoteHost h, int group)
        {
            List<Card> cards = new List<Card>();
            RemoteSample s;
            lock (h) s = h.Last;
            Card sys = new Card { Key = "m." + h.Peer.Name, Title = h.Peer.Name, Accent = Theme.Cpu, Group = group, Graph = h.Cpu, BigNote = "load" };
            cards.Add(sys);
            if (s == null) { sys.Subtitle = (h.Peer.Container ? ContainerNote(h.Peer) + "  " : "") + h.Peer.Ip; sys.Graph = null; sys.Empty = MachineHint(h); return cards; }
            string what = h.Peer.Container ? ContainerNote(h.Peer) : h.Model.Length > 0 ? h.Model : h.System_;
            sys.Subtitle = (what.Length > 0 ? what + " · " : "") + s.Cores + " cores · up " + Fmt.Span(TimeSpan.FromSeconds(s.UptimeS));
            sys.Big = s.CpuPct.ToString("0.0", CultureInfo.InvariantCulture) + "%";
            if (h.Status.Length > 0) sys.Lines.Add(Line.Text(new Span(h.Status, Theme.Warn)));
            float? temp = s.CpuTemp ?? s.HottestTemp;
            sys.Facts.Add(new Fact("temp", temp.HasValue ? Fmt.Temp(temp) : "–", temp.HasValue ? Theme.TempColor(temp) : D));
            if (s.CpuMhz.HasValue)
                sys.Facts.Add(new Fact("clock", s.CpuMhz.Value.ToString("0", CultureInfo.InvariantCulture) +
                                       (s.CpuMaxMhz.HasValue && s.CpuMaxMhz.Value > s.CpuMhz.Value + 1 ? " / " + s.CpuMaxMhz.Value.ToString("0", CultureInfo.InvariantCulture) : "") + " MHz", T));
            if (s.Throttled.HasValue)
            {
                Color pc;
                string power = PiPower(s.Throttled.Value, out pc);
                sys.Facts.Add(new Fact("power", power, pc));
            }
            sys.Facts.Add(new Fact("load", s.Load, T));
            sys.Facts.Add(new Fact("tasks", s.Running + " / " + s.Tasks, T));
            long usedKb = s.MemTotalKb - s.MemAvailKb;
            sys.Facts.Add(new Fact("memory", Fmt.Bytes(usedKb * 1024) + " / " + Fmt.Bytes(s.MemTotalKb * 1024), T));
            sys.Facts.Add(new Fact("cached", Fmt.Bytes(s.CachedKb * 1024), T));
            if (s.SwapTotalKb > 0) sys.Facts.Add(new Fact("swap", Fmt.Bytes((s.SwapTotalKb - s.SwapFreeKb) * 1024) + " / " + Fmt.Bytes(s.SwapTotalKb * 1024), s.SwapFreeKb < s.SwapTotalKb / 2 ? Theme.Warn : T));
            if (s.CorePct.Length > 1)
            {
                int busiest = 0;
                for (int i = 1; i < s.CorePct.Length; i++) if (s.CorePct[i] > s.CorePct[busiest]) busiest = i;
                sys.Lines.Add(Line.Text(new Span("per core " + s.CorePct.Length + " · busiest ", S), new Span("#" + busiest + " " + s.CorePct[busiest].ToString("0", CultureInfo.InvariantCulture) + "%", T, true)));
                sys.Lines.Add(Line.Of(s.CorePct));
            }
            if (s.MemTotalKb > 0) sys.Meters.Add(new Meter("memory", (float)usedKb / s.MemTotalKb, ((float)usedKb / s.MemTotalKb * 100).ToString("0", CultureInfo.InvariantCulture) + "% used", Theme.Ram));
            if (s.GpuCoreMhz.HasValue)
                sys.Lines.Add(Line.Text(new Span("VideoCore GPU  ", Theme.Gpu, true), new Span(s.GpuCoreMhz.Value.ToString("0", CultureInfo.InvariantCulture) + " MHz", T, true),
                                        new Span(h.GpuMem.Length > 0 ? "  ·  " + h.GpuMem.Replace("M", " MB") + " memory" : "", S)));
            foreach (RemoteGpu g in s.Gpus)
            {
                sys.Lines.Add(Line.Text(new Span(g.Name + "  ", Theme.Gpu, true), new Span(g.Load.HasValue ? g.Load.Value.ToString("0") + "% " : "", T, true),
                                        new Span(g.Temp.HasValue ? " " + Fmt.Temp(g.Temp) : "", Theme.TempColor(g.Temp)),
                                        new Span(g.Power.HasValue ? "  " + g.Power.Value.ToString("0") + " W" : "", T)));
                if (g.MemTotalMb.HasValue && g.MemTotalMb.Value > 0)
                    sys.Meters.Add(new Meter("video memory", g.MemUsedMb / g.MemTotalMb, Fmt.Mb(g.MemUsedMb) + " / " + Fmt.Mb(g.MemTotalMb), Theme.Gpu));
            }

            Card disks = new Card { Key = "m." + h.Peer.Name + ".disks", Title = "Disks", Subtitle = h.Peer.Name, Accent = Theme.Disk, Group = group + 1, BigNote = "r+w" };
            double total = 0;
            foreach (RemoteDisk d in s.Disks)
            {
                total += d.ReadBps + d.WriteBps;
                bool idle = d.Read.Kind == "idle" && d.Write.Kind == "idle" && d.ReadBps + d.WriteBps < 1024;
                disks.Lines.Add(Line.Text(new Span(d.Name + " ", idle ? S : T, true), new Span(idle ? " idle" : " busy " + d.BusyPct.ToString("0", CultureInfo.InvariantCulture) + "%", idle ? D : d.BusyPct >= 90 ? Theme.Warn : S)));
                if (idle) continue;
                disks.Lines.Add(IoLine(" R", d.ReadBps, d.ReadIops, d.ReadIops > 0 ? d.ReadBps / d.ReadIops : 0, -1, "io", Theme.Read));
                disks.Lines.Add(IoLine(" W", d.WriteBps, d.WriteIops, d.WriteIops > 0 ? d.WriteBps / d.WriteIops : 0, -1, "io", Theme.Write));
                disks.Lines.Add(PatternLine(" R", d.Read));
                disks.Lines.Add(PatternLine(" W", d.Write));
            }
            foreach (RemoteFs f in s.Filesystems)
                if (f.SizeKb > 0)
                    disks.Meters.Add(new Meter(f.Mount, (float)f.UsedKb / f.SizeKb, Fmt.Bytes((f.SizeKb - f.UsedKb) * 1024) + " free", f.UsedKb > f.SizeKb * 0.95 ? Theme.Warn : Theme.Disk));
            disks.Big = Rate(total);
            disks.Empty = "No disks.";
            cards.Add(disks);

            Card net = new Card { Key = "m." + h.Peer.Name + ".net", Title = "Network", Subtitle = h.Peer.Name, Accent = Theme.Net, Group = group + 2, Graph = h.Down, Graph2 = h.Up, GraphScale = 0, GraphColor = Theme.Read, BigNote = "↓", GraphLabel = "↓", Graph2Label = "↑" };
            double down = 0;
            int shown = 0;
            foreach (RemoteNet n in s.Nets)
            {
                down += n.DownBps;
                if (shown++ >= 3) continue;
                net.Lines.Add(Line.Text(new Span(n.Name + "  ", T, true), new Span("since up ↓ " + Fmt.Bytes(n.DownTotal) + "  ↑ " + Fmt.Bytes(n.UpTotal), S)));
                net.Lines.Add(Line.Text(new Span(" ↓ ", Theme.Read, true), new Span(Pad(Rate(n.DownBps), 9), Theme.Read, true), new Span("   ↑ ", Theme.Write, true), new Span(Pad(Rate(n.UpBps), 9), Theme.Write, true)));
                net.Lines.Add(PatternLine(" ↓", n.Down));
                net.Lines.Add(PatternLine(" ↑", n.Up));
            }
            net.Big = Rate(down);
            net.Empty = "No network adapters.";
            cards.Add(net);

            if (s.Services.Count > 0)
            {
                List<RemoteService> featured = new List<RemoteService>(), system = new List<RemoteService>();
                foreach (RemoteService svc in s.Services)
                {
                    if (svc.Custom || svc.Failed) featured.Add(svc);
                    else system.Add(svc);
                }
                if (featured.Count > 0)
                {
                    int alive = 0, dead = 0;
                    foreach (RemoteService svc in featured) { if (svc.Alive) alive++; else if (!svc.Transitioning) dead++; }
                    Card sc = new Card
                    {
                        Key = "m." + h.Peer.Name + ".services",
                        Title = "Services",
                        Subtitle = h.Peer.Name + " · custom" + (system.Count > 0 ? " · +" + system.Count + " system" : ""),
                        Accent = dead > 0 ? Theme.Bad : Theme.Good,
                        Group = group + 3,
                        Big = alive + "/" + featured.Count,
                        BigNote = dead > 0 ? dead + " dead" : "alive"
                    };
                    foreach (RemoteService svc in featured)
                    {
                        Color col = svc.Alive ? Theme.Good : svc.Transitioning ? Theme.Warn : Theme.Bad;
                        List<Span> sp = new List<Span>
                        {
                            new Span("● ", col, true),
                            new Span(svc.Name + "  ", svc.Alive ? T : col, !svc.Alive),
                            new Span(svc.StatusText, col, !svc.Alive)
                        };
                        if (svc.Scope == "user") sp.Add(new Span("  user", D));
                        sc.Lines.Add(Line.Text(sp.ToArray()));
                    }
                    cards.Add(sc);
                }
                if (system.Count > 0)
                {
                    int sysAlive = 0, sysDead = 0;
                    foreach (RemoteService svc in system) { if (svc.Alive) sysAlive++; else if (!svc.Transitioning) sysDead++; }
                    Card sysc = new Card
                    {
                        Key = featured.Count > 0 ? "m." + h.Peer.Name + ".sysservices" : "m." + h.Peer.Name + ".services",
                        Title = featured.Count > 0 ? "System services" : "Services",
                        Subtitle = h.Peer.Name + " · systemd",
                        Accent = sysDead > 0 ? Theme.Bad : Theme.Good,
                        Group = group + 3,
                        Big = sysAlive.ToString(CultureInfo.InvariantCulture),
                        BigNote = sysDead > 0 ? sysDead + " dead" : "alive"
                    };
                    foreach (RemoteService svc in system)
                    {
                        Color col = svc.Alive ? Theme.Good : svc.Transitioning ? Theme.Warn : Theme.Bad;
                        sysc.Facts.Add(new Fact(svc.Name, svc.StatusText, col));
                    }
                    cards.Add(sysc);
                }
            }
            return cards;
        }

        internal static string ContainerNote(Peer p)
        {
            return "container" + (p.HostedOn.Length > 0 ? " on " + p.HostedOn : "");
        }

        // A Raspberry Pi's get_throttled bits: now (low 4) and since boot (16-19).
        internal static string PiPower(int bits, out Color color)
        {
            if ((bits & 0x1) != 0) { color = Theme.Bad; return "under-voltage"; }
            if ((bits & 0x4) != 0) { color = Theme.Bad; return "throttled"; }
            if ((bits & 0xA) != 0) { color = Theme.Warn; return (bits & 0x8) != 0 ? "hot, slowed" : "clock capped"; }
            if ((bits & 0x10000) != 0) { color = Theme.Warn; return "low voltage earlier"; }
            if ((bits & 0xE0000) != 0) { color = Theme.Warn; return "throttled earlier"; }
            color = Theme.Good;
            return "ok";
        }

        static string MachineHint(RemoteHost h)
        {
            if (h.Status.StartsWith("no SSH", StringComparison.Ordinal))
                return "No SSH (port 22 closed). To read it, turn on Tailscale SSH there: sudo tailscale set --ssh";
            if (h.Status.StartsWith("SSH is there", StringComparison.Ordinal))
                return "SSH is open, but none of your keys gets in. Add your public key there.";
            return h.Status.Length > 0 ? h.Status : "Connecting...";
        }

        // ---- header, uptime ----

        internal static DateTime BootTime { get { return DateTime.Now - TimeSpan.FromMilliseconds(Native.GetTickCount64()); } }

        internal sealed class Header : Control
        {
            readonly MainForm form;
            Font title = Theme.Ui(13f, FontStyle.Bold), small = Theme.Ui(9f), smallBold = Theme.Ui(9f, FontStyle.Bold);
            float zoom = 1f;
            int Z(float v) { return (int)Math.Round(v * Theme.Scale * zoom); }
            public const int BaseHeight = 64;

            // Follows the overview's zoom, so the header's text is as large as the cards'.
            public float Zoom
            {
                get { return zoom; }
                set
                {
                    zoom = value;
                    foreach (Font f in new[] { title, small, smallBold }) f.Dispose();
                    title = Theme.Ui(13f * zoom, FontStyle.Bold); small = Theme.Ui(9f * zoom); smallBold = Theme.Ui(9f * zoom, FontStyle.Bold);
                    Height = Z(BaseHeight);
                    Invalidate();
                }
            }
            public long ReadMs;
            internal MachineBar Machines;   // placed in the free space between the title and the admin state
            // for tests
            internal bool? DebugOverride = null;
            internal string BuildOverride = null;
            internal bool ShowBuildForTests, ShowDebugForTests, ShowTrackingForTests, ShowAdminForTests, ShowUpForTests, ShowTitleForTests;
            // the menu buttons at the right, left to right
            readonly string[] labels = { "Options ▾", "Help ▾" };
            readonly Rectangle[] boxes = new Rectangle[2];
            int hot = -1;

            ContextMenuStrip MenuOf(int i) { return i == 0 ? form.optionsMenu : form.helpMenu; }

            public Header(MainForm f)
            {
                form = f;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Bar;
                Cursor = Cursors.Default;
            }

            static void Span(int pad, int gap, int menuLeft, int menuGap,
                             bool showTitle, bool showDebug, bool showBuild, bool showUp, bool showAdmin, bool showTracking,
                             int titleW, int debugTitleW, int buildW, int upW, int adminLeft, int trackLeft,
                             out int from, out int to)
            {
                int leftW = showTitle ? (showDebug ? debugTitleW : titleW) + (showBuild ? buildW : 0) : 0;
                if (showUp && upW > leftW) leftW = upW;
                from = leftW > 0 ? pad + leftW + gap : pad;
                if (showAdmin && showTracking) to = Math.Min(adminLeft, trackLeft) - gap;
                else if (showAdmin) to = adminLeft - gap;
                else if (showTracking) to = trackLeft - gap;
                else to = menuLeft - menuGap;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(BackColor);
                int pad = Z(16), gap = Z(16), menuGap = Z(12);

                // right side: the menu buttons always stay
                int right = Width - pad;
                for (int i = labels.Length - 1; i >= 0; i--)
                {
                    Size hs = TextRenderer.MeasureText(g, labels[i], smallBold);
                    boxes[i] = new Rectangle(right - hs.Width - Z(12), (Height - Z(28)) / 2, hs.Width + Z(12), Z(28));
                    if (hot == i) using (SolidBrush b = new SolidBrush(Theme.CardHover)) g.FillRectangle(b, boxes[i]);
                    TextRenderer.DrawText(g, labels[i], smallBold, boxes[i], Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    right = boxes[i].X - Z(4);
                }
                int left = boxes[0].X - Z(18);

                bool isDebug = DebugOverride.HasValue ? DebugOverride.Value : App.IsDebug;
                string buildText = BuildOverride != null ? BuildOverride : (isDebug ? App.Build : "");
                DateTime boot = BootTime;
                string up = "PC up " + Fmt.Span(DateTime.Now - boot) + "  ·  since " + Fmt.When(boot);
                string state = form.admin ? "Administrator" : "Not administrator: no CPU temps, fans or disks";
                Color sc = form.admin ? Theme.Good : Theme.Warn;
                string tracking = "Tracking " + Fmt.Span(DateTime.Now - form.started) + (ReadMs > 0 ? "  ·  read in " + ReadMs + " ms" : "");

                Size titleSize = TextRenderer.MeasureText(g, App.Name, title);
                Size debugTitleSize = isDebug ? TextRenderer.MeasureText(g, App.Name + "  DEBUG", title) : titleSize;
                int buildW = (isDebug && buildText.Length > 0) ? TextRenderer.MeasureText(g, buildText, small).Width + Z(6) : 0;
                Size upSize = TextRenderer.MeasureText(g, up, small);
                Size ss = TextRenderer.MeasureText(g, state, smallBold);
                Size ts = TextRenderer.MeasureText(g, tracking, small);
                int sx = left - ss.Width, adminLeft = sx - Z(14), trackLeft = left - ts.Width;

                bool hasMachines = Machines != null && Machines.Visible;
                int needFull = hasMachines ? Machines.PreferredWidth(g) : 0;
                int needMin = hasMachines ? Machines.MinimumWidth(g) : 0;

                bool showBuild = isDebug && buildText.Length > 0;
                bool showDebug = isDebug;
                bool showTracking = true, showAdmin = true, showUp = true, showTitle = true;

                // Shed secondary header text first so the machine buttons stay visible on narrow or zoomed windows.
                int from, to;
                Span(pad, gap, boxes[0].X, menuGap, showTitle, showDebug, showBuild, showUp, showAdmin, showTracking,
                     titleSize.Width, debugTitleSize.Width, buildW, upSize.Width, adminLeft, trackLeft, out from, out to);
                if (to - from < needFull && showBuild)
                {
                    showBuild = false;
                    Span(pad, gap, boxes[0].X, menuGap, showTitle, showDebug, showBuild, showUp, showAdmin, showTracking,
                         titleSize.Width, debugTitleSize.Width, buildW, upSize.Width, adminLeft, trackLeft, out from, out to);
                }
                if (to - from < needFull && showDebug)
                {
                    showDebug = false;
                    Span(pad, gap, boxes[0].X, menuGap, showTitle, showDebug, showBuild, showUp, showAdmin, showTracking,
                         titleSize.Width, debugTitleSize.Width, buildW, upSize.Width, adminLeft, trackLeft, out from, out to);
                }
                if (to - from < needFull && showTracking)
                {
                    showTracking = false;
                    Span(pad, gap, boxes[0].X, menuGap, showTitle, showDebug, showBuild, showUp, showAdmin, showTracking,
                         titleSize.Width, debugTitleSize.Width, buildW, upSize.Width, adminLeft, trackLeft, out from, out to);
                }
                if (to - from < needFull && showAdmin)
                {
                    showAdmin = false;
                    Span(pad, gap, boxes[0].X, menuGap, showTitle, showDebug, showBuild, showUp, showAdmin, showTracking,
                         titleSize.Width, debugTitleSize.Width, buildW, upSize.Width, adminLeft, trackLeft, out from, out to);
                }
                if (to - from < needFull && showUp && upSize.Width > titleSize.Width)
                {
                    showUp = false;
                    Span(pad, gap, boxes[0].X, menuGap, showTitle, showDebug, showBuild, showUp, showAdmin, showTracking,
                         titleSize.Width, debugTitleSize.Width, buildW, upSize.Width, adminLeft, trackLeft, out from, out to);
                }
                if (to - from < needMin && showUp)
                {
                    showUp = false;
                    Span(pad, gap, boxes[0].X, menuGap, showTitle, showDebug, showBuild, showUp, showAdmin, showTracking,
                         titleSize.Width, debugTitleSize.Width, buildW, upSize.Width, adminLeft, trackLeft, out from, out to);
                }
                if (to - from < needMin && showTitle)
                {
                    showTitle = false;
                    Span(pad, gap, boxes[0].X, menuGap, showTitle, showDebug, showBuild, showUp, showAdmin, showTracking,
                         titleSize.Width, debugTitleSize.Width, buildW, upSize.Width, adminLeft, trackLeft, out from, out to);
                }
                ShowBuildForTests = showBuild; ShowDebugForTests = showDebug; ShowTrackingForTests = showTracking;
                ShowAdminForTests = showAdmin; ShowUpForTests = showUp; ShowTitleForTests = showTitle;

                if (showTitle)
                {
                    int ty = showUp ? Z(10) : (Height - titleSize.Height) / 2;
                    TextRenderer.DrawText(g, showDebug ? App.Name + "  DEBUG" : App.Name, title, new Point(pad, ty), Theme.Text, TextFormatFlags.NoPrefix);
                    if (showBuild) TextRenderer.DrawText(g, buildText, small, new Point(pad + debugTitleSize.Width + Z(6), ty + Z(7)), Theme.Warn, TextFormatFlags.NoPrefix);
                }
                if (showUp)
                    TextRenderer.DrawText(g, up, small, new Point(pad, showTitle ? Z(36) : (Height - upSize.Height) / 2), Theme.SubText, TextFormatFlags.NoPrefix);

                if (showAdmin)
                {
                    int ay = showTracking ? Z(12) : (Height - ss.Height) / 2;
                    using (SolidBrush b = new SolidBrush(sc)) g.FillEllipse(b, sx - Z(14), ay + ss.Height / 2 - Z(4), Z(8), Z(8));
                    TextRenderer.DrawText(g, state, smallBold, new Point(sx, ay), sc, TextFormatFlags.NoPrefix);
                }
                if (showTracking)
                    TextRenderer.DrawText(g, tracking, small, new Point(trackLeft, showAdmin ? Z(36) : (Height - ts.Height) / 2), Theme.Dim, TextFormatFlags.NoPrefix);

                if (Machines != null)
                {
                    Rectangle want = new Rectangle(from, (Height - Machines.Height) / 2, Math.Max(0, to - from), Machines.Height);
                    if (Machines.Bounds != want) Machines.Bounds = want;
                }
                using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                int h = HitTest(e.Location);
                if (h != hot) { hot = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            }

            int HitTest(Point p)
            {
                for (int i = 0; i < boxes.Length; i++) if (boxes[i].Contains(p)) return i;
                return -1;
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                if (hot >= 0) { hot = -1; Cursor = Cursors.Default; Invalidate(); }
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                int h = HitTest(e.Location);
                if (h < 0) return;
                ContextMenuStrip m = MenuOf(h);
                m.Show(this, new Point(boxes[h].Right - m.Width, boxes[h].Bottom));
            }
        }

        // ---- options menu: start with Windows ----
        // Whether the task exists is asked once at start (schtasks takes ~100 ms), off the window's
        // thread; the item follows each change. settings.txt keeps "startup=on" for the uninstaller.

        internal static Func<bool> StartupIsOn = Startup.IsOn;
        internal static Action<bool> SetStartup = delegate(bool on) { if (on) Startup.TurnOn(Application.ExecutablePath); else Startup.TurnOff(); };
        internal static Action RepairStartup = delegate { Startup.Repair(Application.ExecutablePath); };
        internal ToolStripMenuItem StartupItem;
        internal bool StartupBusy;

        void BuildMenus()
        {
            foreach (ContextMenuStrip m in new[] { optionsMenu, helpMenu })
            {
                m.Renderer = new ToolStripProfessionalRenderer(new DarkColors());
                m.BackColor = Theme.Card;
                m.ForeColor = Theme.Text;
                m.Font = Theme.Ui(9.5f);
            }
            StartupItem = new ToolStripMenuItem("Start with Windows", null, delegate { ToggleStartup(); });
            StartupItem.ToolTipText = "Starts the tracker when you sign in, as administrator, without asking.";
            StartupItem.Enabled = false;   // until we know
            if (!App.IsDebug) optionsMenu.Items.Add(StartupItem);   // the debug copy never starts with Windows
            optionsMenu.ShowItemToolTips = true;
            StartupItem.ForeColor = Theme.Text;
            ToolStripMenuItem alertsItem = new ToolStripMenuItem("Bandwidth alerts...", null, delegate { EditAlerts(); });
            alertsItem.ToolTipText = "Warns you when any app uses more network than you set.";
            alertsItem.ForeColor = Theme.Text;
            optionsMenu.Items.Add(alertsItem);
            ToolStripMenuItem watchdogItem = new ToolStripMenuItem("Internet health watchdog...", null, delegate { EditInternetWatchdog(); });
            watchdogItem.ToolTipText = "Checks YouTube, X and Netflix video CDNs for throttling while you're away.";
            watchdogItem.ForeColor = Theme.Text;
            optionsMenu.Items.Add(watchdogItem);
            ZoomFitItem = new ToolStripMenuItem("Fit overview to window", null, delegate { SetZoom(null); }) { Checked = ZoomFits, ForeColor = Theme.Text };
            ZoomFitItem.ToolTipText = "Ctrl + mouse wheel or Ctrl +/- to zoom. Ctrl+0 fits again.";
            optionsMenu.Items.Add(ZoomFitItem);
            optionsMenu.Items.Add(new ToolStripMenuItem("Reset overview layout", null,
                delegate { Dash.SetOrder(""); }) { ForeColor = Theme.Text });
            ShareItem = new ToolStripMenuItem("Share over Tailscale", null, delegate { SetShare(share == null, true); }) { ForeColor = Theme.Text };
            ShareItem.ToolTipText = "Lets your own devices on Tailscale see this PC's Overview.";
            optionsMenu.Items.Add(ShareItem);
            MinimizeToTrayItem = new ToolStripMenuItem("Minimize to tray", null, delegate
            {
                bool next = !MinimizeToTrayItem.Checked;
                MinimizeToTrayItem.Checked = next;
                if (Tray != null) Tray.SetMinimizeToTray(next);
            }) { Checked = Settings.Get("tray.minimize") != "off", ForeColor = Theme.Text };
            MinimizeToTrayItem.ToolTipText = "Hides the window into the system tray when minimized.";
            optionsMenu.Items.Add(MinimizeToTrayItem);
            Alerts.Load();
            Watchdog.Load();
            BuildAppMenu();
            BuildStartupMenu();
            BuildHelpMenu();
        }

        void BuildTray()
        {
            Tray = new TrayManager(Icon, new ToolStripProfessionalRenderer(new DarkColors()), TestMode);
            Tray.IsWindowVisible = delegate { return Visible && !InTray && WindowState != FormWindowState.Minimized; };
            Tray.RestoreWindowRequested += RestoreFromTray;
            Tray.ToggleWindowRequested += ToggleFromTray;
            Tray.EditBandwidthAlertsRequested += delegate { RestoreFromTray(); EditAlerts(); };
            Tray.EditWatchdogRequested += delegate { RestoreFromTray(); EditInternetWatchdog(); };
            Tray.CheckInternetNowRequested += delegate { RunWatchdogAsync(true); };
            Tray.MinimizeToTrayChanged += delegate(bool on) { if (MinimizeToTrayItem != null) MinimizeToTrayItem.Checked = on; };
            Tray.ToggleStartupRequested += ToggleStartup;
            Tray.CheckUpdateRequested += delegate { RestoreFromTray(); if (pendingRelease != null) AskAndUpdate(pendingRelease); else CheckForUpdate(true); };
            Tray.ExitRequested += delegate { Close(); };
            SyncTrayAlerts();
        }

        void SyncTrayAlerts()
        {
            if (Tray == null) return;
            bool watching = Alerts.On || Watchdog.Enabled;
            Tray.UpdateAlertConfig(watching, AlertSummary(), Watchdog.Enabled ? "every " + Watchdog.IntervalMinutes + " min" : "off");
        }

        void LoadStartupState()
        {
            StartupBusy = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool on = false;
                try
                {
                    on = StartupIsOn();
                    if (on && admin) RepairStartup();
                }
                catch (Exception ex) { Log.Write(ex); }
                Post(delegate { StartupBusy = false; ShowStartup(on); });
            });
        }

        void ShowStartup(bool on)
        {
            StartupItem.Checked = on;
            StartupItem.Enabled = true;
            if (Tray != null && Tray.StartupItem != null) { Tray.StartupItem.Checked = on; Tray.StartupItem.Enabled = true; }
            Settings.Set("startup", on ? "on" : "off");
        }

        internal void ToggleStartup()
        {
            if (StartupBusy) return;
            bool want = !StartupItem.Checked;
            if (want && !admin)
            {
                Tell("Start with Windows needs the tracker to run as administrator.");
                return;
            }
            StartupBusy = true;
            StartupItem.Enabled = false;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                Exception error = null;
                try { SetStartup(want); }
                catch (Exception ex) { error = ex; }
                Post(delegate
                {
                    StartupBusy = false;
                    if (error != null)
                    {
                        StartupItem.Enabled = true;
                        Tell("Could not " + (want ? "turn on" : "turn off") + " Start with Windows:\n" + error.Message);
                        return;
                    }
                    ShowStartup(want);
                });
            });
        }

        // ---- help menu ----

        void BuildHelpMenu()
        {
            updateItem = new ToolStripMenuItem("Check for updates", null, delegate
            {
                if (pendingRelease != null) AskAndUpdate(pendingRelease); else CheckForUpdate(true);
            });
            updateItem.Visible = !App.IsDebug;   // the debug copy follows the code, not releases
            helpMenu.Items.Add(updateItem);
            helpMenu.Items.Add(new ToolStripMenuItem("Open data folder", null, delegate
            {
                Directory.CreateDirectory(App.DataDir);
                Process.Start("explorer.exe", "\"" + App.DataDir + "\"");
            }));
            helpMenu.Items.Add(new ToolStripSeparator());
            helpMenu.Items.Add(new ToolStripMenuItem("About", null, delegate
            {
                Tell(App.Name + " v" + App.Version + "\n\nSensors: LibreHardwareMonitorLib (MPL 2.0). Licences of all libraries: THIRD-PARTY-NOTICES.txt next to the exe.\nCPU temperatures need administrator rights and the PawnIO driver.");
            }));
            foreach (ToolStripItem i in helpMenu.Items) i.ForeColor = Theme.Text;
        }

        sealed class DarkColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
            public override Color MenuItemSelected { get { return Theme.CardHover; } }
            public override Color MenuItemBorder { get { return Theme.Line; } }
            public override Color MenuBorder { get { return Theme.Line; } }
            public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
            public override Color SeparatorDark { get { return Theme.Line; } }
            public override Color SeparatorLight { get { return Theme.Card; } }
        }

        // ---- updates (Updater has the GitHub side) ----
        // A little after starting, then at most once a day, the app looks for a newer release and
        // shows the offer as a dialog. "Check for updates" looks at once. Tests answer through hooks.

        internal static Func<Updater.Release, string> AskUpdate = null;   // null: the update dialog
        internal static Action<string> Tell = delegate(string text) { MessageBox.Show(text, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Information); };
        internal static Func<string, bool> Confirm = delegate(string text)
        {
            return MessageBox.Show(text, App.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK;
        };
        internal static Action<string> RunHelper = Updater.LaunchHelper;
        internal static Action<string> OpenPage = delegate(string url) { Process.Start(url); };
        internal static string UpdateAppDir = Application.StartupPath;
        internal static bool RelaunchAfterUpdate = true, HelperVisible = true;
        Updater.Release pendingRelease;
        bool updateBusy;

        void AutoCheckForUpdate()
        {
            if (App.IsDebug || Updater.InSourceTree(UpdateAppDir) || Settings.Get("update.auto") == "off") return;
            long lastCheck;
            if (long.TryParse(Settings.Get("update.checked"), NumberStyles.Integer, CultureInfo.InvariantCulture, out lastCheck) &&
                DateTime.UtcNow.Ticks - lastCheck >= 0 && DateTime.UtcNow.Ticks - lastCheck < Updater.CheckEvery.Ticks) return;
            CheckForUpdate(false);
        }

        internal void CheckForUpdate(bool manual)
        {
            if (updateBusy)
            {
                if (manual) Tell("Already checking for an update.");
                return;
            }
            if (manual && Updater.InSourceTree(UpdateAppDir))
            {
                Tell("This copy runs from its source folder. Update it with git pull and build.ps1.");
                return;
            }
            updateBusy = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                Updater.Release r = null;
                Exception error = null;
                try { r = Updater.FetchLatest(); }
                catch (Exception ex) { error = ex; }
                Post(delegate { CheckDone(r, error, manual); });
            });
        }

        void CheckDone(Updater.Release r, Exception error, bool manual)
        {
            updateBusy = false;
            if (error != null)
            {
                if (manual) Tell("Could not check for updates:\n" + error.Message);
                else Log.Write(error);
                return;
            }
            if (r == null)
            {
                if (manual) Tell("No release has been published yet.");
                return;
            }
            Settings.Set("update.checked", DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
            if (!Updater.IsNewer(r.Tag, App.Version))
            {
                if (manual) Tell("You have the latest version (" + App.Version + ")." + (r.Notes.Length > 0 ? "\n\nWhat's new in " + App.Version + ":\n" + r.Notes : ""));
                return;
            }
            if (!manual && Settings.Get("update.skipped") == r.Tag) return;
            pendingRelease = r;
            updateItem.Text = "Update to version " + r.Version;
            if (Tray != null && Tray.UpdateItem != null) Tray.UpdateItem.Text = updateItem.Text;
            AskAndUpdate(r);
        }

        internal void AskAndUpdate(Updater.Release r)
        {
            string choice = AskUpdate != null ? AskUpdate(r) : AskWithDialog(r);
            if (choice == "later") return;
            pendingRelease = null;
            updateItem.Text = "Check for updates";
            if (Tray != null && Tray.UpdateItem != null) Tray.UpdateItem.Text = updateItem.Text;
            if (choice == "skip") Settings.Set("update.skipped", r.Tag);
            else if (choice == "update") StartUpdate(r);
        }

        string AskWithDialog(Updater.Release r)
        {
            using (UpdateDialog d = new UpdateDialog(r, Settings.Get("update.auto") != "off"))
            {
                d.Icon = Icon;
                d.ShowDialog(this);
                Settings.Set("update.auto", d.AutoCheck ? "on" : "off");
                return d.Choice;
            }
        }

        // An installed copy downloads and runs the installer. A portable copy is a folder of files
        // (the exe and its libraries), which the suite's helper cannot swap yet: it opens the
        // release page for the new zip.
        void StartUpdate(Updater.Release r)
        {
            if (!Updater.Installed(UpdateAppDir))
            {
                Tell("This is a portable copy. The release page opens: download " + Updater.PortableAsset + " and unzip it over this folder.");
                OpenPage(r.PageUrl);
                return;
            }
            Updater.Asset a = r.Find(Updater.SetupAsset);
            if (a == null) { Tell("Version " + r.Version + " has no " + Updater.SetupAsset + " to download."); return; }
            updateBusy = true;
            string folder = Path.Combine(Updater.UpdateFolder, Guid.NewGuid().ToString("N"));
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                MethodInvoker done;
                try
                {
                    string hash;
                    string path = Updater.DownloadSetup(r, folder, out hash);
                    done = delegate { InstallUpdate(r, folder, path, hash); };
                }
                catch (Exception ex)
                {
                    done = delegate { updateBusy = false; Tell("Could not download version " + r.Version + ":\n" + ex.Message); };
                }
                Post(done);
            });
        }

        void InstallUpdate(Updater.Release r, string folder, string setup, string hash)
        {
            updateBusy = false;
            if (!Confirm("Version " + r.Version + " is downloaded.\n\nThe tracker will close, update itself and start again."))
            {
                try { Directory.Delete(folder, true); } catch (Exception) { }
                return;
            }
            try
            {
                string script = Path.Combine(folder, "update.ps1");
                File.WriteAllText(script, Updater.HelperScript(Process.GetCurrentProcess().Id, UpdateAppDir, setup, null, r.Version, RelaunchAfterUpdate, HelperVisible, hash),
                                  new System.Text.UTF8Encoding(true));
                RunHelper(script);
            }
            catch (Exception ex)
            {
                Tell("Could not start the update:\n" + ex.Message);
                return;
            }
            Close();
        }

        // ---- window position ----

        void RestoreBounds_()
        {
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            Size size = new Size(Math.Min(Theme.Px(1180), work.Width - 40), Math.Min(Theme.Px(780), work.Height - 40));
            Rectangle r = new Rectangle(work.X + (work.Width - size.Width) / 2, work.Y + (work.Height - size.Height) / 2, size.Width, size.Height);
            string s = Settings.Get("window");
            bool max = false;
            if (s != null)
            {
                string[] p = s.Split(',');
                int x, y, w, h;
                if (p.Length >= 4 && int.TryParse(p[0], out x) && int.TryParse(p[1], out y) && int.TryParse(p[2], out w) && int.TryParse(p[3], out h))
                {
                    Rectangle saved = new Rectangle(x, y, w, h);
                    foreach (Screen sc in Screen.AllScreens)
                        if (sc.WorkingArea.IntersectsWith(new Rectangle(x + 40, y + 10, Math.Max(1, w - 80), 30))) { r = saved; break; }
                    max = p.Length >= 5 && p[4] == "1";
                }
            }
            Bounds = r;
            if (max) WindowState = FormWindowState.Maximized;
        }

        void SaveBounds()
        {
            Rectangle r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            bool max = InTray ? lastNormalState == FormWindowState.Maximized : WindowState == FormWindowState.Maximized;
            Settings.Set("window", r.X + "," + r.Y + "," + r.Width + "," + r.Height + "," + (max ? "1" : "0"));
        }
    }

    // The page switcher under the header.
    public sealed class TabBar : Control
    {
        public readonly List<string> Items = new List<string>();
        public event Action Changed;
        int selected, hot = -1;
        Font font = Theme.Ui(10f, FontStyle.Bold);
        float zoom = 1f;
        int Z(float v) { return (int)Math.Round(v * Theme.Scale * zoom); }
        public const int BaseHeight = 40;

        public float Zoom
        {
            get { return zoom; }
            set
            {
                zoom = value;
                font.Dispose();
                font = Theme.Ui(10f * zoom, FontStyle.Bold);
                Height = Z(BaseHeight);
                Invalidate();
            }
        }
        readonly List<Rectangle> boxes = new List<Rectangle>();

        public TabBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Back;
        }

        public int Selected
        {
            get { return selected; }
            set { if (value != selected && value >= 0 && value < Items.Count) { selected = value; Invalidate(); if (Changed != null) Changed(); } }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            boxes.Clear();
            int x = Z(10);
            for (int i = 0; i < Items.Count; i++)
            {
                Size s = TextRenderer.MeasureText(g, Items[i], font);
                Rectangle r = new Rectangle(x, 0, s.Width + Z(16), Height);
                boxes.Add(r);
                Color c = i == selected ? Theme.Text : i == hot ? Theme.Text : Theme.SubText;
                TextRenderer.DrawText(g, Items[i], font, r, c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (i == selected)
                    using (SolidBrush b = new SolidBrush(Theme.Cpu)) g.FillRectangle(b, r.X + Z(8), r.Bottom - Z(3), r.Width - Z(16), Z(3));
                x = r.Right + Z(4);
            }
        }

        int HitTest(Point p)
        {
            for (int i = 0; i < boxes.Count; i++) if (boxes[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitTest(e.Location);
            if (h != hot) { hot = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            int h = HitTest(e.Location);
            if (h >= 0) Selected = h;
        }
    }

    // The machine buttons under the header: this PC, then the others on Tailscale.
    public sealed class MachineBar : Control
    {
        public sealed class Item { public string Name = "", Label = ""; public Color Dot; public bool Dim, Container; }
        public event Action<string> Picked;
        List<Item> items = new List<Item>();
        string selected = "";
        int hot = -1;
        Font font = Theme.Ui(9.5f, FontStyle.Bold);
        float zoom = 1f;
        readonly List<Rectangle> boxes = new List<Rectangle>();
        public const int BaseHeight = 34;
        int Z(float v) { return (int)Math.Round(v * Theme.Scale * zoom); }

        public MachineBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bar;
        }

        public IList<Item> Items { get { return items; } }

        public float Zoom
        {
            get { return zoom; }
            set { zoom = value; font.Dispose(); font = Theme.Ui(9.5f * zoom, FontStyle.Bold); Height = Z(BaseHeight); Invalidate(); }
        }

        public string Selected { get { return selected; } set { selected = value ?? ""; Invalidate(); } }
        public bool Underline = true;

        public void SetItems(List<Item> list, string sel) { items = list; selected = sel ?? ""; Invalidate(); }

        readonly List<int> boxItem = new List<int>();   // which item each box is; -1: the "+N" button
        readonly List<int> hidden = new List<int>();

        // its width; startsContainers: the divider and "containers" go before it
        int ItemWidth(Graphics g, int i, bool startsContainers)
        {
            int w = TextRenderer.MeasureText(g, items[i].Label, font).Width + Z(7) + Z(26) + Z(6);
            if (startsContainers) w += Z(14) + TextRenderer.MeasureText(g, "containers", font).Width + Z(6);
            return w;
        }

        public int PreferredWidth(Graphics g)
        {
            int total = Z(10);
            for (int i = 0; i < items.Count; i++) total += ItemWidth(g, i, items[i].Container && (i == 0 || !items[i - 1].Container));
            return total;
        }

        // Enough for This PC, the picked machine (if different), and "+N" when others are folded away.
        public int MinimumWidth(Graphics g)
        {
            if (items.Count == 0) return 0;
            int full = PreferredWidth(g);
            int w = Z(10);
            int sel = items.FindIndex(delegate(Item it) { return it.Name == selected; });
            int shown = 0;
            if (items.Count > 0) { w += ItemWidth(g, 0, items[0].Container); shown++; }
            if (sel > 0) { w += ItemWidth(g, sel, items[sel].Container); shown++; }
            if (items.Count > shown) w += TextRenderer.MeasureText(g, "+" + items.Count, font).Width + Z(24);
            return Math.Min(full, w);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            boxes.Clear(); boxItem.Clear(); hidden.Clear();
            int dot = Z(7);
            // which fit: in order, the selected one always; the rest behind "+N"
            int total = PreferredWidth(g);
            bool[] show = new bool[items.Count];
            if (total <= Width) for (int i = 0; i < items.Count; i++) show[i] = true;
            else
            {
                int room = Width - Z(10) - TextRenderer.MeasureText(g, "+" + items.Count, font).Width - Z(24);
                int sel = items.FindIndex(delegate(Item it) { return it.Name == selected; });
                if (sel >= 0) { show[sel] = true; room -= ItemWidth(g, sel, items[sel].Container); }
                bool full = false, prev = false;
                for (int i = 0; i < items.Count; i++)
                {
                    if (i == sel) { prev = items[i].Container; continue; }
                    int w = ItemWidth(g, i, items[i].Container && !prev);
                    if (!full && w <= room) { show[i] = true; room -= w; prev = items[i].Container; }
                    else { full = true; hidden.Add(i); }
                }
            }
            int x = Z(10);
            bool prevContainer = false;
            for (int i = 0; i < items.Count; i++)
            {
                if (!show[i]) continue;
                Item it = items[i];
                bool startsContainers = it.Container && !prevContainer;
                prevContainer = it.Container;
                if (startsContainers)
                {
                    // the containers start here: a divider and a label
                    using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, x + Z(4), Z(8), x + Z(4), Height - Z(8));
                    x += Z(14);
                    Size ls = TextRenderer.MeasureText(g, "containers", font);
                    TextRenderer.DrawText(g, "containers", font, new Rectangle(x, 0, ls.Width, Height), Theme.Dim, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    x += ls.Width + Z(6);
                }
                Size s = TextRenderer.MeasureText(g, it.Label, font);
                Rectangle r = new Rectangle(x, Z(4), s.Width + dot + Z(26), Height - Z(8));
                boxes.Add(r); boxItem.Add(i);
                bool sel = it.Name == selected;
                if (sel || boxes.Count - 1 == hot) using (SolidBrush b = new SolidBrush(sel ? Theme.Card : Theme.CardHover)) g.FillRectangle(b, r);
                if (sel) using (Pen p = new Pen(Theme.Cpu)) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (SolidBrush b = new SolidBrush(it.Dot)) g.FillEllipse(b, r.X + Z(10), r.Y + (r.Height - dot) / 2, dot, dot);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
                Rectangle tr = new Rectangle(r.X + Z(10) + dot + Z(6), r.Y, s.Width + Z(4), r.Height);
                TextRenderer.DrawText(g, it.Label, font, tr, sel ? Theme.Text : it.Dim ? Theme.Dim : Theme.SubText, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                x = r.Right + Z(6);
            }
            if (hidden.Count > 0)
            {
                string more = "+" + hidden.Count;
                Size ms = TextRenderer.MeasureText(g, more, font);
                Rectangle r = new Rectangle(x, Z(4), ms.Width + Z(16), Height - Z(8));
                boxes.Add(r); boxItem.Add(-1);
                if (boxes.Count - 1 == hot) using (SolidBrush b = new SolidBrush(Theme.CardHover)) g.FillRectangle(b, r);
                TextRenderer.DrawText(g, more, font, r, Theme.SubText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            if (Underline) using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
        }

        // for tests: the names shown as buttons, and how many are behind "+N"
        public List<string> ShownForTests { get { List<string> r = new List<string>(); foreach (int i in boxItem) if (i >= 0) r.Add(items[i].Name); return r; } }
        public int HiddenForTests { get { return hidden.Count; } }

        int HitTest(Point p) { for (int i = 0; i < boxes.Count; i++) if (boxes[i].Contains(p)) return i; return -1; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitTest(e.Location);
            if (h != hot) { hot = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            int h = HitTest(e.Location);
            if (h < 0 || Picked == null) return;
            if (boxItem[h] >= 0) { Picked(items[boxItem[h]].Name); return; }
            // "+N": the ones that didn't fit, as a menu
            ContextMenuStrip m = new ContextMenuStrip { ShowImageMargin = false, BackColor = Theme.Card, ForeColor = Theme.Text, Font = font };
            foreach (int i in hidden)
            {
                string name = items[i].Name;
                m.Items.Add(new ToolStripMenuItem((items[i].Container ? "container  " : "") + items[i].Label, null, delegate { Picked(name); }) { ForeColor = items[i].Dim ? Theme.Dim : Theme.Text });
            }
            m.Closed += delegate { BeginInvoke((MethodInvoker)delegate { m.Dispose(); }); };
            m.Show(this, new Point(boxes[h].X, boxes[h].Bottom));
        }
    }

    sealed class DoubleBufferedPanel : Panel
    {
        public DoubleBufferedPanel() { DoubleBuffered = true; }
    }

    sealed class DoubleBufferedGrid : DataGridView
    {
        public DoubleBufferedGrid() { DoubleBuffered = true; }
    }
}
