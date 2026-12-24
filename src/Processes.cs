// Network, memory, CPU and I/O per app, once a second.
//
// Memory: one NtQuerySystemInformation(SystemProcessInformation) call lists every process with its
// private working set, the figure Task Manager shows as "Memory".
// Network: an ETW real-time session on the Microsoft-Windows-Kernel-Network provider, the source
// Resource Monitor uses. Each TCP/UDP send or receive is an event whose payload starts with the
// process id and the byte count. Starting the session needs administrator rights. Traffic to the
// computer itself (127.x, ::1) is left out, so the totals match the network adapters.
// Processes are grouped by exe name, like Task Manager groups an app's processes.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace BarkBarkTracker
{
    public sealed class AppUsage
    {
        public string Name = "";              // exe name, "chrome.exe"
        public int Count;                     // processes
        public float DownBps, UpBps;          // this second
        public long MemBytes;                 // private working set, all its processes
        public long VramBytes;                // video memory (dedicated), all graphics cards
        public long TotalDown, TotalUp;       // since the tracker started
        public float CpuPct;                  // share of the whole CPU (all cores = 100), this second
        public float IoReadBps, IoWriteBps;   // file and disk I/O, this second (cached reads too)
        public float NetBps { get { return DownBps + UpBps; } }
        public float IoBps { get { return IoReadBps + IoWriteBps; } }
    }

    public sealed class ProcessSnapshot
    {
        public DateTime Time;
        public List<AppUsage> Apps = new List<AppUsage>();
        public bool NetworkAvailable;         // false: no admin rights (or the session failed)
        public string NetworkError = "";
    }

    public sealed class ProcessMonitor : IDisposable
    {
        public event Action<ProcessSnapshot> Updated;   // on the monitor thread
        public int IntervalMs = 1000;

        readonly Thread thread;
        volatile bool stop;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        NetTrace net;
        readonly Dictionary<string, long[]> totals = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<int, string> lastNames = new Dictionary<int, string>();   // for processes that ended this second
        Dictionary<int, long[]> lastCounters = new Dictionary<int, long[]>();         // pid: cpu time, I/O read, I/O write

        public ProcessMonitor()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "processes" };
        }

        public void Start() { thread.Start(); }

        // Started once the first sensor reading is in: Windows' first read of these counters takes
        // seconds and would hold up the sensors, which read performance counters too.
        public void StartVideoMemory()
        {
            if (vramStarted) return;
            vramStarted = true;
            new Thread(VramLoop) { IsBackground = true, Name = "video memory" }.Start();
        }

        bool vramStarted;

        // Video memory per process: Windows' "GPU Process Memory" counters. The first read takes a few
        // seconds (Windows loads the counters), so it runs here, beside the rest.
        Dictionary<int, long> vram = new Dictionary<int, long>();

        void VramLoop()
        {
            System.Diagnostics.PerformanceCounterCategory cat;
            try { cat = new System.Diagnostics.PerformanceCounterCategory("GPU Process Memory"); }
            catch (Exception ex) { Log.Write("Video memory per app: " + ex.Message); return; }
            while (!stop)
            {
                try
                {
                    Dictionary<int, long> now = VramOf(cat.ReadCategory());
                    lock (wake) vram = now;
                }
                catch (Exception ex) { Log.Write("Video memory per app: " + ex.Message); wake.WaitOne(10000); }
                wake.WaitOne(IntervalMs);
            }
        }

        // Dedicated Usage can grow after allocations are freed (Windows KB 4490156).
        // Bound each process/adapter separately. Local can include system RAM on
        // integrated GPUs, so it must never raise a smaller dedicated reading.
        internal static long DedicatedBytes(long dedicated, long? local, long? committed)
        {
            if (local >= 0) dedicated = Math.Min(dedicated, local.Value);
            if (committed >= 0) dedicated = Math.Min(dedicated, committed.Value);
            return Math.Max(0, dedicated);
        }

        // Instances are "pid_1234_luid_0x..._phys_0", one per process and graphics card.
        internal static Dictionary<int, long> VramOf(System.Diagnostics.InstanceDataCollectionCollection data)
        {
            Dictionary<int, long> d = new Dictionary<int, long>();
            System.Diagnostics.InstanceDataCollection ded = data["Dedicated Usage"];
            if (ded == null) return d;
            var local = data["Local Usage"];
            var committed = data["Total Committed"];
            foreach (System.Diagnostics.InstanceData i in ded.Values)
            {
                int pid = PidOf(i.InstanceName);
                if (pid <= 0) continue;
                long v;
                d.TryGetValue(pid, out v);
                var l = local == null ? null : local[i.InstanceName];
                var c = committed == null ? null : committed[i.InstanceName];
                d[pid] = v + DedicatedBytes(i.RawValue, l == null ? (long?)null : l.RawValue,
                                           c == null ? (long?)null : c.RawValue);
            }
            return d;
        }

        internal static int PidOf(string instance)
        {
            if (instance == null || !instance.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) return 0;
            int end = instance.IndexOf('_', 4);
            int pid;
            return int.TryParse(end > 4 ? instance.Substring(4, end - 4) : instance.Substring(4), out pid) ? pid : 0;
        }

        void Loop()
        {
            net = new NetTrace();
            try { net.Start(); }
            catch (Exception ex) { Log.Write("Network per app: " + ex.Message); }
            DateTime last = DateTime.UtcNow;
            while (!stop)
            {
                try
                {
                    double secs = Math.Max(0.2, (DateTime.UtcNow - last).TotalSeconds);
                    last = DateTime.UtcNow;
                    Dictionary<int, long> v;
                    lock (wake) v = vram;
                    ProcessSnapshot s = Build(ProcessList.Read(), net.Take(), secs, v);
                    s.NetworkAvailable = net.Running;
                    s.NetworkError = net.Error;
                    if (Updated != null && !stop) Updated(s);
                }
                catch (Exception ex) { Log.Write(ex); }
                wake.WaitOne(IntervalMs);
            }
            net.Dispose();
        }

        // Groups processes and their traffic by exe name.
        internal ProcessSnapshot Build(List<ProcInfo> procs, Dictionary<int, long[]> traffic, double secs)
        {
            return Build(procs, traffic, secs, null);
        }

        internal ProcessSnapshot Build(List<ProcInfo> procs, Dictionary<int, long[]> traffic, double secs, Dictionary<int, long> vramByPid)
        {
            ProcessSnapshot s = new ProcessSnapshot { Time = DateTime.Now };
            Dictionary<string, AppUsage> byName = new Dictionary<string, AppUsage>(StringComparer.OrdinalIgnoreCase);
            Dictionary<int, string> names = new Dictionary<int, string>();
            Dictionary<int, long[]> counters = new Dictionary<int, long[]>();
            double cpuCapacity = secs * 1e7 * Environment.ProcessorCount;
            foreach (ProcInfo p in procs)
            {
                names[p.Pid] = p.Name;
                AppUsage a = Get(byName, p.Name);
                a.Count++;
                a.MemBytes += p.PrivateBytes;
                // CPU and I/O: the change since the last second, for the same process
                counters[p.Pid] = new[] { p.CpuTime, p.IoRead, p.IoWrite };
                long[] was;
                string wasName;
                if (lastCounters.TryGetValue(p.Pid, out was) && lastNames.TryGetValue(p.Pid, out wasName) && wasName == p.Name)
                {
                    a.CpuPct += (float)(Math.Max(0, p.CpuTime - was[0]) / cpuCapacity * 100);
                    a.IoReadBps += (float)(Math.Max(0, p.IoRead - was[1]) / secs);
                    a.IoWriteBps += (float)(Math.Max(0, p.IoWrite - was[2]) / secs);
                }
                long v;
                if (vramByPid != null && vramByPid.TryGetValue(p.Pid, out v)) a.VramBytes += v;
            }
            foreach (KeyValuePair<int, long[]> t in traffic)
            {
                string name;
                if (!names.TryGetValue(t.Key, out name) && !lastNames.TryGetValue(t.Key, out name)) name = "Process " + t.Key;
                AppUsage a = Get(byName, name);
                a.DownBps += (float)(t.Value[0] / secs);
                a.UpBps += (float)(t.Value[1] / secs);
                long[] tot;
                if (!totals.TryGetValue(name, out tot)) totals[name] = tot = new long[2];
                tot[0] += t.Value[0];
                tot[1] += t.Value[1];
            }
            foreach (AppUsage a in byName.Values)
            {
                long[] tot;
                if (totals.TryGetValue(a.Name, out tot)) { a.TotalDown = tot[0]; a.TotalUp = tot[1]; }
            }
            lastNames.Clear();
            foreach (KeyValuePair<int, string> kv in names) lastNames[kv.Key] = kv.Value;
            lastCounters = counters;
            s.Apps.AddRange(byName.Values);
            return s;
        }

        static AppUsage Get(Dictionary<string, AppUsage> d, string name)
        {
            AppUsage a;
            if (!d.TryGetValue(name, out a)) d[name] = a = new AppUsage { Name = name };
            return a;
        }

        public void Dispose()
        {
            stop = true;
            wake.Set();
            if (thread.IsAlive) thread.Join(3000);
        }
    }

    // Each app's I/O and network, second by second, for the last 70 s: to tell which apps were busy
    // while a disk or adapter was. Apps' I/O counters don't say which disk, so this goes by timing.
    public sealed class AppTimeline
    {
        public const int IoRead = 0, IoWrite = 1, Down = 2, Up = 3;
        readonly Dictionary<long, Dictionary<string, float[]>> seconds = new Dictionary<long, Dictionary<string, float[]>>();

        static long Key(DateTime t) { return t.Ticks / TimeSpan.TicksPerSecond; }

        // A snapshot's rates cover the second before its time.
        public void Add(ProcessSnapshot s)
        {
            DateTime t = s.Time == default(DateTime) ? DateTime.Now : s.Time;
            Dictionary<string, float[]> d = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
            foreach (AppUsage a in s.Apps)
                if (a.IoReadBps > 0 || a.IoWriteBps > 0 || a.DownBps > 0 || a.UpBps > 0)
                    d[a.Name] = new[] { a.IoReadBps, a.IoWriteBps, a.DownBps, a.UpBps };
            long k = Key(t.AddMilliseconds(-500));
            seconds[k] = d;
            List<long> old = new List<long>();
            foreach (long s2 in seconds.Keys) if (s2 < k - 70) old.Add(s2);
            foreach (long s2 in old) seconds.Remove(s2);
        }

        // The apps with the most of one figure in the seconds a stream was active, with their share.
        // active: the stream's ticks, oldest first, the last one ending at end.
        public List<KeyValuePair<string, double>> Who(bool[] active, DateTime end, int tickMs, int field, int n)
        {
            List<KeyValuePair<string, double>> top = new List<KeyValuePair<string, double>>();
            if (active == null) return top;
            HashSet<long> secs = new HashSet<long>();
            for (int i = 0; i < active.Length; i++)
                if (active[i]) secs.Add(Key(end.AddMilliseconds(-(active.Length - 1 - i) * (double)tickMs)));
            Dictionary<string, double> sum = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            double total = 0;
            foreach (long k in secs)
            {
                Dictionary<string, float[]> d;
                if (!seconds.TryGetValue(k, out d)) continue;
                foreach (KeyValuePair<string, float[]> kv in d)
                {
                    double v = kv.Value[field];
                    if (v <= 0) continue;
                    double was;
                    sum.TryGetValue(kv.Key, out was);
                    sum[kv.Key] = was + v;
                    total += v;
                }
            }
            if (total <= 0) return top;
            foreach (KeyValuePair<string, double> kv in sum) top.Add(new KeyValuePair<string, double>(kv.Key, kv.Value / total));
            top.Sort(delegate(KeyValuePair<string, double> a, KeyValuePair<string, double> b) { return b.Value.CompareTo(a.Value); });
            if (top.Count > n) top.RemoveRange(n, top.Count - n);
            return top;
        }
    }

    // Ranks apps by their last three minutes: every second's figure counts, the recent ones most
    // (weight e^(-age/60 s): now 1, a minute ago 0.37, three minutes ago 0.05). So an app that was busy
    // all along stays ahead of a short spike, and one that just went quiet slides down soon.
    public sealed class RecentRank
    {
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(3);
        public static double HalfLifeSeconds = 60;   // the decay's time constant

        readonly Dictionary<string, Queue<KeyValuePair<DateTime, double>>> seen =
            new Dictionary<string, Queue<KeyValuePair<DateTime, double>>>(StringComparer.OrdinalIgnoreCase);

        public void Add(string app, double value, DateTime now)
        {
            Queue<KeyValuePair<DateTime, double>> q;
            if (!seen.TryGetValue(app, out q)) seen[app] = q = new Queue<KeyValuePair<DateTime, double>>();
            q.Enqueue(new KeyValuePair<DateTime, double>(now, value));
        }

        // Drops figures older than the window, and apps with none left.
        public void Clear() { seen.Clear(); }

        public void Prune(DateTime now)
        {
            List<string> empty = new List<string>();
            foreach (KeyValuePair<string, Queue<KeyValuePair<DateTime, double>>> kv in seen)
            {
                while (kv.Value.Count > 0 && now - kv.Value.Peek().Key > Window) kv.Value.Dequeue();
                if (kv.Value.Count == 0) empty.Add(kv.Key);
            }
            foreach (string e in empty) seen.Remove(e);
        }

        public double Score(string app, DateTime now)
        {
            Queue<KeyValuePair<DateTime, double>> q;
            if (!seen.TryGetValue(app, out q)) return 0;
            double s = 0;
            foreach (KeyValuePair<DateTime, double> p in q)
            {
                double age = (now - p.Key).TotalSeconds;
                if (age <= Window.TotalSeconds) s += p.Value * Math.Exp(-age / HalfLifeSeconds);
            }
            return s;
        }

        // The top apps by score (apps with no score left out).
        public List<string> Top(int n, DateTime now)
        {
            List<KeyValuePair<string, double>> all = new List<KeyValuePair<string, double>>();
            foreach (string app in seen.Keys)
            {
                double s = Score(app, now);
                if (s > 0) all.Add(new KeyValuePair<string, double>(app, s));
            }
            all.Sort(delegate(KeyValuePair<string, double> a, KeyValuePair<string, double> b)
            {
                int r = b.Value.CompareTo(a.Value);
                return r != 0 ? r : string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
            });
            List<string> top = new List<string>();
            for (int i = 0; i < all.Count && i < n; i++) top.Add(all[i].Key);
            return top;
        }
    }

    // ---- every process, with its private working set ----

    public sealed class ProcInfo
    {
        public int Pid;
        public string Name = "";
        public long PrivateBytes;
        public long CpuTime;           // user + kernel, 100 ns units, since it started
        public long IoRead, IoWrite;   // bytes, every read/write the process made (files, disks, devices)
    }

    public static class ProcessList
    {
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int needed);
        const int SystemProcessInformation = 5;
        const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

        public static List<ProcInfo> Read()
        {
            List<ProcInfo> list = new List<ProcInfo>();
            int size = 1 << 20;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    int needed;
                    int st = NtQuerySystemInformation(SystemProcessInformation, buf, size, out needed);
                    if (st == StatusInfoLengthMismatch) { size = Math.Max(size * 2, needed + (1 << 16)); continue; }
                    if (st != 0) throw new InvalidOperationException("NtQuerySystemInformation failed: 0x" + st.ToString("X8"));
                    // SYSTEM_PROCESS_INFORMATION, x64 offsets
                    long p = buf.ToInt64();
                    while (true)
                    {
                        IntPtr e = new IntPtr(p);
                        int next = Marshal.ReadInt32(e, 0x00);
                        long privateWs = Marshal.ReadInt64(e, 0x08);
                        long cpu = Marshal.ReadInt64(e, 0x28) + Marshal.ReadInt64(e, 0x30);   // user + kernel time, 100 ns
                        long ioRead = Marshal.ReadInt64(e, 0xE8), ioWrite = Marshal.ReadInt64(e, 0xF0);   // Read/WriteTransferCount
                        int nameLen = Marshal.ReadInt16(e, 0x38) & 0xFFFF;
                        IntPtr namePtr = Marshal.ReadIntPtr(e, 0x40);
                        int pid = (int)Marshal.ReadIntPtr(e, 0x50).ToInt64();
                        string name = nameLen > 0 && namePtr != IntPtr.Zero ? Marshal.PtrToStringUni(namePtr, nameLen / 2) : pid == 0 ? "System Idle Process" : "System";
                        if (pid != 0) list.Add(new ProcInfo { Pid = pid, Name = name, PrivateBytes = privateWs, CpuTime = cpu, IoRead = ioRead, IoWrite = ioWrite });
                        if (next == 0) break;
                        p += next;
                    }
                    return list;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return list;
        }
    }

    // ---- bytes sent and received per process, from ETW ----

    public sealed class NetTrace : IDisposable
    {
        public static string SessionName = App.IsDebug ? "BBSystemTracker Debug Network" : "BBSystemTracker Network";
        static readonly Guid KernelNetwork = new Guid("7DD42A49-5329-4832-8DFD-43D979153A88");

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int StartTraceW(out ulong handle, string name, IntPtr props);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int ControlTraceW(ulong handle, string name, IntPtr props, int code);
        [DllImport("advapi32.dll")] static extern int EnableTraceEx2(ulong handle, ref Guid provider, int control, byte level, ulong any, ulong all, int timeout, IntPtr parameters);
        [DllImport("advapi32.dll")] static extern ulong OpenTraceW(IntPtr logfile);
        [DllImport("advapi32.dll")] static extern int ProcessTrace(ulong[] handles, int count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")] static extern int CloseTrace(ulong handle);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void RecordCallback(IntPtr record);

        const int PropsSize = 120, NameOffset = 120, PropsTotal = 120 + 2 * 256;
        const int LogfileSize = 448;
        const int ErrorAlreadyExists = 183, ErrorAccessDenied = 5;
        const ulong InvalidHandle = ulong.MaxValue;

        readonly object gate = new object();
        Dictionary<int, long[]> counts = new Dictionary<int, long[]>();
        ulong session, trace = InvalidHandle;
        IntPtr logfile, loggerName;
        RecordCallback callback;   // kept alive while ETW may call it
        Thread pump;
        public bool Running { get; private set; }
        public string Error = "";

        public void Start()
        {
            if (!Native.IsAdmin()) { Error = "needs administrator"; return; }
            IntPtr props = Props();
            try
            {
                int r = StartTraceW(out session, SessionName, props);
                if (r == ErrorAlreadyExists)
                {
                    // left over from a copy that crashed: stop it, start again
                    ControlTraceW(0, SessionName, Props(props), 1);
                    r = StartTraceW(out session, SessionName, Props(props));
                }
                if (r == ErrorAccessDenied) { Error = "needs administrator"; return; }
                if (r != 0) { Error = "could not start (error " + r + ")"; return; }
            }
            finally { Marshal.FreeHGlobal(props); }

            Guid g = KernelNetwork;
            int e = EnableTraceEx2(session, ref g, 1, 4, 0x30, 0, 0, IntPtr.Zero);   // IPv4 | IPv6, information level
            if (e != 0) { Error = "could not listen (error " + e + ")"; StopSession(); return; }

            callback = OnRecord;
            loggerName = Marshal.StringToHGlobalUni(SessionName);
            logfile = Marshal.AllocHGlobal(LogfileSize);
            for (int i = 0; i < LogfileSize; i += 8) Marshal.WriteInt64(logfile, i, 0);
            Marshal.WriteIntPtr(logfile, 8, loggerName);
            Marshal.WriteInt32(logfile, 28, 0x00000100 | 0x10000000);   // real time, EVENT_RECORD callbacks
            Marshal.WriteIntPtr(logfile, 424, Marshal.GetFunctionPointerForDelegate(callback));
            trace = OpenTraceW(logfile);
            if (trace == InvalidHandle) { Error = "could not open (error " + Marshal.GetLastWin32Error() + ")"; StopSession(); return; }
            pump = new Thread(delegate() { ProcessTrace(new[] { trace }, 1, IntPtr.Zero, IntPtr.Zero); }) { IsBackground = true, Name = "etw network" };
            pump.Start();
            Running = true;
        }

        static IntPtr Props() { return Props(Marshal.AllocHGlobal(PropsTotal)); }

        static IntPtr Props(IntPtr p)
        {
            for (int i = 0; i < PropsTotal; i += 4) Marshal.WriteInt32(p, i, 0);
            Marshal.WriteInt32(p, 0, PropsTotal);          // Wnode.BufferSize
            Marshal.WriteInt32(p, 40, 1);                  // Wnode.ClientContext: QPC time stamps
            Marshal.WriteInt32(p, 44, 0x00020000);         // Wnode.Flags: WNODE_FLAG_TRACED_GUID
            Marshal.WriteInt32(p, 48, 64);                 // BufferSize, KB
            Marshal.WriteInt32(p, 64, 0x00000100);         // LogFileMode: EVENT_TRACE_REAL_TIME_MODE
            Marshal.WriteInt32(p, 68, 1);                  // FlushTimer, s
            Marshal.WriteInt32(p, 116, NameOffset);        // LoggerNameOffset
            return p;
        }

        // Bytes per process since the last call: [received, sent].
        public Dictionary<int, long[]> Take()
        {
            lock (gate)
            {
                Dictionary<int, long[]> c = counts;
                counts = new Dictionary<int, long[]>();
                return c;
            }
        }

        // EVENT_RECORD (x64): EventHeader.EventDescriptor.Id at 40, UserDataLength at 86, UserData at 96.
        internal void OnRecord(IntPtr record)
        {
            try
            {
                int id = Marshal.ReadInt16(record, 40) & 0xFFFF;
                int len = Marshal.ReadInt16(record, 86) & 0xFFFF;
                IntPtr data = Marshal.ReadIntPtr(record, 96);
                bool send, v6;
                if (!Kind(id, out send, out v6) || data == IntPtr.Zero || len < 8) return;
                int pid = Marshal.ReadInt32(data, 0);
                long size = Marshal.ReadInt32(data, 4) & 0xFFFFFFFFL;
                if (Local(data, len, v6)) return;
                lock (gate)
                {
                    long[] c;
                    if (!counts.TryGetValue(pid, out c)) counts[pid] = c = new long[2];
                    c[send ? 1 : 0] += size;
                }
            }
            catch { }   // never let an exception reach ETW
        }

        // Kernel-Network event ids: TCP 10/11 (IPv4 send/receive), 26/27 (IPv6); UDP 42/43, 58/59.
        static bool Kind(int id, out bool send, out bool v6)
        {
            send = id == 10 || id == 26 || id == 42 || id == 58;
            v6 = id == 26 || id == 27 || id == 58 || id == 59;
            return send || id == 11 || id == 27 || id == 43 || id == 59;
        }

        // Payload after pid and size: daddr, saddr (4 bytes each for IPv4, 16 for IPv6).
        static bool Local(IntPtr data, int len, bool v6)
        {
            if (!v6) return len >= 16 && Marshal.ReadByte(data, 8) == 127 && Marshal.ReadByte(data, 12) == 127;
            if (len < 40) return false;
            for (int i = 0; i < 15; i++) if (Marshal.ReadByte(data, 8 + i) != 0) return false;
            return Marshal.ReadByte(data, 23) == 1;   // ::1
        }

        void StopSession()
        {
            IntPtr props = Props();
            try { ControlTraceW(session, null, props, 1); }   // EVENT_TRACE_CONTROL_STOP
            finally { Marshal.FreeHGlobal(props); }
            session = 0;
        }

        public void Dispose()
        {
            if (trace != InvalidHandle) { CloseTrace(trace); trace = InvalidHandle; }
            if (session != 0) StopSession();
            if (pump != null) pump.Join(2000);
            Running = false;
            if (logfile != IntPtr.Zero) { Marshal.FreeHGlobal(logfile); logfile = IntPtr.Zero; }
            if (loggerName != IntPtr.Zero) { Marshal.FreeHGlobal(loggerName); loggerName = IntPtr.Zero; }
        }
    }
}
