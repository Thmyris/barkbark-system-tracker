using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace BarkBarkTracker
{
    // Other computers on the Tailscale network. Linux ones are read over SSH (with your own keys):
    // one hidden ssh session each, running a small sh loop that prints /proc once a second.
    // Nothing is installed on them.

    public sealed class Peer
    {
        public string Name = "", Host = "", Ip = "", Os = "";
        public bool Online;
        public string LastSeen = "";
        // Tagged nodes aren't anyone's device: services, here Docker containers with Tailscale in them.
        public string[] Tags = new string[0];
        public string Addr = "";       // the address it is reached at directly (LAN or public), when known
        public string HostedOn = "";   // the device with that same address: the PC it runs on
        public bool Container { get { return Tags.Length > 0; } }
    }

    public static class Tailnet
    {
        public static string Exe()
        {
            string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Tailscale\tailscale.exe");
            if (File.Exists(pf)) return pf;
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                try { string p = Path.Combine(dir.Trim(), "tailscale.exe"); if (File.Exists(p)) return p; } catch (Exception) { }
            return null;
        }

        // The other machines of the tailnet, or null when Tailscale isn't there or isn't running.
        public static List<Peer> Peers()
        {
            string exe = Exe();
            if (exe == null) return null;
            string json = Run(exe, "status --json", 8000);
            if (string.IsNullOrEmpty(json)) return null;
            return Parse(json);
        }

        public static List<Peer> Parse(string json)
        {
            JavaScriptSerializer js = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
            Dictionary<string, object> root = js.DeserializeObject(json) as Dictionary<string, object>;
            List<Peer> list = new List<Peer>();
            if (root == null) return list;
            object peers;
            if (!root.TryGetValue("Peer", out peers) || !(peers is Dictionary<string, object>)) return list;
            foreach (object o in ((Dictionary<string, object>)peers).Values)
            {
                Dictionary<string, object> p = o as Dictionary<string, object>;
                if (p == null) continue;
                Peer peer = new Peer();
                peer.Host = Str(p, "HostName");
                string dns = Str(p, "DNSName");
                peer.Name = dns.Length > 0 ? dns.Split('.')[0] : peer.Host;
                peer.Os = Str(p, "OS");
                object on;
                peer.Online = p.TryGetValue("Online", out on) && on is bool && (bool)on;
                object ips;
                if (p.TryGetValue("TailscaleIPs", out ips) && ips is object[] && ((object[])ips).Length > 0) peer.Ip = ((object[])ips)[0] as string ?? "";
                peer.LastSeen = Str(p, "LastSeen");
                object tags;
                if (p.TryGetValue("Tags", out tags) && tags is object[])
                    peer.Tags = Array.ConvertAll((object[])tags, delegate(object t) { return t as string ?? ""; });
                peer.Addr = HostOf(Str(p, "CurAddr"));
                if (peer.Ip.Length > 0) list.Add(peer);
            }
            // a container is reached at the same address as the PC it runs on
            foreach (Peer c in list)
                if (c.Container && c.Addr.Length > 0)
                    foreach (Peer d in list)
                        if (!d.Container && d.Addr == c.Addr) { c.HostedOn = d.Name; break; }
            list.Sort(delegate(Peer a, Peer b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            return list;
        }

        // "192.168.1.69:41641" or "[fe80::1]:41641" -> the address alone
        internal static string HostOf(string endpoint)
        {
            if (endpoint.Length == 0) return "";
            if (endpoint.StartsWith("[", StringComparison.Ordinal)) { int e = endpoint.IndexOf(']'); return e > 0 ? endpoint.Substring(1, e - 1) : endpoint; }
            int c = endpoint.LastIndexOf(':');
            return c > 0 && endpoint.IndexOf(':') == c ? endpoint.Substring(0, c) : endpoint;
        }

        static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v is string ? (string)v : ""; }

        internal static string Run(string exe, string args, int timeoutMs)
        {
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using (Process p = Process.Start(si))
                {
                    p.ErrorDataReceived += delegate { };
                    p.BeginErrorReadLine();
                    string outp = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch (Exception) { } return null; }
                    return outp;
                }
            }
            catch (Exception ex) { Log.Write(ex); return null; }
        }

        public static bool PortOpen(string ip, int port, int timeoutMs)
        {
            try
            {
                using (TcpClient c = new TcpClient())
                    return c.ConnectAsync(ip, port).Wait(timeoutMs) && c.Connected;
            }
            catch (Exception) { return false; }
        }
    }

    // A Windows job that closes the ssh processes when the tracker ends, however it ends.
    static class KillWithUs
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool SetInformationJobObject(IntPtr job, int infoClass, byte[] info, int length);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        static IntPtr job;
        static readonly object gate = new object();

        public static void Add(Process p)
        {
            try
            {
                lock (gate)
                {
                    if (job == IntPtr.Zero)
                    {
                        job = CreateJobObject(IntPtr.Zero, null);
                        byte[] info = new byte[144];   // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, x64
                        BitConverter.GetBytes(0x2000).CopyTo(info, 16);   // LimitFlags: KILL_ON_JOB_CLOSE
                        SetInformationJobObject(job, 9, info, info.Length);
                    }
                    AssignProcessToJobObject(job, p.Handle);
                }
            }
            catch (Exception ex) { Log.Write(ex); }
        }
    }

    // How to SSH to a machine: found by trying, then remembered in the settings ("ssh.<name>").
    public static class SshAccess
    {
        public static string SshExe()
        {
            string sys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"OpenSSH\ssh.exe");
            return File.Exists(sys) ? sys : "ssh.exe";
        }

        // Common options: never ask anything (no password prompts), remember new host keys.
        public static string Options(int connectTimeout)
        {
            return "-o BatchMode=yes -o ConnectTimeout=" + connectTimeout + " -o StrictHostKeyChecking=accept-new -o ServerAliveInterval=5 -o ServerAliveCountMax=3 -o LogLevel=ERROR";
        }

        // The names in ~/.ssh/config ("Host pi3b") with their HostName, lower case.
        public static Dictionary<string, string> ConfigHosts()
        {
            Dictionary<string, string> hosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".ssh\config");
            try
            {
                if (!File.Exists(path)) return hosts;
                List<string> current = new List<string>();
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    Match m = Regex.Match(line, @"^(\w+)\s*=?\s*(.+)$");
                    if (!m.Success) continue;
                    string key = m.Groups[1].Value.ToLowerInvariant(), val = m.Groups[2].Value.Trim();
                    if (key == "host")
                    {
                        current.Clear();
                        foreach (string h in val.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                            if (h.IndexOfAny(new[] { '*', '?', '!' }) < 0) { current.Add(h); hosts[h] = h; }
                    }
                    else if (key == "hostname") foreach (string h in current) hosts[h] = val;
                }
            }
            catch (Exception ex) { Log.Write(ex); }
            return hosts;
        }

        // What to try, best first: a saved target, a ~/.ssh/config entry named like the machine (its
        // user and key, at the Tailscale address), then root, your Windows user name and pi.
        public static List<string> Candidates(Peer p)
        {
            List<string> c = new List<string>();
            string saved = Settings.Get("ssh." + p.Name);
            if (!string.IsNullOrEmpty(saved)) c.Add(saved);
            foreach (KeyValuePair<string, string> kv in ConfigHosts())
                if (string.Equals(kv.Key, p.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(kv.Key, p.Host, StringComparison.OrdinalIgnoreCase) ||
                    kv.Value == p.Ip)
                {
                    string t = "-o HostName=" + p.Ip + " " + kv.Key;   // its user and key, at the Tailscale address
                    if (!c.Contains(t)) c.Add(t);
                }
            foreach (string user in new[] { "root", Environment.UserName.ToLowerInvariant(), "pi" })
                if (!c.Contains(user + "@" + p.Ip)) c.Add(user + "@" + p.Ip);
            return c;
        }

        // The first target that logs in with a key, or null. why: what went wrong otherwise.
        public static string Find(Peer p, out string why)
        {
            why = "";
            List<string> cands = Candidates(p);
            if (!Tailnet.PortOpen(p.Ip, 22, 3000))
            {
                why = "no SSH: port 22 is closed";
                return null;
            }
            foreach (string c in cands)
            {
                string outp = Tailnet.Run(SshExe(), Options(6) + " " + c + " echo bbst-ok", 15000);
                if (outp != null && outp.Contains("bbst-ok"))
                {
                    Settings.Set("ssh." + p.Name, c);
                    return c;
                }
            }
            why = "SSH is there, but none of your keys gets in";
            return null;
        }
    }

    // ---- one reading of a Linux machine, and what changed since the last ----

    public sealed class RemoteDisk
    {
        public string Name;
        public double ReadBps, WriteBps, ReadIops, WriteIops, BusyPct;
        public Pattern Read, Write;
    }

    public sealed class RemoteNet
    {
        public string Name;
        public double DownBps, UpBps;
        public long DownTotal, UpTotal;
        public Pattern Down, Up;
    }

    public sealed class RemoteFs
    {
        public string Device, Mount;
        public long SizeKb, UsedKb;
    }

    public sealed class RemoteGpu
    {
        public string Name;
        public float? Load, MemUsedMb, MemTotalMb, Temp, Power;
    }

    public sealed class RemoteService
    {
        public string Name = "";      // unit name without ".service"
        public string Scope = "sys";  // "sys" or "user"
        public string State = "";     // active, inactive, failed, activating, deactivating, reloading
        public string SubState = "";  // running, dead, exited, start, ...
        public bool Custom;           // regular .service file in /etc/systemd/system or ~/.config/systemd/user
        public bool Alive { get { return State == "active"; } }
        public bool Failed { get { return State == "failed"; } }
        public bool Transitioning { get { return State == "activating" || State == "deactivating" || State == "reloading"; } }
        public string StatusText
        {
            get
            {
                if (Alive) return "alive";
                if (State == "activating" || State == "reloading") return "starting";
                if (State == "deactivating") return "stopping";
                if (Failed) return "dead (failed)";
                return "dead";
            }
        }
    }

    public sealed class RemoteSample
    {
        public DateTime Time;
        public double UptimeS;
        public float CpuPct;
        public float[] CorePct = new float[0];
        public int Cores;
        public long MemTotalKb, MemAvailKb, SwapTotalKb, SwapFreeKb, CachedKb;
        public string Load = "";
        public int Running, Tasks;
        public float? CpuTemp;
        public string CpuTempName = "";
        public float? HottestTemp;
        public string HottestName = "";
        public List<RemoteDisk> Disks = new List<RemoteDisk>();
        public List<RemoteNet> Nets = new List<RemoteNet>();
        public List<RemoteFs> Filesystems = new List<RemoteFs>();
        public List<RemoteGpu> Gpus = new List<RemoteGpu>();
        public List<RemoteService> Services = new List<RemoteService>();
        public float? CpuMhz, CpuMaxMhz;    // cpufreq
        public int? Throttled;              // Raspberry Pi: vcgencmd get_throttled bits
        public float? GpuCoreMhz;           // Raspberry Pi: VideoCore clock
    }

    // Turns frames of the remote script's output into samples. Keeps the last counters and 2 min of
    // per-second history for the burst/batch patterns.
    public sealed class RemoteParser
    {
        public const int Window = 120;   // seconds kept for patterns
        double lastUptime = -1;
        long[] lastCpu;
        long[][] lastCores = new long[0][];
        readonly Dictionary<string, long[]> lastDisk = new Dictionary<string, long[]>();
        readonly Dictionary<string, long[]> lastNet = new Dictionary<string, long[]>();
        readonly Dictionary<string, Series> series = new Dictionary<string, Series>();
        List<RemoteService> lastServices = new List<RemoteService>();

        sealed class Series
        {
            public readonly long[] Bytes = new long[Window], Ops = new long[Window];
            int next, filled;
            public void Add(long b, long o) { Bytes[next] = Math.Max(0, b); Ops[next] = Math.Max(0, o); next = (next + 1) % Window; if (filled < Window) filled++; }
            public Pattern Pattern()
            {
                long[] b = new long[filled], o = new long[filled];
                for (int i = 0; i < filled; i++) { int k = (next - filled + i + Window) % Window; b[i] = Bytes[k]; o[i] = Ops[k]; }
                return BarkBarkTracker.Pattern.Of(b, o, 1.0, BarkBarkTracker.Pattern.DefaultFloor * 10);
            }
        }

        Series Of(string key) { Series s; if (!series.TryGetValue(key, out s)) series[key] = s = new Series(); return s; }

        static readonly Regex WholeDisk = new Regex(@"^(sd[a-z]+|hd[a-z]+|vd[a-z]+|xvd[a-z]+|nvme\d+n\d+|mmcblk\d+)$");
        static readonly Regex VirtualNet = new Regex(@"^(lo|veth|docker|br-|virbr|cni|flannel|cali|vxlan|tailscale|tun|tap|kube|wg)");

        static long L(string s) { long v; return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0; }
        static double Dbl(string s) { double v; return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0; }
        static float? F(string s) { float v; return float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? (float?)v : null; }

        // One frame: the lines between "@@T" and "@@E". Null for the first (no deltas yet).
        public RemoteSample Add(List<string> lines, DateTime now)
        {
            RemoteSample s = new RemoteSample { Time = now };
            double uptime = -1;
            long[] cpu = null;
            List<long[]> cores = new List<long[]>();
            Dictionary<string, long[]> disk = new Dictionary<string, long[]>(), net = new Dictionary<string, long[]>();
            HashSet<string> readOnly = new HashSet<string>();
            bool hasServices = false;
            Dictionary<string, RemoteService> svcMap = null;
            foreach (string line in lines)
            {
                string[] f = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (f.Length == 0) continue;
                switch (f[0])
                {
                    case "@@T": if (f.Length > 1) uptime = Dbl(f[1]); break;
                    case "@@L":
                        if (f.Length > 4)
                        {
                            s.Load = f[1] + " " + f[2] + " " + f[3];
                            string[] rt = f[4].Split('/');
                            if (rt.Length == 2) { s.Running = (int)L(rt[0]); s.Tasks = (int)L(rt[1]); }
                        }
                        break;
                    case "@@N":
                        {
                            string rest = line.Substring(3).Trim();
                            int c = rest.IndexOf(':');
                            if (c < 0) break;
                            string name = rest.Substring(0, c).Trim();
                            string[] v = rest.Substring(c + 1).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                            if (v.Length >= 10 && !VirtualNet.IsMatch(name)) net[name] = new[] { L(v[0]), L(v[1]), L(v[8]), L(v[9]) };
                        }
                        break;
                    case "@@D":
                        if (f.Length >= 14 && WholeDisk.IsMatch(f[3]))
                            disk[f[3]] = new[] { L(f[4]), L(f[6]), L(f[8]), L(f[10]), L(f[13]) };   // reads, sectors read, writes, sectors written, ms busy
                        break;
                    case "@@Z":
                    case "@@H":
                        if (f.Length >= 3)
                        {
                            float? milli = F(f[f.Length - 1]);
                            if (!milli.HasValue || milli.Value <= 0 || milli.Value > 150000) break;
                            float c = milli.Value / 1000f;
                            string name = string.Join(" ", f, 1, f.Length - 2);
                            string low = name.ToLowerInvariant();
                            bool isCpu = Regex.IsMatch(low, @"^(coretemp|k10temp|zenpower|cpu_thermal|cpu-thermal|x86_pkg_temp|soc_thermal|cpu)");
                            if (isCpu && (!s.CpuTemp.HasValue || c > s.CpuTemp.Value)) { s.CpuTemp = c; s.CpuTempName = name; }
                            if (!s.HottestTemp.HasValue || c > s.HottestTemp.Value) { s.HottestTemp = c; s.HottestName = name; }
                        }
                        break;
                    case "@@G":
                        {
                            string[] g = line.Substring(3).Split(',');
                            if (g.Length >= 6)
                                s.Gpus.Add(new RemoteGpu { Name = g[0].Trim(), Load = F(g[1]), MemUsedMb = F(g[2]), MemTotalMb = F(g[3]), Temp = F(g[4]), Power = F(g[5]) });
                        }
                        break;
                    case "@@C":   // cpufreq, kHz: current, max
                        if (f.Length > 1 && F(f[1]).HasValue) s.CpuMhz = F(f[1]) / 1000f;
                        if (f.Length > 2 && F(f[2]).HasValue) s.CpuMaxMhz = F(f[2]) / 1000f;
                        break;
                    case "@@V":   // Raspberry Pi: throttled bits (0x...), VideoCore clock (Hz)
                        if (f.Length > 1)
                        {
                            int bits;
                            string hex = f[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? f[1].Substring(2) : f[1];
                            if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bits)) s.Throttled = bits;
                        }
                        if (f.Length > 2 && F(f[2]).HasValue && F(f[2]).Value > 0) s.GpuCoreMhz = F(f[2]) / 1000000f;
                        break;
                    case "@@M":
                        if (f.Length >= 5 && Array.IndexOf(f[4].Split(','), "ro") >= 0) readOnly.Add(f[2].Replace("\\040", " "));
                        break;
                    case "@@UB":
                        hasServices = true;
                        svcMap = new Dictionary<string, RemoteService>(StringComparer.OrdinalIgnoreCase);
                        break;
                    case "@@U":
                        // @@U <sys|user> <custom|unit> <unit.service> [activeState] [subState]
                        if (f.Length >= 4)
                        {
                            if (svcMap == null) { hasServices = true; svcMap = new Dictionary<string, RemoteService>(StringComparer.OrdinalIgnoreCase); }
                            string scope = f[1];
                            bool custom = f[2] == "custom";
                            string rawName = f[3];
                            string name = rawName.EndsWith(".service", StringComparison.OrdinalIgnoreCase) ? rawName.Substring(0, rawName.Length - 8) : rawName;
                            string state = f.Length >= 5 ? f[4].ToLowerInvariant() : "inactive";
                            string sub = f.Length >= 6 ? f[5].ToLowerInvariant() : "";
                            string key = scope + ":" + name;
                            RemoteService cur;
                            if (!svcMap.TryGetValue(key, out cur))
                            {
                                cur = new RemoteService { Name = name, Scope = scope, State = state, SubState = sub, Custom = custom };
                                svcMap[key] = cur;
                            }
                            else
                            {
                                if (custom) cur.Custom = true;
                                if (state.Length > 0 && (cur.State.Length == 0 || !custom)) cur.State = state;
                                if (sub.Length > 0) cur.SubState = sub;
                            }
                        }
                        break;
                    case "@@F":
                        if (f.Length >= 7)
                        {
                            string mount = string.Join(" ", f, 6, f.Length - 6);
                            if (mount.StartsWith("/boot", StringComparison.Ordinal) || mount.StartsWith("/snap", StringComparison.Ordinal)) break;
                            bool dup = false;
                            foreach (RemoteFs x in s.Filesystems) if (x.Device == f[1]) dup = true;
                            if (!dup) s.Filesystems.Add(new RemoteFs { Device = f[1], SizeKb = L(f[2]), UsedKb = L(f[3]), Mount = mount });
                        }
                        break;
                    default:
                        if (f[0] == "cpu" && f.Length >= 8) cpu = CpuFields(f);
                        else if (f[0].StartsWith("cpu", StringComparison.Ordinal) && f.Length >= 8) cores.Add(CpuFields(f));
                        else if (f[0] == "MemTotal:" && f.Length > 1) s.MemTotalKb = L(f[1]);
                        else if (f[0] == "MemAvailable:" && f.Length > 1) s.MemAvailKb = L(f[1]);
                        else if (f[0] == "SwapTotal:" && f.Length > 1) s.SwapTotalKb = L(f[1]);
                        else if (f[0] == "SwapFree:" && f.Length > 1) s.SwapFreeKb = L(f[1]);
                        else if (f[0] == "Cached:" && f.Length > 1) s.CachedKb = L(f[1]);
                        break;
                }
            }
            s.Filesystems.RemoveAll(delegate(RemoteFs x) { return readOnly.Contains(x.Mount); });   // read-only: "0 free" means nothing
            s.UptimeS = uptime;
            s.Cores = cores.Count;
            double dt = lastUptime >= 0 && uptime > lastUptime ? uptime - lastUptime : 0;
            bool first = lastCpu == null || dt <= 0;

            if (cpu != null && lastCpu != null) s.CpuPct = Busy(lastCpu, cpu);
            if (cores.Count == lastCores.Length)
            {
                s.CorePct = new float[cores.Count];
                for (int i = 0; i < cores.Count; i++) s.CorePct[i] = Busy(lastCores[i], cores[i]);
            }
            foreach (KeyValuePair<string, long[]> kv in disk)
            {
                RemoteDisk d = new RemoteDisk { Name = kv.Key };
                long[] was;
                if (!first && lastDisk.TryGetValue(kv.Key, out was))
                {
                    long r = kv.Value[0] - was[0], rb = (kv.Value[1] - was[1]) * 512, w = kv.Value[2] - was[2], wb = (kv.Value[3] - was[3]) * 512;
                    d.ReadIops = r / dt; d.WriteIops = w / dt; d.ReadBps = rb / dt; d.WriteBps = wb / dt;
                    d.BusyPct = Math.Min(100, (kv.Value[4] - was[4]) / (dt * 10));
                    Of("dr" + kv.Key).Add(rb, r);
                    Of("dw" + kv.Key).Add(wb, w);
                }
                d.Read = Of("dr" + kv.Key).Pattern();
                d.Write = Of("dw" + kv.Key).Pattern();
                s.Disks.Add(d);
            }
            foreach (KeyValuePair<string, long[]> kv in net)
            {
                RemoteNet n = new RemoteNet { Name = kv.Key, DownTotal = kv.Value[0], UpTotal = kv.Value[2] };
                long[] was;
                if (!first && lastNet.TryGetValue(kv.Key, out was))
                {
                    long db = kv.Value[0] - was[0], ub = kv.Value[2] - was[2];
                    n.DownBps = db / dt; n.UpBps = ub / dt;
                    Of("nd" + kv.Key).Add(db, kv.Value[1] - was[1]);
                    Of("nu" + kv.Key).Add(ub, kv.Value[3] - was[3]);
                }
                n.Down = Of("nd" + kv.Key).Pattern();
                n.Up = Of("nu" + kv.Key).Pattern();
                if (n.DownTotal > 0 || n.UpTotal > 0) s.Nets.Add(n);
            }
            s.Disks.Sort(delegate(RemoteDisk a, RemoteDisk b) { return string.CompareOrdinal(a.Name, b.Name); });
            s.Nets.Sort(delegate(RemoteNet a, RemoteNet b) { return b.DownTotal.CompareTo(a.DownTotal); });
            if (hasServices)
            {
                List<RemoteService> svcs = new List<RemoteService>(svcMap.Values);
                svcs.Sort(delegate(RemoteService a, RemoteService b)
                {
                    if (a.Custom != b.Custom) return a.Custom ? -1 : 1;
                    int ra = a.Alive ? 2 : a.Transitioning ? 1 : 0;
                    int rb = b.Alive ? 2 : b.Transitioning ? 1 : 0;
                    if (ra != rb) return ra.CompareTo(rb);
                    int nc = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    return nc != 0 ? nc : string.CompareOrdinal(a.Scope, b.Scope);
                });
                lastServices = svcs;
            }
            s.Services = new List<RemoteService>(lastServices);

            lastUptime = uptime;
            lastCpu = cpu;
            lastCores = cores.ToArray();
            lastDisk.Clear(); foreach (KeyValuePair<string, long[]> kv in disk) lastDisk[kv.Key] = kv.Value;
            lastNet.Clear(); foreach (KeyValuePair<string, long[]> kv in net) lastNet[kv.Key] = kv.Value;
            return first ? null : s;
        }

        static long[] CpuFields(string[] f)
        {
            long total = 0, idle = L(f[4]) + (f.Length > 5 ? L(f[5]) : 0);
            for (int i = 1; i < Math.Min(f.Length, 9); i++) total += L(f[i]);   // user..steal; guest is already in user
            return new[] { total, idle };
        }

        static float Busy(long[] a, long[] b)
        {
            long dt = b[0] - a[0], di = b[1] - a[1];
            return dt <= 0 ? 0 : (float)Math.Max(0, Math.Min(100, 100.0 * (dt - di) / dt));
        }
    }

    // One machine: finds SSH access, keeps the ssh session running, restarts it when it drops.
    public sealed class RemoteHost
    {
        public readonly Peer Peer;
        public string Target;            // user@host or ~/.ssh/config name
        public string Status = "";       // when there is no data: why
        public string System_ = "";      // "Linux aarch64"
        public string Model = "";        // "Raspberry Pi 3 Model B Rev 1.2", when the board says
        public string GpuMem = "";       // Raspberry Pi: memory given to the GPU, "76M"
        public RemoteSample Last;
        public readonly History Cpu = new History(), Down = new History(), Up = new History();
        public event Action<RemoteHost> Updated;
        public bool Supported { get { return string.Equals(Peer.Os, "linux", StringComparison.OrdinalIgnoreCase); } }

        Process proc;
        Thread thread;
        volatile bool stopping;

        public RemoteHost(Peer p) { Peer = p; }
        public bool Running { get { Thread t = thread; return t != null && t.IsAlive; } }

        // The loop run on the machine: plain sh, works with busybox. "@@x" marks each kind of line.
        public const string Script =
            "uname -sm | sed 's/^/@@S /'\n" +
            "[ -r /proc/device-tree/model ] && echo \"@@P $(tr -d '\\000' < /proc/device-tree/model)\"\n" +
            "command -v vcgencmd >/dev/null 2>&1 && echo \"@@Q $(vcgencmd get_mem gpu 2>/dev/null | cut -d= -f2)\"\n" +
            "svct=0\n" +
            "while :; do\n" +
            "echo \"@@T $(cut -d' ' -f1 /proc/uptime)\"\n" +
            "grep '^cpu' /proc/stat\n" +
            "grep -E '^(MemTotal|MemAvailable|SwapTotal|SwapFree|Cached):' /proc/meminfo\n" +
            "sed 's/^/@@L /' /proc/loadavg\n" +
            "tail -n +3 /proc/net/dev | sed 's/^/@@N /'\n" +
            "sed 's/^/@@D /' /proc/diskstats\n" +
            "for z in /sys/class/thermal/thermal_zone*; do [ -r $z/temp ] && echo \"@@Z $(cat $z/type 2>/dev/null) $(cat $z/temp 2>/dev/null)\"; done\n" +
            "for h in /sys/class/hwmon/hwmon*; do n=$(cat $h/name 2>/dev/null); for t in $h/temp*_input; do [ -r $t ] && echo \"@@H $n $(cat $t 2>/dev/null)\"; done; done\n" +
            "command -v nvidia-smi >/dev/null 2>&1 && nvidia-smi --query-gpu=name,utilization.gpu,memory.used,memory.total,temperature.gpu,power.draw --format=csv,noheader,nounits 2>/dev/null | sed 's/^/@@G /'\n" +
            "df -kP 2>/dev/null | grep '^/dev/' | sed 's/^/@@F /'\n" +
            "c=/sys/devices/system/cpu/cpu0/cpufreq; [ -r $c/scaling_cur_freq ] && echo \"@@C $(cat $c/scaling_cur_freq) $(cat $c/cpuinfo_max_freq 2>/dev/null)\"\n" +
            "command -v vcgencmd >/dev/null 2>&1 && echo \"@@V $(vcgencmd get_throttled 2>/dev/null | cut -d= -f2) $(vcgencmd measure_clock core 2>/dev/null | cut -d= -f2)\"\n" +
            "grep '^/dev/' /proc/mounts | sed 's/^/@@M /'\n" +
            "if [ $((svct % 5)) -eq 0 ] && command -v systemctl >/dev/null 2>&1; then\n" +
            "  echo @@UB\n" +
            "  xr=${XDG_RUNTIME_DIR:-/run/user/$(id -u)}\n" +
            "  for f in /etc/systemd/system/*.service; do [ -f \"$f\" ] && [ ! -L \"$f\" ] && u=${f##*/} && echo \"@@U sys custom $u $(systemctl is-active \"$u\" 2>/dev/null)\"; done\n" +
            "  for f in \"$HOME/.config/systemd/user\"/*.service; do [ -f \"$f\" ] && [ ! -L \"$f\" ] && u=${f##*/} && echo \"@@U user custom $u $(XDG_RUNTIME_DIR=$xr systemctl --user is-active \"$u\" 2>/dev/null)\"; done\n" +
            "  systemctl list-units --type=service --state=running,failed,activating,deactivating,reloading --no-pager --no-legend --plain 2>/dev/null | while read -r u ld act sub rest; do [ -n \"$u\" ] && echo \"@@U sys unit $u $act $sub\"; done\n" +
            "  XDG_RUNTIME_DIR=$xr systemctl --user list-units --type=service --state=running,failed,activating,deactivating,reloading --no-pager --no-legend --plain 2>/dev/null | while read -r u ld act sub rest; do [ -n \"$u\" ] && echo \"@@U user unit $u $act $sub\"; done\n" +
            "fi\n" +
            "svct=$((svct + 1))\n" +
            "echo @@E\n" +
            "sleep 1\n" +
            "done\n";

        public void Start()
        {
            if (!Supported || Running) return;
            stopping = false;
            thread = new Thread(Loop) { IsBackground = true, Name = "remote " + Peer.Name };
            thread.Start();
        }

        public void Stop()
        {
            stopping = true;
            try { if (proc != null && !proc.HasExited) proc.Kill(); } catch (Exception) { }
        }

        void Raise() { Action<RemoteHost> h = Updated; if (h != null) h(this); }

        void Loop()
        {
            while (!stopping)
            {
                try
                {
                    if (!Peer.Online) { Status = "offline"; Raise(); return; }
                    if (Target == null)
                    {
                        Status = "connecting...";
                        Raise();
                        string why;
                        Target = SshAccess.Find(Peer, out why);
                        if (Target == null) { Status = why; Raise(); Sleep(60000); continue; }
                    }
                    RunSession();
                }
                catch (Exception ex) { Log.Write(ex); Status = ex.Message; Raise(); }
                if (!stopping) Sleep(10000);
            }
        }

        void Sleep(int ms) { for (int i = 0; i < ms / 200 && !stopping; i++) Thread.Sleep(200); }

        void RunSession()
        {
            ProcessStartInfo si = new ProcessStartInfo(SshAccess.SshExe(), SshAccess.Options(8) + " -T " + Target + " sh -s")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            string lastError = "";
            using (Process p = Process.Start(si))
            {
                KillWithUs.Add(p);
                proc = p;
                p.ErrorDataReceived += delegate(object o, DataReceivedEventArgs e) { if (!string.IsNullOrEmpty(e.Data)) lastError = e.Data; };
                p.BeginErrorReadLine();
                p.StandardInput.NewLine = "\n";
                p.StandardInput.Write(Script);
                p.StandardInput.Close();
                RemoteParser parser = new RemoteParser();
                List<string> frame = new List<string>();
                string line;
                while ((line = p.StandardOutput.ReadLine()) != null && !stopping)
                {
                    if (line.StartsWith("@@S ", StringComparison.Ordinal)) { System_ = line.Substring(4).Trim(); continue; }
                    if (line.StartsWith("@@P ", StringComparison.Ordinal)) { Model = line.Substring(4).Trim(); continue; }
                    if (line.StartsWith("@@Q ", StringComparison.Ordinal)) { GpuMem = line.Substring(4).Trim(); continue; }
                    if (line.StartsWith("@@T", StringComparison.Ordinal)) frame.Clear();
                    frame.Add(line);
                    if (line != "@@E") continue;
                    RemoteSample s = parser.Add(frame, DateTime.Now);
                    frame = new List<string>();
                    if (s == null) continue;
                    double down = 0, up = 0;
                    foreach (RemoteNet n in s.Nets) { down += n.DownBps; up += n.UpBps; }
                    lock (this)
                    {
                        Last = s;
                        Cpu.Add(s.CpuPct);
                        Down.Add((float)down);
                        Up.Add((float)up);
                    }
                    Status = "";
                    Raise();
                }
                if (!stopping)
                {
                    try { if (!p.HasExited) p.Kill(); } catch (Exception) { }
                    Status = "connection lost" + (lastError.Length > 0 ? ": " + lastError : "") + "; retrying";
                    Raise();
                }
                proc = null;
            }
        }
    }
}
