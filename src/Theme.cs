// Colours, fonts, scaling and number formats shared by the whole window.
using System;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;

namespace BarkBarkTracker
{
    public static class Theme
    {
        public static readonly Color Back = Color.FromArgb(0x16, 0x17, 0x1B);
        public static readonly Color Bar = Color.FromArgb(0x1D, 0x1F, 0x24);
        public static readonly Color Card = Color.FromArgb(0x22, 0x24, 0x2A);
        public static readonly Color CardHover = Color.FromArgb(0x29, 0x2B, 0x32);
        public static readonly Color Line = Color.FromArgb(0x33, 0x36, 0x3E);
        public static readonly Color Track = Color.FromArgb(0x30, 0x33, 0x3A);
        public static readonly Color Text = Color.FromArgb(0xEC, 0xED, 0xF0);
        public static readonly Color SubText = Color.FromArgb(0x9A, 0x9E, 0xA8);
        public static readonly Color Dim = Color.FromArgb(0x6B, 0x70, 0x7A);

        public static readonly Color Cpu = Color.FromArgb(0x4F, 0x8E, 0xF7);
        public static readonly Color Gpu = Color.FromArgb(0x22, 0xC5, 0x5E);
        public static readonly Color Ram = Color.FromArgb(0xA7, 0x8B, 0xFA);
        public static readonly Color Net = Color.FromArgb(0xF5, 0x9E, 0x0B);
        public static readonly Color Disk = Color.FromArgb(0x14, 0xB8, 0xA6);
        public static readonly Color Good = Color.FromArgb(0x4A, 0xDE, 0x80);
        public static readonly Color Warn = Color.FromArgb(0xFB, 0xBF, 0x24);
        public static readonly Color Bad = Color.FromArgb(0xF8, 0x71, 0x71);

        // The window is DPI-aware (system DPI, from its manifest); sizes in code are at 96 DPI.
        public static float Scale = 1f;
        public static int Px(float v) { return (int)Math.Round(v * Scale); }

        public static Font Ui(float points, FontStyle style = FontStyle.Regular)
        {
            return new Font("Segoe UI", points, style);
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
            if (b >= 1L << 20) return (b / (double)(1L << 20)).ToString("0", C) + " MB";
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
