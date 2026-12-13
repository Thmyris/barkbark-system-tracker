// Colours, fonts, scaling and number formats shared by the whole window.
using System;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;

namespace BarkBarkTracker
{
    public static class Theme
    {
        // Dark greys with muted colours: one per subject (titles, graphs, bars), one for reads and
        // downloads, one for writes and uploads, one per kind of activity pattern.
        public static readonly Color Back = Color.FromArgb(0x10, 0x11, 0x13);
        public static readonly Color Bar = Color.FromArgb(0x17, 0x18, 0x1B);
        public static readonly Color Card = Color.FromArgb(0x16, 0x17, 0x1A);
        public static readonly Color CardHover = Color.FromArgb(0x22, 0x24, 0x28);
        public static readonly Color Line = Color.FromArgb(0x2A, 0x2C, 0x31);
        public static readonly Color Track = Color.FromArgb(0x26, 0x28, 0x2D);
        public static readonly Color Text = Color.FromArgb(0xD8, 0xDA, 0xDE);
        public static readonly Color SubText = Color.FromArgb(0x8C, 0x90, 0x98);
        public static readonly Color Dim = Color.FromArgb(0x5E, 0x62, 0x6A);

        public static readonly Color Cpu = Color.FromArgb(0x6F, 0xA8, 0xDC);    // blue
        public static readonly Color Gpu = Color.FromArgb(0x7C, 0xC7, 0x9A);    // green
        public static readonly Color Ram = Color.FromArgb(0xB3, 0x9D, 0xDB);    // violet
        public static readonly Color Disk = Color.FromArgb(0x5F, 0xC4, 0xB8);   // teal
        public static readonly Color Net = Color.FromArgb(0xE0, 0xA4, 0x58);    // amber
        public static readonly Color Peripheral = Color.FromArgb(0xD9, 0x8C, 0xB3);   // pink
        public static readonly Color Read = Color.FromArgb(0x6F, 0xC3, 0xDF);   // reads, downloads: cyan
        public static readonly Color Write = Color.FromArgb(0xE8, 0x92, 0x5A);  // writes, uploads: orange
        public static readonly Color Accent = Cpu, Accent2 = Write;
        public static readonly Color Good = Color.FromArgb(0x8F, 0xC9, 0x9B);
        public static readonly Color Warn = Color.FromArgb(0xE0, 0xB0, 0x40);
        public static readonly Color Bad = Color.FromArgb(0xE5, 0x6B, 0x6B);

        public static Color PatternColor(string kind)
        {
            switch (kind)
            {
                case "bursts": return Color.FromArgb(0xF0, 0xC0, 0x5A);    // yellow
                case "batches": return Color.FromArgb(0xD0, 0x8C, 0xE0);   // magenta
                case "steady": return Color.FromArgb(0x8F, 0xC9, 0x9B);    // green
                case "mixed": return Color.FromArgb(0x9F, 0xB8, 0xD8);     // pale blue
                default: return Dim;
            }
        }

        // Inconsolata when it is installed, else Consolas (on every Windows).
        public static readonly string FontName = Installed("Inconsolata") ? "Inconsolata" : "Consolas";

        static bool Installed(string family)
        {
            try
            {
                using (System.Drawing.Text.InstalledFontCollection all = new System.Drawing.Text.InstalledFontCollection())
                    foreach (FontFamily f in all.Families)
                        if (string.Equals(f.Name, family, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (Exception) { }
            return false;
        }

        public static Font Mono(float points, FontStyle style = FontStyle.Regular)
        {
            return new Font(FontName, points, style);
        }

        // The window is DPI-aware (system DPI, from its manifest); sizes in code are at 96 DPI.
        public static float Scale = 1f;
        public static int Px(float v) { return (int)Math.Round(v * Scale); }

        public static Font Ui(float points, FontStyle style = FontStyle.Regular)
        {
            return Mono(points, style);   // one font everywhere: the overview, header, tabs, menus, grids, dialogs
        }

        public static Color TempColor(float? c)
        {
            if (!c.HasValue) return SubText;
            if (c.Value >= 85) return Bad;
            if (c.Value >= 70) return Warn;
            return Text;
        }

        public static Color BatteryColor(int? p)
        {
            if (!p.HasValue) return SubText;
            if (p.Value <= 15) return Bad;
            if (p.Value <= 30) return Warn;
            return Good;
        }

        public static Color LoadColor(float? p, Color normal)
        {
            if (!p.HasValue) return normal;
            return p.Value >= 90 ? Warn : normal;
        }

        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        // ---- dark title bar (Windows 10 1809+) ----
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static void DarkTitleBar(IntPtr hwnd)
        {
            int on = 1;
            if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref on, 4);
        }
    }

    // How values are written: one decimal where it helps, units the way monitoring tools show them.
    public static class Fmt
    {
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        public static string Pct(float? v) { return v.HasValue ? Math.Round(v.Value).ToString(C) + " %" : "–"; }
        public static string Temp(float? v) { return v.HasValue ? Math.Round(v.Value).ToString(C) + " °C" : "–"; }
        public static string Mhz(float? v)
        {
            if (!v.HasValue) return "–";
            return v.Value >= 1000 ? (v.Value / 1000f).ToString("0.00", C) + " GHz" : Math.Round(v.Value).ToString(C) + " MHz";
        }
        public static string Watts(float? v) { return v.HasValue ? (v.Value < 10 ? v.Value.ToString("0.0", C) : Math.Round(v.Value).ToString(C)) + " W" : "–"; }
        public static string Rpm(float? v) { return v.HasValue ? Math.Round(v.Value).ToString(C) + " RPM" : "–"; }
        public static string Gb(float? v) { return v.HasValue ? v.Value.ToString("0.0", C) + " GB" : "–"; }
        public static string Bytes(long b)
        {
            if (b >= 1L << 30) return (b / (double)(1L << 30)).ToString("0.0", C) + " GB";
            if (b >= 1L << 20) return (b / (double)(1L << 20)).ToString(b < 10L << 20 ? "0.0" : "0", C) + " MB";
            if (b >= 1L << 10) return (b / 1024.0).ToString("0", C) + " KB";
            return b.ToString(C) + " B";
        }

        public static string Mb(float? mb)
        {
            if (!mb.HasValue) return "–";
            return mb.Value >= 1024 ? (mb.Value / 1024f).ToString("0.0", C) + " GB" : Math.Round(mb.Value).ToString(C) + " MB";
        }

        public static string Rate(float? bytesPerSec)
        {
            if (!bytesPerSec.HasValue) return "–";
            double b = bytesPerSec.Value;
            if (b >= 1024 * 1024 * 1024) return (b / (1024.0 * 1024 * 1024)).ToString("0.0", C) + " GB/s";
            if (b >= 1024 * 1024) return (b / (1024.0 * 1024)).ToString("0.0", C) + " MB/s";
            if (b >= 1024) return (b / 1024.0).ToString("0", C) + " KB/s";
            return Math.Round(b).ToString(C) + " B/s";
        }

        // A sensor's value with its unit, by LibreHardwareMonitor's sensor type.
        public static string Sensor(string type, float? v)
        {
            if (!v.HasValue) return "–";
            float x = v.Value;
            switch (type)
            {
                case "Temperature": return x == 0 ? "–" : x.ToString("0.0", C) + " °C";   // 0: not read
                case "Load": case "Control": case "Level": case "Humidity": return x.ToString("0.0", C) + " %";
                case "Clock": return Math.Round(x).ToString(C) + " MHz";
                case "Voltage": return x.ToString("0.000", C) + " V";
                case "Current": return x.ToString("0.000", C) + " A";
                case "Power": return x.ToString("0.0", C) + " W";
                case "Fan": return Math.Round(x).ToString(C) + " RPM";
                case "Flow": return x.ToString("0.0", C) + " L/h";
                case "Data": return x.ToString("0.00", C) + " GB";
                case "SmallData": return Math.Round(x).ToString(C) + " MB";
                case "Throughput": return Rate(x);
                case "Frequency": return x.ToString("0.0", C) + " Hz";
                case "Energy": return Math.Round(x).ToString(C) + " mWh";
                case "Noise": return x.ToString("0.0", C) + " dBA";
                case "TimeSpan": return Span(TimeSpan.FromSeconds(x));
                case "Factor": return x.ToString("0.00", C);
                default: return x.ToString("0.##", C);
            }
        }

        // "3 d 4 h", "2 h 05 min", "12 min", "40 s"
        public static string Span(TimeSpan t)
        {
            if (t.Ticks < 0) t = TimeSpan.Zero;
            if (t.TotalDays >= 1) return (int)t.TotalDays + " d " + t.Hours + " h";
            if (t.TotalHours >= 1) return t.Hours + " h " + t.Minutes.ToString("00") + " min";
            if (t.TotalMinutes >= 1) return t.Minutes + " min";
            return t.Seconds + " s";
        }

        // "14:02" today, "Tue 14:02" this week, "8 Dec 14:02" before.
        public static string When(DateTime? d)
        {
            if (!d.HasValue) return "–";
            DateTime v = d.Value, now = DateTime.Now;
            if (v.Date == now.Date) return v.ToString("HH:mm", C);
            if ((now.Date - v.Date).TotalDays < 7) return v.ToString("ddd HH:mm", C);
            return v.ToString("d MMM HH:mm", C);
        }
    }
}
