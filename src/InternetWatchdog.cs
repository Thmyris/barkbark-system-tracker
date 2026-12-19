// Internet health watchdog: checks YouTube, X and Netflix video CDNs for throttling, blocking and
// TCP SYN drops while the user is away, comparing them against a local Cloudflare baseline and a
// neutral Google international control.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace BarkBarkTracker
{
    public sealed class WatchdogTargetConfig
    {
        public string Name = "";
        public string Label = "";
        public bool Enabled = true;
        public string Url = "";
        public double MinMbps = 30.0;
        public double MinRatio = 0.10;
        public double MaxSynDropPct = 20.0;
        public double MinSampleMB = 3.0;
    }

    public sealed class SynProbeResult
    {
        public string Host = "";
        public string Ip = "";
        public int Ok, Total, Fails, SynDrops;
        public double SynDropPct;
        public double RttMinMs, RttAvgMs, RttMaxMs;
        public string Error = "";
    }

    public sealed class ProbeResult
    {
        public bool Ok;
        public double Mbps;
        public long Bytes;
        public double WallSeconds;
        public string Host = "";
        public SynProbeResult Syn = new SynProbeResult();
        public string Error = "";
    }

    public sealed class WatchdogRun
    {
        public DateTime Timestamp;
        public double IdleSeconds;
        public string PublicIp = "";
        public string NetworkOrg = "";
        public ProbeResult Baseline = new ProbeResult();
        public ProbeResult IntlControl = new ProbeResult();
        public readonly Dictionary<string, ProbeResult> Targets = new Dictionary<string, ProbeResult>(StringComparer.OrdinalIgnoreCase);
        public List<InternetAlert> Alerts = new List<InternetAlert>();

        public string OneLineSummary()
        {
            double cf = Baseline != null ? Baseline.Mbps : 0;
            double intl = IntlControl != null ? IntlControl.Mbps : 0;
            double yt = TargetMbps("youtube");
            double x = TargetMbps("x");
            double nf = TargetMbps("netflix");
            return string.Format(CultureInfo.InvariantCulture,
                "CF {0:0} | Intl {1:0} | YT {2:0} | X {3:0} | NF {4:0} Mbps", cf, intl, yt, x, nf);
        }

        double TargetMbps(string name)
        {
            ProbeResult r;
            return Targets.TryGetValue(name, out r) && r != null ? r.Mbps : 0;
        }
    }

    public sealed class InternetAlert
    {
        public string Target = "";
        public string Kind = "";   // general_slowdown, blocked, throttled, syn_loss
        public string Scope = "";  // line, site_specific, intl_transit
        public string Summary = "";
    }

    public sealed class InternetAlertBatch
    {
        public DateTime Timestamp;
        public List<InternetAlert> Alerts = new List<InternetAlert>();

        public string Caption { get { return "Internet health - " + App.Name; } }

        public string Text
        {
            get
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("Detected at " + Timestamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + ":");
                sb.AppendLine();
                foreach (InternetAlert a in Alerts)
                    sb.AppendLine("- [" + a.Kind.ToUpperInvariant() + " / " + a.Scope + "] " + a.Summary);
                return sb.ToString().TrimEnd();
            }
        }
    }

    public sealed class InternetWatchdog
    {
        const string BrowserUa =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        public bool Enabled = true;
        public int AfkMinutes = 5;
        public int IntervalMinutes = 15;
        public int CooldownMinutes = 60;
        public int SynProbeCount = 10;
        public double SynDropThresholdMs = 900.0;
        public double MinBaselineMbps = 100.0;
        public double IntlControlMinMbps = 60.0;
        public int MaxHistoryEntries = 2000;

        public readonly WatchdogTargetConfig YouTube = new WatchdogTargetConfig
        {
            Name = "youtube", Label = "YouTube", Enabled = true,
            Url = "https://www.youtube.com/watch?v=LXb3EKWsInQ",
            MinMbps = 50.0, MinRatio = 0.12, MaxSynDropPct = 20.0, MinSampleMB = 3.0
        };
        public readonly WatchdogTargetConfig X = new WatchdogTargetConfig
        {
            Name = "x", Label = "X", Enabled = true,
            Url = "https://x.com/SpaceX/status/1845442658397049011",
            MinMbps = 40.0, MinRatio = 0.10, MaxSynDropPct = 20.0, MinSampleMB = 3.0
        };
        public readonly WatchdogTargetConfig Netflix = new WatchdogTargetConfig
        {
            Name = "netflix", Label = "Netflix", Enabled = true,
            Url = "https://fast.com/",
            MinMbps = 40.0, MinRatio = 0.10, MaxSynDropPct = 20.0, MinSampleMB = 3.0
        };

        readonly Dictionary<string, DateTime> lastSent = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        public DateTime LastRunTime = DateTime.MinValue;
        public WatchdogRun LastRun;

        public WatchdogTargetConfig[] AllTargets() { return new[] { YouTube, X, Netflix }; }

        public static string HistoryPath { get { return Path.Combine(App.DataDir, "internet-watchdog.jsonl"); } }

        public void Load()
        {
            string on = Settings.Get("watchdog.on");
            Enabled = on == null || !string.Equals(on, "off", StringComparison.OrdinalIgnoreCase);
            AfkMinutes = IntSetting("watchdog.afk", 5, 1, 120);
            IntervalMinutes = IntSetting("watchdog.interval", 15, 5, 240);
            CooldownMinutes = IntSetting("watchdog.cooldown", 60, 5, 1440);
            LoadTarget(YouTube, "yt", 50.0);
            LoadTarget(X, "x", 40.0);
            LoadTarget(Netflix, "nf", 40.0);
        }

        public void Save()
        {
            Settings.Set("watchdog.on", Enabled ? "on" : "off");
            Settings.Set("watchdog.afk", AfkMinutes.ToString(CultureInfo.InvariantCulture));
            Settings.Set("watchdog.interval", IntervalMinutes.ToString(CultureInfo.InvariantCulture));
            Settings.Set("watchdog.cooldown", CooldownMinutes.ToString(CultureInfo.InvariantCulture));
            SaveTarget(YouTube, "yt");
            SaveTarget(X, "x");
            SaveTarget(Netflix, "nf");
        }

        static void LoadTarget(WatchdogTargetConfig t, string key, double defMin)
        {
            string on = Settings.Get("watchdog." + key + ".on");
            t.Enabled = on == null || !string.Equals(on, "off", StringComparison.OrdinalIgnoreCase);
            double v;
            if (double.TryParse(Settings.Get("watchdog." + key + ".min"), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 1)
                t.MinMbps = v;
            else
                t.MinMbps = defMin;
        }

        static void SaveTarget(WatchdogTargetConfig t, string key)
        {
            Settings.Set("watchdog." + key + ".on", t.Enabled ? "on" : "off");
            Settings.Set("watchdog." + key + ".min", t.MinMbps.ToString("0.#", CultureInfo.InvariantCulture));
        }

        static int IntSetting(string key, int def, int min, int max)
        {
            int n;
            return int.TryParse(Settings.Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)
                ? Math.Max(min, Math.Min(max, n)) : def;
        }

        public string Summary()
        {
            if (!Enabled) return "Off";
            List<string> names = new List<string>();
            foreach (WatchdogTargetConfig t in AllTargets())
                if (t.Enabled) names.Add(t.Label + " (<" + t.MinMbps.ToString("0", CultureInfo.InvariantCulture) + " Mbps)");
            return "Every " + IntervalMinutes + " min when away " + AfkMinutes + " min: " +
                   (names.Count > 0 ? string.Join(", ", names.ToArray()) : "no targets");
        }

        public bool ShouldRunNow(DateTime now, double idleSeconds)
        {
            if (!Enabled) return false;
            if (idleSeconds < AfkMinutes * 60.0) return false;
            if (LastRunTime != DateTime.MinValue && (now - LastRunTime).TotalMinutes < IntervalMinutes) return false;
            return true;
        }

        // Pure deterministic evaluator (unit-tested directly).
        public List<InternetAlert> Evaluate(WatchdogRun run)
        {
            List<InternetAlert> alerts = new List<InternetAlert>();
            if (run == null || run.Baseline == null || !run.Baseline.Ok || run.Baseline.Mbps <= 0)
                return alerts;   // offline, not selective throttling

            double baseMbps = run.Baseline.Mbps;
            double baseSynDrop = run.Baseline.Syn != null ? run.Baseline.Syn.SynDropPct : 0;

            if (baseMbps < MinBaselineMbps)
            {
                alerts.Add(new InternetAlert
                {
                    Target = "baseline",
                    Kind = "general_slowdown",
                    Scope = "line",
                    Summary = string.Format(CultureInfo.InvariantCulture,
                        "Baseline Cloudflare dropped to {0:0.0} Mbps (< {1:0} Mbps)", baseMbps, MinBaselineMbps)
                });
                return alerts;
            }

            bool intlSlow = run.IntlControl == null || !run.IntlControl.Ok || run.IntlControl.Mbps < IntlControlMinMbps;
            double intlMbps = run.IntlControl != null ? run.IntlControl.Mbps : 0;

            foreach (WatchdogTargetConfig tcfg in AllTargets())
            {
                if (!tcfg.Enabled) continue;
                ProbeResult r;
                if (!run.Targets.TryGetValue(tcfg.Name, out r) || r == null) continue;

                bool isLocalCache = string.Equals(tcfg.Name, "youtube", StringComparison.OrdinalIgnoreCase) ||
                    (string.Equals(tcfg.Name, "netflix", StringComparison.OrdinalIgnoreCase) && r.Syn != null && r.Syn.RttAvgMs > 0 && r.Syn.RttAvgMs < 35.0);
                string scope = (intlSlow && !isLocalCache) ? "intl_transit" : "site_specific";

                if (!r.Ok)
                {
                    alerts.Add(new InternetAlert
                    {
                        Target = tcfg.Name,
                        Kind = "blocked",
                        Scope = scope,
                        Summary = string.Format(CultureInfo.InvariantCulture,
                            "{0} unreachable/blocked ({1}) while baseline is {2:0} Mbps",
                            tcfg.Label, string.IsNullOrEmpty(r.Error) ? "error" : r.Error, baseMbps)
                    });
                    continue;
                }

                double ratio = baseMbps > 0 ? r.Mbps / baseMbps : 1.0;
                double synDrop = r.Syn != null ? r.Syn.SynDropPct : 0;
                // Require either >= MinSampleMB transferred or >= 2.0s wall time so tiny HLS clips
                // that finish in TCP Slow Start (<1s, ~1.6 MB) don't trigger false throttle alerts.
                bool enoughSample = r.Bytes >= (long)(tcfg.MinSampleMB * 1000000.0) || r.WallSeconds >= 2.0;

                if (enoughSample && (r.Mbps < tcfg.MinMbps || ratio < tcfg.MinRatio))
                {
                    alerts.Add(new InternetAlert
                    {
                        Target = tcfg.Name,
                        Kind = "throttled",
                        Scope = scope,
                        Summary = string.Format(CultureInfo.InvariantCulture,
                            "{0} throttled at {1:0.0} Mbps ({2:0}% of {3:0} Mbps baseline; intl ctrl {4:0} Mbps)",
                            tcfg.Label, r.Mbps, ratio * 100.0, baseMbps, intlMbps)
                    });
                }
                else if (synDrop >= tcfg.MaxSynDropPct && baseSynDrop < 10.0)
                {
                    alerts.Add(new InternetAlert
                    {
                        Target = tcfg.Name,
                        Kind = "syn_loss",
                        Scope = scope,
                        Summary = string.Format(CultureInfo.InvariantCulture,
                            "{0} TCP SYN loss {1:0}% (+1s stalls) while baseline is {2:0}%",
                            tcfg.Label, synDrop, baseSynDrop)
                    });
                }
            }
            return alerts;
        }

        public List<InternetAlert> FilterCooldown(List<InternetAlert> alerts, DateTime now)
        {
            List<InternetAlert> fresh = new List<InternetAlert>();
            TimeSpan cd = TimeSpan.FromMinutes(CooldownMinutes);
            foreach (InternetAlert a in alerts)
            {
                string key = a.Target + ":" + a.Kind;
                DateTime prev;
                if (!lastSent.TryGetValue(key, out prev) || (now - prev) >= cd)
                {
                    fresh.Add(a);
                    lastSent[key] = now;
                }
            }
            return fresh;
        }

        // Runs all network probes synchronously (call from a background thread).
        public WatchdogRun RunProbes(double idleSeconds)
        {
            EnsureTls();
            WatchdogRun run = new WatchdogRun { Timestamp = DateTime.Now, IdleSeconds = Math.Round(idleSeconds, 1) };
            FetchNetworkContext(run);
            run.Baseline = ProbeCloudflare();
            run.IntlControl = ProbeGoogleIntl();
            if (YouTube.Enabled) run.Targets[YouTube.Name] = ProbeYouTube(YouTube);
            if (X.Enabled) run.Targets[X.Name] = ProbeX(X);
            if (Netflix.Enabled) run.Targets[Netflix.Name] = ProbeNetflix(Netflix);
            run.Alerts = Evaluate(run);
            LastRunTime = run.Timestamp;
            LastRun = run;
            AppendHistory(run);
            return run;
        }

        static void EnsureTls()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                if (ServicePointManager.DefaultConnectionLimit < 32)
                    ServicePointManager.DefaultConnectionLimit = 32;
            }
            catch { }
        }

        static void FetchNetworkContext(WatchdogRun run)
        {
            try
            {
                string raw = FetchString("https://ipinfo.io/json", "curl/8.13.0", 4000, null);
                JavaScriptSerializer js = new JavaScriptSerializer();
                Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(raw);
                if (d != null)
                {
                    object v;
                    if (d.TryGetValue("ip", out v) && v != null) run.PublicIp = v.ToString();
                    if (d.TryGetValue("org", out v) && v != null) run.NetworkOrg = v.ToString();
                }
            }
            catch { }
        }

        SynProbeResult TcpSynProbe(string host)
        {
            SynProbeResult res = new SynProbeResult { Host = host, Total = SynProbeCount };
            IPAddress[] addrs;
            try { addrs = Dns.GetHostAddresses(host); }
            catch (Exception ex) { res.SynDrops = SynProbeCount; res.SynDropPct = 100.0; res.Error = ex.Message; return res; }

            IPAddress ip = null;
            foreach (IPAddress a in addrs) if (a.AddressFamily == AddressFamily.InterNetwork) { ip = a; break; }
            if (ip == null && addrs.Length > 0) ip = addrs[0];
            if (ip == null) { res.SynDrops = SynProbeCount; res.SynDropPct = 100.0; res.Error = "No IP"; return res; }
            res.Ip = ip.ToString();

            List<double> rtts = new List<double>();
            List<double> clean = new List<double>();
            for (int i = 0; i < SynProbeCount; i++)
            {
                Stopwatch sw = Stopwatch.StartNew();
                try
                {
                    using (TcpClient cli = new TcpClient(ip.AddressFamily))
                    {
                        IAsyncResult ar = cli.BeginConnect(ip, 443, null, null);
                        if (!ar.AsyncWaitHandle.WaitOne(2500))
                        {
                            res.Fails++;
                            res.SynDrops++;
                        }
                        else
                        {
                            cli.EndConnect(ar);
                            double ms = sw.Elapsed.TotalMilliseconds;
                            rtts.Add(ms);
                            if (ms >= SynDropThresholdMs) res.SynDrops++;
                            else clean.Add(ms);
                        }
                    }
                }
                catch
                {
                    res.Fails++;
                    res.SynDrops++;
                }
                Thread.Sleep(20);
            }
            res.Ok = rtts.Count;
            res.SynDropPct = Math.Round((res.SynDrops * 100.0) / Math.Max(1, SynProbeCount), 1);
            if (clean.Count > 0)
            {
                double min = clean[0], sum = 0;
                foreach (double v in clean) { if (v < min) min = v; sum += v; }
                res.RttMinMs = Math.Round(min, 1);
                res.RttAvgMs = Math.Round(sum / clean.Count, 1);
            }
            if (rtts.Count > 0)
            {
                double max = rtts[0];
                foreach (double v in rtts) if (v > max) max = v;
                res.RttMaxMs = Math.Round(max, 1);
            }
            return res;
        }

        ProbeResult ProbeCloudflare()
        {
            string url = "https://speed.cloudflare.com/__down?bytes=25000000";
            SynProbeResult syn = TcpSynProbe("1.1.1.1");
            try
            {
                long bytes; double wall;
                double mbps = ParallelDownload(new[] { url, url }, "curl/8.13.0", null, 5.0, 0, out bytes, out wall);
                return new ProbeResult { Ok = true, Mbps = mbps, Bytes = bytes, WallSeconds = wall, Host = "speed.cloudflare.com", Syn = syn };
            }
            catch (Exception ex)
            {
                return new ProbeResult { Ok = false, Host = "speed.cloudflare.com", Syn = syn, Error = ex.Message };
            }
        }

        ProbeResult ProbeGoogleIntl()
        {
            string url = "https://dl.google.com/dl/cloudsdk/channels/rapid/downloads/google-cloud-cli-windows-x86_64.zip";
            SynProbeResult syn = TcpSynProbe("dl.google.com");
            try
            {
                long[] got = new long[4];
                Exception err = null;
                Stopwatch sw = Stopwatch.StartNew();
                using (CountdownEvent done = new CountdownEvent(4))
                {
                    for (int i = 0; i < 4; i++)
                    {
                        int idx = i;
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            try
                            {
                                long start = idx * 8000000L;
                                got[idx] = DownloadOne(url, BrowserUa, null, 5.0, 8000000L, start, start + 7999999L);
                            }
                            catch (Exception ex) { err = ex; }
                            finally { done.Signal(); }
                        });
                    }
                    done.Wait(15000);
                }
                double wall = Math.Max(sw.Elapsed.TotalSeconds, 0.001);
                long total = got[0] + got[1] + got[2] + got[3];
                if (total == 0 && err != null) throw err;
                return new ProbeResult
                {
                    Ok = true, Mbps = Math.Round((total * 8.0 / 1e6) / wall, 2),
                    Bytes = total, WallSeconds = Math.Round(wall, 2), Host = "dl.google.com", Syn = syn
                };
            }
            catch (Exception ex)
            {
                return new ProbeResult { Ok = false, Host = "dl.google.com", Syn = syn, Error = ex.Message };
            }
        }

        ProbeResult ProbeYouTube(WatchdogTargetConfig cfg)
        {
            string host = "www.youtube.com";
            try
            {
                string ytdlp = FindOnPath("yt-dlp.exe");
                if (ytdlp != null)
                {
                    string mediaUrl = RunYtDlpFirstUrl(ytdlp, cfg.Url, "bestvideo[ext=mp4]/bestvideo");
                    if (!string.IsNullOrEmpty(mediaUrl)) host = ExtractHost(mediaUrl) ?? host;
                    SynProbeResult syn = TcpSynProbe(host);
                    long bytes; double wall;
                    if (StreamYtDlp(ytdlp, cfg.Url, "bestvideo[ext=mp4]/bestvideo", 30 * 1024 * 1024L, 6.0, out bytes, out wall) && bytes > 0)
                    {
                        return new ProbeResult
                        {
                            Ok = true, Mbps = Math.Round((bytes * 8.0 / 1e6) / wall, 2),
                            Bytes = bytes, WallSeconds = Math.Round(wall, 2), Host = host, Syn = syn
                        };
                    }
                }

                // Fallback: player base.js on www.youtube.com
                SynProbeResult fbSyn = TcpSynProbe(host);
                string html = FetchString(cfg.Url, BrowserUa, 10000, null);
                Match m = Regex.Match(html, @"(/s/player/[a-zA-Z0-9/_.-]+/base\.js)");
                if (!m.Success) throw new InvalidOperationException("Could not resolve YouTube stream or base.js");
                string jsUrl = "https://www.youtube.com" + m.Groups[1].Value;
                long fbBytes; double fbWall;
                double fbMbps = ParallelDownload(new[] { jsUrl, jsUrl, jsUrl, jsUrl }, BrowserUa, null, 6.0, 0, out fbBytes, out fbWall);
                return new ProbeResult { Ok = true, Mbps = fbMbps, Bytes = fbBytes, WallSeconds = fbWall, Host = "www.youtube.com", Syn = fbSyn };
            }
            catch (Exception ex)
            {
                return new ProbeResult { Ok = false, Host = host, Syn = TcpSynProbe(host), Error = ex.Message };
            }
        }

        ProbeResult ProbeX(WatchdogTargetConfig cfg)
        {
            string host = "video.twimg.com";
            try
            {
                string ytdlp = FindOnPath("yt-dlp.exe");
                if (ytdlp != null)
                {
                    string mediaUrl = RunYtDlpFirstUrl(ytdlp, cfg.Url, "best");
                    if (!string.IsNullOrEmpty(mediaUrl))
                    {
                        host = ExtractHost(mediaUrl) ?? host;
                        SynProbeResult syn = TcpSynProbe(host);
                        long bytes; double wall;
                        double mbps = ParallelDownload(new[] { mediaUrl, mediaUrl, mediaUrl, mediaUrl }, BrowserUa, "https://x.com/", 6.0, 0, out bytes, out wall);
                        return new ProbeResult { Ok = true, Mbps = mbps, Bytes = bytes, WallSeconds = wall, Host = host, Syn = syn };
                    }
                }

                // Fallback: abs.twimg.com JS
                string html = FetchString("https://x.com/", BrowserUa, 10000, null);
                MatchCollection mc = Regex.Matches(html, @"https://abs\.twimg\.com/[^""'<>\s]+\.js");
                List<string> urls = new List<string>();
                foreach (Match m in mc) { if (!urls.Contains(m.Value)) urls.Add(m.Value); if (urls.Count >= 4) break; }
                if (urls.Count == 0) throw new InvalidOperationException("Could not resolve X media or abs.twimg.com");
                SynProbeResult fbSyn = TcpSynProbe("abs.twimg.com");
                long fbBytes; double fbWall;
                double fbMbps = ParallelDownload(urls.ToArray(), BrowserUa, null, 6.0, 0, out fbBytes, out fbWall);
                return new ProbeResult { Ok = true, Mbps = fbMbps, Bytes = fbBytes, WallSeconds = fbWall, Host = "abs.twimg.com", Syn = fbSyn };
            }
            catch (Exception ex)
            {
                return new ProbeResult { Ok = false, Host = host, Syn = TcpSynProbe(host), Error = ex.Message };
            }
        }

        ProbeResult ProbeNetflix(WatchdogTargetConfig cfg)
        {
            string host = "api.fast.com";
            try
            {
                string html = FetchString(cfg.Url, BrowserUa, 10000, null);
                Match jsMatch = Regex.Match(html, @"src=""(/app-[^""]+\.js)""");
                if (!jsMatch.Success) throw new InvalidOperationException("Could not find Fast.com script");
                string jsText = FetchString("https://fast.com" + jsMatch.Groups[1].Value, BrowserUa, 10000, null);
                Match tokMatch = Regex.Match(jsText, @"token:""([^""]+)""");
                if (!tokMatch.Success) throw new InvalidOperationException("Could not find Netflix OCA token");

                string apiUrl = "https://api.fast.com/netflix/speedtest/v2?https=true&token=" +
                                Uri.EscapeDataString(tokMatch.Groups[1].Value) + "&urlCount=5";
                string raw = FetchString(apiUrl, BrowserUa, 10000, null);
                List<string> urls = ParseNetflixTargetUrls(raw, 4);
                if (urls.Count == 0) throw new InvalidOperationException("Empty Netflix OCA target list");

                host = ExtractHost(urls[0]) ?? host;
                SynProbeResult syn = TcpSynProbe(host);
                long bytes; double wall;
                double mbps = ParallelDownload(urls.ToArray(), BrowserUa, null, 5.0, 10 * 1024 * 1024L, out bytes, out wall);
                return new ProbeResult { Ok = true, Mbps = mbps, Bytes = bytes, WallSeconds = wall, Host = host, Syn = syn };
            }
            catch (Exception ex)
            {
                return new ProbeResult { Ok = false, Host = host, Syn = TcpSynProbe(host), Error = ex.Message };
            }
        }

        // JavaScriptSerializer deserializes JSON arrays into ArrayList (IEnumerable), not object[].
        public static List<string> ParseNetflixTargetUrls(string rawJson, int maxCount)
        {
            List<string> urls = new List<string>();
            if (string.IsNullOrEmpty(rawJson) || maxCount <= 0) return urls;
            JavaScriptSerializer js = new JavaScriptSerializer();
            Dictionary<string, object> data = js.Deserialize<Dictionary<string, object>>(rawJson);
            object targetsObj;
            if (data == null || !data.TryGetValue("targets", out targetsObj)) return urls;
            IEnumerable items = targetsObj as IEnumerable;
            if (items == null || targetsObj is string) return urls;
            foreach (object item in items)
            {
                IDictionary<string, object> d = item as IDictionary<string, object>;
                object uObj;
                if (d != null && d.TryGetValue("url", out uObj) && uObj != null)
                {
                    string u = uObj.ToString();
                    if (!string.IsNullOrEmpty(u))
                    {
                        urls.Add(u);
                        if (urls.Count >= maxCount) break;
                    }
                }
            }
            return urls;
        }

        static string FetchString(string url, string ua, int timeoutMs, string referer)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = ua;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            if (!string.IsNullOrEmpty(referer)) req.Referer = referer;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                return sr.ReadToEnd();
        }

        static long DownloadOne(string url, string ua, string referer, double maxSec, long maxBytes, long rangeStart, long rangeEnd)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = ua;
            req.Timeout = 10000;
            req.ReadWriteTimeout = 10000;
            if (!string.IsNullOrEmpty(referer)) req.Referer = referer;
            if (rangeEnd >= rangeStart && rangeEnd > 0) req.AddRange(rangeStart, rangeEnd);
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            {
                byte[] buf = new byte[131072];
                long got = 0;
                Stopwatch sw = Stopwatch.StartNew();
                while (true)
                {
                    int n = s.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    got += n;
                    if (maxBytes > 0 && got >= maxBytes) break;
                    if (sw.Elapsed.TotalSeconds >= maxSec) break;
                }
                return got;
            }
        }

        static double ParallelDownload(string[] urls, string ua, string referer, double maxSec, long maxBytesPerConn, out long totalBytes, out double wallSec)
        {
            long[] got = new long[urls.Length];
            Exception firstErr = null;
            Stopwatch sw = Stopwatch.StartNew();
            using (CountdownEvent done = new CountdownEvent(urls.Length))
            {
                for (int i = 0; i < urls.Length; i++)
                {
                    int idx = i;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try { got[idx] = DownloadOne(urls[idx], ua, referer, maxSec, maxBytesPerConn, 0, -1); }
                        catch (Exception ex) { if (firstErr == null) firstErr = ex; }
                        finally { done.Signal(); }
                    });
                }
                done.Wait(15000);
            }
            wallSec = Math.Round(Math.Max(sw.Elapsed.TotalSeconds, 0.001), 2);
            long sum = 0;
            foreach (long g in got) sum += g;
            totalBytes = sum;
            if (sum == 0 && firstErr != null) throw firstErr;
            return Math.Round((sum * 8.0 / 1e6) / Math.Max(sw.Elapsed.TotalSeconds, 0.001), 2);
        }

        static double ParallelDownloadQueue(List<string> urls, int workers, string ua, string referer, double maxSec, long targetBytes, out long totalBytes, out double wallSec)
        {
            int nextIdx = 0;
            long sum = 0;
            Exception firstErr = null;
            Stopwatch sw = Stopwatch.StartNew();
            int n = Math.Min(workers, urls.Count);
            using (CountdownEvent done = new CountdownEvent(n))
            {
                for (int i = 0; i < n; i++)
                {
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try
                        {
                            while (sw.Elapsed.TotalSeconds < maxSec && Interlocked.Read(ref sum) < targetBytes)
                            {
                                int k = Interlocked.Increment(ref nextIdx) - 1;
                                if (k >= urls.Count) break;
                                long g = DownloadOne(urls[k], ua, referer, Math.Max(1.0, maxSec - sw.Elapsed.TotalSeconds), 0, 0, -1);
                                Interlocked.Add(ref sum, g);
                            }
                        }
                        catch (Exception ex) { if (firstErr == null) firstErr = ex; }
                        finally { done.Signal(); }
                    });
                }
                done.Wait(15000);
            }
            wallSec = Math.Round(Math.Max(sw.Elapsed.TotalSeconds, 0.001), 2);
            totalBytes = Interlocked.Read(ref sum);
            if (totalBytes == 0 && firstErr != null) throw firstErr;
            return Math.Round((totalBytes * 8.0 / 1e6) / Math.Max(sw.Elapsed.TotalSeconds, 0.001), 2);
        }

        static string FindOnPath(string exe)
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in path.Split(';'))
            {
                if (string.IsNullOrEmpty(dir)) continue;
                try
                {
                    string full = Path.Combine(dir.Trim(), exe);
                    if (File.Exists(full)) return full;
                }
                catch { }
            }
            return null;
        }

        static string RunYtDlpFirstUrl(string ytdlp, string pageUrl, string fmt)
        {
            ProcessStartInfo psi = new ProcessStartInfo(ytdlp, "-g -f \"" + fmt + "\" --no-playlist --no-warnings \"" + pageUrl + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using (Process p = Process.Start(psi))
            {
                string stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit(20000);
                foreach (string raw in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string s = raw.Trim();
                    if (s.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return s;
                }
            }
            return null;
        }

        static bool StreamYtDlp(string ytdlp, string pageUrl, string fmt, long maxBytes, double maxSec, out long bytes, out double wallSec)
        {
            bytes = 0; wallSec = 0;
            ProcessStartInfo psi = new ProcessStartInfo(ytdlp, "-f \"" + fmt + "\" --no-playlist --no-warnings -q -N 4 -o - \"" + pageUrl + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using (Process p = Process.Start(psi))
            {
                byte[] buf = new byte[131072];
                Stopwatch sw = null;
                try
                {
                    Stream s = p.StandardOutput.BaseStream;
                    while (bytes < maxBytes)
                    {
                        int n = s.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        if (sw == null) sw = Stopwatch.StartNew();
                        bytes += n;
                        if (sw.Elapsed.TotalSeconds >= maxSec) break;
                    }
                }
                finally
                {
                    try { if (!p.HasExited) p.Kill(); } catch { }
                }
                wallSec = sw != null ? Math.Max(sw.Elapsed.TotalSeconds, 0.001) : 1.0;
                return sw != null && bytes > 0;
            }
        }

        static string ExtractHost(string url)
        {
            Match m = Regex.Match(url ?? "", @"https?://([^/:]+)");
            return m.Success ? m.Groups[1].Value : null;
        }

        void AppendHistory(WatchdogRun run)
        {
            try
            {
                Directory.CreateDirectory(App.DataDir);
                JavaScriptSerializer js = new JavaScriptSerializer();
                Dictionary<string, object> rec = new Dictionary<string, object>();
                rec["timestamp"] = run.Timestamp.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
                rec["ip"] = run.PublicIp;
                rec["org"] = run.NetworkOrg;
                rec["idle_s"] = run.IdleSeconds;
                rec["cf_mbps"] = run.Baseline != null ? run.Baseline.Mbps : 0;
                rec["intl_mbps"] = run.IntlControl != null ? run.IntlControl.Mbps : 0;
                Dictionary<string, object> tmap = new Dictionary<string, object>();
                foreach (KeyValuePair<string, ProbeResult> kv in run.Targets)
                {
                    Dictionary<string, object> tr = new Dictionary<string, object>();
                    tr["ok"] = kv.Value.Ok;
                    tr["mbps"] = kv.Value.Mbps;
                    tr["bytes"] = kv.Value.Bytes;
                    tr["wall_s"] = kv.Value.WallSeconds;
                    tr["host"] = kv.Value.Host;
                    tr["syn_drop_pct"] = kv.Value.Syn != null ? kv.Value.Syn.SynDropPct : 0;
                    tr["error"] = kv.Value.Error;
                    tmap[kv.Key] = tr;
                }
                rec["targets"] = tmap;
                List<string> al = new List<string>();
                foreach (InternetAlert a in run.Alerts) al.Add("[" + a.Kind + "/" + a.Scope + "] " + a.Summary);
                rec["alerts"] = al;
                File.AppendAllText(HistoryPath, js.Serialize(rec) + Environment.NewLine, Encoding.UTF8);

                string[] lines = File.ReadAllLines(HistoryPath, Encoding.UTF8);
                if (lines.Length > MaxHistoryEntries)
                {
                    string[] tail = new string[MaxHistoryEntries];
                    Array.Copy(lines, lines.Length - MaxHistoryEntries, tail, 0, MaxHistoryEntries);
                    File.WriteAllLines(HistoryPath, tail, Encoding.UTF8);
                }
            }
            catch (Exception ex) { Log.Write(ex); }
        }
    }

    // Options > Internet health watchdog...
    public sealed class InternetWatchdogDialog : Form
    {
        public readonly CheckBox EnabledBox = new CheckBox();
        public readonly NumericUpDown Interval = new NumericUpDown(), Afk = new NumericUpDown();
        public readonly CheckBox YtOn = new CheckBox(), XOn = new CheckBox(), NfOn = new CheckBox();
        public readonly NumericUpDown YtMin = new NumericUpDown(), XMin = new NumericUpDown(), NfMin = new NumericUpDown();
        public readonly Button CheckNowButton;
        public bool CheckNowRequested;

        public InternetWatchdogDialog(InternetWatchdog w)
        {
            Text = "Internet health watchdog";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            Font = Theme.Ui(9.5f);
            AutoScaleMode = AutoScaleMode.None;
            int pad = Theme.Px(18), y = pad, line = Theme.Px(34), width = Theme.Px(410);

            EnabledBox.Text = "Watch for throttling while away";
            EnabledBox.AutoSize = true;
            EnabledBox.Checked = w.Enabled;
            EnabledBox.Location = new Point(pad, y);
            EnabledBox.ForeColor = Theme.Text;
            Controls.Add(EnabledBox);
            y += Theme.Px(32);

            Controls.Add(new Label { Text = "Check every", AutoSize = true, ForeColor = Theme.SubText, Location = new Point(pad + Theme.Px(20), y + Theme.Px(4)) });
            SetupInt(Interval, 5, 240, w.IntervalMinutes, new Point(pad + Theme.Px(112), y), Theme.Px(60));
            Controls.Add(new Label { Text = "min after", AutoSize = true, ForeColor = Theme.SubText, Location = new Point(pad + Theme.Px(178), y + Theme.Px(4)) });
            SetupInt(Afk, 1, 120, w.AfkMinutes, new Point(pad + Theme.Px(246), y), Theme.Px(56));
            Controls.Add(new Label { Text = "min idle", AutoSize = true, ForeColor = Theme.SubText, Location = new Point(pad + Theme.Px(308), y + Theme.Px(4)) });
            y += line + Theme.Px(8);

            Controls.Add(new Label
            {
                Text = "Alert when speed drops below (vs Cloudflare):",
                AutoSize = true, ForeColor = Theme.SubText, Location = new Point(pad, y)
            });
            y += Theme.Px(26);

            TargetRow(YtOn, w.YouTube, YtMin, ref y, line, pad);
            TargetRow(XOn, w.X, XMin, ref y, line, pad);
            TargetRow(NfOn, w.Netflix, NfMin, ref y, line, pad);
            y += Theme.Px(6);

            string lastText = w.LastRun != null
                ? "Last run (" + w.LastRun.Timestamp.ToString("HH:mm", CultureInfo.InvariantCulture) + "): " + w.LastRun.OneLineSummary()
                : "Last run: none yet";
            Controls.Add(new Label
            {
                Text = lastText, AutoSize = false,
                Size = new Size(width - 2 * pad, Theme.Px(24)), ForeColor = Theme.SubText, Location = new Point(pad, y)
            });
            y += Theme.Px(30);

            CheckNowButton = MakeButton("Check now", DialogResult.OK, false, Theme.Px(96));
            CheckNowButton.Location = new Point(pad, y);
            CheckNowButton.Click += delegate { CheckNowRequested = true; };

            Button ok = MakeButton("Save", DialogResult.OK, true, Theme.Px(84));
            Button cancel = MakeButton("Cancel", DialogResult.Cancel, false, Theme.Px(84));
            ClientSize = new Size(width, y + Theme.Px(32) + pad);
            cancel.Location = new Point(ClientSize.Width - pad - cancel.Width, y);
            ok.Location = new Point(cancel.Left - Theme.Px(8) - ok.Width, y);
            AcceptButton = ok;
            CancelButton = cancel;

            UpdateEnabled();
            EnabledBox.CheckedChanged += delegate { UpdateEnabled(); };
        }

        void UpdateEnabled()
        {
            bool on = EnabledBox.Checked;
            Interval.Enabled = Afk.Enabled = YtOn.Enabled = XOn.Enabled = NfOn.Enabled = on;
            YtMin.Enabled = on && YtOn.Checked;
            XMin.Enabled = on && XOn.Checked;
            NfMin.Enabled = on && NfOn.Checked;
        }

        void TargetRow(CheckBox box, WatchdogTargetConfig cfg, NumericUpDown num, ref int y, int line, int pad)
        {
            box.Text = cfg.Label;
            box.AutoSize = true;
            box.Checked = cfg.Enabled;
            box.Location = new Point(pad + Theme.Px(20), y + Theme.Px(4));
            box.ForeColor = Theme.Text;
            Controls.Add(box);
            SetupInt(num, 1, 2000, (int)Math.Round(cfg.MinMbps), new Point(pad + Theme.Px(140), y), Theme.Px(74));
            box.CheckedChanged += delegate { num.Enabled = EnabledBox.Checked && box.Checked; };
            Controls.Add(new Label { Text = "Mbps", AutoSize = true, ForeColor = Theme.SubText, Location = new Point(pad + Theme.Px(220), y + Theme.Px(4)) });
            y += line;
        }

        void SetupInt(NumericUpDown n, int min, int max, int val, Point at, int w)
        {
            n.Minimum = min; n.Maximum = max;
            n.Value = Math.Max(min, Math.Min(max, val));
            n.Location = at; n.Width = w;
            n.BackColor = Theme.Card; n.ForeColor = Theme.Text;
            n.BorderStyle = BorderStyle.FixedSingle;
            n.TextAlign = HorizontalAlignment.Right;
            Controls.Add(n);
        }

        Button MakeButton(string text, DialogResult result, bool primary, int w)
        {
            Button b = new Button
            {
                Text = text, DialogResult = result, FlatStyle = FlatStyle.Flat, Size = new Size(w, Theme.Px(32)),
                BackColor = primary ? Theme.Cpu : Theme.Card, ForeColor = Theme.Text
            };
            b.FlatAppearance.BorderColor = primary ? Theme.Cpu : Theme.Line;
            Controls.Add(b);
            return b;
        }

        public void ApplyTo(InternetWatchdog w)
        {
            w.Enabled = EnabledBox.Checked;
            w.IntervalMinutes = (int)Interval.Value;
            w.AfkMinutes = (int)Afk.Value;
            w.YouTube.Enabled = YtOn.Checked; w.YouTube.MinMbps = (double)YtMin.Value;
            w.X.Enabled = XOn.Checked; w.X.MinMbps = (double)XMin.Value;
            w.Netflix.Enabled = NfOn.Checked; w.Netflix.MinMbps = (double)NfMin.Value;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(Handle);
        }
    }
}
