// Hardware sensors, read with LibreHardwareMonitorLib (the open-source library behind
// LibreHardwareMonitor; it talks to the CPU, chipset, GPUs and disks the way MSI Afterburner and
// HWiNFO do, through the PawnIO driver when run as administrator).
//
// One thread owns the library: it opens it, updates every sensor once a second, and hands the
// window a Snapshot, a plain copy of every value, so the window never touches the library.
using System;
using System.Collections.Generic;
using System.Threading;
using LibreHardwareMonitor.Hardware;

namespace BarkBarkTracker
{
    public sealed class SensorValue
    {
        public string Id = "", Name = "", Type = "";   // Type: SensorType's name ("Temperature", "Load"...)
        public float? Value, Min, Max;
    }

    public sealed class HardwareValues
    {
        public string Id = "", Name = "", Kind = "";    // Kind: HardwareType's name ("Cpu", "GpuNvidia"...)
        public List<SensorValue> Sensors = new List<SensorValue>();
        public List<HardwareValues> Sub = new List<HardwareValues>();

        public SensorValue Find(string type, params string[] names)
        {
            foreach (string n in names)
                foreach (SensorValue s in All())
                    if (s.Type == type && string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase) && s.Value.HasValue) return s;
            return null;
        }

        public float? Get(string type, params string[] names)
        {
            SensorValue s = Find(type, names);
            return s != null ? s.Value : null;
        }

        // The highest value of a type whose name contains the text ("" for all).
        public float? MaxOf(string type, string contains)
        {
            float? best = null;
            foreach (SensorValue s in All())
                if (s.Type == type && s.Value.HasValue && s.Name.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0 &&
                    (!best.HasValue || s.Value.Value > best.Value)) best = s.Value;
            return best;
        }

        public IEnumerable<SensorValue> All()
        {
            foreach (SensorValue s in Sensors) yield return s;
            foreach (HardwareValues h in Sub) foreach (SensorValue s in h.All()) yield return s;
        }

        public bool IsGpu { get { return Kind.StartsWith("Gpu"); } }
    }

    // Everything at one moment, with the figures the overview shows already picked out.
    public sealed class Snapshot
    {
        public DateTime Time;
        public List<HardwareValues> Hardware = new List<HardwareValues>();

        public float? CpuLoad, CpuTemp, CpuClock, CpuPower;
        public string CpuName = "";
        public float? CpuFan, CpuFanPercent, CpuPump;   // rpm, rpm; from the board's fan chip (needs admin)
        public string CpuFanName = "";
        public float? RamUsedGb, RamTotalGb;
        public float[] CoreLoads = new float[0];          // per core or thread, as the CPU reports them
        public PerfInfo Perf;                             // commit, cache, pools, counts (Windows)
        public float? NetDownBps, NetUpBps;
        public List<GpuFigures> Gpus = new List<GpuFigures>();
        public List<DiskFigures> Disks = new List<DiskFigures>();
    }

    // GetPerformanceInfo: the memory figures Task Manager's Memory page shows, and the counts.
    public sealed class PerfInfo
    {
        public long CommitBytes, CommitLimitBytes, CommitPeakBytes, CacheBytes, PagedBytes, NonPagedBytes, PhysTotal, PhysAvail;
        public int Handles, Processes, Threads;

        [System.Runtime.InteropServices.DllImport("psapi.dll")] static extern bool GetPerformanceInfo(byte[] info, int size);

        public static PerfInfo Read()
        {
            byte[] b = new byte[104];
            BitConverter.GetBytes(104).CopyTo(b, 0);
            if (!GetPerformanceInfo(b, b.Length)) return null;
            long page = BitConverter.ToInt64(b, 80);
            Func<int, long> pages = delegate(int off) { return BitConverter.ToInt64(b, off) * page; };
            return new PerfInfo
            {
                CommitBytes = pages(8), CommitLimitBytes = pages(16), CommitPeakBytes = pages(24), PhysTotal = pages(32), PhysAvail = pages(40),
                CacheBytes = pages(48), PagedBytes = pages(64), NonPagedBytes = pages(72),
                Handles = BitConverter.ToInt32(b, 88), Processes = BitConverter.ToInt32(b, 92), Threads = BitConverter.ToInt32(b, 96)
            };
        }
    }

    public sealed class GpuFigures
    {
        public string Name = "";
        public bool Discrete;
        public float? Load, Temp, HotSpot, MemTemp, Clock, Power, Fan, FanPercent, VramUsedMb, VramTotalMb;
    }

    public sealed class DiskFigures
    {
        public string Name = "";
        public float? Temp, UsedPercent, ReadBps, WriteBps;
    }

    public sealed class Sensors : IDisposable
    {
        public event Action<Snapshot> Updated;      // on the sensor thread
        public event Action<Exception> Failed;      // opening failed; on the sensor thread
        public int IntervalMs = 1000;
        public long LastUpdateMs { get; private set; }

        readonly Thread thread;
        volatile bool stop;
        readonly AutoResetEvent wake = new AutoResetEvent(false);

        public Sensors()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "sensors" };
        }

        public void Start() { thread.Start(); }

        void Loop()
        {
            Computer c;
            try
            {
                c = new Computer
                {
                    IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true, IsMotherboardEnabled = true,
                    IsStorageEnabled = true, IsNetworkEnabled = true, IsControllerEnabled = true, IsBatteryEnabled = true,
                    IsPsuEnabled = true
                };
                c.Open();
            }
            catch (Exception ex)
            {
                Log.Write(ex);
                if (Failed != null) Failed(ex);
                return;
            }
            try
            {
                while (!stop)
                {
                    System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                    Snapshot snap = null;
                    try { snap = Read(c); }
                    catch (Exception ex) { Log.Write(ex); }
                    LastUpdateMs = sw.ElapsedMilliseconds;
                    if (snap != null && Updated != null && !stop) Updated(snap);
                    wake.WaitOne(Math.Max(100, IntervalMs - (int)sw.ElapsedMilliseconds));
                }
            }
            finally
            {
                try { c.Close(); } catch (Exception ex) { Log.Write(ex); }
            }
        }

        static Snapshot Read(Computer c)
        {
            Snapshot snap = new Snapshot { Time = DateTime.Now };
            foreach (IHardware h in c.Hardware) snap.Hardware.Add(Copy(h, true));
            Pick(snap);
            try { snap.Perf = PerfInfo.Read(); } catch (Exception ex) { Log.Write(ex); }
            return snap;
        }

        static HardwareValues Copy(IHardware h, bool update)
        {
            if (update) h.Update();
            HardwareValues v = new HardwareValues { Id = h.Identifier.ToString(), Name = h.Name, Kind = h.HardwareType.ToString() };
            foreach (ISensor s in h.Sensors)
                v.Sensors.Add(new SensorValue { Id = s.Identifier.ToString(), Name = s.Name, Type = s.SensorType.ToString(), Value = Clean(s.Value), Min = Clean(s.Min), Max = Clean(s.Max) });
            foreach (IHardware sub in h.SubHardware) v.Sub.Add(Copy(sub, true));
            return v;
        }

        static float? Clean(float? f)
        {
            if (!f.HasValue || float.IsNaN(f.Value) || float.IsInfinity(f.Value)) return null;
            return f;
        }

        // A temperature of 0 means "not read" (no driver access without admin).
        static float? Temp(float? t) { return t.HasValue && t.Value > 0.5f && t.Value < 150 ? t : null; }

        internal static void Pick(Snapshot snap)
        {
            float down = 0, up = 0;
            bool anyNet = false;
            foreach (HardwareValues h in snap.Hardware)
            {
                switch (h.Kind)
                {
                    case "Cpu":
                        if (snap.CpuName.Length > 0) break;   // first CPU only
                        snap.CpuName = h.Name;
                        snap.CpuLoad = h.Get("Load", "CPU Total");
                        List<float> cores = new List<float>();
                        foreach (SensorValue sv in h.Sensors)
                            if (sv.Type == "Load" && sv.Value.HasValue && sv.Name.StartsWith("CPU Core #", StringComparison.OrdinalIgnoreCase)) cores.Add(sv.Value.Value);
                        snap.CoreLoads = cores.ToArray();
                        snap.CpuTemp = Temp(h.Get("Temperature", "CPU Package", "Core (Tctl/Tdie)", "Core (Tctl)", "Core Max", "Core Average"));
                        if (!snap.CpuTemp.HasValue) snap.CpuTemp = Temp(h.MaxOf("Temperature", ""));
                        snap.CpuClock = h.Get("Clock", "Cores (Average)");
                        if (!snap.CpuClock.HasValue || snap.CpuClock.Value <= 0) snap.CpuClock = h.MaxOf("Clock", "Core #");
                        if (snap.CpuClock.HasValue && snap.CpuClock.Value <= 0) snap.CpuClock = null;
                        snap.CpuPower = h.Get("Power", "Package", "CPU Package");
                        if (snap.CpuPower.HasValue && snap.CpuPower.Value <= 0) snap.CpuPower = null;
                        break;
                    case "Motherboard":
                        if (snap.CpuFan.HasValue) break;
                        // The fan chip (Super I/O) is under the board. Boards it knows name the headers
                        // ("CPU Fan", "Pump Fan"); others number them, and fan 1 is the CPU header on nearly all.
                        SensorValue fan = FirstNamed(h, "Fan", "CPU"), pump = FirstNamed(h, "Fan", "Pump") ?? FirstNamed(h, "Fan", "AIO");
                        if (fan == null) fan = h.Find("Fan", "Fan #1", "Fan 1");
                        if (fan != null)
                        {
                            snap.CpuFan = fan.Value;
                            snap.CpuFanName = fan.Name;
                            SensorValue control = h.Find("Control", fan.Name);
                            if (control != null) snap.CpuFanPercent = control.Value;
                        }
                        if (pump != null && pump != fan) snap.CpuPump = pump.Value;
                        break;
                    case "Memory":
                        // "Total Memory" is RAM; "Virtual Memory" adds the page file.
                        if (h.Name.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0) break;
                        float? used = h.Get("Data", "Memory Used"), avail = h.Get("Data", "Memory Available");
                        if (used.HasValue && avail.HasValue) { snap.RamUsedGb = used; snap.RamTotalGb = used + avail; }
                        break;
                    case "GpuNvidia":
                    case "GpuAmd":
                    case "GpuIntel":
                        snap.Gpus.Add(GpuOf(h));
                        break;
                    case "Storage":
                        snap.Disks.Add(new DiskFigures
                        {
                            Name = h.Name,
                            Temp = Temp(h.Get("Temperature", "Temperature", "Composite Temperature")) ?? Temp(h.MaxOf("Temperature", "")),
                            UsedPercent = h.Get("Load", "Used Space"),
                            ReadBps = h.Get("Throughput", "Read Rate"),
                            WriteBps = h.Get("Throughput", "Write Rate")
                        });
                        break;
                    case "Network":
                        float? d = h.Get("Throughput", "Download Speed"), u = h.Get("Throughput", "Upload Speed");
                        if (d.HasValue) { down += d.Value; anyNet = true; }
                        if (u.HasValue) { up += u.Value; anyNet = true; }
                        break;
                }
            }
            if (anyNet) { snap.NetDownBps = down; snap.NetUpBps = up; }
            // The graphics card that matters first: a discrete one, the one with the most memory.
            snap.Gpus.Sort(delegate(GpuFigures a, GpuFigures b)
            {
                if (a.Discrete != b.Discrete) return a.Discrete ? -1 : 1;
                return (b.VramTotalMb ?? 0).CompareTo(a.VramTotalMb ?? 0);
            });
        }

        static SensorValue FirstNamed(HardwareValues h, string type, string contains)
        {
            foreach (SensorValue s in h.All())
                if (s.Type == type && s.Value.HasValue && s.Name.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0) return s;
            return null;
        }

        static GpuFigures GpuOf(HardwareValues h)
        {
            GpuFigures g = new GpuFigures { Name = h.Name };
            g.Load = h.Get("Load", "GPU Core", "D3D 3D");
            g.Temp = Temp(h.Get("Temperature", "GPU Core"));
            g.HotSpot = Temp(h.Get("Temperature", "GPU Hot Spot"));
            g.MemTemp = Temp(h.Get("Temperature", "GPU Memory Junction", "GPU Memory"));
            g.Clock = h.Get("Clock", "GPU Core");
            g.Power = h.Get("Power", "GPU Package", "GPU Core", "GPU Power");
            g.Fan = h.MaxOf("Fan", "");
            g.FanPercent = h.MaxOf("Control", "Fan");
            g.VramUsedMb = h.Get("SmallData", "GPU Memory Used", "D3D Dedicated Memory Used");
            g.VramTotalMb = h.Get("SmallData", "GPU Memory Total", "D3D Dedicated Memory Total");
            // An integrated GPU has a small carve-out and shares system memory.
            g.Discrete = h.Kind == "GpuNvidia" || (g.VramTotalMb.HasValue && g.VramTotalMb.Value >= 2048);
            return g;
        }

        public void Dispose()
        {
            stop = true;
            wake.Set();
            if (thread.IsAlive) thread.Join(3000);
        }
    }
}
