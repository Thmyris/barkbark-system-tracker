// System tray icons and context menu: minimize to tray, plus optional live stat icons
// (temperatures, CPU/GPU/RAM/VRAM usage graphs & numbers, network graph/rate, and network alert
// status). Graph and text icon rasterization is adapted from System Informer's PhDrawGraphDirect
// (phlib/graph.c) and PhDrawTrayIconText (SystemInformer/notifico.c).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BarkBarkTracker
{
    public enum TrayStat
    {
        AppIcon,
        CpuGraph,
        CpuText,
        CpuTemp,
        GpuGraph,
        GpuText,
        GpuTemp,
        RamGraph,
        RamText,
        VramGraph,
        VramText,
        NetGraph,
        NetText,
        NetAlerts
    }

    public sealed class TrayAlertEntry
    {
        public DateTime Time;
        public string Source = "";   // "Bandwidth" or "Internet"
        public string Summary = "";
    }

    public sealed class TrayStatDef
    {
        public readonly TrayStat Stat;
        public readonly string Key;
        public readonly string Label;
        public TrayStatDef(TrayStat stat, string key, string label) { Stat = stat; Key = key; Label = label; }
    }

    // Pure bitmap rendering for 16x16..32x32 tray icons (DPI-aware). Kept stateless so tests can
    // exercise every icon style directly without touching the Windows shell.
    public static class TrayIconRenderer
    {
        const int SM_CXSMICON = 49;
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] internal static extern bool DestroyIcon(IntPtr hIcon);

        public static int IconSize()
        {
            int s = GetSystemMetrics(SM_CXSMICON);
            return s >= 16 && s <= 64 ? s : 16;
        }

        // System Informer's PhHalveColorBrightness: half brightness for the filled area under a graph line.
        public static Color HalveBrightness(Color c)
        {
            return Color.FromArgb(255, c.R >> 1, c.G >> 1, c.B >> 1);
        }

        // Right-to-left scrolling history graph, ported from System Informer's PhDrawGraphDirect
        // (step = 2 pixels per sample, bright top outline + halved-brightness fill, optional stacked
        // second series for dual metrics like Network Down + Up).
        // line1/line2 are oldest-first (like Dashboard.History); values are normalized to [0..maxValue].
        public static Bitmap DrawGraph(int size, float[] line1, float[] line2, Color color1, Color color2, float maxValue)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            Color back = Color.FromArgb(255, 0x10, 0x11, 0x13);
            Color border = Color.FromArgb(255, 0x2A, 0x2C, 0x31);
            Color fill1 = HalveBrightness(color1);
            Color fill2 = HalveBrightness(color2);
            bool has2 = line2 != null && line2.Length > 0;
            if (maxValue <= 0) maxValue = 100f;

            // LockBits for fast, exact pixel rasterization (no GDI+ anti-alias blur at 16x16).
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int[] px = new int[size * size];
                int backArgb = back.ToArgb();
                int borderArgb = border.ToArgb();
                int line1Argb = color1.ToArgb();
                int fill1Argb = fill1.ToArgb();
                int line2Argb = color2.ToArgb();
                int fill2Argb = fill2.ToArgb();

                for (int i = 0; i < px.Length; i++) px[i] = backArgb;

                // Inner plot area leaves a 1px dark border so the graph is legible on both dark & light taskbars.
                int innerW = Math.Max(2, size - 2);
                int innerH = Math.Max(2, size - 2);
                int step = size >= 24 ? 2 : 2;
                int count1 = line1 != null ? line1.Length : 0;
                int count2 = has2 ? line2.Length : 0;

                Func<int, float> sample1 = delegate(int age)
                {
                    int idx = count1 - 1 - age;
                    if (idx < 0 || idx >= count1) return 0f;
                    float v = line1[idx];
                    return float.IsNaN(v) || v < 0 ? 0f : v;
                };
                Func<int, float> sample2 = delegate(int age)
                {
                    int idx = count2 - 1 - age;
                    if (idx < 0 || idx >= count2) return 0f;
                    float v = line2[idx];
                    return float.IsNaN(v) || v < 0 ? 0f : v;
                };

                Func<float, int> toHeight = delegate(float v)
                {
                    float norm = v / maxValue;
                    if (norm < 0f) norm = 0f;
                    if (norm > 1f) norm = 1f;
                    int h = (int)Math.Round(norm * (innerH - 1));
                    if (v > 0 && h == 0) h = 1;   // show faint activity instead of flat zero
                    return h;
                };

                int dataIndex = 0;
                bool intermediate = false;
                int h1_i = toHeight(sample1(0));
                int h2_i = has2 ? toHeight(sample1(0) + sample2(0)) : h1_i;
                int h1_o = h1_i, h2_o = h2_i;
                int h1_left = h1_i, h2_left = h2_i;

                for (int ix = innerW - 1; ix >= 0; ix--)
                {
                    int h1, h2;
                    if (!intermediate)
                    {
                        h1_o = h1_i;
                        h2_o = h2_i;
                        dataIndex++;
                        float v1 = sample1(dataIndex);
                        float v2 = has2 ? sample2(dataIndex) : 0f;
                        h1_i = toHeight(v1);
                        h2_i = has2 ? toHeight(v1 + v2) : h1_i;
                        h1 = h1_o;
                        h1_left = (h1_i + h1_o) / 2;
                        h2 = h2_o;
                        h2_left = (h2_i + h2_o) / 2;
                    }
                    else
                    {
                        h1 = h1_left;
                        h1_left = h1_i;
                        h2 = h2_left;
                        h2_left = h2_i;
                    }
                    if (step > 1) intermediate = !intermediate;

                    int x = ix + 1;
                    int bottom = size - 2;
                    // Fill series 1 (bottom)
                    for (int k = 0; k < h1; k++)
                    {
                        int y = bottom - k;
                        if (y >= 1 && y <= bottom) px[y * size + x] = fill1Argb;
                    }
                    if (h1 > 0)
                    {
                        int y = bottom - h1;
                        if (y >= 1 && y <= bottom) px[y * size + x] = line1Argb;
                    }
                    // Fill stacked series 2 (above series 1)
                    if (has2 && h2 > h1)
                    {
                        for (int k = h1; k < h2; k++)
                        {
                            int y = bottom - k;
                            if (y >= 1 && y <= bottom) px[y * size + x] = fill2Argb;
                        }
                        int y2 = bottom - h2;
                        if (y2 >= 1 && y2 <= bottom) px[y2 * size + x] = line2Argb;
                    }
                }

                // 1px border
                for (int x = 0; x < size; x++) { px[x] = borderArgb; px[(size - 1) * size + x] = borderArgb; }
                for (int y = 0; y < size; y++) { px[y * size] = borderArgb; px[y * size + (size - 1)] = borderArgb; }

                Marshal.Copy(px, 0, data.Scan0, px.Length);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return bmp;
        }

        // Crisp centered text tray icon, adapted from System Informer's PhDrawTrayIconText.
        // When degree is true and the number is 1-2 chars, draws a tiny degree dot in the top-right
        // corner so temperature icons are instantly distinguishable from percentage icons.
        public static Bitmap DrawText(int size, string text, Color color, bool degree)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            if (string.IsNullOrEmpty(text)) text = "-";
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(255, 0x10, 0x11, 0x13));
                using (Pen border = new Pen(Color.FromArgb(255, 0x2A, 0x2C, 0x31)))
                    g.DrawRectangle(border, 0, 0, size - 1, size - 1);

                g.TextRenderingHint = size >= 24 ? TextRenderingHint.AntiAliasGridFit : TextRenderingHint.SingleBitPerPixelGridFit;
                float fontPx = text.Length >= 3 ? size * 0.50f : size * 0.64f;
                using (Font f = new Font("Tahoma", Math.Max(6f, fontPx), FontStyle.Bold, GraphicsUnit.Pixel))
                using (SolidBrush br = new SolidBrush(color))
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap | StringFormatFlags.NoClip))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    float xOff = degree && text.Length <= 2 ? -Math.Max(1f, size * 0.06f) : 0f;
                    g.DrawString(text, f, br, new RectangleF(xOff, 0.5f, size, size), sf);
                }

                if (degree && text.Length <= 2)
                {
                    int d = Math.Max(2, size / 7);
                    int dx = size - d - Math.Max(1, size / 10);
                    int dy = Math.Max(2, size / 8);
                    using (Pen p = new Pen(color, Math.Max(1f, size / 16f)))
                        g.DrawEllipse(p, dx, dy, d, d);
                }
            }
            return bmp;
        }

        // Network alert status badge: red/amber count when alerts are active, green dot when watching,
        // dim grey dot when no alerts/watchdog are enabled.
        public static Bitmap DrawAlertBadge(int size, int alertCount, bool watching)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.FromArgb(255, 0x10, 0x11, 0x13));
                Color border = alertCount > 0 ? Theme.Bad : Color.FromArgb(255, 0x2A, 0x2C, 0x31);
                using (Pen bp = new Pen(border))
                    g.DrawRectangle(bp, 0, 0, size - 1, size - 1);

                if (alertCount > 0)
                {
                    int pad = Math.Max(2, size / 8);
                    using (SolidBrush br = new SolidBrush(Theme.Bad))
                        g.FillEllipse(br, pad, pad, size - pad * 2 - 1, size - pad * 2 - 1);
                    string label = alertCount > 9 ? "!" : alertCount.ToString(CultureInfo.InvariantCulture);
                    g.TextRenderingHint = size >= 24 ? TextRenderingHint.AntiAliasGridFit : TextRenderingHint.SingleBitPerPixelGridFit;
                    using (Font f = new Font("Tahoma", Math.Max(7f, size * 0.56f), FontStyle.Bold, GraphicsUnit.Pixel))
                    using (SolidBrush tb = new SolidBrush(Color.White))
                    using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap | StringFormatFlags.NoClip))
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        g.DrawString(label, f, tb, new RectangleF(0, 0.5f, size, size), sf);
                    }
                }
                else
                {
                    // Quiet status dot: green when watching, dim when off.
                    Color dot = watching ? Theme.Good : Theme.Dim;
                    int r = Math.Max(4, size / 3);
                    int off = (size - r) / 2;
                    using (SolidBrush br = new SolidBrush(dot))
                        g.FillEllipse(br, off, off, r, r);
                }
            }
            return bmp;
        }

        // Convert a Bitmap to an owned Icon without leaking the intermediate Win32 HICON handle.
        public static Icon ToIcon(Bitmap bmp)
        {
            IntPtr hIcon = bmp.GetHicon();
            try
            {
                using (Icon temp = Icon.FromHandle(hIcon))
                    return (Icon)temp.Clone();
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }
    }

    // Owns the NotifyIcons, their shared dark ContextMenuStrip, enabled-icon persistence, and
    // recent network alert tracking.
    public sealed class TrayManager : IDisposable
    {
        public static readonly TrayStatDef[] AllDefs =
        {
            new TrayStatDef(TrayStat.AppIcon,   "app",       "App icon"),
            new TrayStatDef(TrayStat.CpuGraph,  "cpugraph",  "CPU usage (graph)"),
            new TrayStatDef(TrayStat.CpuText,   "cputext",   "CPU usage (text)"),
            new TrayStatDef(TrayStat.CpuTemp,   "cputemp",   "CPU temperature (°C)"),
            new TrayStatDef(TrayStat.GpuGraph,  "gpugraph",  "GPU usage (graph)"),
            new TrayStatDef(TrayStat.GpuText,   "gputext",   "GPU usage (text)"),
            new TrayStatDef(TrayStat.GpuTemp,   "gputemp",   "GPU temperature (°C)"),
            new TrayStatDef(TrayStat.RamGraph,  "ramgraph",  "RAM usage (graph)"),
            new TrayStatDef(TrayStat.RamText,   "ramtext",   "RAM usage (text)"),
            new TrayStatDef(TrayStat.VramGraph, "vramgraph", "VRAM usage (graph)"),
            new TrayStatDef(TrayStat.VramText,  "vramtext",  "VRAM usage (text)"),
            new TrayStatDef(TrayStat.NetGraph,  "netgraph",  "Network (graph)"),
            new TrayStatDef(TrayStat.NetText,   "nettext",   "Network (text)"),
            new TrayStatDef(TrayStat.NetAlerts, "netalerts", "Network alerts"),
        };

        readonly Icon appIcon;
        readonly bool headless;
        readonly Dictionary<TrayStat, NotifyIcon> icons = new Dictionary<TrayStat, NotifyIcon>();
        readonly Dictionary<TrayStat, ToolStripMenuItem> statMenuItems = new Dictionary<TrayStat, ToolStripMenuItem>();
        readonly HashSet<TrayStat> enabled = new HashSet<TrayStat>();

        // Histories for tray-only graphs (VRAM %); others are read from the latest Snapshot/History.
        readonly History vramPctHistory = new History();
        readonly History gpuLoadHistory = new History();
        readonly History cpuLoadHistory = new History();
        readonly History ramPctHistory = new History();
        readonly History netDownHistory = new History();
        readonly History netUpHistory = new History();

        Snapshot lastSnap;
        double lastNetDown, lastNetUp;
        readonly List<TrayAlertEntry> recentAlerts = new List<TrayAlertEntry>();
        int unreadAlerts;
        bool alertsWatching;
        string bandwidthSummary = "off";
        string watchdogSummary = "off";

        public readonly ContextMenuStrip Menu = new ContextMenuStrip();
        public ToolStripMenuItem ShowHideItem { get; private set; }
        public ToolStripMenuItem SummaryCpuGpuItem { get; private set; }
        public ToolStripMenuItem SummaryMemNetItem { get; private set; }
        public ToolStripMenuItem IconsSubMenu { get; private set; }
        public ToolStripMenuItem AlertsSubMenu { get; private set; }
        public ToolStripMenuItem BandwidthItem { get; private set; }
        public ToolStripMenuItem WatchdogItem { get; private set; }
        public ToolStripMenuItem CheckInternetItem { get; private set; }
        public ToolStripMenuItem ClearAlertsItem { get; private set; }
        public ToolStripMenuItem MinimizeToTrayItem { get; private set; }
        public ToolStripMenuItem StartupItem { get; private set; }
        public ToolStripMenuItem UpdateItem { get; private set; }
        public ToolStripMenuItem ExitItem { get; private set; }

        public event Action ToggleWindowRequested;
        public event Action RestoreWindowRequested;
        public event Action EditBandwidthAlertsRequested;
        public event Action EditWatchdogRequested;
        public event Action CheckInternetNowRequested;
        public event Action<bool> MinimizeToTrayChanged;
        public event Action ToggleStartupRequested;
        public event Action CheckUpdateRequested;
        public event Action ExitRequested;

        public Func<bool> IsWindowVisible = delegate { return true; };

        public bool MinimizeToTray { get; private set; }
        public int UnreadAlertCount { get { return unreadAlerts; } }
        public IList<TrayAlertEntry> RecentAlerts { get { return recentAlerts; } }

        public TrayManager(Icon baseIcon, ToolStripProfessionalRenderer menuRenderer, bool headless)
        {
            appIcon = baseIcon;
            this.headless = headless;
            LoadSettings();
            BuildMenu(menuRenderer);
            SyncIcons();
        }

        void LoadSettings()
        {
            MinimizeToTray = Settings.Get("tray.minimize") != "off";
            enabled.Clear();
            string saved = Settings.Get("tray.icons");
            if (saved != null)
            {
                foreach (string part in saved.Split(','))
                {
                    string k = part.Trim();
                    foreach (TrayStatDef def in AllDefs)
                        if (string.Equals(def.Key, k, StringComparison.OrdinalIgnoreCase))
                            enabled.Add(def.Stat);
                }
            }
            if (enabled.Count == 0) enabled.Add(TrayStat.AppIcon);
        }

        void SaveEnabled()
        {
            List<string> keys = new List<string>();
            foreach (TrayStatDef def in AllDefs)
                if (enabled.Contains(def.Stat)) keys.Add(def.Key);
            Settings.Set("tray.icons", string.Join(",", keys.ToArray()));
        }

        public void SetMinimizeToTray(bool on)
        {
            MinimizeToTray = on;
            if (MinimizeToTrayItem != null) MinimizeToTrayItem.Checked = on;
            Settings.Set("tray.minimize", on ? "on" : "off");
        }

        public bool IsEnabled(TrayStat stat) { return enabled.Contains(stat); }

        public void SetEnabled(TrayStat stat, bool on)
        {
            if (on) enabled.Add(stat);
            else enabled.Remove(stat);
            // Never leave the user with zero tray icons when minimized to tray.
            if (enabled.Count == 0) enabled.Add(TrayStat.AppIcon);
            SaveEnabled();
            SyncMenuChecks();
            SyncIcons();
            RefreshIcons();
        }

        public void Toggle(TrayStat stat) { SetEnabled(stat, !IsEnabled(stat)); }

        void BuildMenu(ToolStripProfessionalRenderer renderer)
        {
            Menu.Renderer = renderer;
            Menu.BackColor = Theme.Card;
            Menu.ForeColor = Theme.Text;
            Menu.Font = Theme.Ui(9.5f);

            ShowHideItem = new ToolStripMenuItem("Show " + App.Name, null, delegate { if (ToggleWindowRequested != null) ToggleWindowRequested(); });
            ShowHideItem.Font = Theme.Ui(9.5f, FontStyle.Bold);
            ShowHideItem.ForeColor = Theme.Text;
            Menu.Items.Add(ShowHideItem);

            Menu.Items.Add(new ToolStripSeparator());

            SummaryCpuGpuItem = new ToolStripMenuItem("CPU – · GPU –") { Enabled = false, ForeColor = Theme.SubText };
            SummaryMemNetItem = new ToolStripMenuItem("RAM – · VRAM – · Net –") { Enabled = false, ForeColor = Theme.SubText };
            Menu.Items.Add(SummaryCpuGpuItem);
            Menu.Items.Add(SummaryMemNetItem);

            Menu.Items.Add(new ToolStripSeparator());

            IconsSubMenu = new ToolStripMenuItem("Tray icons") { ForeColor = Theme.Text };
            StyleDropDown(IconsSubMenu.DropDown, renderer);
            foreach (TrayStatDef def in AllDefs)
            {
                TrayStat st = def.Stat;
                ToolStripMenuItem item = new ToolStripMenuItem(def.Label, null, delegate { Toggle(st); }) { ForeColor = Theme.Text };
                statMenuItems[st] = item;
                IconsSubMenu.DropDownItems.Add(item);
                if (st == TrayStat.AppIcon || st == TrayStat.CpuTemp || st == TrayStat.GpuTemp || st == TrayStat.VramText || st == TrayStat.NetText)
                    IconsSubMenu.DropDownItems.Add(new ToolStripSeparator());
            }
            Menu.Items.Add(IconsSubMenu);

            AlertsSubMenu = new ToolStripMenuItem("Network alerts") { ForeColor = Theme.Text };
            StyleDropDown(AlertsSubMenu.DropDown, renderer);
            BandwidthItem = new ToolStripMenuItem("Bandwidth alerts...", null, delegate { if (EditBandwidthAlertsRequested != null) EditBandwidthAlertsRequested(); }) { ForeColor = Theme.Text };
            WatchdogItem = new ToolStripMenuItem("Internet health watchdog...", null, delegate { if (EditWatchdogRequested != null) EditWatchdogRequested(); }) { ForeColor = Theme.Text };
            CheckInternetItem = new ToolStripMenuItem("Check internet health now", null, delegate { if (CheckInternetNowRequested != null) CheckInternetNowRequested(); }) { ForeColor = Theme.Text };
            ClearAlertsItem = new ToolStripMenuItem("Clear alert badge", null, delegate { ClearAlerts(); }) { ForeColor = Theme.Text };
            Menu.Items.Add(AlertsSubMenu);

            Menu.Items.Add(new ToolStripSeparator());

            MinimizeToTrayItem = new ToolStripMenuItem("Minimize to tray", null, delegate
            {
                bool next = !MinimizeToTray;
                SetMinimizeToTray(next);
                if (MinimizeToTrayChanged != null) MinimizeToTrayChanged(next);
            }) { Checked = MinimizeToTray, ForeColor = Theme.Text };
            Menu.Items.Add(MinimizeToTrayItem);

            StartupItem = new ToolStripMenuItem("Start with Windows", null, delegate { if (ToggleStartupRequested != null) ToggleStartupRequested(); }) { ForeColor = Theme.Text, Visible = !App.IsDebug };
            Menu.Items.Add(StartupItem);

            UpdateItem = new ToolStripMenuItem("Check for updates", null, delegate { if (CheckUpdateRequested != null) CheckUpdateRequested(); }) { ForeColor = Theme.Text, Visible = !App.IsDebug };
            Menu.Items.Add(UpdateItem);

            Menu.Items.Add(new ToolStripSeparator());

            ExitItem = new ToolStripMenuItem("Exit", null, delegate { if (ExitRequested != null) ExitRequested(); }) { ForeColor = Theme.Text };
            Menu.Items.Add(ExitItem);

            Menu.Opening += delegate { RefreshMenuBeforeOpen(); };
            SyncMenuChecks();
            RebuildAlertsSubMenu();
        }

        static void StyleDropDown(ToolStripDropDown dd, ToolStripProfessionalRenderer renderer)
        {
            dd.Renderer = renderer;
            dd.BackColor = Theme.Card;
            dd.ForeColor = Theme.Text;
            dd.Font = Theme.Ui(9.5f);
        }

        void SyncMenuChecks()
        {
            foreach (KeyValuePair<TrayStat, ToolStripMenuItem> kv in statMenuItems)
                kv.Value.Checked = enabled.Contains(kv.Key);
        }

        public void RefreshMenuBeforeOpen()
        {
            bool vis = IsWindowVisible != null && IsWindowVisible();
            ShowHideItem.Text = (vis ? "Hide to tray" : "Show " + App.Name);
            SummaryCpuGpuItem.Text = FormatCpuGpuLine();
            SummaryMemNetItem.Text = FormatMemNetLine();
            SyncMenuChecks();
            RebuildAlertsSubMenu();
        }

        void RebuildAlertsSubMenu()
        {
            AlertsSubMenu.DropDownItems.Clear();
            BandwidthItem.Text = "Bandwidth alerts (" + bandwidthSummary + ")...";
            WatchdogItem.Text = "Internet watchdog (" + watchdogSummary + ")...";
            AlertsSubMenu.DropDownItems.Add(BandwidthItem);
            AlertsSubMenu.DropDownItems.Add(WatchdogItem);
            AlertsSubMenu.DropDownItems.Add(CheckInternetItem);

            if (recentAlerts.Count > 0)
            {
                AlertsSubMenu.DropDownItems.Add(new ToolStripSeparator());
                int show = Math.Min(5, recentAlerts.Count);
                for (int i = 0; i < show; i++)
                {
                    TrayAlertEntry e = recentAlerts[i];
                    string text = e.Time.ToString("HH:mm:ss") + " " + e.Source + ": " + e.Summary;
                    if (text.Length > 64) text = text.Substring(0, 61) + "...";
                    AlertsSubMenu.DropDownItems.Add(new ToolStripMenuItem(text) { Enabled = false, ForeColor = Theme.Warn });
                }
            }
            if (unreadAlerts > 0)
            {
                AlertsSubMenu.DropDownItems.Add(new ToolStripSeparator());
                ClearAlertsItem.Text = "Clear alert badge (" + unreadAlerts + ")";
                AlertsSubMenu.DropDownItems.Add(ClearAlertsItem);
            }
            AlertsSubMenu.Text = unreadAlerts > 0 ? "Network alerts (" + unreadAlerts + ")" : "Network alerts";
            AlertsSubMenu.ForeColor = unreadAlerts > 0 ? Theme.Bad : Theme.Text;
        }

        void SyncIcons()
        {
            foreach (TrayStatDef def in AllDefs)
            {
                TrayStat st = def.Stat;
                bool want = enabled.Contains(st);
                NotifyIcon ni;
                if (want && !icons.TryGetValue(st, out ni))
                {
                    ni = new NotifyIcon { ContextMenuStrip = Menu, Icon = appIcon, Text = ClipTip(App.Name) };
                    ni.MouseClick += delegate(object s, MouseEventArgs e)
                    {
                        if (e.Button == MouseButtons.Left && RestoreWindowRequested != null) RestoreWindowRequested();
                    };
                    ni.DoubleClick += delegate
                    {
                        if (RestoreWindowRequested != null) RestoreWindowRequested();
                    };
                    if (!headless) ni.Visible = true;
                    icons[st] = ni;
                }
                else if (!want && icons.TryGetValue(st, out ni))
                {
                    DisposeIcon(ni);
                    icons.Remove(st);
                }
            }
        }

        public void UpdateSnapshot(Snapshot s)
        {
            if (s == null) return;
            lastSnap = s;
            cpuLoadHistory.Add(s.CpuLoad);
            float? ramPct = s.RamUsedGb.HasValue && s.RamTotalGb.HasValue && s.RamTotalGb.Value > 0
                ? s.RamUsedGb.Value / s.RamTotalGb.Value * 100f : (float?)null;
            ramPctHistory.Add(ramPct);

            GpuFigures gpu = PrimaryGpu(s);
            gpuLoadHistory.Add(gpu != null ? gpu.Load : null);
            float? vramPct = gpu != null && gpu.VramUsedMb.HasValue && gpu.VramTotalMb.HasValue && gpu.VramTotalMb.Value > 0
                ? gpu.VramUsedMb.Value / gpu.VramTotalMb.Value * 100f : (float?)null;
            vramPctHistory.Add(vramPct);

            if (s.NetDownBps.HasValue && lastNetDown == 0 && lastNetUp == 0)
            {
                lastNetDown = s.NetDownBps.Value;
                lastNetUp = s.NetUpBps ?? 0;
            }
            RefreshIcons();
        }

        public void UpdateNetwork(double downBps, double upBps)
        {
            lastNetDown = Math.Max(0, downBps);
            lastNetUp = Math.Max(0, upBps);
            netDownHistory.Add((float)lastNetDown);
            netUpHistory.Add((float)lastNetUp);
            if (icons.ContainsKey(TrayStat.NetGraph)) UpdateSingleIcon(TrayStat.NetGraph, icons[TrayStat.NetGraph]);
            if (icons.ContainsKey(TrayStat.NetText)) UpdateSingleIcon(TrayStat.NetText, icons[TrayStat.NetText]);
        }

        public void UpdateAlertConfig(bool watching, string bwSummary, string wdSummary)
        {
            alertsWatching = watching;
            bandwidthSummary = string.IsNullOrEmpty(bwSummary) ? "off" : bwSummary;
            watchdogSummary = string.IsNullOrEmpty(wdSummary) ? "off" : wdSummary;
            if (icons.ContainsKey(TrayStat.NetAlerts)) UpdateSingleIcon(TrayStat.NetAlerts, icons[TrayStat.NetAlerts]);
        }

        public void RecordAlert(string source, string summary)
        {
            recentAlerts.Insert(0, new TrayAlertEntry { Time = DateTime.Now, Source = source ?? "Alert", Summary = summary ?? "" });
            if (recentAlerts.Count > 20) recentAlerts.RemoveRange(20, recentAlerts.Count - 20);
            unreadAlerts++;
            if (icons.ContainsKey(TrayStat.NetAlerts)) UpdateSingleIcon(TrayStat.NetAlerts, icons[TrayStat.NetAlerts]);
        }

        public void ClearAlerts()
        {
            unreadAlerts = 0;
            if (icons.ContainsKey(TrayStat.NetAlerts)) UpdateSingleIcon(TrayStat.NetAlerts, icons[TrayStat.NetAlerts]);
        }

        public void RefreshIcons()
        {
            foreach (KeyValuePair<TrayStat, NotifyIcon> kv in icons)
                UpdateSingleIcon(kv.Key, kv.Value);
        }

        void UpdateSingleIcon(TrayStat stat, NotifyIcon ni)
        {
            ni.Text = ClipTip(TooltipFor(stat));
            if (stat == TrayStat.AppIcon)
            {
                if (ni.Icon != appIcon)
                {
                    Icon old = ni.Icon;
                    ni.Icon = appIcon;
                    if (old != null && old != appIcon) old.Dispose();
                }
                return;
            }
            using (Bitmap bmp = RenderStatBitmap(stat, TrayIconRenderer.IconSize()))
            {
                Icon next = TrayIconRenderer.ToIcon(bmp);
                Icon old = ni.Icon;
                ni.Icon = next;
                if (old != null && old != appIcon) old.Dispose();
            }
        }

        public Bitmap RenderStatBitmap(TrayStat stat, int size)
        {
            Snapshot s = lastSnap;
            GpuFigures gpu = PrimaryGpu(s);
            switch (stat)
            {
                case TrayStat.CpuGraph:
                    return TrayIconRenderer.DrawGraph(size, ToArray(cpuLoadHistory), null, Theme.Cpu, Color.Empty, 100f);
                case TrayStat.CpuText:
                    return TrayIconRenderer.DrawText(size, s != null && s.CpuLoad.HasValue ? Math.Round(s.CpuLoad.Value).ToString(CultureInfo.InvariantCulture) : "-",
                        Theme.LoadColor(s != null ? s.CpuLoad : null, Theme.Cpu), false);
                case TrayStat.CpuTemp:
                    return TrayIconRenderer.DrawText(size, s != null && s.CpuTemp.HasValue ? Math.Round(s.CpuTemp.Value).ToString(CultureInfo.InvariantCulture) : "-",
                        TempIconColor(s != null ? s.CpuTemp : null, Theme.Cpu), true);
                case TrayStat.GpuGraph:
                    return TrayIconRenderer.DrawGraph(size, ToArray(gpuLoadHistory), null, Theme.Gpu, Color.Empty, 100f);
                case TrayStat.GpuText:
                    return TrayIconRenderer.DrawText(size, gpu != null && gpu.Load.HasValue ? Math.Round(gpu.Load.Value).ToString(CultureInfo.InvariantCulture) : "-",
                        Theme.LoadColor(gpu != null ? gpu.Load : null, Theme.Gpu), false);
                case TrayStat.GpuTemp:
                    return TrayIconRenderer.DrawText(size, gpu != null && gpu.Temp.HasValue ? Math.Round(gpu.Temp.Value).ToString(CultureInfo.InvariantCulture) : "-",
                        TempIconColor(gpu != null ? gpu.Temp : null, Theme.Gpu), true);
                case TrayStat.RamGraph:
                    return TrayIconRenderer.DrawGraph(size, ToArray(ramPctHistory), null, Theme.Ram, Color.Empty, 100f);
                case TrayStat.RamText:
                {
                    float? pct = s != null && s.RamUsedGb.HasValue && s.RamTotalGb.HasValue && s.RamTotalGb.Value > 0
                        ? s.RamUsedGb.Value / s.RamTotalGb.Value * 100f : (float?)null;
                    return TrayIconRenderer.DrawText(size, pct.HasValue ? Math.Round(pct.Value).ToString(CultureInfo.InvariantCulture) : "-",
                        Theme.LoadColor(pct, Theme.Ram), false);
                }
                case TrayStat.VramGraph:
                    return TrayIconRenderer.DrawGraph(size, ToArray(vramPctHistory), null, Theme.Disk, Color.Empty, 100f);
                case TrayStat.VramText:
                {
                    float? pct = gpu != null && gpu.VramUsedMb.HasValue && gpu.VramTotalMb.HasValue && gpu.VramTotalMb.Value > 0
                        ? gpu.VramUsedMb.Value / gpu.VramTotalMb.Value * 100f : (float?)null;
                    return TrayIconRenderer.DrawText(size, pct.HasValue ? Math.Round(pct.Value).ToString(CultureInfo.InvariantCulture) : "-",
                        Theme.LoadColor(pct, Theme.Disk), false);
                }
                case TrayStat.NetGraph:
                {
                    float[] dn = ToArray(netDownHistory);
                    float[] up = ToArray(netUpHistory);
                    float peak = 1024f * 1024f;   // 1 MB/s minimum scale (like System Informer)
                    for (int i = 0; i < dn.Length; i++)
                    {
                        float sum = (float.IsNaN(dn[i]) ? 0 : dn[i]) + (i < up.Length && !float.IsNaN(up[i]) ? up[i] : 0);
                        if (sum > peak) peak = sum;
                    }
                    return TrayIconRenderer.DrawGraph(size, dn, up, Theme.Read, Theme.Write, peak);
                }
                case TrayStat.NetText:
                    return TrayIconRenderer.DrawText(size, ShortRate(lastNetDown + lastNetUp),
                        (lastNetDown + lastNetUp) >= 1024 * 1024 ? Theme.Net : Theme.Read, false);
                case TrayStat.NetAlerts:
                    return TrayIconRenderer.DrawAlertBadge(size, unreadAlerts, alertsWatching);
                default:
                    return TrayIconRenderer.DrawText(size, "BB", Theme.Text, false);
            }
        }

        public string TooltipFor(TrayStat stat)
        {
            Snapshot s = lastSnap;
            GpuFigures gpu = PrimaryGpu(s);
            switch (stat)
            {
                case TrayStat.AppIcon:
                    return s == null ? App.Name
                        : "CPU " + Fmt.Pct(s.CpuLoad) + (s.CpuTemp.HasValue ? " " + Fmt.Temp(s.CpuTemp) : "")
                          + (gpu != null ? " · GPU " + Fmt.Pct(gpu.Load) + (gpu.Temp.HasValue ? " " + Fmt.Temp(gpu.Temp) : "") : "");
                case TrayStat.CpuGraph:
                case TrayStat.CpuText:
                    return s == null ? "CPU: –" : "CPU: " + Fmt.Pct(s.CpuLoad) + (s.CpuTemp.HasValue ? " · " + Fmt.Temp(s.CpuTemp) : "");
                case TrayStat.CpuTemp:
                    return s == null ? "CPU temp: –" : "CPU temp: " + Fmt.Temp(s.CpuTemp) + " (load " + Fmt.Pct(s.CpuLoad) + ")";
                case TrayStat.GpuGraph:
                case TrayStat.GpuText:
                    return gpu == null ? "GPU: –" : "GPU: " + Fmt.Pct(gpu.Load) + (gpu.Temp.HasValue ? " · " + Fmt.Temp(gpu.Temp) : "");
                case TrayStat.GpuTemp:
                    return gpu == null ? "GPU temp: –" : "GPU temp: " + Fmt.Temp(gpu.Temp) + (gpu.HotSpot.HasValue ? " (hot " + Fmt.Temp(gpu.HotSpot) + ")" : "");
                case TrayStat.RamGraph:
                case TrayStat.RamText:
                    if (s == null || !s.RamUsedGb.HasValue || !s.RamTotalGb.HasValue || s.RamTotalGb.Value <= 0) return "RAM: –";
                    return "RAM: " + Fmt.Gb(s.RamUsedGb) + " / " + Fmt.Gb(s.RamTotalGb) + " (" + Math.Round(s.RamUsedGb.Value / s.RamTotalGb.Value * 100) + "%)";
                case TrayStat.VramGraph:
                case TrayStat.VramText:
                    if (gpu == null || !gpu.VramUsedMb.HasValue || !gpu.VramTotalMb.HasValue || gpu.VramTotalMb.Value <= 0) return "VRAM: –";
                    return "VRAM: " + Fmt.Mb(gpu.VramUsedMb) + " / " + Fmt.Mb(gpu.VramTotalMb) + " (" + Math.Round(gpu.VramUsedMb.Value / gpu.VramTotalMb.Value * 100) + "%)";
                case TrayStat.NetGraph:
                case TrayStat.NetText:
                    return "Net: ↓ " + Fmt.Rate((float)lastNetDown) + " · ↑ " + Fmt.Rate((float)lastNetUp);
                case TrayStat.NetAlerts:
                    if (unreadAlerts > 0 && recentAlerts.Count > 0)
                        return "Alerts (" + unreadAlerts + "): " + recentAlerts[0].Summary;
                    return alertsWatching ? "Network alerts: OK (watching)" : "Network alerts: off";
                default:
                    return App.Name;
            }
        }

        string FormatCpuGpuLine()
        {
            Snapshot s = lastSnap;
            if (s == null) return "CPU – · GPU –";
            GpuFigures gpu = PrimaryGpu(s);
            string cpu = "CPU " + Fmt.Pct(s.CpuLoad) + (s.CpuTemp.HasValue ? " " + Fmt.Temp(s.CpuTemp) : "");
            string g = gpu != null ? " · GPU " + Fmt.Pct(gpu.Load) + (gpu.Temp.HasValue ? " " + Fmt.Temp(gpu.Temp) : "") : "";
            return cpu + g;
        }

        string FormatMemNetLine()
        {
            Snapshot s = lastSnap;
            if (s == null) return "RAM – · VRAM – · Net –";
            GpuFigures gpu = PrimaryGpu(s);
            string ram = s.RamUsedGb.HasValue && s.RamTotalGb.HasValue && s.RamTotalGb.Value > 0
                ? "RAM " + Math.Round(s.RamUsedGb.Value / s.RamTotalGb.Value * 100) + "%" : "RAM –";
            string vram = gpu != null && gpu.VramUsedMb.HasValue && gpu.VramTotalMb.HasValue && gpu.VramTotalMb.Value > 0
                ? " · VRAM " + Math.Round(gpu.VramUsedMb.Value / gpu.VramTotalMb.Value * 100) + "%" : "";
            string net = " · Net ↓" + Fmt.Rate((float)lastNetDown) + " ↑" + Fmt.Rate((float)lastNetUp);
            return ram + vram + net;
        }

        static Color TempIconColor(float? c, Color normal)
        {
            if (!c.HasValue) return Theme.SubText;
            if (c.Value >= 85) return Theme.Bad;
            if (c.Value >= 70) return Theme.Warn;
            return normal;
        }

        static GpuFigures PrimaryGpu(Snapshot s)
        {
            if (s == null || s.Gpus == null || s.Gpus.Count == 0) return null;
            foreach (GpuFigures g in s.Gpus) if (g.Discrete) return g;
            return s.Gpus[0];
        }

        static float[] ToArray(History h)
        {
            int n = h.Count;
            float[] a = new float[n];
            for (int i = 0; i < n; i++) a[i] = h[i];
            return a;
        }

        // Ultra-compact rate for a 16x16 tray icon: "0", "4K", "12M", "1G".
        public static string ShortRate(double bps)
        {
            if (bps < 1024) return "0";
            if (bps < 1024 * 1024)
            {
                int k = (int)Math.Round(bps / 1024.0);
                return k >= 100 ? (k / 100) + "h" : k + "K";
            }
            if (bps < 1024.0 * 1024.0 * 1024.0)
            {
                double m = bps / (1024.0 * 1024.0);
                return m >= 100 ? Math.Round(m).ToString("0", CultureInfo.InvariantCulture) : Math.Round(m).ToString("0", CultureInfo.InvariantCulture) + "M";
            }
            return Math.Round(bps / (1024.0 * 1024.0 * 1024.0)).ToString("0", CultureInfo.InvariantCulture) + "G";
        }

        // WinForms NotifyIcon.Text throws ArgumentOutOfRangeException above 63 characters.
        public static string ClipTip(string s)
        {
            if (string.IsNullOrEmpty(s)) return App.Name;
            return s.Length <= 63 ? s : s.Substring(0, 60) + "...";
        }

        public int ActiveIconCount { get { return icons.Count; } }

        public string ActiveTooltip(TrayStat stat)
        {
            NotifyIcon ni;
            return icons.TryGetValue(stat, out ni) ? ni.Text : null;
        }

        void DisposeIcon(NotifyIcon ni)
        {
            ni.Visible = false;
            Icon old = ni.Icon;
            ni.Icon = null;
            if (old != null && old != appIcon) old.Dispose();
            ni.Dispose();
        }

        public void Dispose()
        {
            foreach (NotifyIcon ni in icons.Values) DisposeIcon(ni);
            icons.Clear();
            Menu.Dispose();
        }
    }
}
