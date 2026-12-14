using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace BarkBarkTracker
{
    // The Overview's cards as JSON, so another tracker can draw exactly what this one shows.
    public static class CardJson
    {
        static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }

        static Color Col(object o, Color fallback)
        {
            string s = o as string;
            if (s == null || s.Length != 7 || s[0] != '#') return fallback;
            int v;
            return int.TryParse(s.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) ? Color.FromArgb(v >> 16 & 255, v >> 8 & 255, v & 255) : fallback;
        }

        static object[] Hist(History h)
        {
            if (h == null) return null;
            object[] a = new object[h.Count];
            for (int i = 0; i < h.Count; i++) { float v = h[i]; a[i] = float.IsNaN(v) || float.IsInfinity(v) ? null : (object)Math.Round(v, 2); }
            return a;
        }

        public static string Write(string machine, IEnumerable<Card> cards)
        {
            List<object> list = new List<object>();
            foreach (Card c in cards)
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["key"] = c.Key; d["title"] = c.Title; d["subtitle"] = c.Subtitle; d["accent"] = Hex(c.Accent);
                d["big"] = c.Big; d["bigNote"] = c.BigNote; d["bigColor"] = Hex(c.BigColor);
                d["graph"] = Hist(c.Graph); d["graph2"] = Hist(c.Graph2); d["graphScale"] = c.GraphScale;
                d["graph2Color"] = Hex(c.Graph2Color); d["graphColor"] = c.GraphColor.HasValue ? Hex(c.GraphColor.Value) : null;
                d["empty"] = c.Empty; d["group"] = c.Group;
                d["graphLabel"] = c.GraphLabel; d["graph2Label"] = c.Graph2Label; d["graphFormat"] = c.GraphFormat; d["graphTickS"] = c.GraphTickS;
                List<object> facts = new List<object>();
                foreach (Fact f in c.Facts) facts.Add(new Dictionary<string, object> { { "l", f.Label }, { "v", f.Value }, { "c", Hex(f.Color) } });
                d["facts"] = facts;
                List<object> meters = new List<object>();
                foreach (Meter m in c.Meters)
                    meters.Add(new Dictionary<string, object> { { "l", m.Label }, { "f", m.Fraction.HasValue ? (object)Math.Round(m.Fraction.Value, 4) : null }, { "t", m.Text }, { "c", Hex(m.Color) }, { "dim", m.Dim } });
                d["meters"] = meters;
                List<object> lines = new List<object>();
                foreach (Line l in c.Lines)
                {
                    Dictionary<string, object> ld = new Dictionary<string, object>();
                    if (l.Spans != null)
                    {
                        List<object> spans = new List<object>();
                        foreach (Span s in l.Spans) spans.Add(new Dictionary<string, object> { { "t", s.Text }, { "c", Hex(s.Color) }, { "b", s.Bold } });
                        ld["s"] = spans;
                    }
                    else if (l.Bars != null) ld["bars"] = l.Bars;
                    else { ld["up"] = l.Up; ld["down"] = l.Down; ld["upLabel"] = l.UpLabel; ld["downLabel"] = l.DownLabel; ld["tickS"] = l.TickS; }
                    lines.Add(ld);
                }
                d["lines"] = lines;
                list.Add(d);
            }
            Dictionary<string, object> root = new Dictionary<string, object> { { "machine", machine }, { "app", App.Name }, { "version", App.Version }, { "cards", list } };
            return new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 }.Serialize(root);
        }

        static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : ""; }
        static object Get(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v : null; }
        static float Num(object o, float fallback) { try { return o == null ? fallback : Convert.ToSingle(o, CultureInfo.InvariantCulture); } catch (Exception) { return fallback; } }

        static History HistOf(object o)
        {
            object[] a = o as object[];
            if (a == null) return null;
            History h = new History();
            foreach (object v in a) h.Add(v == null ? (float?)null : Num(v, 0));
            return h;
        }

        static long[] Longs(object o)
        {
            object[] a = o as object[];
            if (a == null) return null;
            long[] r = new long[a.Length];
            for (int i = 0; i < a.Length; i++) try { r[i] = Convert.ToInt64(a[i], CultureInfo.InvariantCulture); } catch (Exception) { }
            return r;
        }

        // The machine's name and its cards; throws on JSON that isn't ours.
        public static List<Card> Read(string json, out string machine)
        {
            Dictionary<string, object> root = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 }.DeserializeObject(json);
            machine = Str(root, "machine");
            List<Card> cards = new List<Card>();
            foreach (object o in (object[])root["cards"])
            {
                Dictionary<string, object> d = (Dictionary<string, object>)o;
                Card c = new Card
                {
                    Key = Str(d, "key"), Title = Str(d, "title"), Subtitle = Str(d, "subtitle"), Accent = Col(Get(d, "accent"), Theme.Accent),
                    Big = Str(d, "big"), BigNote = Str(d, "bigNote"), BigColor = Col(Get(d, "bigColor"), Theme.Text),
                    Graph = HistOf(Get(d, "graph")), Graph2 = HistOf(Get(d, "graph2")), GraphScale = Num(Get(d, "graphScale"), 100),
                    Graph2Color = Col(Get(d, "graph2Color"), Theme.Write), Empty = Str(d, "empty"), Group = (int)Num(Get(d, "group"), 0)
                };
                if (Get(d, "graphColor") != null) c.GraphColor = Col(Get(d, "graphColor"), Theme.Accent);
                c.GraphLabel = Str(d, "graphLabel"); c.Graph2Label = Str(d, "graph2Label"); c.GraphFormat = Str(d, "graphFormat");
                c.GraphTickS = Num(Get(d, "graphTickS"), 1);
                object[] facts = Get(d, "facts") as object[];
                if (facts != null)
                    foreach (Dictionary<string, object> f in facts) c.Facts.Add(new Fact(Str(f, "l"), Str(f, "v"), Col(Get(f, "c"), Theme.Text)));
                object[] meters = Get(d, "meters") as object[];
                if (meters != null)
                    foreach (Dictionary<string, object> m in meters)
                        c.Meters.Add(new Meter(Str(m, "l"), Get(m, "f") == null ? (float?)null : Num(Get(m, "f"), 0), Str(m, "t"), Col(Get(m, "c"), Theme.Accent)) { Dim = Get(m, "dim") is bool && (bool)Get(m, "dim") });
                object[] lines = Get(d, "lines") as object[];
                if (lines != null)
                    foreach (Dictionary<string, object> l in lines)
                    {
                        if (Get(l, "s") is object[])
                        {
                            List<Span> spans = new List<Span>();
                            foreach (Dictionary<string, object> s in (object[])Get(l, "s")) spans.Add(new Span(Str(s, "t"), Col(Get(s, "c"), Theme.Text), Get(s, "b") is bool && (bool)Get(s, "b")));
                            c.Lines.Add(Line.Text(spans.ToArray()));
                        }
                        else if (Get(l, "bars") is object[])
                        {
                            object[] b = (object[])Get(l, "bars");
                            float[] bars = new float[b.Length];
                            for (int i = 0; i < b.Length; i++) bars[i] = Num(b[i], 0);
                            c.Lines.Add(Line.Of(bars));
                        }
                        else
                        {
                            Line strip = Line.Strip(Longs(Get(l, "up")), Longs(Get(l, "down")));
                            if (Get(l, "upLabel") != null) strip.UpLabel = Str(l, "upLabel");
                            if (Get(l, "downLabel") != null) strip.DownLabel = Str(l, "downLabel");
                            strip.TickS = Num(Get(l, "tickS"), 0.1f);
                            c.Lines.Add(strip);
                        }
                    }
                cards.Add(c);
            }
            return cards;
        }
    }

    // Serves this tracker's Overview on its Tailscale address, to devices signed in as the same
    // Tailscale user only (asked of tailscale whois, remembered for 10 minutes).
    public sealed class ShareServer : IDisposable
    {
        public static int Port { get { return App.IsDebug ? 47562 : 47561; } }
        public const string RuleName = "BarkBark System Tracker (Tailscale share)";

        readonly TcpListener listener;
        readonly Func<string> overview;
        readonly bool checkOwner;
        readonly Dictionary<string, KeyValuePair<bool, DateTime>> allowed = new Dictionary<string, KeyValuePair<bool, DateTime>>();
        string ownUser;
        volatile bool stopping;
        public int Served;

        // address: where to listen (this PC's Tailscale address). checkOwner false: tests on loopback.
        public ShareServer(IPAddress address, int port, Func<string> overview, bool checkOwner)
        {
            this.overview = overview;
            this.checkOwner = checkOwner;
            listener = new TcpListener(address, port);
            listener.Start();
            Thread t = new Thread(Accept) { IsBackground = true, Name = "share" };
            t.Start();
        }

        public int LocalPort { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }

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
                    c.SendTimeout = 5000;
                    NetworkStream ns = c.GetStream();
                    StreamReader r = new StreamReader(ns, Encoding.ASCII);
                    string request = r.ReadLine() ?? "";
                    string h;
                    while (!string.IsNullOrEmpty(h = r.ReadLine())) { }
                    string ip = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString();
                    int status = 200;
                    string body;
                    if (!request.StartsWith("GET /overview ", StringComparison.Ordinal)) { status = 404; body = "{}"; }
                    else if (checkOwner && !Allowed(ip)) { status = 403; body = "{\"error\":\"not your device\"}"; }
                    else { body = overview(); Served++; }
                    byte[] data = Encoding.UTF8.GetBytes(body);
                    string head = "HTTP/1.0 " + status + (status == 200 ? " OK" : status == 403 ? " Forbidden" : " Not Found") + "\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: " + data.Length + "\r\nConnection: close\r\n\r\n";
                    byte[] hb = Encoding.ASCII.GetBytes(head);
                    ns.Write(hb, 0, hb.Length);
                    ns.Write(data, 0, data.Length);
                }
            }
            catch (Exception) { }
        }

        // Is the device at this address signed in as the same Tailscale user (not a tagged device)?
        bool Allowed(string ip)
        {
            lock (allowed)
            {
                KeyValuePair<bool, DateTime> was;
                if (allowed.TryGetValue(ip, out was) && DateTime.UtcNow - was.Value < TimeSpan.FromMinutes(10)) return was.Key;
            }
            bool ok = false;
            try
            {
                string exe = Tailnet.Exe();
                if (exe != null)
                {
                    if (ownUser == null)
                    {
                        Dictionary<string, object> st = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 }.DeserializeObject(Tailnet.Run(exe, "status --json", 8000) ?? "{}") as Dictionary<string, object>;
                        Dictionary<string, object> self = st != null && st.ContainsKey("Self") ? st["Self"] as Dictionary<string, object> : null;
                        if (self != null && self.ContainsKey("UserID")) ownUser = Convert.ToString(self["UserID"], CultureInfo.InvariantCulture);
                    }
                    Dictionary<string, object> who = new JavaScriptSerializer().DeserializeObject(Tailnet.Run(exe, "whois --json " + ip, 8000) ?? "{}") as Dictionary<string, object>;
                    Dictionary<string, object> node = who != null && who.ContainsKey("Node") ? who["Node"] as Dictionary<string, object> : null;
                    ok = node != null && ownUser != null && Convert.ToString(node["User"], CultureInfo.InvariantCulture) == ownUser && !(node.ContainsKey("Tags") && node["Tags"] is object[] && ((object[])node["Tags"]).Length > 0);
                }
            }
            catch (Exception ex) { Log.Write(ex); }
            lock (allowed) allowed[ip] = new KeyValuePair<bool, DateTime>(ok, DateTime.UtcNow);
            return ok;
        }

        public void Dispose()
        {
            stopping = true;
            try { listener.Stop(); } catch (Exception) { }
        }

        // This PC's Tailscale IPv4 address, or null.
        public static IPAddress TailscaleAddress()
        {
            string exe = Tailnet.Exe();
            if (exe == null) return null;
            string outp = Tailnet.Run(exe, "ip -4", 5000);
            IPAddress a;
            return outp != null && IPAddress.TryParse(outp.Trim().Split('\n')[0].Trim(), out a) ? a : null;
        }

        // An inbound rule for this program, this port, from Tailscale addresses only (needs admin).
        public static string AllowInFirewall(bool on)
        {
            string netsh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe");
            Tailnet.Run(netsh, "advfirewall firewall delete rule name=\"" + RuleName + (App.IsDebug ? " debug" : "") + "\"", 15000);
            if (!on) return null;
            string outp = Tailnet.Run(netsh, "advfirewall firewall add rule name=\"" + RuleName + (App.IsDebug ? " debug" : "") + "\" dir=in action=allow protocol=TCP localport=" + Port +
                                       " remoteip=100.64.0.0/10 program=\"" + System.Windows.Forms.Application.ExecutablePath + "\" enable=yes", 15000);
            return outp != null && outp.IndexOf("Ok", StringComparison.OrdinalIgnoreCase) >= 0 ? null : (outp ?? "netsh failed").Trim();
        }
    }

    // Reads another tracker's Overview once a second.
    public sealed class TrackerClient
    {
        public readonly Peer Peer;
        public List<Card> Cards;
        public string Machine = "", Status = "";
        public bool Found;                // a tracker answered once
        public event Action<TrackerClient> Updated;
        Thread thread;
        volatile bool stopping;
        public int Port = ShareServer.Port;
        public int OtherPort = App.IsDebug ? 47561 : 47562;   // a debug copy there, or a release one for this debug copy

        public TrackerClient(Peer p) { Peer = p; }

        public bool Running { get { Thread t = thread; return t != null && t.IsAlive; } }

        public void Start()
        {
            if (Running) return;
            stopping = false;
            thread = new Thread(Loop) { IsBackground = true, Name = "tracker " + Peer.Name };
            thread.Start();
        }

        public void Stop() { stopping = true; }

        void Raise() { Action<TrackerClient> h = Updated; if (h != null) h(this); }

        void Loop()
        {
            while (!stopping)
            {
                if (!Peer.Online) { Status = "offline"; Raise(); return; }
                string error;
                string json = Fetch("http://" + Peer.Ip + ":" + Port + "/overview", out error);
                if (json == null && OtherPort > 0)
                {
                    string e2;
                    string j2 = Fetch("http://" + Peer.Ip + ":" + OtherPort + "/overview", out e2);
                    if (j2 != null) { int p = Port; Port = OtherPort; OtherPort = p; json = j2; }
                }
                if (json != null)
                {
                    try
                    {
                        string m;
                        List<Card> cards = CardJson.Read(json, out m);
                        lock (this) { Cards = cards; Machine = m; }
                        Found = true;
                        Status = "";
                    }
                    catch (Exception ex) { Status = "unreadable answer: " + ex.Message; }
                }
                else Status = error;
                Raise();
                for (int i = 0; i < (json != null ? 5 : 75) && !stopping; i++) Thread.Sleep(200);   // 1 s; 15 s when nobody answers
            }
        }

        public static string Fetch(string url, out string error)
        {
            error = "";
            try
            {
                HttpWebRequest q = (HttpWebRequest)WebRequest.Create(url);
                q.Timeout = 4000;
                q.ReadWriteTimeout = 4000;
                q.Proxy = null;
                q.KeepAlive = false;
                using (HttpWebResponse r = (HttpWebResponse)q.GetResponse())
                using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException ex)
            {
                HttpWebResponse r = ex.Response as HttpWebResponse;
                if (r != null && r.StatusCode == HttpStatusCode.Forbidden) error = "its tracker shares only with devices signed in as its owner";
                else if (ex.Status == WebExceptionStatus.ConnectFailure || ex.Status == WebExceptionStatus.Timeout) error = "no tracker sharing there";
                else error = ex.Message;
                return null;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }
    }
}
