// Disk and network activity, sampled ten times a second, so short bursts show and can be told
// apart from long transfers.
//
// Disks: IOCTL_DISK_PERFORMANCE on each \\.\PhysicalDriveN, the counters behind Performance Monitor's
// PhysicalDisk: bytes and operations read and written, the time reads and writes took, idle time and
// the queue. No administrator rights needed. The model, bus and SSD/HDD come from
// IOCTL_STORAGE_QUERY_PROPERTY; drive letters from each volume's disk extents.
// Network: each adapter's byte and packet counters (the IP Helper's interface table).
//
// Each stream (a disk's reads, an adapter's download...) keeps its last 60 s in 100 ms ticks. Once a
// second the window gets a copy, with each stream's pattern (see Pattern).
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace BarkBarkTracker
{
    // The last 60 s of one stream, in 100 ms ticks: bytes and operations (or packets) per tick.
    public sealed class Ticks
    {
        public const int TickMs = 100, Count = 600;
        readonly long[] bytes = new long[Count], ops = new long[Count];
        int next, filled;

        public void Add(long b, long o)
        {
            bytes[next] = Math.Max(0, b);
            ops[next] = Math.Max(0, o);
            next = (next + 1) % Count;
            if (filled < Count) filled++;
        }

        // Spread a multi-tick sample (e.g. after a brief stall) evenly across 'span' ticks
        // so one late sample never creates a fake mega-spike.
        public void AddSpan(long b, long o, int span)
        {
            if (span <= 1) { Add(b, o); return; }
            if (span > Count) span = Count;
            long sb = Math.Max(0, b), so = Math.Max(0, o);
            long pb = sb / span, rb = sb % span;
            long po = so / span, ro = so % span;
            for (int i = 0; i < span; i++)
                Add(pb + (i < rb ? 1 : 0), po + (i < ro ? 1 : 0));
        }

        // Oldest first; ticks not yet seen are 0.
        public long[] Bytes() { return Ordered(bytes); }
        public long[] Ops() { return Ordered(ops); }

        long[] Ordered(long[] a)
        {
            long[] r = new long[Count];
            for (int i = 0; i < Count; i++) r[i] = a[(next + i) % Count];
            return r;
        }

        // The sum of the last n ticks.
        public long Last(int n, bool ofOps)
        {
            long[] a = ofOps ? ops : bytes;
            long s = 0;
            for (int i = 1; i <= n && i <= filled; i++) s += a[(next - i + Count) % Count];
            return s;
        }
    }

    // How a stream was used over the last minute: idle, a steady stream, short bursts, big batches,
    // or in between. A tick is active when it moves at least Floor bytes and at least 5% of the busiest
    // tick; one quiet tick inside a run doesn't end it (sampling jitter).
    public sealed class Pattern
    {
        public string Kind = "idle";   // idle, steady, bursts, batches, mixed
        public double Duty;            // share of ticks active, 0-1
        public int Runs;               // bursts or batches in the window
        public double MedianRunS, LongestRunS, MedianGapS;
        public long MedianRunBytes;
        public bool Regular;           // gaps within ±25% of each other
        public double PeakBps, ActiveBps, BytesPerOp;
        public long Bytes;
        public bool[] Active;          // which ticks were active (null when idle): to find the apps behind them
        public double WindowS;

        public const long DefaultFloor = 8 * 1024;   // 80 KB/s

        public static Pattern Of(long[] bytes, long[] ops, double tickS, long floor)
        {
            Pattern p = new Pattern { WindowS = bytes.Length * tickS };
            long peak = 0, totalOps = 0;
            for (int i = 0; i < bytes.Length; i++) { p.Bytes += bytes[i]; if (bytes[i] > peak) peak = bytes[i]; if (ops != null) totalOps += ops[i]; }
            p.BytesPerOp = totalOps > 0 ? p.Bytes / (double)totalOps : 0;
            p.PeakBps = peak / tickS;
            if (peak < floor || p.Bytes < floor * 3) return p;   // idle

            // Use the byte-weighted median tick (where 50% of transferred bytes sit at or above)
            // as the reference level instead of the raw peak, so a single outlier spike or cache
            // flush cannot push the threshold above a sustained transfer, while real bursts over
            // low background chatter still keep a high threshold.
            long refLevel = ByteWeightedMedian(bytes, p.Bytes);
            long thr = Math.Max(floor, (long)(refLevel * 0.05));
            bool[] on = new bool[bytes.Length];
            for (int i = 0; i < bytes.Length; i++) on[i] = bytes[i] >= thr;
            for (int i = 1; i < bytes.Length - 1; i++) if (!on[i] && on[i - 1] && on[i + 1]) on[i] = true;   // bridge one quiet tick
            p.Active = on;

            List<int> runs = new List<int>(), gaps = new List<int>();
            List<long> runBytes = new List<long>();
            int activeTicks = 0, start = -1, lastEnd = -1;
            long activeBytes = 0, cur = 0;
            for (int i = 0; i <= bytes.Length; i++)
            {
                bool a = i < bytes.Length && on[i];
                if (a)
                {
                    if (start < 0) { start = i; cur = 0; if (lastEnd >= 0) gaps.Add(i - lastEnd); }
                    activeTicks++; activeBytes += bytes[i]; cur += bytes[i];
                }
                else if (start >= 0)
                {
                    runs.Add(i - start); runBytes.Add(cur);
                    lastEnd = i; start = -1;
                }
            }
            p.Runs = runs.Count;
            p.Duty = activeTicks / (double)bytes.Length;
            p.ActiveBps = activeTicks > 0 ? activeBytes / (activeTicks * tickS) : 0;
            p.MedianRunS = Median(runs) * tickS;
            p.MedianRunBytes = MedianL(runBytes);
            foreach (int r in runs) p.LongestRunS = Math.Max(p.LongestRunS, r * tickS);
            p.MedianGapS = gaps.Count > 0 ? Median(gaps) * tickS : 0;
            if (gaps.Count >= 3)
            {
                double m = Median(gaps);
                p.Regular = true;
                foreach (int g in gaps) if (Math.Abs(g - m) > Math.Max(1, m * 0.25)) p.Regular = false;
            }

            if (p.Duty >= 0.75) p.Kind = "steady";
            else if (p.MedianRunS <= 0.5) p.Kind = "bursts";
            else if (p.MedianRunS >= 3) p.Kind = "batches";
            else p.Kind = "mixed";
            return p;
        }

        static long ByteWeightedMedian(long[] bytes, long total)
        {
            if (bytes.Length == 0 || total <= 0) return 0;
            long[] s = (long[])bytes.Clone();
            Array.Sort(s);
            long half = (total + 1) / 2, acc = 0;
            for (int i = s.Length - 1; i >= 0; i--)
            {
                acc += s[i];
                if (acc >= half) return s[i];
            }
            return s[s.Length - 1];
        }

        static double Median(List<int> l)
        {
            if (l.Count == 0) return 0;
            List<int> s = new List<int>(l); s.Sort();
            return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2.0;
        }

        static long MedianL(List<long> l)
        {
            if (l.Count == 0) return 0;
            List<long> s = new List<long>(l); s.Sort();
            return s[s.Count / 2];
        }

        public string Label
        {
            get
            {
                switch (Kind)
                {
                    case "steady": return "steady stream";
                    case "bursts": return "short bursts";
                    case "batches": return "big batches";
                    case "mixed": return "medium bursts";
                    default: return "idle";
                }
            }
        }

        // One line: "short bursts · 23× 0.2 s, 1.4 MB · every 2.6 s (regular)": how many, how long and how big (median), how often
        public string Describe()
        {
            if (Kind == "idle") return Bytes > 0 ? "idle · " + Fmt.Bytes(Bytes) + " in " + WindowS.ToString("0") + " s" : "idle";
            string s = Label;
            if (Kind == "steady") return s + " · " + (Duty * 100).ToString("0") + "% of the time · " + Fmt.Rate((float)ActiveBps);
            s += " · " + Runs + "× " + Secs(MedianRunS) + ", " + Fmt.Bytes(MedianRunBytes);
            if (Runs >= 2) s += " · every " + Secs(MedianGapS + MedianRunS) + (Regular ? " (regular)" : "");
            return s;
        }

        static string Secs(double s) { return s < 10 ? s.ToString("0.0") + " s" : s.ToString("0") + " s"; }
    }

    public sealed class VolumeInfo
    {
        public string Letter = "", Label = "";
        public long Free, Total;
    }

    public sealed class DiskActivity
    {
        public int Number;
        public string Model = "", Bus = "";
        public bool? Ssd;
        public long Size;
        public List<VolumeInfo> Volumes = new List<VolumeInfo>();
        // the last second
        public double ReadBps, WriteBps, ReadIops, WriteIops, ReadBytesPerOp, WriteBytesPerOp, ReadMs, WriteMs, ActivePct;
        public int Queue;              // the most waiting at any tick this second
        public long TotalRead, TotalWritten;   // since Windows started
        public long[] ReadTicks, WriteTicks;   // last 60 s, oldest first
        public Pattern Read, Write;
        public bool IdleMinute { get { return Read.Kind == "idle" && Write.Kind == "idle"; } }
        public string Letters { get { List<string> l = Volumes.ConvertAll(delegate(VolumeInfo v) { return v.Letter; }); return string.Join(" ", l.ToArray()); } }
    }

    public sealed class NetActivity
    {
        public string Name = "", Description = "", Type = "", Address = "";
        public bool Virtual;           // a tunnel or VM adapter: its traffic also crosses a real one
        public long Speed;             // link, bits/s
        public double DownBps, UpBps, DownPps, UpPps;
        public long TotalDown, TotalUp;        // since the adapter came up
        public long[] DownTicks, UpTicks;
        public Pattern Down, Up;
        public bool IdleMinute { get { return Down.Kind == "idle" && Up.Kind == "idle"; } }
    }

    public sealed class ActivitySnapshot
    {
        public DateTime Time;
        public List<DiskActivity> Disks = new List<DiskActivity>();
        public List<NetActivity> Adapters = new List<NetActivity>();
        // real adapters only (a VPN's traffic would count twice)
        public double DownBps, UpBps;
        public long[] DownTicks, UpTicks;
        public Pattern Down, Up;
    }

    public sealed class ActivityMonitor : IDisposable
    {
        public event Action<ActivitySnapshot> Updated;   // once a second, on the sampler thread
        readonly Thread thread;
        volatile bool stop;
        readonly AutoResetEvent wake = new AutoResetEvent(false);

        public ActivityMonitor() { thread = new Thread(Loop) { IsBackground = true, Name = "activity", Priority = ThreadPriority.AboveNormal }; }
        public void Start() { thread.Start(); }

        sealed class DiskState
        {
            public DiskActivity Info;
            public SafeFileHandle Handle;
            public DiskPerf Last;
            public bool HasLast;
            public readonly Ticks Read = new Ticks(), Write = new Ticks();
            public double ReadTime, WriteTime, IdleTime, Elapsed;   // this second, 100 ns units / seconds
            public long ReadOps, WriteOps;
            public int QueueMax;
        }

        sealed class NetState
        {
            public NetActivity Info;
            public NetworkInterface Nic;
            public long LastDown, LastUp, LastDownPk, LastUpPk;
            public bool HasLast;
            public readonly Ticks Down = new Ticks(), Up = new Ticks();
            public bool Seen;
        }

        readonly List<DiskState> disks = new List<DiskState>();
        readonly Dictionary<string, NetState> nets = new Dictionary<string, NetState>();
        readonly Ticks sumDown = new Ticks(), sumUp = new Ticks();
        int refreshingMeta;

        void Loop()
        {
            try { OpenDisks(); RefreshAdapters(); RefreshVolumes(); } catch (Exception ex) { Log.Write(ex); }
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            long nextTick = 0;
            int tick = 0;
            double lastAt = 0;
            double tickS = Ticks.TickMs / 1000.0;
            double windowS = Ticks.Count * tickS;
            while (!stop)
            {
                try
                {
                    if (tick > 0 && tick % 100 == 0) KickMetaRefresh();   // every 10 s, off the 100 ms loop
                    double now = clock.Elapsed.TotalSeconds, dt = tick == 0 ? tickS : now - lastAt;
                    lastAt = now;
                    int span = dt > windowS ? 0 : Math.Max(1, (int)Math.Round(dt / tickS));
                    SampleDisks(dt, span);
                    SampleNet(span);
                    tick++;
                    if (tick % 10 == 0 && Updated != null && !stop) Updated(Build());
                }
                catch (Exception ex) { Log.Write(ex); }
                nextTick += Ticks.TickMs;
                int wait = (int)(nextTick - clock.ElapsedMilliseconds);
                if (wait < -1000) { nextTick = clock.ElapsedMilliseconds; wait = 0; }   // fell behind (sleep): don't race to catch up
                if (wait > 0) wake.WaitOne(wait);
            }
            foreach (DiskState d in disks) d.Handle.Dispose();
        }

        void KickMetaRefresh()
        {
            if (Interlocked.CompareExchange(ref refreshingMeta, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { if (!stop) { RefreshAdapters(); RefreshVolumes(); } }
                catch (Exception ex) { Log.Write(ex); }
                finally { Interlocked.Exchange(ref refreshingMeta, 0); }
            });
        }

        // ---- disks ----

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inLen, byte[] outBuf, int outLen, out int ret, IntPtr ov);

        const uint IOCTL_DISK_PERFORMANCE = 0x70020, IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400,
                   IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x700A0, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x560000;

        struct DiskPerf
        {
            public long BytesRead, BytesWritten, ReadTime, WriteTime, IdleTime;
            public uint ReadCount, WriteCount, QueueDepth;
        }

        static SafeFileHandle Open(string path) { return CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); }   // no access asked: no admin needed

        void OpenDisks()
        {
            for (int n = 0, misses = 0; n < 64 && misses < 8; n++)
            {
                SafeFileHandle h = Open(@"\\.\PhysicalDrive" + n);
                if (h.IsInvalid) { h.Dispose(); misses++; continue; }
                DiskPerf p;
                if (!Perf(h, out p)) { h.Dispose(); continue; }
                DiskState d = new DiskState { Handle = h, Info = new DiskActivity { Number = n } };
                Describe(h, d.Info);
                disks.Add(d);
            }
        }

        static bool Perf(SafeFileHandle h, out DiskPerf p)
        {
            p = new DiskPerf();
            byte[] o = new byte[88];
            int r;
            if (!DeviceIoControl(h, IOCTL_DISK_PERFORMANCE, null, 0, o, o.Length, out r, IntPtr.Zero) || r < 52) return false;
            p.BytesRead = BitConverter.ToInt64(o, 0);
            p.BytesWritten = BitConverter.ToInt64(o, 8);
            p.ReadTime = BitConverter.ToInt64(o, 16);
            p.WriteTime = BitConverter.ToInt64(o, 24);
            p.IdleTime = BitConverter.ToInt64(o, 32);
            p.ReadCount = BitConverter.ToUInt32(o, 40);
            p.WriteCount = BitConverter.ToUInt32(o, 44);
            p.QueueDepth = BitConverter.ToUInt32(o, 48);
            return true;
        }

        static readonly string[] Buses = { "?", "SCSI", "ATAPI", "ATA", "1394", "SSA", "Fibre", "USB", "RAID", "iSCSI", "SAS", "SATA", "SD", "MMC", "Virtual", "Storage Spaces", "", "NVMe" };

        static void Describe(SafeFileHandle h, DiskActivity d)
        {
            byte[] q = new byte[12], o = new byte[1024];
            int r;
            if (DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, q, q.Length, o, o.Length, out r, IntPtr.Zero) && r >= 32)
            {
                string vendor = Ascii(o, BitConverter.ToInt32(o, 12)), product = Ascii(o, BitConverter.ToInt32(o, 16));
                d.Model = (vendor.Length > 0 && !product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? vendor + " " : "") + product;
                int bus = BitConverter.ToInt32(o, 28);
                d.Bus = bus >= 0 && bus < Buses.Length ? Buses[bus] : "bus " + bus;
            }
            q[0] = 7;   // StorageDeviceSeekPenaltyProperty: an SSD has none
            if (DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, q, q.Length, o, o.Length, out r, IntPtr.Zero) && r >= 9) d.Ssd = o[8] == 0;
            if (DeviceIoControl(h, IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 0, o, o.Length, out r, IntPtr.Zero) && r >= 32) d.Size = BitConverter.ToInt64(o, 24);
            if (d.Model.Length == 0) d.Model = "Disk " + d.Number;
        }

        static string Ascii(byte[] d, int off)
        {
            if (off <= 0 || off >= d.Length) return "";
            int e = off;
            while (e < d.Length && d[e] != 0) e++;
            return System.Text.Encoding.ASCII.GetString(d, off, e - off).Trim();
        }

        void RefreshVolumes()
        {
            Dictionary<int, List<VolumeInfo>> byDisk = new Dictionary<int, List<VolumeInfo>>();
            foreach (DriveInfo di in DriveInfo.GetDrives())
            {
                if (di.DriveType != DriveType.Fixed && di.DriveType != DriveType.Removable) continue;
                try
                {
                    int disk = -1;
                    using (SafeFileHandle h = Open(@"\\.\" + di.Name.TrimEnd('\\')))
                    {
                        byte[] o = new byte[256];
                        int r;
                        if (!h.IsInvalid && DeviceIoControl(h, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 0, o, o.Length, out r, IntPtr.Zero) && BitConverter.ToInt32(o, 0) > 0)
                            disk = BitConverter.ToInt32(o, 8);
                    }
                    if (disk < 0) continue;
                    VolumeInfo v = new VolumeInfo { Letter = di.Name.TrimEnd('\\') };
                    if (di.IsReady) { v.Free = di.TotalFreeSpace; v.Total = di.TotalSize; v.Label = di.VolumeLabel; }
                    List<VolumeInfo> l;
                    if (!byDisk.TryGetValue(disk, out l)) byDisk[disk] = l = new List<VolumeInfo>();
                    l.Add(v);
                }
                catch (Exception) { }
            }
            foreach (DiskState d in disks)
            {
                List<VolumeInfo> l;
                List<VolumeInfo> now = byDisk.TryGetValue(d.Info.Number, out l) ? l : new List<VolumeInfo>();
                lock (d) d.Info.Volumes = now;
            }
        }

        void SampleDisks(double dt, int span)
        {
            foreach (DiskState d in disks)
            {
                DiskPerf p;
                if (!Perf(d.Handle, out p)) { d.Read.Add(0, 0); d.Write.Add(0, 0); continue; }
                if (d.HasLast && span > 0)
                {
                    long rb = p.BytesRead - d.Last.BytesRead, wb = p.BytesWritten - d.Last.BytesWritten;
                    long ro = (long)p.ReadCount - d.Last.ReadCount, wo = (long)p.WriteCount - d.Last.WriteCount;
                    d.Read.AddSpan(rb, ro, span);
                    d.Write.AddSpan(wb, wo, span);
                    d.ReadOps += Math.Max(0, ro);
                    d.WriteOps += Math.Max(0, wo);
                    d.ReadTime += p.ReadTime - d.Last.ReadTime;
                    d.WriteTime += p.WriteTime - d.Last.WriteTime;
                    d.IdleTime += p.IdleTime - d.Last.IdleTime;
                    d.Elapsed += dt;
                }
                else if (d.HasLast && span == 0)
                {
                    // System sleep / multi-minute gap: don't dump accumulated bytes into one tick.
                    d.Read.Add(0, 0);
                    d.Write.Add(0, 0);
                }
                d.QueueMax = Math.Max(d.QueueMax, (int)p.QueueDepth);
                d.Last = p;
                d.HasLast = true;
                d.Info.TotalRead = p.BytesRead;
                d.Info.TotalWritten = p.BytesWritten;
            }
        }

        // ---- network ----

        sealed class AdapterMeta
        {
            public string Id, Name, Description, Type, Address;
            public long Speed;
            public bool Virtual;
            public NetworkInterface Nic;
        }

        void RefreshAdapters()
        {
            NetworkInterface[] all;
            try { all = NetworkInterface.GetAllNetworkInterfaces(); }
            catch (Exception ex) { Log.Write(ex); return; }
            List<AdapterMeta> found = new List<AdapterMeta>();
            foreach (NetworkInterface ni in all)
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.OperationalStatus != OperationalStatus.Up) continue;
                AdapterMeta m = new AdapterMeta
                {
                    Id = ni.Id, Nic = ni, Name = ni.Name, Description = ni.Description,
                    Type = TypeOf(ni), Speed = ni.Speed, Virtual = IsVirtual(ni), Address = ""
                };
                try
                {
                    foreach (UnicastIPAddressInformation a in ni.GetIPProperties().UnicastAddresses)
                        if (a.Address.AddressFamily == AddressFamily.InterNetwork) { m.Address = a.Address.ToString(); break; }
                }
                catch (Exception) { }
                found.Add(m);
            }
            lock (nets)
            {
                foreach (NetState n in nets.Values) n.Seen = false;
                foreach (AdapterMeta m in found)
                {
                    NetState s;
                    if (!nets.TryGetValue(m.Id, out s)) nets[m.Id] = s = new NetState { Info = new NetActivity() };
                    s.Nic = m.Nic;
                    s.Seen = true;
                    s.Info.Name = m.Name;
                    s.Info.Description = m.Description;
                    s.Info.Type = m.Type;
                    s.Info.Speed = m.Speed;
                    s.Info.Virtual = m.Virtual;
                    s.Info.Address = m.Address;
                }
                List<string> gone = new List<string>();
                foreach (KeyValuePair<string, NetState> kv in nets) if (!kv.Value.Seen) gone.Add(kv.Key);
                foreach (string g in gone) nets.Remove(g);
            }
        }

        internal static bool IsVirtual(NetworkInterface ni)
        {
            NetworkInterfaceType t = ni.NetworkInterfaceType;
            if (t == NetworkInterfaceType.Tunnel || t == NetworkInterfaceType.Ppp) return true;
            if (t != NetworkInterfaceType.Ethernet && t != NetworkInterfaceType.Wireless80211 && t != NetworkInterfaceType.GigabitEthernet &&
                t != NetworkInterfaceType.FastEthernetT && t != NetworkInterfaceType.FastEthernetFx && t != NetworkInterfaceType.Ethernet3Megabit) return true;
            string d = ni.Description.ToLowerInvariant();
            foreach (string w in new[] { "virtual", "vmware", "hyper-v", "virtualbox", "tap-", "tunnel", "vpn", "wintun", "wireguard", "loopback", "bluetooth" })
                if (d.Contains(w)) return true;
            return false;
        }

        static string TypeOf(NetworkInterface ni)
        {
            switch (ni.NetworkInterfaceType)
            {
                case NetworkInterfaceType.Wireless80211: return "Wi-Fi";
                case NetworkInterfaceType.Ethernet:
                case NetworkInterfaceType.GigabitEthernet:
                case NetworkInterfaceType.FastEthernetT:
                case NetworkInterfaceType.FastEthernetFx: return "Ethernet";
                case NetworkInterfaceType.Tunnel: return "Tunnel";
                default: return ni.NetworkInterfaceType.ToString() == "53" ? "Virtual" : ni.NetworkInterfaceType.ToString();
            }
        }

        void SampleNet(int span)
        {
            List<NetState> list;
            lock (nets) list = new List<NetState>(nets.Values);
            long sd = 0, su = 0, sdp = 0, sup = 0;
            foreach (NetState n in list)
            {
                long down, up, dpk, upk;
                try
                {
                    IPInterfaceStatistics st = n.Nic.GetIPStatistics();
                    down = st.BytesReceived; up = st.BytesSent;
                    dpk = st.UnicastPacketsReceived + st.NonUnicastPacketsReceived;
                    upk = st.UnicastPacketsSent + st.NonUnicastPacketsSent;
                }
                catch (Exception) { n.Down.Add(0, 0); n.Up.Add(0, 0); continue; }
                if (n.HasLast && span > 0)
                {
                    long dd = down - n.LastDown, du = up - n.LastUp, ddp = dpk - n.LastDownPk, dup = upk - n.LastUpPk;
                    n.Down.AddSpan(dd, ddp, span);
                    n.Up.AddSpan(du, dup, span);
                    if (!n.Info.Virtual) { sd += Math.Max(0, dd); su += Math.Max(0, du); sdp += Math.Max(0, ddp); sup += Math.Max(0, dup); }
                }
                else if (n.HasLast && span == 0)
                {
                    n.Down.Add(0, 0);
                    n.Up.Add(0, 0);
                }
                n.LastDown = down; n.LastUp = up; n.LastDownPk = dpk; n.LastUpPk = upk;
                n.HasLast = true;
                n.Info.TotalDown = down; n.Info.TotalUp = up;
            }
            if (span > 0)
            {
                sumDown.AddSpan(sd, sdp, span);
                sumUp.AddSpan(su, sup, span);
            }
            else
            {
                sumDown.Add(0, 0);
                sumUp.Add(0, 0);
            }
        }

        // ---- once a second ----

        ActivitySnapshot Build()
        {
            ActivitySnapshot s = new ActivitySnapshot { Time = DateTime.Now };
            double sec = 1.0;
            foreach (DiskState d in disks)
            {
                DiskActivity a, i = d.Info;
                lock (d)
                    a = new DiskActivity { Number = i.Number, Model = i.Model, Bus = i.Bus, Ssd = i.Ssd, Size = i.Size, Volumes = i.Volumes, TotalRead = i.TotalRead, TotalWritten = i.TotalWritten };
                long rb = d.Read.Last(10, false), wb = d.Write.Last(10, false), ro = d.Read.Last(10, true), wo = d.Write.Last(10, true);
                double el = d.Elapsed > 0 ? Math.Min(d.Elapsed, sec) : sec;
                a.ReadBps = rb / el; a.WriteBps = wb / el;
                a.ReadIops = ro / el; a.WriteIops = wo / el;
                a.ReadBytesPerOp = ro > 0 ? rb / (double)ro : 0;
                a.WriteBytesPerOp = wo > 0 ? wb / (double)wo : 0;
                a.ReadMs = d.ReadOps > 0 ? d.ReadTime / d.ReadOps / 10000.0 : 0;     // 100 ns units
                a.WriteMs = d.WriteOps > 0 ? d.WriteTime / d.WriteOps / 10000.0 : 0;
                a.ActivePct = d.Elapsed > 0 ? Math.Max(0, Math.Min(100, 100 - d.IdleTime / (d.Elapsed * 1e7) * 100)) : 0;
                a.Queue = d.QueueMax;
                a.ReadTicks = d.Read.Bytes(); a.WriteTicks = d.Write.Bytes();
                a.Read = Pattern.Of(a.ReadTicks, d.Read.Ops(), Ticks.TickMs / 1000.0, Pattern.DefaultFloor);
                a.Write = Pattern.Of(a.WriteTicks, d.Write.Ops(), Ticks.TickMs / 1000.0, Pattern.DefaultFloor);
                d.ReadTime = d.WriteTime = d.IdleTime = d.Elapsed = 0;
                d.ReadOps = d.WriteOps = 0;
                d.QueueMax = 0;
                s.Disks.Add(a);
            }
            List<NetState> netList;
            lock (nets) netList = new List<NetState>(nets.Values);
            foreach (NetState n in netList)
            {
                NetActivity i = n.Info;
                NetActivity a = new NetActivity
                {
                    Name = i.Name, Description = i.Description, Type = i.Type, Address = i.Address, Virtual = i.Virtual, Speed = i.Speed,
                    TotalDown = i.TotalDown, TotalUp = i.TotalUp,
                    DownBps = n.Down.Last(10, false), UpBps = n.Up.Last(10, false),
                    DownPps = n.Down.Last(10, true), UpPps = n.Up.Last(10, true),
                    DownTicks = n.Down.Bytes(), UpTicks = n.Up.Bytes()
                };
                a.Down = Pattern.Of(a.DownTicks, n.Down.Ops(), 0.1, Pattern.DefaultFloor);
                a.Up = Pattern.Of(a.UpTicks, n.Up.Ops(), 0.1, Pattern.DefaultFloor);
                s.Adapters.Add(a);
            }
            s.Adapters.Sort(delegate(NetActivity a, NetActivity b)
            {
                if (a.Virtual != b.Virtual) return a.Virtual ? 1 : -1;
                return (b.TotalDown + b.TotalUp).CompareTo(a.TotalDown + a.TotalUp);
            });
            s.DownBps = sumDown.Last(10, false); s.UpBps = sumUp.Last(10, false);
            s.DownTicks = sumDown.Bytes(); s.UpTicks = sumUp.Bytes();
            s.Down = Pattern.Of(s.DownTicks, sumDown.Ops(), 0.1, Pattern.DefaultFloor);
            s.Up = Pattern.Of(s.UpTicks, sumUp.Ops(), 0.1, Pattern.DefaultFloor);
            return s;
        }

        public void Dispose()
        {
            stop = true;
            wake.Set();
            if (thread.IsAlive) thread.Join(2000);
        }
    }
}
