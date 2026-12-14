// One-click setup of the tracker on another Windows PC of the tailnet, through RustDesk.
//
// Windows PCs can't be reached over SSH (Tailscale SSH has no Windows server) and the user's
// login has no admin rights there over the network, but a RustDesk session can type and can answer
// the UAC prompt. So: a one-time file server here (this PC's Tailscale address, that PC only, a
// random token), a RustDesk session to that PC, and keystrokes into it:
//   Win+R, paste "powershell -w h -c iex (iwr http://<here>/<token>/s).Content", Ctrl+Shift+Enter
//   (run as administrator), then Yes on the UAC prompt.
// The script it fetches downloads this tracker's own files, unpacks them where the installer puts
// them, and starts the tracker with /share-setup: share over Tailscale and Start with Windows on.
// Whether a step got through is known from the server: the script, the zip and "done" are fetched.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BarkBarkTracker
{
    public static class RustDesk
    {
        public static string ConfigDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"RustDesk\config");

        public static string Exe()
        {
            foreach (string p in new[] {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"RustDesk\rustdesk.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"rustdesk\rustdesk.exe") })
                if (File.Exists(p)) return p;
            return null;
        }

        static string Value(string line, string key)
        {
            line = line.Trim();
            if (!line.StartsWith(key, StringComparison.Ordinal)) return null;
            string rest = line.Substring(key.Length).TrimStart();
            if (!rest.StartsWith("=", StringComparison.Ordinal)) return null;
            return rest.Substring(1).Trim().Trim('\'', '"');
        }

        // The RustDesk ID of a machine RustDesk has connected to before, by its host name; or null.
        public static string IdFor(string hostName)
        {
            string dir = Path.Combine(ConfigDir, "peers");
            if (!Directory.Exists(dir)) return null;
            foreach (string f in Directory.GetFiles(dir, "*.toml"))
            {
                try
                {
                    foreach (string line in File.ReadAllLines(f))
                    {
                        string h = Value(line, "hostname");
                        if (h != null && string.Equals(h, hostName, StringComparison.OrdinalIgnoreCase))
                            return Path.GetFileNameWithoutExtension(f);
                    }
                }
                catch (IOException) { }
            }
            return null;
        }

        // Whether RustDesk remembers the password for it (else it would stop at a password prompt).
        public static bool RemembersPassword(string id)
        {
            string f = Path.Combine(ConfigDir, @"peers\" + id + ".toml");
            if (!File.Exists(f)) return false;
            // password = [1, 2, 3] or, as RustDesk writes it, one number per line until "]"
            string[] lines = File.ReadAllLines(f);
            for (int i = 0; i < lines.Length; i++)
            {
                string v = Value(lines[i], "password");
                if (v == null || !v.StartsWith("[", StringComparison.Ordinal)) continue;
                StringBuilder all = new StringBuilder(v);
                for (int j = i + 1; j < lines.Length && all.ToString().IndexOf(']') < 0; j++) all.Append(lines[j]);
                string inside = all.ToString();
                int close = inside.IndexOf(']');
                inside = inside.Substring(1, (close < 0 ? inside.Length : close) - 1);
                return inside.Trim(' ', ',', '\t').Length > 0;
            }
            return false;
        }
    }

    // Serves the setup script and the tracker's files to one address, under a random token.
    public sealed class SetupServer : IDisposable
    {
        public static int Port { get { return App.IsDebug ? 47564 : 47563; } }
        public const string RuleName = "BarkBark System Tracker (one-time setup)";

        readonly TcpListener listener;
        readonly IPAddress only;          // null: anyone (tests on loopback)
        readonly byte[] zip;
        public readonly string Token = Guid.NewGuid().ToString("N").Substring(0, 12);
        public readonly string Base;      // http://address:port/token
        public volatile bool GotScript, GotZip, Done;
        public volatile string Failed;    // what went wrong over there
        volatile bool stopping;

        public SetupServer(IPAddress address, int port, IPAddress only, byte[] zip)
        {
            this.only = only;
            this.zip = zip;
            listener = new TcpListener(address, port);
            listener.Start();
            Base = "http://" + address + ":" + ((IPEndPoint)listener.LocalEndpoint).Port + "/" + Token;
            new Thread(Accept) { IsBackground = true, Name = "setup server" }.Start();
        }

        // What is typed into the Run box over there.
        public string Command { get { return "powershell -w h -c \"iex (iwr " + Base + "/s -UseB).Content\""; } }

        public string Script
        {
            get
            {
                return
                    "$u = '" + Base + "'\r\n" +
                    "$d = Join-Path $env:LOCALAPPDATA 'Programs\\BarkBark System Tracker'\r\n" +
                    "$z = Join-Path $env:TEMP 'bbst-setup.zip'\r\n" +
                    "try {\r\n" +
                    "  $ErrorActionPreference = 'Stop'\r\n" +
                    "  iwr \"$u/zip\" -UseBasicParsing -OutFile $z\r\n" +
                    "  Get-Process BBSystemTracker -ErrorAction SilentlyContinue | Stop-Process -Force\r\n" +
                    "  Start-Sleep -Milliseconds 800\r\n" +
                    "  New-Item -ItemType Directory -Force $d | Out-Null\r\n" +
                    "  Expand-Archive $z $d -Force\r\n" +
                    "  Remove-Item $z\r\n" +
                    "  Start-Process (Join-Path $d 'BBSystemTracker.exe') '/share-setup'\r\n" +
                    "  iwr \"$u/done\" -UseBasicParsing | Out-Null\r\n" +
                    "} catch {\r\n" +
                    "  iwr (\"$u/fail?\" + [uri]::EscapeDataString($_.Exception.Message)) -UseBasicParsing | Out-Null\r\n" +
                    "}\r\n";
            }
        }

        void Accept()
        {
            while (!stopping)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch (Exception) { if (stopping) return; continue; }
                ThreadPool.QueueUserWorkItem(delegate { Serve(c); });
            }
        }

        void Serve(TcpClient c)
        {
            try
            {
                using (c)
                {
                    c.ReceiveTimeout = 5000;
                    NetworkStream s = c.GetStream();
                    IPAddress from = ((IPEndPoint)c.Client.RemoteEndPoint).Address;
                    string line = new StreamReader(s, Encoding.ASCII).ReadLine() ?? "";
                    string[] parts = line.Split(' ');
                    string path = parts.Length > 1 ? parts[1] : "";
                    string prefix = "/" + Token + "/";
                    byte[] body = null;
                    string type = "text/plain";
                    if ((only == null || from.Equals(only)) && path.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        string what = path.Substring(prefix.Length);
                        if (what == "s") { body = Encoding.UTF8.GetBytes(Script); GotScript = true; }
                        else if (what == "zip") { body = zip; type = "application/zip"; GotZip = true; }
                        else if (what == "done") { body = new byte[0]; Done = true; }
                        else if (what.StartsWith("fail?", StringComparison.Ordinal)) { body = new byte[0]; Failed = Uri.UnescapeDataString(what.Substring(5)); }
                    }
                    string head = body != null
                        ? "HTTP/1.1 200 OK\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n"
                        : "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                    byte[] h = Encoding.ASCII.GetBytes(head);
                    s.Write(h, 0, h.Length);
                    if (body != null && body.Length > 0) s.Write(body, 0, body.Length);
                }
            }
            catch (Exception) { }
        }

        public void Dispose()
        {
            stopping = true;
            try { listener.Stop(); } catch (Exception) { }
        }

        // The folder with the tracker to hand out: this copy's own, or for the debug copy the
        // release build beside it (bin\), so the other PC gets a normal tracker.
        public static string SourceDir(out string problem)
        {
            problem = null;
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            if (App.IsDebug) dir = Path.Combine(Path.GetDirectoryName(dir.TrimEnd('\\')), "bin");
            if (!File.Exists(Path.Combine(dir, "BBSystemTracker.exe"))) { problem = "No release build at " + dir + " (run build.ps1)."; return null; }
            return dir;
        }

        // The tracker's files as a zip: the exe, its DLLs and the notices.
        public static byte[] Pack(string dir)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                using (ZipArchive z = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    List<string> files = new List<string>(Directory.GetFiles(dir, "*.dll"));
                    files.Add(Path.Combine(dir, "BBSystemTracker.exe"));
                    string notices = Path.Combine(dir, "THIRD-PARTY-NOTICES.txt");
                    if (File.Exists(notices)) files.Add(notices);
                    foreach (string f in files)
                    {
                        ZipArchiveEntry e = z.CreateEntry(Path.GetFileName(f), CompressionLevel.Optimal);
                        using (Stream to = e.Open())
                        using (FileStream from = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                            from.CopyTo(to);
                    }
                }
                return ms.ToArray();
            }
        }

        public static string AllowInFirewall(bool on, IPAddress remote)
        {
            string netsh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe");
            string name = RuleName + (App.IsDebug ? " debug" : "");
            Tailnet.Run(netsh, "advfirewall firewall delete rule name=\"" + name + "\"", 15000);
            if (!on) return null;
            string outp = Tailnet.Run(netsh, "advfirewall firewall add rule name=\"" + name + "\" dir=in action=allow protocol=TCP localport=" + Port +
                                      " remoteip=" + remote + " program=\"" + Application.ExecutablePath + "\" enable=yes", 15000);
            return outp != null && outp.IndexOf("Ok", StringComparison.OrdinalIgnoreCase) >= 0 ? null : (outp ?? "netsh failed").Trim();
        }
    }

    // Drives one setup: runs on its own STA thread (the clipboard needs one), reports through Status.
    public sealed class RemoteSetup
    {
        public readonly Peer Peer;
        public volatile string Status = "Starting...";
        public volatile bool Finished, Succeeded;
        public event Action<RemoteSetup> Changed;

        public RemoteSetup(Peer p) { Peer = p; }

        void Say(string s) { Status = s; Action<RemoteSetup> h = Changed; if (h != null) h(this); }

        public void Start()
        {
            Thread t = new Thread(Run) { IsBackground = true, Name = "setup " + Peer.Name };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        // The ways to say Yes to UAC, tried in turn until the script is fetched: Alt+Y (English),
        // Alt+E (Turkish "Evet"), Enter, Left then Enter.
        static readonly byte[][] YesKeys = {
            new byte[] { 0x12, (byte)'Y' }, new byte[] { 0x12, (byte)'E' }, new byte[] { 0x0D }, new byte[] { 0x25, 0x0D } };

        void Run()
        {
            SetupServer server = null;
            bool rule = false;
            IntPtr window = IntPtr.Zero;
            string clip = null;
            try
            {
                string rd = RustDesk.Exe();
                if (rd == null) { Say("RustDesk isn't installed here."); return; }
                string id = RustDesk.IdFor(Peer.Host.Length > 0 ? Peer.Host : Peer.Name) ?? RustDesk.IdFor(Peer.Name);
                if (id == null) { Say("RustDesk hasn't connected to " + Peer.Name + " yet. Connect to it once in RustDesk, then try again."); return; }
                if (!RustDesk.RemembersPassword(id))
                {
                    Process.Start(rd, "--connect " + id);
                    Say("Type the password in RustDesk and tick \"Remember password\". Then click Set up again.");
                    return;
                }
                IPAddress here = ShareServer.TailscaleAddress(), there;
                if (here == null) { Say("Tailscale isn't running here."); return; }
                if (!IPAddress.TryParse(Peer.Ip, out there)) { Say("No Tailscale address for " + Peer.Name + "."); return; }
                string problem;
                string dir = SetupServer.SourceDir(out problem);
                if (dir == null) { Say(problem); return; }
                Say("Packing the tracker...");
                server = new SetupServer(here, SetupServer.Port, there, SetupServer.Pack(dir));
                problem = SetupServer.AllowInFirewall(true, there);
                if (problem != null) { Say("Could not open the firewall here: " + problem); return; }
                rule = true;

                Say("Opening RustDesk...");
                HashSet<IntPtr> before = new HashSet<IntPtr>(Windows.Of("rustdesk"));
                Process.Start(rd, "--connect " + id);
                window = Windows.WaitForNew("rustdesk", before, id, Peer.Name, 30000);
                if (window == IntPtr.Zero) { Say("RustDesk didn't open a window for " + Peer.Name + "."); return; }
                Say("Waiting for the remote screen...");
                Thread.Sleep(7000);

                if (Clipboard.ContainsText()) clip = Clipboard.GetText();
                Clipboard.SetText(server.Command);
                Thread.Sleep(1500);   // RustDesk passes the clipboard over

                foreach (byte[] yes in YesKeys)
                {
                    Say("Typing into " + Peer.Name + "...");
                    if (!Windows.Front(window)) { Say("Couldn't bring RustDesk to the front."); return; }
                    Keys.Chord(0x5B, (byte)'R');   // Win+R
                    Thread.Sleep(900);
                    if (Windows.Foreground() != window)
                    {
                        // the Windows key opened Run here, not over there: close it and stop
                        Windows.CloseLocalRun();
                        Say("RustDesk didn't pass the Windows key on. In RustDesk, turn on keyboard grab for that PC, then try again.");
                        return;
                    }
                    Keys.Chord(0x11, (byte)'V');   // Ctrl+V
                    Thread.Sleep(500);
                    Keys.Chord(0x11, 0x10, 0x0D);  // Ctrl+Shift+Enter: as administrator
                    Say("Answering the admin prompt...");
                    Thread.Sleep(3000);
                    if (!server.GotScript)
                    {
                        if (!Windows.Front(window)) { Say("Couldn't bring RustDesk to the front."); return; }
                        Keys.Chord(yes);
                    }
                    for (int i = 0; i < 40 && !server.GotScript; i++) Thread.Sleep(200);
                    if (server.GotScript) break;
                    Keys.Chord(0x1B);   // Escape: whatever is still open over there
                    Thread.Sleep(800);
                }
                if (!server.GotScript) { Say("The admin prompt over there didn't take any of the keys."); return; }

                Say("Installing on " + Peer.Name + "...");
                for (int i = 0; i < 600 && !server.Done && server.Failed == null; i++) Thread.Sleep(200);
                if (server.Failed != null) { Say("Setup failed over there: " + server.Failed); return; }
                if (!server.Done) { Say("Setup over there didn't finish in 2 minutes."); return; }
                Succeeded = true;
                Say("Installed. Waiting for its first reading...");
            }
            catch (Exception ex) { Log.Write(ex); Say("Setup failed: " + ex.Message); }
            finally
            {
                try { if (clip != null) Clipboard.SetText(clip); else Clipboard.Clear(); } catch (Exception) { }
                if (window != IntPtr.Zero) Windows.Close(window);
                if (server != null) server.Dispose();
                if (rule) SetupServer.AllowInFirewall(false, null);
                Finished = true;
                Action<RemoteSetup> h = Changed;
                if (h != null) h(this);
            }
        }

        static class Keys
        {
            [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
            [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
            const uint Up = 2, Extended = 1;

            static void Send(byte vk, bool down)
            {
                uint flags = down ? 0 : Up;
                if (vk == 0x5B || vk == 0x25 || vk == 0x26 || vk == 0x27 || vk == 0x28) flags |= Extended;
                keybd_event(vk, (byte)MapVirtualKey(vk, 0), flags, UIntPtr.Zero);
            }

            // Presses the keys in order, holds them, lets go in reverse.
            public static void Chord(params byte[] keys)
            {
                foreach (byte k in keys) { Send(k, true); Thread.Sleep(40); }
                for (int i = keys.Length - 1; i >= 0; i--) { Send(keys[i], false); Thread.Sleep(40); }
            }
        }

        static class Windows
        {
            delegate bool EnumProc(IntPtr h, IntPtr p);
            [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr p);
            [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
            [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
            [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
            [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
            [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
            [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
            [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
            [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

            static string Text(IntPtr h) { StringBuilder s = new StringBuilder(256); GetWindowText(h, s, 256); return s.ToString(); }
            static string Class(IntPtr h) { StringBuilder s = new StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }

            static string ProcessName(IntPtr h)
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                try { return Process.GetProcessById((int)pid).ProcessName; }
                catch (Exception) { return ""; }
            }

            public static List<IntPtr> Of(string process)
            {
                List<IntPtr> found = new List<IntPtr>();
                EnumWindows(delegate(IntPtr h, IntPtr p)
                {
                    if (IsWindowVisible(h) && Text(h).Length > 0 && string.Equals(ProcessName(h), process, StringComparison.OrdinalIgnoreCase)) found.Add(h);
                    return true;
                }, IntPtr.Zero);
                return found;
            }

            // A new window of that process, preferably one whose title names the machine.
            public static IntPtr WaitForNew(string process, HashSet<IntPtr> before, string id, string name, int ms)
            {
                Stopwatch sw = Stopwatch.StartNew();
                IntPtr any = IntPtr.Zero;
                while (sw.ElapsedMilliseconds < ms)
                {
                    foreach (IntPtr h in Of(process))
                    {
                        string t = Text(h);
                        if (t.IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0 || t.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) return h;
                        if (!before.Contains(h) && any == IntPtr.Zero) any = h;
                    }
                    if (any != IntPtr.Zero && sw.ElapsedMilliseconds > 4000) return any;
                    Thread.Sleep(250);
                }
                return any;
            }

            public static IntPtr Foreground() { return GetForegroundWindow(); }

            public static bool Front(IntPtr h)
            {
                if (GetForegroundWindow() == h) return true;
                if (IsIconic(h)) ShowWindow(h, 9);
                keybd_event(0x12, 0, 0, UIntPtr.Zero);   // a tap of Alt lets this process set the foreground
                keybd_event(0x12, 0, 2, UIntPtr.Zero);
                SetForegroundWindow(h);
                for (int i = 0; i < 20 && GetForegroundWindow() != h; i++) Thread.Sleep(50);
                return GetForegroundWindow() == h;
            }

            // Closes this PC's own Run box, if the Windows key opened it here.
            public static void CloseLocalRun()
            {
                IntPtr f = GetForegroundWindow();
                if (Class(f) == "#32770" && string.Equals(ProcessName(f), "explorer", StringComparison.OrdinalIgnoreCase))
                    PostMessage(f, 0x0010, IntPtr.Zero, IntPtr.Zero);   // WM_CLOSE
            }

            public static void Close(IntPtr h) { PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero); }
        }
    }
}
