// The tracker's window with the real sensors and the real device list, run hidden: QuietWindows
// keeps every window transparent, off-screen and unable to take the focus. Settings and the log
// go to tests\out\data. Results: tests\out\results.txt; pictures of each page: tests\out\*.png.
//
// TrackerTests.exe [out folder]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using BarkBark;
using BarkBarkTracker;

static class TrackerTests
{
    static MainForm form;
    static string outDir;
    static readonly StringBuilder report = new StringBuilder();
    static int failures;
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static double ctorMs = -1, shownMs = -1;

    [STAThread]
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Program.ResolveFromAppDir;
        outDir = Path.GetFullPath(args.Length > 0 ? args[0] : "out");
        Directory.CreateDirectory(outDir);
        if (args.Length == 2 && args[1] == "--offline")
        {
            QuietWindows.Install();
            try
            {
                TestFormats();
                TestUpdateIntegrity();
                TestDedicatedBytes();
                CheckReorder();
            }
            catch (Exception ex) { Check("offline", "test exception", false, ex.ToString()); }
            Line("SUMMARY failures=" + failures);
            Save();
            return failures;
        }
        // A watchdog: a hung test must not stay around.
        new Thread(delegate() { Thread.Sleep(180000); Line("FAIL watchdog: tests took over 3 minutes"); Save(); Environment.Exit(99); }) { IsBackground = true }.Start();
        return Run();
    }

    static int Run()
    {
        QuietWindows.Install();
        MainForm.TestMode = true;
        App.DataDir = Path.Combine(outDir, "data");
        MainForm.Tell = delegate(string t) { lock (told) told.Add(t); };
        MainForm.Confirm = delegate(string t) { lock (told) told.Add(t); return false; };
        MainForm.OpenPage = delegate(string u) { lock (told) told.Add("open " + u); };
        // Start with Windows: a pretend task, never a real one
        MainForm.StartupIsOn = delegate { return fakeStartup; };
        MainForm.SetStartup = delegate(bool on) { if (startupFails) throw new IOException("Access is denied."); fakeStartup = on; };
        MainForm.RepairStartup = delegate { };
        MainForm.ScanLogitech = delegate { return new List<LogiDevice>(); };   // the real one is checked by LogiProbe
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        double t0 = clock.Elapsed.TotalMilliseconds;
        form = new MainForm();
        ctorMs = clock.Elapsed.TotalMilliseconds - t0;
        form.Opacity = 0;
        form.ShowInTaskbar = false;
        form.Shown += delegate
        {
            shownMs = clock.Elapsed.TotalMilliseconds - t0;
            new Thread(RunAll) { IsBackground = true }.Start();
        };
        Application.Run(form);
        Line(string.Format("SUMMARY failures={0}", failures));
        Save();
        return failures;
    }

    static readonly List<string> told = new List<string>();
    static volatile bool fakeStartup, startupFails;

    static void RunAll()
    {
        try
        {
            Step("startup", TestStartup);
            Step("formats", TestFormats);
            Step("device scan", TestDeviceScan);
            Step("sensors", TestSensors);
            Step("cpu fan", TestCpuFan);
            Step("device events", TestDeviceEvents);
            Step("logitech", TestLogitech);
            Step("apps", TestApps);
            Step("internet watchdog", TestInternetWatchdog);
            Step("tray icons", TestTrayIcons);
            Step("startup apps", TestStartupApps);
            Step("activity", TestActivity);
            Step("debug copy", TestDebugBuildWatch);
            Step("bursts by app", TestWhoAndZoom);
            Step("machines", TestMachines);
            Step("header", TestHeaderCrowd);
            Step("share", TestShare);
            Step("hover", TestHover);
            Step("reorder", TestReorder);
            Step("pages", TestPages);
            Step("small window", TestSmallWindow);
            Step("updates", TestUpdates);
            Step("start with Windows", TestStartupTask);
            Check("focus", "the tests never took the foreground", QuietWindows.ForegroundHits == 0 && !QuietWindows.ForegroundIsSelf(),
                  string.Join("; ", QuietWindows.ForegroundLog.ToArray()));
        }
        finally
        {
            Ui(delegate { form.Close(); });
        }
    }

    // ---- tests ----

    static void TestStartup()
    {
        Check("startup", "window built within 1 s", ctorMs < 1000, ctorMs.ToString("0") + " ms");
        Check("startup", "window shown within 1 s", shownMs < 1000, shownMs.ToString("0") + " ms");
        Stopwatch sw = Stopwatch.StartNew();
        bool got = WaitFor(delegate { return Ui(delegate { return form.LastSnapshot != null; }); }, 10000);
        Check("startup", "first sensor reading within 3 s of showing", got && sw.ElapsedMilliseconds < 3000, sw.ElapsedMilliseconds + " ms");
    }

    static void TestFormats()
    {
        Check("formats", "rates", Fmt.Rate(512) == "512 B/s" && Fmt.Rate(2048) == "2 KB/s" && Fmt.Rate(3.5f * 1024 * 1024) == "3.5 MB/s", Fmt.Rate(3.5f * 1024 * 1024));
        Check("formats", "spans", Fmt.Span(TimeSpan.FromSeconds(40)) == "40 s" && Fmt.Span(TimeSpan.FromMinutes(125)) == "2 h 05 min" &&
              Fmt.Span(TimeSpan.FromHours(50)) == "2 d 2 h", Fmt.Span(TimeSpan.FromMinutes(125)));
        Check("formats", "memory", Fmt.Mb(512) == "512 MB" && Fmt.Mb(24564) == "24.0 GB", Fmt.Mb(24564));
        Check("formats", "clock", Fmt.Mhz(4850) == "4.85 GHz" && Fmt.Mhz(600) == "600 MHz", Fmt.Mhz(4850));
        Check("formats", "missing values show a dash", Fmt.Temp(null) == "–" && Fmt.Pct(null) == "–", "");
    }

    static void TestDeviceScan()
    {
        Stopwatch sw = Stopwatch.StartNew();
        List<Device> list = Devices.Scan();
        long ms = sw.ElapsedMilliseconds;
        Check("devices", "scan finishes within 1 s", ms < 1000, ms + " ms");
        Check("devices", "finds devices", list.Count > 0, list.Count + " devices");
        bool named = list.TrueForAll(delegate(Device d) { return d.Name.Length > 0 && d.Kind.Length > 0 && d.Key.Length > 0; });
        Check("devices", "every device has a name, kind and key", named, "");
        HashSet<string> keys = new HashSet<string>();
        bool unique = list.TrueForAll(delegate(Device d) { return keys.Add(d.Key); });
        Check("devices", "keys are unique", unique, "");
        bool batteriesOk = list.TrueForAll(delegate(Device d) { return !d.Battery.HasValue || (d.Battery.Value >= 0 && d.Battery.Value <= 100); });
        Check("devices", "battery levels are 0-100", batteriesOk, "");
        List<Device> usb = list.FindAll(delegate(Device d) { return d.Kind == "USB"; });
        Check("devices", "USB devices say which port", usb.Count == 0 || usb.Exists(delegate(Device d) { return d.Where.StartsWith("Port "); }),
              usb.Count > 0 ? usb[0].Name + ": " + usb[0].Where : "no USB devices");
        StringBuilder sb = new StringBuilder();
        foreach (Device d in list)
            sb.AppendLine(d.Kind + " | " + d.Name + " | " + d.Type + " | " + d.Where + " | " + (d.Battery.HasValue ? d.Battery + "%" : "") + " | " +
                          (d.Connected ? "connected" : "not connected") + " | " + (d.Since.HasValue ? d.Since.Value.ToString("u") : ""));
        File.WriteAllText(Path.Combine(outDir, "devices.txt"), sb.ToString());
        // The window gets the same list from its own scan.
        bool shown = WaitFor(delegate { return Ui(delegate { return form.CurrentDevices.Count > 0; }); }, 5000);
        Check("devices", "the window lists them", shown, "");
    }

    static void TestSensors()
    {
        Snapshot s = Ui(delegate { return form.LastSnapshot; });
        Check("sensors", "CPU load read", s.CpuLoad.HasValue && s.CpuLoad.Value >= 0 && s.CpuLoad.Value <= 100, Fmt.Pct(s.CpuLoad));
        Check("sensors", "CPU named", s.CpuName.Length > 0, s.CpuName);
        Check("sensors", "memory read", s.RamUsedGb.HasValue && s.RamTotalGb.HasValue && s.RamUsedGb.Value < s.RamTotalGb.Value, Fmt.Gb(s.RamUsedGb) + " / " + Fmt.Gb(s.RamTotalGb));
        Check("sensors", "a graphics card found", s.Gpus.Count > 0, s.Gpus.Count > 0 ? s.Gpus[0].Name : "none");
        if (s.Gpus.Count > 0)
        {
            GpuFigures g = s.Gpus[0];
            Check("sensors", "first GPU is the discrete one", g.Discrete || s.Gpus.Count == 1, g.Name);
            Check("sensors", "GPU load and video memory read", g.Load.HasValue && g.VramUsedMb.HasValue && g.VramTotalMb.HasValue && g.VramTotalMb > g.VramUsedMb,
                  Fmt.Pct(g.Load) + ", " + Fmt.Mb(g.VramUsedMb) + " / " + Fmt.Mb(g.VramTotalMb));
        }
        if (Native.IsAdmin()) Check("sensors", "CPU temperature read (admin)", s.CpuTemp.HasValue, Fmt.Temp(s.CpuTemp));
        else Line("NOTE not run as administrator: CPU temperature, fans and disks not checked");
        // the overview's cards follow the readings
        bool cards = WaitFor(delegate { return Ui(delegate { return form.Dash.Cards.Count >= 4 && form.Dash.Cards[0].Big != "–"; }); }, 3000);
        Check("sensors", "overview cards filled", cards, Ui(delegate { return form.Dash.Cards.Count + " cards"; }));
        // a second of history
        int before = Ui(delegate { return GraphCount(); });
        WaitFor(delegate { return Ui(delegate { return GraphCount() > before; }); }, 3000);
        Check("sensors", "readings keep coming, once a second", Ui(delegate { return GraphCount() > before; }), "");
    }

    static int GraphCount() { return form.Dash.Cards[0].Graph.Count; }

    static void TestDeviceEvents()
    {
        Ui(delegate
        {
            List<Device> a = new List<Device>
            {
                new Device { Key = "USB\\A", Kind = "USB", Name = "Test Mouse", Where = "Port 1 on Hub", Type = "Mouse" },
                new Device { Key = "BT:Test Headset", Kind = "Bluetooth", Name = "Test Headset", Connected = false, Battery = 80, Where = "Bluetooth" },
                new Device { Key = "BT:Test Pad", Kind = "Bluetooth", Name = "Test Pad", Connected = true, Battery = 40, Where = "Bluetooth" },
            };
            form.OnDevices(a);
            List<Device> b = new List<Device>
            {
                new Device { Key = "USB\\B", Kind = "USB", Name = "Test Stick", Where = "Port 2 on Hub", Type = "Storage" },
                new Device { Key = "BT:Test Headset", Kind = "Bluetooth", Name = "Test Headset", Connected = true, Battery = 80, Where = "Bluetooth" },
                new Device { Key = "BT:Test Pad", Kind = "Bluetooth", Name = "Test Pad", Connected = true, Battery = 12, Where = "Bluetooth" },
            };
            form.OnDevices(b);
        });
        string log = Ui(delegate { return LogText(); });
        Check("events", "unplugging is logged", log.Contains("Unplugged|Test Mouse"), "");
        Check("events", "plugging in is logged", log.Contains("Plugged in|Test Stick"), "");
        Check("events", "a Bluetooth connection is logged", log.Contains("Connected|Test Headset"), "");
        Check("events", "a battery going low is logged", log.Contains("Battery low|Test Pad"), "");
        Device h = Ui(delegate { return form.CurrentDevices.Find(delegate(Device d) { return d.Key == "BT:Test Headset"; }); });
        Check("events", "a new Bluetooth connection gets its time", h != null && h.Since.HasValue && (DateTime.Now - h.Since.Value).TotalSeconds < 10, "");
        int rows = Ui(delegate { return form.DeviceGrid.Rows.Count; });
        Check("events", "devices page shows groups and devices", rows == 5, rows + " rows");
        // the battery card lists both, the low one in its warning colour
        Card bat = Ui(delegate { return form.Dash.Cards.Count > 0 ? new List<Card>(form.Dash.Cards).Find(delegate(Card c) { return c.Key == "battery"; }) : null; });
        Check("events", "battery card lists the devices with a battery", bat != null && bat.Meters.Count == 2, bat != null ? bat.Meters.Count + " meters" : "no card");
        // back to the real devices
        Ui(delegate { form.OnDevices(Devices.Scan()); });
    }

    static HardwareValues Board(params object[] sensors)
    {
        HardwareValues chip = new HardwareValues { Name = "Nuvoton NCT6687D", Kind = "SuperIO" };
        for (int i = 0; i < sensors.Length; i += 3)
            chip.Sensors.Add(new SensorValue { Type = (string)sensors[i], Name = (string)sensors[i + 1], Value = (float)sensors[i + 2] });
        HardwareValues board = new HardwareValues { Name = "Test Board", Kind = "Motherboard" };
        board.Sub.Add(chip);
        return board;
    }

    static void TestCpuFan()
    {
        Snapshot named = new Snapshot();
        named.Hardware.Add(Board("Fan", "System Fan #1", 800f, "Fan", "CPU Fan", 1210f, "Fan", "Pump Fan", 2650f, "Control", "CPU Fan", 41f));
        Sensors.Pick(named);
        Check("cpu fan", "named header: CPU fan, its % and the pump", named.CpuFan == 1210f && named.CpuFanPercent == 41f && named.CpuPump == 2650f,
              named.CpuFan + " rpm, " + named.CpuFanPercent + " %, pump " + named.CpuPump);
        Snapshot numbered = new Snapshot();
        numbered.Hardware.Add(Board("Fan", "Fan #2", 700f, "Fan", "Fan #1", 980f));
        Sensors.Pick(numbered);
        Check("cpu fan", "numbered headers: fan 1", numbered.CpuFan == 980f && numbered.CpuFanName == "Fan #1" && !numbered.CpuPump.HasValue, numbered.CpuFanName);
        Snapshot none = new Snapshot();
        none.Hardware.Add(Board());
        Sensors.Pick(none);
        Check("cpu fan", "no fan chip: nothing", !none.CpuFan.HasValue, "");
    }

    static LogiDevice Logi(int index, string name, int? battery, params string[] parents)
    {
        return new LogiDevice { Index = index, Name = name, Type = "Mouse", Battery = battery, Parents = new List<string>(parents), Path = "test" };
    }

    static void TestLogitech()
    {
        Check("logitech", "voltage curve", Logitech.VoltagePercent(4200) == 100 && Logitech.VoltagePercent(3400) == 0 &&
              Logitech.VoltagePercent(3859) == 60, Logitech.VoltagePercent(3859) + " % at 3859 mV");

        // the merge, with made-up devices
        Device receiver = new Device { Key = @"USB\VID_046D&PID_C53F\TEST", Kind = "USB", Name = "USB Receiver", Where = "Port 3 on Hub", Type = "Input (HID)" };
        Device keyboard = new Device { Key = "BT:Test Keys", Kind = "Bluetooth", Name = "Test Keys", Battery = null, Where = "Bluetooth",
                                       Detail = @"BTHLE\DEV_D6EC6648DF71\B&1&0&D6EC6648DF71" };
        List<Device> windows = new List<Device> { receiver, keyboard };
        List<LogiDevice> logi = new List<LogiDevice>
        {
            Logi(1, "Test Mouse", 77, @"USB\VID_046D&PID_C53F&MI_02\X", @"usb\vid_046d&pid_c53f\test"),
            Logi(0xFF, "Test Keys", 55, @"BTHLEDEVICE\{00001812-0000-1000-8000-00805F9B34FB}_DEV_VID&02046D_PID&B367_D6EC6648DF71\C", @"BTHLE\DEV_D6EC6648DF71\B&1&0&D6EC6648DF71"),
            Logi(2, "Orphan", 10, @"USB\VID_046D&PID_C548&MI_02\Y", @"USB\VID_046D&PID_C548\GONE"),
        };
        List<Device> merged = Logitech.Merge(windows, logi);
        Device mouse = merged.Find(delegate(Device d) { return d.Kind == "Wireless"; });
        Check("logitech", "a device behind a receiver gets its own row", mouse != null && mouse.Name == "Test Mouse" && mouse.Battery == 77 &&
              mouse.Where == "via USB Receiver, Port 3 on Hub", mouse != null ? mouse.Where : "none");
        Check("logitech", "no row for a receiver that is gone", merged.Count == 3, merged.Count + " rows");
        Device keys = merged.Find(delegate(Device d) { return d.Key == "BT:Test Keys"; });
        Check("logitech", "a Bluetooth device gets its battery on its own row", keys != null && keys.Battery == 55, "");
        Check("logitech", "the Windows list is left as it was", keyboard.Battery == null && windows.Count == 2, "");

        // silent devices stay, greyed out; a log line when one stops answering
        Ui(delegate
        {
            form.OnDevices(windows);
            typeof(MainForm).GetField("windowsDevices", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(form, windows);
            form.OnLogitech(logi);
            form.OnLogitech(new List<LogiDevice>());
        });
        Device silent = Ui(delegate { return form.CurrentDevices.Find(delegate(Device d) { return d.Kind == "Wireless"; }); });
        Check("logitech", "a device that stops answering stays, not connected", silent != null && !silent.Connected && silent.Where.EndsWith("not answering") &&
              silent.Battery == 77, silent != null ? silent.Where : "gone");
        Check("logitech", "not answering is logged", Ui(delegate { return LogText(); }).Contains("Not answering|Test Mouse"), "");

        // the real devices, Logitech ones included, for the pictures
        MainForm.ScanLogitech = Logitech.Scan;
        Stopwatch sw = Stopwatch.StartNew();
        int scans = Ui(delegate { return form.LogiScans; });
        Ui(delegate
        {
            typeof(MainForm).GetField("logi", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(form, new List<LogiDevice>());
            form.ScanDevicesAsync();
            form.ScanLogitechAsync();
        });
        WaitFor(delegate { return Ui(delegate { return form.LogiScans > scans; }); }, 10000);
        string found = Ui(delegate
        {
            List<string> n = new List<string>();
            foreach (Device d in form.CurrentDevices) if (d.Kind == "Wireless") n.Add(d.Name + " " + d.Battery + "%");
            return string.Join(", ", n.ToArray());
        });
        Check("logitech", "real scan finishes", Ui(delegate { return form.LogiScans > scans; }), sw.ElapsedMilliseconds + " ms; wireless: " + (found.Length > 0 ? found : "none"));
    }

    static string LogText()
    {
        StringBuilder sb = new StringBuilder();
        foreach (DataGridViewRow r in form.LogGrid.Rows) sb.Append(r.Cells[1].Value).Append('|').Append(r.Cells[2].Value).Append('\n');
        return sb.ToString();
    }

    static void TestPages()
    {
        Ui(delegate { form.Size = new Size(1180, 780); });
        string[] names = { "overview", "sensors", "devices", "apps-real", "startup-real", "log" };
        for (int i = 0; i < names.Length; i++)
        {
            int page = i;
            Ui(delegate { SelectTab(page); });
            Thread.Sleep(300);
            Ui(delegate { Picture(names[page]); });
        }
        int sensorRows = Ui(delegate { return form.SensorGrid.Rows.Count; });
        Check("pages", "sensors page lists every sensor", sensorRows > 20, sensorRows + " rows");
        // values update in place: the same rows a second later
        string before = Ui(delegate { return form.SensorGrid.Rows.Count > 2 ? form.SensorGrid.Rows[1].Cells[0].Value as string : ""; });
        Thread.Sleep(1200);
        string after = Ui(delegate { return form.SensorGrid.Rows.Count > 2 ? form.SensorGrid.Rows[1].Cells[0].Value as string : ""; });
        Check("pages", "sensor rows stay put while values change", before == after && before.Length > 0, before);
        Ui(delegate { SelectTab(0); });
    }

    static void TestSmallWindow()
    {
        Ui(delegate { form.Size = form.MinimumSize; });
        Thread.Sleep(300);
        Ui(delegate { Picture("overview-small"); });
        bool fits = Ui(delegate { return form.Dash.Width <= form.ClientSize.Width; });
        Check("layout", "overview fits the smallest window's width", fits, "");
        Ui(delegate { form.Size = new Size(1180, 780); });
    }

    static void TestUpdateIntegrity()
    {
        using (Stream key = typeof(Updater).Assembly.GetManifestResourceStream("UpdatePublicKey"))
            Check("integrity", "verification key embedded", key != null && key.Length > 0, "");
        string path = Path.Combine(outDir, "update-test.bin");
        byte[] data = Encoding.UTF8.GetBytes("sample payload");
        File.WriteAllBytes(path, data);
        using (var rsa = new System.Security.Cryptography.RSACryptoServiceProvider(2048))
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            rsa.PersistKeyInCsp = false;
            string key = rsa.ToXmlString(false);
            string hash = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
            byte[] signature = rsa.SignData(Encoding.UTF8.GetBytes("v9.9\n" + Updater.SetupAsset + "\n" + hash), "SHA256");
            Check("integrity", "signed installer accepted", Updater.VerifyUpdate(path, "v9.9", Updater.SetupAsset, signature, key) == hash, "");
            foreach (string change in new[] { "version", "filename", "contents" })
            {
                bool rejected = false;
                if (change == "contents") { data[0]++; File.WriteAllBytes(path, data); }
                try { Updater.VerifyUpdate(path, change == "version" ? "v9.8" : "v9.9",
                    change == "filename" ? Updater.PortableAsset : Updater.SetupAsset, signature, key); }
                catch (IOException) { rejected = true; }
                Check("integrity", "rejects changed " + change, rejected, "");
            }
        }
        bool missing = false;
        try { string hash; Updater.DownloadSetup(new Updater.Release(), outDir, out hash); }
        catch (IOException) { missing = true; }
        Check("integrity", "unsigned release rejected", missing, "");
    }

    static void TestUpdates()
    {
        TestUpdateIntegrity();
        using (FakeGitHub gh = new FakeGitHub())
        {
            gh.RequireToken = false;
            Updater.ApiBase = gh.Base;
            MainForm.UpdateAppDir = Path.Combine(outDir, "fake-install");
            Directory.CreateDirectory(MainForm.UpdateAppDir);
            List<string> offered = new List<string>();
            MainForm.AskUpdate = delegate(Updater.Release r) { lock (offered) offered.Add(r.Version); return "later"; };
            gh.Tag = "v9.9";
            Ui(delegate { form.CheckForUpdate(true); });
            WaitFor(delegate { lock (offered) return offered.Count > 0; }, 10000);
            Check("updates", "a newer release is offered", offered.Contains("9.9"), string.Join(",", offered.ToArray()));
            gh.Tag = "v" + App.Version;
            lock (told) told.Clear();
            Ui(delegate { form.CheckForUpdate(true); });
            WaitFor(delegate { lock (told) return told.Count > 0; }, 10000);
            string said;
            lock (told) said = told.Count > 0 ? told[0] : "";
            Check("updates", "the same version says it is the latest", said.StartsWith("You have the latest version"), said);
        }
    }

    static void TestStartupTask()
    {
        // the task's XML: valid, elevated, at sign-in, the exe path escaped
        string xml = Startup.TaskXml(@"C:\A & B\BBSystemTracker.exe", @"PC\some user");
        System.Xml.XmlDocument doc = new System.Xml.XmlDocument();
        bool parses = true;
        try { doc.LoadXml(xml.Substring(xml.IndexOf("<Task", StringComparison.Ordinal))); } catch (System.Xml.XmlException) { parses = false; }
        Check("startup", "task XML is valid", parses, "");
        Check("startup", "task runs elevated at sign-in, minimized",
              parses && doc.InnerXml.Contains("<RunLevel>HighestAvailable</RunLevel>") && doc.InnerXml.Contains("<LogonTrigger>") &&
              doc.InnerXml.Contains("<Arguments>/minimized</Arguments>"), "");
        Check("startup", "task command keeps the path", parses && doc.GetElementsByTagName("Command")[0].InnerText == "\"C:\\A & B\\BBSystemTracker.exe\"",
              parses ? doc.GetElementsByTagName("Command")[0].InnerText : "");
        // a task that doesn't exist reads as off (a read-only query, under a test name)
        string realName = Startup.TaskName;
        Startup.TaskName = "BBSystemTrackerTest-" + Guid.NewGuid().ToString("N");
        Stopwatch sw = Stopwatch.StartNew();
        bool on = Startup.IsOn();
        Check("startup", "a missing task reads as off", !on && Startup.TaskExe() == null, sw.ElapsedMilliseconds + " ms for the query");
        Startup.TaskName = realName;

        // the menu item, with a pretend task
        WaitFor(delegate { return Ui(delegate { return form.StartupItem.Enabled; }); }, 5000);
        Check("startup", "menu item ready and off", Ui(delegate { return form.StartupItem.Enabled && !form.StartupItem.Checked; }), "");
        if (!Native.IsAdmin())
        {
            lock (told) told.Clear();
            Ui(delegate { form.ToggleStartup(); });
            string said;
            lock (told) said = told.Count > 0 ? told[0] : "";
            Check("startup", "without admin rights it says so", said.Contains("administrator") && !fakeStartup, said);
        }
        // as administrator (pretend): on, then a failure to turn it off
        typeof(MainForm).GetField("admin", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(form, true);
        Ui(delegate { form.ToggleStartup(); });
        WaitFor(delegate { return Ui(delegate { return form.StartupItem.Checked; }); }, 3000);
        Check("startup", "turning it on checks the item and notes it", Ui(delegate { return form.StartupItem.Checked; }) && fakeStartup &&
              Ui(delegate { return Settings.Get("startup"); }) == "on", "");
        startupFails = true;
        lock (told) told.Clear();
        Ui(delegate { form.ToggleStartup(); });
        WaitFor(delegate { lock (told) return told.Count > 0; }, 3000);
        string msg;
        lock (told) msg = told.Count > 0 ? told[0] : "";
        Check("startup", "a failure says why and leaves it on", msg.StartsWith("Could not turn off") && msg.Contains("Access is denied") &&
              Ui(delegate { return form.StartupItem.Checked && form.StartupItem.Enabled; }), msg);
        startupFails = false;
    }

    // An EVENT_RECORD laid out like ETW's (x64): event id at 40, payload length at 86, payload pointer at 96.
    static void FeedRecord(NetTrace t, int id, int pid, int size, byte[] daddr, byte[] saddr)
    {
        byte[] payload = new byte[8 + daddr.Length + saddr.Length + 8];
        BitConverter.GetBytes(pid).CopyTo(payload, 0);
        BitConverter.GetBytes(size).CopyTo(payload, 4);
        daddr.CopyTo(payload, 8);
        saddr.CopyTo(payload, 8 + daddr.Length);
        IntPtr rec = Marshal.AllocHGlobal(112), data = Marshal.AllocHGlobal(payload.Length);
        try
        {
            for (int i = 0; i < 112; i++) Marshal.WriteByte(rec, i, 0);
            Marshal.Copy(payload, 0, data, payload.Length);
            Marshal.WriteInt16(rec, 40, (short)id);
            Marshal.WriteInt16(rec, 86, (short)payload.Length);
            Marshal.WriteIntPtr(rec, 96, data);
            t.OnRecord(rec);
        }
        finally { Marshal.FreeHGlobal(rec); Marshal.FreeHGlobal(data); }
    }

    static AppUsage UsageOf(ProcessSnapshot s, string name) { return s.Apps.Find(delegate(AppUsage a) { return a.Name == name; }); }

    static void TestDedicatedBytes()
    {
        const long mb = 1L << 20;
        Check("apps", "inflated dedicated counter uses local GPU memory",
              ProcessMonitor.DedicatedBytes(92891 * mb, 54 * mb, 116 * mb) == 54 * mb, "");
        Check("apps", "shared RAM does not inflate dedicated usage",
              ProcessMonitor.DedicatedBytes(0, 700 * mb, 800 * mb) == 0, "");
        Check("apps", "missing counters fall back to available readings",
              ProcessMonitor.DedicatedBytes(900 * mb, null, 300 * mb) == 300 * mb &&
              ProcessMonitor.DedicatedBytes(500 * mb, null, null) == 500 * mb &&
              ProcessMonitor.DedicatedBytes(500 * mb, 0, null) == 0, "");
    }

    static void TestApps()
    {
        TestDedicatedBytes();
        // every process with its memory, quickly
        Stopwatch sw = Stopwatch.StartNew();
        List<ProcInfo> procs = ProcessList.Read();
        long readMs = sw.ElapsedMilliseconds;
        int me = Process.GetCurrentProcess().Id;
        ProcInfo self = procs.Find(delegate(ProcInfo p) { return p.Pid == me; });
        Check("apps", "lists every process with its memory", procs.Count > 30 && self != null && self.Name == "TrackerTests.exe" && self.PrivateBytes > 1 << 20,
              procs.Count + " processes, read in " + readMs + " ms; this one " + (self != null ? Fmt.Bytes(self.PrivateBytes) : "missing"));
        Check("apps", "reading them is quick", readMs < 100, readMs + " ms");

        // network events: what counts, what doesn't
        NetTrace t = new NetTrace();
        byte[] google = { 8, 8, 8, 8 }, lan = { 192, 168, 1, 20 }, loop = { 127, 0, 0, 1 };
        byte[] v6 = new byte[16], v6loop = new byte[16];
        v6[0] = 0x2A; v6[15] = 7; v6loop[15] = 1;
        FeedRecord(t, 11, 1234, 5000, lan, google);    // TCP IPv4 received
        FeedRecord(t, 10, 1234, 700, google, lan);     // TCP IPv4 sent
        FeedRecord(t, 43, 1234, 300, lan, google);     // UDP IPv4 received
        FeedRecord(t, 26, 99, 2000, v6, v6);           // TCP IPv6 sent
        FeedRecord(t, 11, 1234, 9999, loop, loop);     // to the computer itself: left out
        FeedRecord(t, 27, 99, 8888, v6loop, v6loop);   // ::1: left out
        FeedRecord(t, 12, 1234, 4444, lan, google);    // another event: left out
        Dictionary<int, long[]> got = t.Take();
        Check("apps", "network events counted per process", got.ContainsKey(1234) && got[1234][0] == 5300 && got[1234][1] == 700 &&
              got.ContainsKey(99) && got[99][1] == 2000 && got[99][0] == 0,
              got.ContainsKey(1234) ? got[1234][0] + " in, " + got[1234][1] + " out" : "none");
        Check("apps", "taking the counts starts them again", t.Take().Count == 0, "");
        if (!Native.IsAdmin())
        {
            string realName = NetTrace.SessionName;
            NetTrace.SessionName = "BBSystemTracker Test " + Guid.NewGuid().ToString("N");
            NetTrace n = new NetTrace();
            n.Start();
            Check("apps", "without admin rights network per app says so", !n.Running && n.Error == "needs administrator", n.Error);
            n.Dispose();
            NetTrace.SessionName = realName;
        }

        // grouping by app, rates, totals, a process that ended
        ProcessMonitor m = new ProcessMonitor();
        List<ProcInfo> list = new List<ProcInfo>
        {
            new ProcInfo { Pid = 10, Name = "chrome.exe", PrivateBytes = 300L << 20 },
            new ProcInfo { Pid = 11, Name = "chrome.exe", PrivateBytes = 200L << 20 },
            new ProcInfo { Pid = 20, Name = "steam.exe", PrivateBytes = 100L << 20 },
        };
        Dictionary<int, long[]> traffic = new Dictionary<int, long[]> { { 10, new long[] { 1000, 100 } }, { 11, new long[] { 3000, 0 } } };
        m.Build(list, traffic, 2.0);
        list.RemoveAt(2);
        ProcessSnapshot s = m.Build(list, new Dictionary<int, long[]> { { 10, new long[] { 2000, 0 } }, { 20, new long[] { 500, 50 } } }, 1.0);
        AppUsage chrome = UsageOf(s, "chrome.exe"), steam = UsageOf(s, "steam.exe");
        Check("apps", "processes grouped by app", chrome != null && chrome.Count == 2 && chrome.MemBytes == 500L << 20, chrome != null ? chrome.Count + " processes" : "none");
        Check("apps", "rate per second and total since start", chrome != null && chrome.DownBps == 2000 && chrome.TotalDown == 6000 && chrome.TotalUp == 100,
              chrome != null ? chrome.DownBps + " B/s, " + chrome.TotalDown + " total" : "");
        Check("apps", "traffic of an app that just ended keeps its name", steam != null && steam.Count == 0 && steam.UpBps == 50, "");

        // the alert rule
        BandwidthAlerts rule = new BandwidthAlerts { DownMBps = 10, UpMBps = 0, Seconds = 3 };
        DateTime now = new DateTime(2026, 12, 12, 12, 0, 0);
        Func<float, int> second = delegate(float mbps)
        {
            ProcessSnapshot snap = new ProcessSnapshot();
            snap.Apps.Add(new AppUsage { Name = "big.exe", DownBps = mbps * 1024 * 1024, UpBps = 50 * 1024 * 1024 });
            now = now.AddSeconds(1);
            return rule.Check(snap, now).Count;
        };
        int a1 = second(12) + second(12);
        int a2 = second(12);
        int a3 = second(12) + second(12);
        Check("alerts", "an alert only after the set seconds over the limit (upload, off, never)", a1 == 0 && a2 == 1, a1 + " then " + a2);
        Check("alerts", "no second alert while it stays over", a3 == 0, "");
        int a4 = second(5) + second(12) + second(12) + second(12);
        Check("alerts", "under the limit again: not before five minutes", a4 == 0, "");
        now = now.AddMinutes(5);
        int a5 = second(5) + second(12) + second(12) + second(12);
        Check("alerts", "after five minutes it can alert again", a5 == 1, a5 + " alerts");
        BandwidthAlert text = new BandwidthAlert { App = "big.exe", Bps = 12.5f * 1024 * 1024, LimitBps = 10 * 1024 * 1024, Seconds = 3 };
        Check("alerts", "the alert says what and why", text.Text.StartsWith("big.exe is downloading 12.5 MB/s.") && text.Text.Contains("over 10.0 MB/s for 3 s"), text.Text.Replace("\n", " "));

        // saved and read back, on a computer that writes 1,5 for 1.5
        CultureInfo was = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new CultureInfo("tr-TR");
        try
        {
            new BandwidthAlerts { DownMBps = 1.5f, UpMBps = 0, Seconds = 7 }.Save();
            BandwidthAlerts back = new BandwidthAlerts();
            back.Load();
            Check("alerts", "settings saved and read back (Turkish number format)", back.DownMBps == 1.5f && back.UpMBps == 0 && back.Seconds == 7,
                  back.DownMBps + " / " + back.UpMBps + " / " + back.Seconds);
        }
        finally { Thread.CurrentThread.CurrentCulture = was; }

        // the window: alerts shown, the Apps page and overview cards
        List<BandwidthAlert> shown = new List<BandwidthAlert>();
        MainForm.ShowAlert = delegate(BandwidthAlert b) { lock (shown) shown.Add(b); };
        MainForm.ShowAlertsDialog = delegate(AlertsDialog d, IWin32Window owner)
        {
            d.DownOn.Checked = true; d.Down.Value = 2; d.UpOn.Checked = false; d.Seconds.Value = 1;
            d.StartPosition = FormStartPosition.Manual;
            d.Location = form.Location;
            d.Opacity = 0;
            d.Show(owner);
            d.Refresh();
            using (Bitmap b = new Bitmap(d.Width, d.Height)) { d.DrawToBitmap(b, new Rectangle(Point.Empty, d.Size)); b.Save(Path.Combine(outDir, "alerts-dialog.png")); }
            d.Hide();
            return DialogResult.OK;
        };
        Ui(delegate { form.Alerts.PerApp.Clear(); form.Alerts.Save(); form.EditAlerts(); });
        Check("alerts", "the dialog sets the rule", Ui(delegate { return form.Alerts.DownMBps == 2 && form.Alerts.UpMBps == 0 && form.Alerts.Seconds == 1; }) &&
              Settings.Get("alert.down") == "2", "");
        ProcessSnapshot fake = new ProcessSnapshot { NetworkAvailable = true };
        fake.Apps.Add(new AppUsage { Name = "steam.exe", Count = 3, DownBps = 24.6f * 1024 * 1024, UpBps = 40 * 1024, MemBytes = 412L << 20, VramBytes = 180L << 20, TotalDown = 9L << 30, TotalUp = 120L << 20 });
        fake.Apps.Add(new AppUsage { Name = "chrome.exe", Count = 31, DownBps = 310 * 1024, UpBps = 22 * 1024, MemBytes = 3100L << 20, VramBytes = 620L << 20, TotalDown = 1400L << 20, TotalUp = 90L << 20 });
        fake.Apps.Add(new AppUsage { Name = "Discord.exe", Count = 6, DownBps = 18 * 1024, UpBps = 9 * 1024, MemBytes = 640L << 20, VramBytes = 240L << 20, TotalDown = 80L << 20, TotalUp = 30L << 20 });
        fake.Apps.Add(new AppUsage { Name = "explorer.exe", Count = 1, MemBytes = 150L << 20, VramBytes = 90L << 20 });
        fake.Apps.Add(new AppUsage { Name = "dwm.exe", Count = 1, MemBytes = 120L << 20, VramBytes = 300L << 20, UpBps = 1 });
        string[] overview = null;
        bool placed = false;
        Ui(delegate
        {
            form.Size = new Size(1180, 780);
            form.NetRank.Clear(); form.MemRank.Clear(); form.VramRank.Clear();   // only the made-up figures
            form.OnApps(fake);
            SelectTab(3);
            Picture("apps");
            SelectTab(0);
            form.overviewPageForTests.AutoScrollPosition = new Point(0, 0);
            Picture("overview-apps");
            using (Bitmap full = new Bitmap(form.Dash.Width, form.Dash.Height)) { form.Dash.DrawToBitmap(full, new Rectangle(Point.Empty, form.Dash.Size)); full.Save(Path.Combine(outDir, "overview-full.png")); }
            overview = new string[3];
            string[] keys = { "netapps", "memapps", "vramapps" };
            for (int k = 0; k < 3; k++)
            {
                Card c = new List<Card>(form.Dash.Cards).Find(delegate(Card x) { return x.Key == keys[k]; });
                overview[k] = c == null ? "missing" : string.Join(", ", c.Meters.ConvertAll(delegate(Meter mt) { return mt.Label + " " + mt.Text; }).ToArray());
            }
            // each one right below its counterpart, in the same column
            placed = true;
            foreach (string[] pair in new[] { new[] { "net", "netapps" }, new[] { "ram", "memapps" }, new[] { "gpu0", "vramapps" } })
            {
                Card a = new List<Card>(form.Dash.Cards).Find(delegate(Card x) { return x.Key == pair[0]; });
                Card b = new List<Card>(form.Dash.Cards).Find(delegate(Card x) { return x.Key == pair[1]; });
                if (a == null || b == null) { placed = false; continue; }
                Rectangle ra = form.Dash.BoxOf(a), rb = form.Dash.BoxOf(b);
                if (rb.X != ra.X || rb.Y <= ra.Bottom || rb.Y - ra.Bottom > Theme.Px(20)) placed = false;
            }
        });
        Check("apps", "overview: each by-app card right below its counterpart", placed, "");
        Check("apps", "overview: top 3 network", overview[0].StartsWith("steam.exe") && overview[0].Split(',').Length >= 3 && !overview[0].Contains("dwm"), overview[0]);
        Check("apps", "overview: top 3 memory", overview[1].StartsWith("chrome.exe  ×31 3.0 GB") && overview[1].Split(',').Length == 3 && !overview[1].Contains("explorer"), overview[1]);
        Check("apps", "overview: top 3 video memory", overview[2].StartsWith("chrome.exe  ×31 620 MB, dwm.exe 300 MB, Discord.exe") && overview[2].Split(',').Length == 3, overview[2]);
        Check("alerts", "an app over the limit shows the alert, and the log says so", shown.Count == 1 && shown[0].App == "steam.exe" &&
              Ui(delegate { return LogText(); }).Contains("Bandwidth alert|steam.exe"), shown.Count + " shown");
        string firstRow = "", memFirstRow = "", vramCell = "";
        int rowCount = 0;
        Ui(delegate
        {
            // Keep synthetic Apps assertions in one UI turn so a live ProcessMonitor tick cannot overwrite AppGrid mid-check.
            form.OnApps(fake);
            SelectTab(3);
            rowCount = form.AppGrid.Rows.Count;
            firstRow = rowCount > 0 ? form.AppGrid.Rows[0].Cells[0].Value as string : "";
            typeof(MainForm).GetMethod("SortApps", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(form, new object[] { 7 });
            memFirstRow = form.AppGrid.Rows.Count > 0 ? form.AppGrid.Rows[0].Cells[0].Value as string : "";
            foreach (DataGridViewRow r in form.AppGrid.Rows) if ((string)r.Cells[0].Value == "dwm.exe") { vramCell = r.Cells[8].Value as string; break; }
            SelectTab(0);
        });
        Check("apps", "Apps page: the busiest app first", firstRow == "steam.exe" && rowCount == 5, firstRow);
        Check("apps", "sorting by memory puts the largest first", memFirstRow == "chrome.exe", memFirstRow);
        Check("apps", "Apps page shows video memory", vramCell == "300 MB", vramCell);

        // ranking by the last three minutes, recent seconds weighing most
        RecentRank rank = new RecentRank();
        DateTime t0 = new DateTime(2026, 12, 12, 12, 0, 0);
        for (int sec = 0; sec < 180; sec++)
        {
            DateTime at = t0.AddSeconds(sec);
            rank.Add("steady.exe", 100, at);                           // 100 every second
            if (sec >= 170) rank.Add("spike.exe", 300, at);            // a short burst just now
            if (sec < 60) rank.Add("earlier.exe", 400, at);            // 4x as busy, then quiet for two minutes
        }
        DateTime end = t0.AddSeconds(179);
        rank.Prune(end);
        List<string> order = rank.Top(3, end);
        Check("apps", "a steady app outranks a short burst; one quiet for minutes slides down",
              string.Join(",", order.ToArray()) == "steady.exe,spike.exe,earlier.exe", string.Join(",", order.ToArray()));
        rank.Prune(end.AddSeconds(125));
        Check("apps", "after three minutes of nothing an app is gone", !rank.Top(3, end.AddSeconds(125)).Contains("earlier.exe") &&
              rank.Top(3, end.AddSeconds(125)).Contains("spike.exe"), string.Join(",", rank.Top(3, end.AddSeconds(125)).ToArray()));

        // video memory per process: counter instance names, grouped by app
        Check("apps", "video memory counter names give the process", ProcessMonitor.PidOf("pid_1964_luid_0x00000000_0x000129FA_phys_0") == 1964 &&
              ProcessMonitor.PidOf("_Total") == 0, "");
        ProcessSnapshot vs = new ProcessMonitor().Build(new List<ProcInfo>
        {
            new ProcInfo { Pid = 1, Name = "game.exe", PrivateBytes = 1 }, new ProcInfo { Pid = 2, Name = "game.exe", PrivateBytes = 1 }
        }, new Dictionary<int, long[]>(), 1, new Dictionary<int, long> { { 1, 500L << 20 }, { 2, 100L << 20 }, { 9, 1L << 30 } });
        Check("apps", "video memory added up per app", UsageOf(vs, "game.exe").VramBytes == 600L << 20, Fmt.Bytes(UsageOf(vs, "game.exe").VramBytes));

        // the real monitor reports within a second or so
        ProcessSnapshot real = null;
        WaitFor(delegate { real = Ui(delegate { return form.LastApps; }); return real != null && real != fake; }, 3000);
        Check("apps", "the real list arrives every second", real != null && real != fake && real.Apps.Count > 10,
              real != null ? real.Apps.Count + " apps; network: " + (real.NetworkAvailable ? "on" : real.NetworkError) : "nothing");
        // the real video memory figures (the first read takes Windows a few seconds)
        Stopwatch vw = Stopwatch.StartNew();
        AppUsage vtop = null;
        WaitFor(delegate
        {
            ProcessSnapshot r = Ui(delegate { return form.LastApps; });
            vtop = null;
            if (r != null) foreach (AppUsage a in r.Apps) if (a.VramBytes > 0 && (vtop == null || a.VramBytes > vtop.VramBytes)) vtop = a;
            return vtop != null;
        }, 15000);
        Check("apps", "real video memory per app arrives", vtop != null, vw.ElapsedMilliseconds + " ms; most: " + (vtop != null ? vtop.Name + " " + Fmt.Bytes(vtop.VramBytes) : "none"));
        Ui(delegate { form.Alerts.DownMBps = 0; });
        TestAppRules();
    }

    static void TestAppRules()
    {
        // the engine: never, own limit, the rest on the rule for every app
        BandwidthAlerts rule = new BandwidthAlerts { DownMBps = 10, Seconds = 1 };
        rule.PerApp["steam.exe"] = new AppRule { Never = true };
        rule.PerApp["obs64.exe"] = new AppRule { UpMBps = 2 };
        ProcessSnapshot snap = new ProcessSnapshot();
        snap.Apps.Add(new AppUsage { Name = "steam.exe", DownBps = 80f * 1024 * 1024 });
        snap.Apps.Add(new AppUsage { Name = "obs64.exe", DownBps = 30f * 1024 * 1024, UpBps = 3f * 1024 * 1024 });
        snap.Apps.Add(new AppUsage { Name = "chrome.exe", DownBps = 12f * 1024 * 1024 });
        List<BandwidthAlert> got = rule.Check(snap, DateTime.Now);
        List<string> who = got.ConvertAll(delegate(BandwidthAlert b) { return b.App + (b.Upload ? " up" : " down"); });
        Check("alerts", "own rules: never, own limit, the rest on the rule for every app",
              who.Count == 2 && who.Contains("obs64.exe up") && who.Contains("chrome.exe down"), string.Join(", ", who.ToArray()));
        BandwidthAlerts onlyOwn = new BandwidthAlerts();
        onlyOwn.PerApp["obs64.exe"] = new AppRule { UpMBps = 2 };
        Check("alerts", "an own limit alone turns alerts on", onlyOwn.On && !new BandwidthAlerts { PerApp = { } }.On, "");

        // saved and read back
        rule.PerApp["My App=v2.exe"] = new AppRule { DownMBps = 1.5f, UpMBps = 0.5f };
        rule.Save();
        BandwidthAlerts back = new BandwidthAlerts();
        back.Load();
        AppRule mine;
        Check("alerts", "own rules saved and read back", back.PerApp.Count == 3 && back.PerApp["steam.exe"].Never && back.PerApp["obs64.exe"].UpMBps == 2 &&
              back.PerApp.TryGetValue("My App=v2.exe", out mine) && mine.DownMBps == 1.5f && mine.UpMBps == 0.5f, Settings.Get("alert.apps"));

        // the window: menu, own limit dialog, the list in the every-app dialog
        Ui(delegate { form.Alerts.Load(); });
        Ui(delegate { form.PrepareAppMenu("steam.exe"); });
        Check("alerts", "the menu shows the app's rule", Ui(delegate { return form.AppNeverItem.Checked && !form.AppOwnItem.Checked && !form.AppGeneralItem.Checked; }), "");
        Ui(delegate { form.PrepareAppMenu("obs64.exe"); });
        string ownText = Ui(delegate { return form.AppOwnItem.Text; });
        Check("alerts", "the menu names an own limit", ownText == "Own alert limit: upload over 2 MB/s...", ownText);
        MainForm.ShowAlertsDialog = delegate(AlertsDialog d, IWin32Window owner)
        {
            HiddenPicture(d, "alerts-app-dialog", owner);
            d.DownOn.Checked = true; d.Down.Value = 50; d.UpOn.Checked = false;
            return DialogResult.OK;
        };
        Ui(delegate { form.EditAppAlert("steam.exe"); });
        Check("alerts", "own limit dialog sets the app's limit", Ui(delegate { return !form.Alerts.PerApp["steam.exe"].Never && form.Alerts.PerApp["steam.exe"].DownMBps == 50; }), "");
        MainForm.ShowAlertsDialog = delegate(AlertsDialog d, IWin32Window owner)
        {
            d.DownOn.Checked = false; d.UpOn.Checked = false;
            return DialogResult.OK;
        };
        Ui(delegate { form.EditAppAlert("obs64.exe"); });
        Check("alerts", "unticking both means never for that app", Ui(delegate { return form.Alerts.PerApp["obs64.exe"].Never; }), "");
        MainForm.ShowAlertsDialog = delegate(AlertsDialog d, IWin32Window owner)
        {
            HiddenPicture(d, "alerts-dialog-own", owner);
            d.OwnRules.SelectedIndex = 0;   // "My App=v2.exe", sorted first
            d.RemoveSelected();
            return DialogResult.OK;
        };
        Ui(delegate { form.EditAlerts(); });
        Check("alerts", "Remove in the dialog drops an app's own rule", Ui(delegate { return form.Alerts.PerApp.Count == 2 && !form.Alerts.PerApp.ContainsKey("My App=v2.exe"); }), "");
        // the overview's top 3: a click on an app's row opens its menu, and the row shows its rule
        ProcessSnapshot busy = new ProcessSnapshot { NetworkAvailable = true };
        busy.Apps.Add(new AppUsage { Name = "steam.exe", Count = 3, DownBps = 24.6f * 1024 * 1024 });
        string atRow = Ui(delegate
        {
            form.OnApps(busy);   // the real list (no network without admin) would leave the card empty
            Card c = new List<Card>(form.Dash.Cards).Find(delegate(Card x) { return x.Key == "netapps"; });
            Meter steam = c == null ? null : c.Meters.Find(delegate(Meter mt) { return mt.Tag == "steam.exe"; });
            if (steam == null) return "no steam row";
            Rectangle r = form.Dash.BoxOf(c, steam);
            Meter hit = form.Dash.MeterAt(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
            return (hit == null ? "nothing" : hit.Tag) + " | " + steam.Label;
        });
        Check("alerts", "overview: clicking an app's row finds that app, and the row shows its own limit", atRow == "steam.exe | steam.exe  · alert ↓ 50 MB/s", atRow);
        Ui(delegate { form.PrepareAppMenu("chrome.exe"); });
        Check("alerts", "the menu names the app", Ui(delegate { return form.AppTitleItem.Text; }) == "chrome.exe · bandwidth alert", "");
        Ui(delegate { form.SetAppRule("steam.exe", null); });
        Check("alerts", "back to the rule for every app", Ui(delegate { return !form.Alerts.PerApp.ContainsKey("steam.exe"); }) &&
              Ui(delegate { return LogText(); }).Contains("Bandwidth alert for steam.exe"), "");
        Ui(delegate { form.Alerts.PerApp.Clear(); form.Alerts.Save(); });
    }

    [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(IntPtr process, long[] counters);

    static long[] Ticks_(params int[] onAt) { long[] a = new long[600]; foreach (int i in onAt) a[i] = 2L << 20; return a; }

    // Disks and network ten times a second: the burst/batch analysis on made-up minutes, per-app
    // CPU and I/O, the real sampler, and real bursts written to this disk.
    static void TestActivity()
    {
        const double tick = 0.1;
        long f = Pattern.DefaultFloor;
        // short bursts: 0.2 s every 3 s
        List<int> on = new List<int>();
        for (int s = 0; s < 600; s += 30) { on.Add(s); on.Add(s + 1); }
        Pattern bursts = Pattern.Of(Ticks_(on.ToArray()), null, tick, f);
        Check("activity", "short bursts found, with count, length and a regular interval", bursts.Kind == "bursts" && bursts.Runs == 20 &&
              Math.Abs(bursts.MedianRunS - 0.2) < 0.01 && bursts.Regular && Math.Abs(bursts.MedianGapS + bursts.MedianRunS - 3.0) < 0.01, bursts.Describe());
        // big batches: 8 s on, 12 s off
        on.Clear();
        for (int s = 0; s < 600; s += 200) for (int k = 0; k < 80; k++) on.Add(s + k);
        Pattern batches = Pattern.Of(Ticks_(on.ToArray()), null, tick, f);
        Check("activity", "big batches found", batches.Kind == "batches" && batches.Runs == 3 && Math.Abs(batches.MedianRunS - 8) < 0.01 && batches.MedianRunBytes == 160L << 20, batches.Describe());
        // steady: on all the time, with a dip every second that is bridged
        on.Clear();
        for (int i = 0; i < 600; i++) if (i % 10 != 5) on.Add(i);
        Pattern steady = Pattern.Of(Ticks_(on.ToArray()), null, tick, f);
        Check("activity", "a steady stream with single-tick dips stays one stream", steady.Kind == "steady" && steady.Runs == 1, steady.Describe());
        // sustained file copy with a single huge spike (e.g. cache burst or stall) stays steady, not "short bursts"
        long[] copyWithSpike = new long[600];
        for (int i = 0; i < 600; i++) copyWithSpike[i] = 5L << 20;
        copyWithSpike[120] = 400L << 20;
        Pattern steadySpike = Pattern.Of(copyWithSpike, null, tick, f);
        Check("activity", "sustained copy with a huge spike stays steady", steadySpike.Kind == "steady" && steadySpike.Runs == 1, steadySpike.Describe());
        // sustained NVMe writes with periodic larger cache flushes stay steady
        long[] nvmeFlush = new long[600];
        for (int i = 0; i < 600; i++) nvmeFlush[i] = (i % 12 == 0) ? (12L << 20) : (1600L << 10);
        Pattern steadyFlush = Pattern.Of(nvmeFlush, null, tick, f);
        Check("activity", "sustained writes with periodic cache flushes stay steady", steadyFlush.Kind == "steady" && steadyFlush.Runs == 1, steadyFlush.Describe());
        // genuine bursts over low background chatter still classify as short bursts
        long[] burstsOverChatter = new long[600];
        for (int i = 0; i < 600; i++) burstsOverChatter[i] = 15L << 10;
        for (int b = 100; b <= 500; b += 200) { burstsOverChatter[b] = 20L << 20; burstsOverChatter[b + 1] = 20L << 20; }
        Pattern chatterBursts = Pattern.Of(burstsOverChatter, null, tick, f);
        Check("activity", "real bursts over low chatter still show as short bursts", chatterBursts.Kind == "bursts" && chatterBursts.Runs == 3, chatterBursts.Describe());
        // Ticks.AddSpan spreads a multi-tick stall evenly without creating a fake spike
        Ticks spanTicks = new Ticks();
        spanTicks.AddSpan(400L << 20, 400, 80);
        long[] spanArr = spanTicks.Bytes();
        long spanSum = 0, spanMax = 0;
        for (int i = 0; i < spanArr.Length; i++) { spanSum += spanArr[i]; if (spanArr[i] > spanMax) spanMax = spanArr[i]; }
        Check("activity", "Ticks.AddSpan spreads a stall across ticks without a fake spike", spanSum == (400L << 20) && spanMax == (5L << 20), "sum=" + spanSum + " max=" + spanMax);
        Pattern idle = Pattern.Of(new long[600], null, tick, f);
        long[] crumbs = new long[600];
        for (int i = 0; i < 600; i += 10) crumbs[i] = 512;   // 5 KB/s of chatter
        Check("activity", "nothing, or chatter under the floor, is idle", idle.Kind == "idle" && Pattern.Of(crumbs, null, tick, f).Kind == "idle", Pattern.Of(crumbs, null, tick, f).Describe());
        long[] big = Ticks_(10, 11, 12), ops = new long[600];
        ops[10] = ops[11] = ops[12] = 2;
        Check("activity", "bytes per operation", Math.Abs(Pattern.Of(big, ops, tick, f).BytesPerOp - (1L << 20)) < 1, "");

        // per-app CPU and I/O: the change between two readings
        ProcessMonitor pm = new ProcessMonitor();
        pm.Build(new List<ProcInfo> { new ProcInfo { Pid = 7, Name = "busy.exe", CpuTime = 0, IoRead = 0, IoWrite = 0 } }, new Dictionary<int, long[]>(), 1);
        ProcessSnapshot two = pm.Build(new List<ProcInfo> { new ProcInfo { Pid = 7, Name = "busy.exe", CpuTime = 10000000L * Environment.ProcessorCount / 4, IoRead = 3L << 20, IoWrite = 1L << 20 } },
                                       new Dictionary<int, long[]>(), 1);
        AppUsage busy = UsageOf(two, "busy.exe");
        Check("activity", "per-app CPU share and I/O rates", Math.Abs(busy.CpuPct - 25) < 0.01 && busy.IoReadBps == 3 << 20 && busy.IoWriteBps == 1 << 20,
              busy.CpuPct + "% R " + busy.IoReadBps + " W " + busy.IoWriteBps);

        // the process list's CPU time and I/O for this process match Windows' own figures
        Process me = Process.GetCurrentProcess();
        long[] io = new long[6];
        GetProcessIoCounters(me.Handle, io);
        ProcInfo mine = ProcessList.Read().Find(delegate(ProcInfo p) { return p.Pid == me.Id; });
        me.Refresh();
        double cpuDiff = mine == null ? 999 : Math.Abs(mine.CpuTime / 1e7 - me.TotalProcessorTime.TotalSeconds);
        Check("activity", "CPU time and I/O read from the right place", mine != null && cpuDiff < 0.5 && mine.IoRead >= io[3] && mine.IoRead - io[3] < (64L << 20) && mine.IoWrite >= io[4],
              mine == null ? "missing" : "cpu off by " + cpuDiff.ToString("0.000") + " s; read " + mine.IoRead + " vs " + io[3]);

        // the real sampler
        ActivitySnapshot a = null;
        WaitFor(delegate { a = Ui(delegate { return form.LastActivity; }); return a != null; }, 3000);
        Check("activity", "disks and adapters arrive every second", a != null && a.Disks.Count > 0 && a.Adapters.Count > 0, a == null ? "nothing" :
              a.Disks.Count + " disks: " + string.Join("; ", a.Disks.ConvertAll(delegate(DiskActivity d) { return "#" + d.Number + " " + d.Letters + " " + d.Model + " " + d.Bus + (d.Ssd == true ? " SSD" : d.Ssd == false ? " HDD" : "") + " " + Fmt.Bytes(d.Size); }).ToArray()) +
              " | adapters: " + string.Join("; ", a.Adapters.ConvertAll(delegate(NetActivity n) { return n.Name + (n.Virtual ? " (virtual)" : ""); }).ToArray()));
        string sysLetter = Path.GetPathRoot(Environment.SystemDirectory).TrimEnd('\\');
        Check("activity", "the Windows drive's disk is known, with its model", a != null && a.Disks.Exists(delegate(DiskActivity d) { return d.Letters.Contains(sysLetter) && d.Model.Length > 0; }), sysLetter);

        // real bursts: 3 × 24 MB written straight to the disk (no cache), 2 s apart
        string outLetter = Path.GetPathRoot(outDir).TrimEnd('\\');
        string file = Path.Combine(outDir, "burst-test.bin");
        byte[] block = new byte[24 << 20];
        new Random(1).NextBytes(block);
        for (int k = 0; k < 3; k++)
        {
            using (FileStream fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                fs.Write(block, 0, block.Length);
            Thread.Sleep(2000);   // the gap between bursts is what's measured
        }
        Thread.Sleep(1100);
        DiskActivity mineDisk = null;
        a = Ui(delegate { return form.LastActivity; });
        if (a != null) mineDisk = a.Disks.Find(delegate(DiskActivity d) { return d.Letters.Contains(outLetter); });
        Check("activity", "real writes show as bursts on the disk they went to", mineDisk != null && mineDisk.Write.Runs >= 3 && mineDisk.Write.Kind != "idle" && mineDisk.Write.Kind != "steady",
              mineDisk == null ? "no disk for " + outLetter : mineDisk.Write.Describe() + " | read: " + mineDisk.Read.Describe());

        // the overview: everything on one screen at a normal full-screen size
        Ui(delegate { form.Size = new Size(1920, 1040); SelectTab(0); form.overviewPageForTests.AutoScrollPosition = Point.Empty; });
        Thread.Sleep(1200);
        Ui(delegate { Picture("overview-1920"); });
        int dashH = Ui(delegate { return form.Dash.Height; }), pageH = Ui(delegate { return form.overviewPageForTests.ClientSize.Height; });
        Check("activity", "the overview fits one 1920×1080 screen", dashH <= pageH, dashH + " px of " + pageH);
        Ui(delegate { form.Size = new Size(1600, 900); });
        Thread.Sleep(300);
        Ui(delegate { Picture("overview-1600"); form.Size = new Size(1180, 780); });
    }

    // Which apps were busy when a disk or adapter was, and the overview's zoom.
    static void TestWhoAndZoom()
    {
        AppTimeline tl = new AppTimeline();
        DateTime t0 = new DateTime(2026, 12, 13, 22, 0, 0);
        for (int s = 1; s <= 60; s++)
        {
            ProcessSnapshot ps = new ProcessSnapshot { Time = t0.AddSeconds(s) };
            ps.Apps.Add(new AppUsage { Name = "steady.exe", IoWriteBps = 1000 });                         // writes all the time, a little
            if (s % 10 == 0) ps.Apps.Add(new AppUsage { Name = "burst.exe", IoWriteBps = 50000000 });    // big writes every 10 s
            if (s % 10 == 5) ps.Apps.Add(new AppUsage { Name = "other.exe", IoWriteBps = 80000000 });    // big writes, but at other times
            tl.Add(ps);
        }
        // the disk's writes: active in the seconds burst.exe wrote (ticks covering s-1..s)
        bool[] active = new bool[600];
        DateTime end = t0.AddSeconds(60);
        for (int i = 0; i < 600; i++)
        {
            DateTime at = end.AddMilliseconds(-(599 - i) * 100.0);
            int sec = (int)Math.Ceiling((at - t0).TotalSeconds);
            active[i] = sec % 10 == 0 && (at - t0).TotalSeconds % 1 > 0.3;   // the middle of those seconds
        }
        List<KeyValuePair<string, double>> who = tl.Who(active, end, 100, AppTimeline.IoWrite, 3);
        string got = string.Join(", ", who.ConvertAll(delegate(KeyValuePair<string, double> kv) { return kv.Key + " " + (kv.Value * 100).ToString("0.0"); }).ToArray());
        Check("bursts by app", "the app writing in the burst seconds is named first, an app busy at other times isn't", who.Count >= 1 && who[0].Key == "burst.exe" &&
              who[0].Value > 0.99 && !who.Exists(delegate(KeyValuePair<string, double> kv) { return kv.Key == "other.exe"; }), got);
        Check("bursts by app", "no active ticks: nobody", tl.Who(new bool[600], end, 100, AppTimeline.IoWrite, 3).Count == 0 && tl.Who(null, end, 100, 0, 3).Count == 0, "");

        // zoom: fit makes the overview bigger on a big screen and keeps the four columns
        float wide = Ui(delegate { return form.Dash.FitZoom(3440, 1340); });
        float small = Ui(delegate { return form.Dash.FitZoom(1280, 640); });
        Check("zoom", "fit zooms in on a big screen, out on a small one", wide > 1.3f && small < wide, "3440×1340: " + wide.ToString("0.00") + ", 1280×640: " + small.ToString("0.00"));
        Ui(delegate { form.Size = new Size(1920, 1040); SelectTab(0); form.SetZoom(null); });
        Thread.Sleep(400);
        bool fits = Ui(delegate { return form.Dash.Height <= form.overviewPageForTests.ClientSize.Height; });
        float fitZ = Ui(delegate { return form.Dash.Zoom; });
        Ui(delegate { Picture("overview-fit-1920"); });
        Check("zoom", "at 1920×1080 the fitted overview has no scroll bar", fits, "zoom " + fitZ.ToString("0.00"));
        Ui(delegate { form.SetZoom(fitZ * 1.1f * 1.1f); });
        Check("zoom", "a set zoom is kept and saved; fit again goes back", Ui(delegate { return !form.ZoomFits && Math.Abs(form.Dash.Zoom - fitZ * 1.21f) < 0.02f; }) &&
              Settings.Get("zoom") != "fit", (Settings.Get("zoom") ?? "") + " dash " + Ui(delegate { return form.Dash.Zoom; }).ToString("0.000") + " fitZ " + fitZ.ToString("0.000") + " fits " + Ui(delegate { return form.ZoomFits; }));
        Ui(delegate { form.SetZoom(null); });
        Check("zoom", "Ctrl+0 / Fit: back to fitting", Ui(delegate { return form.ZoomFits && form.ZoomFitItem.Checked && Math.Abs(form.Dash.Zoom - fitZ) < 0.06f; }), "");

        // your screen: 3440×1440, a maximized window (the test runs at your scaling, sizes are real pixels)
        Ui(delegate { form.Size = new Size(3440, 1400); form.SetZoom(null); });
        Thread.Sleep(400);
        float wideZ = Ui(delegate { return form.Dash.Zoom; });
        int wideCols = Ui(delegate { return form.Dash.ColumnCount; });
        bool wideFits = Ui(delegate { return form.Dash.Height <= form.overviewPageForTests.ClientSize.Height; });
        Ui(delegate { Picture("overview-fit-wide"); });
        // the fit settles: it doesn't keep switching zoom (the header grows with it)
        HashSet<string> seen = new HashSet<string>();
        for (int i = 0; i < 30; i++) { seen.Add(Ui(delegate { return form.Dash.Zoom.ToString("0.00") + "/" + form.Dash.Height; })); Thread.Sleep(100); }
        Check("zoom", "the header and tabs grow with the zoom", Ui(delegate { return Math.Abs(form.HeaderHeightForTests - Theme.Scale * form.Dash.Zoom * 104) < 3; }),
              Ui(delegate { return form.HeaderHeightForTests + " px"; }));
        Check("zoom", "the fitted zoom stays put", seen.Count == 1, string.Join(", ", new List<string>(seen).ToArray()));
        Check("zoom", "on a 3440×1440 screen the text is clearly bigger than at 1920 and it all fits", wideFits && wideZ >= fitZ * 1.12f,
              "zoom " + wideZ.ToString("0.00") + " (1920: " + fitZ.ToString("0.00") + ") × scaling " + Theme.Scale.ToString("0.00") + ", " + wideCols + " columns");
        Ui(delegate { form.Size = new Size(1180, 780); });
    }

    // Other machines on the tailnet: parsing, then the real ones that SSH gets into.
    static List<string> Frame(double uptime, long user, long idle, long rxBytes, long txBytes, long sectorsRead, long sectorsWritten, long msBusy)
    {
        return new List<string>
        {
            "@@T " + uptime.ToString(CultureInfo.InvariantCulture),
            "cpu  " + user + " 0 0 " + idle + " 0 0 0 0 0 0",
            "cpu0 " + user / 2 + " 0 0 " + idle / 2 + " 0 0 0 0 0 0",
            "cpu1 " + user / 2 + " 0 0 " + idle / 2 + " 0 0 0 0 0 0",
            "MemTotal:        8000000 kB", "MemAvailable:    6000000 kB", "Cached:          1000000 kB", "SwapTotal:       1000000 kB", "SwapFree:         900000 kB",
            "@@L 0.52 0.40 0.31 2/345 9999",
            "@@N   eth0: " + rxBytes + " 100 0 0 0 0 0 0 " + txBytes + " 50 0 0 0 0 0 0",
            "@@N     lo: 999999 10 0 0 0 0 0 0 999999 10 0 0 0 0 0 0",
            "@@N docker0: 5 1 0 0 0 0 0 0 5 1 0 0 0 0 0 0",
            "@@D    8       0 sda 100 0 " + sectorsRead + " 0 200 0 " + sectorsWritten + " 0 0 " + msBusy + " 0",
            "@@D    8       1 sda1 100 0 " + sectorsRead + " 0 200 0 " + sectorsWritten + " 0 0 " + msBusy + " 0",
            "@@D    7       0 loop0 1 0 8 0 0 0 0 0 0 0 0",
            "@@Z cpu-thermal 51540",
            "@@H nvme 38850",
            "@@G NVIDIA GeForce RTX 3060, 12, 2048, 12288, 45, 30.5",
            "@@F /dev/sda1 1000000 250000 750000 25% /",
            "@@F /dev/sda2 2000000 1900000 100000 95% /mnt/data files",
            "@@C 600000 1200000",
            "@@V 0x50000 400000000",
            "@@E"
        };
    }

    static void TestMachines()
    {
        RemoteParser parser = new RemoteParser();
        RemoteSample first = parser.Add(Frame(100, 1000, 9000, 1000000, 500000, 2000, 4000, 100), DateTime.Now);
        RemoteSample s = parser.Add(Frame(102, 1400, 9600, 3000000, 1500000, 2000 + 4096, 4000 + 8192, 100 + 500), DateTime.Now);
        Check("machines", "the first reading only sets the start", first == null, "");
        bool ok = s != null;
        string got = "";
        if (s != null)
        {
            RemoteDisk d = s.Disks.Count == 1 ? s.Disks[0] : null;
            RemoteNet n = s.Nets.Count == 1 ? s.Nets[0] : null;
            got = "cpu " + s.CpuPct + " cores " + s.Cores + " disks " + s.Disks.Count + " nets " + s.Nets.Count + " temp " + s.CpuTemp + " fs " + s.Filesystems.Count + " gpu " + s.Gpus.Count;
            ok = Math.Abs(s.CpuPct - 40) < 0.01 && s.Cores == 2 && s.CorePct.Length == 2
                 && d != null && d.Name == "sda" && Math.Abs(d.ReadBps - 4096 * 512 / 2.0) < 1 && Math.Abs(d.WriteBps - 8192 * 512 / 2.0) < 1 && Math.Abs(d.BusyPct - 25) < 0.01
                 && n != null && n.Name == "eth0" && Math.Abs(n.DownBps - 1000000) < 1 && Math.Abs(n.UpBps - 500000) < 1
                 && s.CpuTemp.HasValue && Math.Abs(s.CpuTemp.Value - 51.54f) < 0.01 && s.Load == "0.52 0.40 0.31" && s.Running == 2 && s.Tasks == 345
                 && s.MemTotalKb == 8000000 && s.MemAvailKb == 6000000 && s.SwapTotalKb - s.SwapFreeKb == 100000
                 && s.Filesystems.Count == 2 && s.Filesystems[1].Mount == "/mnt/data files" && s.Gpus.Count == 1 && s.Gpus[0].MemTotalMb == 12288
                 && s.CpuMhz == 600 && s.CpuMaxMhz == 1200 && s.Throttled == 0x50000 && s.GpuCoreMhz == 400;
            got += " clock " + s.CpuMhz + "/" + s.CpuMaxMhz + " throttled " + s.Throttled + " vc " + s.GpuCoreMhz;
        }
        Check("machines", "a Linux reading becomes CPU, memory, disks (whole disks only), network (real adapters only), temps, GPU, file systems, clock, Pi power", ok, got);
        Color pc;
        Check("machines", "a Pi's power state reads plainly", MainForm.PiPower(0, out pc) == "ok" && MainForm.PiPower(0x50005, out pc) == "under-voltage" &&
              MainForm.PiPower(0x50000, out pc) == "low voltage earlier" && MainForm.PiPower(0x20000, out pc) == "throttled earlier", "");

        // remote systemd services: alive/dead, custom + system deduplication, carry-forward, and live updates when new services appear
        List<string> fSvc = Frame(104, 1500, 9700, 3100000, 1600000, 2000 + 4096, 4000 + 8192, 100 + 500);
        fSvc.Add("@@UB");
        fSvc.Add("@@U user custom calltracker.service active");
        fSvc.Add("@@U user custom calltracker-panel.service inactive");
        fSvc.Add("@@U sys custom zapret.service failed");
        fSvc.Add("@@U user unit calltracker.service active running");
        fSvc.Add("@@U sys unit nginx.service active running");
        RemoteSample sSvc = parser.Add(fSvc, DateTime.Now);
        bool svcOk = sSvc != null && sSvc.Services.Count == 4
            && sSvc.Services[0].Name == "calltracker-panel" && !sSvc.Services[0].Alive && sSvc.Services[0].StatusText == "dead" && sSvc.Services[0].Custom
            && sSvc.Services[1].Name == "zapret" && sSvc.Services[1].Failed && sSvc.Services[1].StatusText == "dead (failed)"
            && sSvc.Services[2].Name == "calltracker" && sSvc.Services[2].Alive && sSvc.Services[2].StatusText == "alive" && sSvc.Services[2].Custom && sSvc.Services[2].SubState == "running"
            && sSvc.Services[3].Name == "nginx" && sSvc.Services[3].Alive && !sSvc.Services[3].Custom;
        Check("machines", "remote services parsed as alive/dead, deduplicated, dead first", svcOk, sSvc == null ? "null" : sSvc.Services.Count + " services");
        // frame without @@UB carries forward the last service list
        RemoteSample sCarry = parser.Add(Frame(105, 1600, 9800, 3200000, 1700000, 2000 + 4096, 4000 + 8192, 100 + 500), DateTime.Now);
        Check("machines", "remote services carry forward between 5 s refreshes", sCarry != null && sCarry.Services.Count == 4, "");
        // next @@UB frame picks up a brand-new service automatically
        List<string> fNew = Frame(106, 1700, 9900, 3300000, 1800000, 2000 + 4096, 4000 + 8192, 100 + 500);
        fNew.Add("@@UB");
        fNew.Add("@@U user custom calltracker.service active");
        fNew.Add("@@U user custom brandnewbot.service active");
        RemoteSample sNew = parser.Add(fNew, DateTime.Now);
        Check("machines", "a newly added remote service shows up automatically on the next refresh",
              sNew != null && sNew.Services.Count == 2 && sNew.Services.Exists(delegate(RemoteService x) { return x.Name == "brandnewbot" && x.Alive; }),
              sNew == null ? "null" : sNew.Services.Count + " services");

        string json = "{\"Self\":{\"HostName\":\"me\"},\"Peer\":{\"k1\":{\"HostName\":\"Box One\",\"DNSName\":\"box-one.tail1234.ts.net.\",\"OS\":\"linux\",\"Online\":true,\"TailscaleIPs\":[\"100.1.2.3\",\"fd7a::1\"],\"CurAddr\":\"192.168.1.9:41641\"}," +
                      "\"k3\":{\"HostName\":\"komodo\",\"DNSName\":\"komodo.tail1234.ts.net.\",\"OS\":\"linux\",\"Online\":true,\"TailscaleIPs\":[\"100.1.2.5\"],\"Tags\":[\"tag:admin\"],\"CurAddr\":\"192.168.1.9:54184\"}," +
                      "\"k2\":{\"HostName\":\"Phone\",\"DNSName\":\"phone.tail1234.ts.net.\",\"OS\":\"android\",\"Online\":false,\"TailscaleIPs\":[\"100.1.2.4\"],\"LastSeen\":\"2026-12-13T10:00:00Z\"}}}";
        List<Peer> peers = Tailnet.Parse(json);
        Check("machines", "the tailnet's machines are read from tailscale status", peers.Count == 3 && peers[0].Name == "box-one" && peers[0].Ip == "100.1.2.3" && peers[0].Online && peers[0].Os == "linux" && !peers[2].Online,
              peers.Count + " peers");
        Peer komodo = peers.Find(delegate(Peer x) { return x.Name == "komodo"; });
        Check("machines", "tagged nodes are containers, on the PC with the same address", komodo != null && komodo.Container && komodo.HostedOn == "box-one" && !peers[0].Container,
              komodo == null ? "none" : komodo.Container + " on " + komodo.HostedOn);

        // the real tailnet
        List<Peer> real = Tailnet.Peers();
        if (real == null) { Check("machines", "real tailnet (skipped: Tailscale not running)", true, ""); return; }
        Ui(delegate { form.Size = new Size(1920, 1040); form.SetPeers(real); });
        Stopwatch sw = Stopwatch.StartNew();
        List<string> readable = new List<string>();
        while (sw.ElapsedMilliseconds < 45000)
        {
            readable = Ui(delegate
            {
                List<string> r = new List<string>();
                foreach (RemoteHost h in form.Remotes.Values) if (h.Last != null) r.Add(h.Peer.Name);
                return r;
            });
            bool waiting = Ui(delegate
            {
                foreach (RemoteHost h in form.Remotes.Values)
                    if (h.Supported && h.Peer.Online && h.Last == null && (h.Status == "" || h.Status == "connecting...")) return true;
                return false;
            });
            if (!waiting && readable.Count > 0) break;
            Thread.Sleep(250);
        }
        Thread.Sleep(2500);   // a few readings for the graphs
        string statuses = Ui(delegate
        {
            string r = "";
            foreach (RemoteHost h in form.Remotes.Values) if (h.Supported && h.Peer.Online) r += h.Peer.Name + "=" + (h.Last != null ? "data" : h.Status) + "; ";
            return r;
        });
        if (readable.Count > 0) Ui(delegate { form.SelectMachine(readable[0]); });
        Thread.Sleep(300);
        Ui(delegate { Picture("machines"); });
        if (readable.Count > 0)
            Check("machines", "the picked machine always shows in the header, the rest behind +N", Ui(delegate { return form.machineBar.ShownForTests.Contains(readable[0]); }),
                  Ui(delegate { return string.Join(" ", form.machineBar.ShownForTests.ToArray()) + " +" + form.machineBar.HiddenForTests; }));
        string bar = Ui(delegate { string r = ""; foreach (MachineBar.Item it in form.machineBar.Items) r += it.Label + " "; return r; });
        Check("machines", "the machines are buttons at the top, this PC first", Ui(delegate { return form.machineBar.Visible && form.machineBar.Items.Count == real.Count + 1 && form.machineBar.Items[0].Name == ""; }), bar);
        Check("machines", "real Linux machines are read over SSH", readable.Count > 0, statuses + " in " + sw.ElapsedMilliseconds + " ms");
        bool cardsOk = Ui(delegate
        {
            foreach (string name in readable)
            {
                form.SelectMachine(name);
                bool sys = false, disks = false;
                foreach (Card c in form.MachinesDash.Cards) { if (c.Key == "m." + name && c.Big.EndsWith("%")) sys = true; if (c.Key == "m." + name + ".disks") disks = true; }
                if (!sys || !disks) return false;
            }
            return true;
        });
        Check("machines", "each readable machine gets its system, disk and network cards", cardsOk, string.Join(", ", readable.ToArray()));
        string svcSummary = Ui(delegate
        {
            foreach (string name in readable)
            {
                RemoteHost h;
                if (!form.Remotes.TryGetValue(name, out h)) continue;
                RemoteSample ls; lock (h) ls = h.Last;
                if (ls != null && ls.Services.Count > 0)
                {
                    form.SelectMachine(name);
                    bool hasCard = false;
                    foreach (Card c in form.MachinesDash.Cards) if (c.Key == "m." + name + ".services") hasCard = true;
                    if (hasCard) return name + ": " + ls.Services.Count + " services";
                }
            }
            return "";
        });
        Check("machines", "real Linux machines report their systemd services on a Services card", svcSummary.Length > 0, svcSummary);

        // the ssh sessions end with the tracker
        List<int> sshPids = new List<int>();
        foreach (Process p in Process.GetProcessesByName("ssh"))
            try { if (ParentPid(p.Id) == Process.GetCurrentProcess().Id) sshPids.Add(p.Id); } catch (Exception) { }
        Ui(delegate { foreach (RemoteHost h in form.Remotes.Values) h.Stop(); });
        Thread.Sleep(1500);
        int left = 0;
        foreach (int pid in sshPids) try { Process.GetProcessById(pid); left++; } catch (ArgumentException) { }
        Check("machines", "stopping ends the ssh sessions", sshPids.Count > 0 && left == 0, sshPids.Count + " sessions, " + left + " left");
        Ui(delegate { form.SelectMachine(""); });
        Check("machines", "This PC brings back its own tabs", Ui(delegate { return form.Dash.Visible && !form.machinesPage.Visible; }), "");
        Ui(delegate { form.Size = new Size(1180, 780); });
    }

    static void TestHeaderCrowd()
    {
        Ui(delegate
        {
            Size oldSize = form.Size;
            float oldZoom = form.Dash.Zoom;
            string oldSel = form.SelectedMachine;
            List<MachineBar.Item> oldItems = new List<MachineBar.Item>(form.machineBar.Items);
            bool oldVis = form.machineBar.Visible;
            try
            {
                List<MachineBar.Item> nine = new List<MachineBar.Item>
                {
                    new MachineBar.Item { Name = "", Label = "This PC", Dot = Theme.Good },
                    new MachineBar.Item { Name = "laptop-workstation", Label = "laptop-workstation", Dot = Theme.Warn },
                    new MachineBar.Item { Name = "phone-android-main", Label = "phone-android-main", Dot = Theme.Warn },
                    new MachineBar.Item { Name = "pi3b", Label = "pi3b", Dot = Theme.Good },
                    new MachineBar.Item { Name = "desktop-office-win2024", Label = "desktop-office-win2024", Dot = Theme.Dim, Dim = true },
                    new MachineBar.Item { Name = "svc-alpha", Label = "svc-alpha", Dot = Theme.Dim, Dim = true, Container = true },
                    new MachineBar.Item { Name = "homelab", Label = "homelab", Dot = Theme.Dim, Dim = true, Container = true },
                    new MachineBar.Item { Name = "svc-beta", Label = "svc-beta", Dot = Theme.Dim, Dim = true, Container = true },
                    new MachineBar.Item { Name = "svc-gamma", Label = "svc-gamma", Dot = Theme.Dim, Dim = true, Container = true },
                };
                form.header.DebugOverride = true;
                form.header.BuildOverride = "eb1a079, built 24 Dec 04:41";
                form.header.ReadMs = 131;
                form.machineBar.Visible = true;
                form.machineBar.SetItems(nine, "pi3b");

                // 1. Crowded debug header at 1.45x zoom: build/debug/status text hides so machine buttons stay visible
                form.Size = new Size(1634, 975);
                form.header.Zoom = 1.45f;
                form.machineBar.Zoom = 1.45f;
                using (Bitmap b = new Bitmap(form.header.Width, Math.Max(1, form.header.Height))) form.header.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size));
                using (Bitmap b = new Bitmap(Math.Max(1, form.machineBar.Width), Math.Max(1, form.machineBar.Height))) form.machineBar.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size));
                int minW;
                using (Graphics g = form.machineBar.CreateGraphics()) minW = form.machineBar.MinimumWidth(g);
                Check("header", "crowded debug header hides build/debug/status instead of crushing machines",
                      form.machineBar.Width >= minW && !form.header.ShowBuildForTests && !form.header.ShowDebugForTests
                      && !form.header.ShowTrackingForTests && !form.header.ShowAdminForTests
                      && form.machineBar.ShownForTests.Contains("") && form.machineBar.ShownForTests.Contains("pi3b"),
                      "w=" + form.machineBar.Width + " min=" + minW + " shown=" + string.Join(",", form.machineBar.ShownForTests.ToArray()) + " +" + form.machineBar.HiddenForTests);

                // 2. Narrow window at 1.45x zoom: drops title/uptime too so the machine bar still fits
                form.Size = new Size(760, 600);
                using (Bitmap b = new Bitmap(form.header.Width, Math.Max(1, form.header.Height))) form.header.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size));
                using (Bitmap b = new Bitmap(Math.Max(1, form.machineBar.Width), Math.Max(1, form.machineBar.Height))) form.machineBar.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size));
                Check("header", "narrow zoomed header drops title/uptime to keep selected machine visible",
                      form.machineBar.Width > 0 && !form.header.ShowTitleForTests && !form.header.ShowUpForTests
                      && form.machineBar.ShownForTests.Contains("pi3b"),
                      "w=" + form.machineBar.Width + " shown=" + string.Join(",", form.machineBar.ShownForTests.ToArray()) + " +" + form.machineBar.HiddenForTests);

                // 3. Wide window with few machines: all header text stays visible
                List<MachineBar.Item> two = new List<MachineBar.Item> { nine[0], nine[3] };
                form.machineBar.SetItems(two, "pi3b");
                form.Size = new Size(1920, 1040);
                form.header.Zoom = 1.0f;
                form.machineBar.Zoom = 1.0f;
                using (Bitmap b = new Bitmap(form.header.Width, Math.Max(1, form.header.Height))) form.header.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size));
                using (Bitmap b = new Bitmap(Math.Max(1, form.machineBar.Width), Math.Max(1, form.machineBar.Height))) form.machineBar.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size));
                Check("header", "wide header keeps build/debug/status text when all machines fit",
                      form.header.ShowBuildForTests && form.header.ShowDebugForTests && form.header.ShowTrackingForTests
                      && form.header.ShowAdminForTests && form.header.ShowTitleForTests && form.header.ShowUpForTests
                      && form.machineBar.HiddenForTests == 0 && form.machineBar.ShownForTests.Count == 2,
                      "w=" + form.machineBar.Width + " build=" + form.header.ShowBuildForTests + " debug=" + form.header.ShowDebugForTests
                      + " track=" + form.header.ShowTrackingForTests + " admin=" + form.header.ShowAdminForTests);
            }
            finally
            {
                form.header.DebugOverride = null;
                form.header.BuildOverride = null;
                form.machineBar.SetItems(oldItems, oldSel);
                form.machineBar.Visible = oldVis;
                form.Size = oldSize;
                form.header.Zoom = oldZoom;
                form.machineBar.Zoom = oldZoom;
                form.header.Invalidate();
            }
        });
    }

    // Mousing over a graph, an activity strip or the per-core bars shows what is there.
    static void TestReorder() { Ui(CheckReorder); }

    static void CheckReorder()
    {
            using (Dashboard d = new Dashboard { Width = 1600, OverviewOrder = "" })
            {
                Card cpu = new Card { Key = "cpu" }, apps = new Card { Key = "cpuapps" };
                Card ram = new Card { Key = "ram" };
                Card disk = new Card { Key = "disk", Group = 1 }, io = new Card { Key = "ioapps", Group = 1 };
                Card net = new Card { Key = "net", Group = 2 };
                List<Card> list = new List<Card> { cpu, apps, ram, disk, io, net };
                d.SetCards(list);
                Action<string, Card, int, int> mouseAt = delegate(string name, Card c, int x, int y)
                {
                    typeof(Dashboard).GetMethod("OnMouse" + name, System.Reflection.BindingFlags.NonPublic |
                        System.Reflection.BindingFlags.Instance).Invoke(d, new object[] {
                            new MouseEventArgs(MouseButtons.Left, 1, x, y, 0) });
                };
                Action<string, Card> mouse = delegate(string name, Card c)
                {
                    Rectangle r = d.BoxOf(c);
                    mouseAt(name, c, r.X + 4, r.Y + 4);
                };

                // Drag net below cpu+cpuapps (bottom half of the pair -> between cpuapps and ram).
                mouse("Down", net);
                Rectangle ar = d.BoxOf(apps);
                mouseAt("Move", apps, ar.X + 10, ar.Bottom - 2);
                mouseAt("Up", apps, ar.X + 10, ar.Bottom - 2);
                Check("reorder", "dragging below a card inserts it there with its column intact",
                    d.OverviewOrder == "cpu,net,ram|disk" &&
                    d.BoxOf(cpu).X == d.BoxOf(net).X && d.BoxOf(net).X == d.BoxOf(ram).X &&
                    d.BoxOf(apps).Bottom < d.BoxOf(net).Y && d.BoxOf(net).Bottom < d.BoxOf(ram).Y &&
                    d.BoxOf(disk).X > d.BoxOf(cpu).X, d.OverviewOrder);

                // Drag ram into empty space below disk+ioapps (bottom of disk's column).
                mouse("Down", ram);
                Rectangle ior = d.BoxOf(io);
                mouseAt("Move", io, ior.X + 10, ior.Bottom + 40);
                mouseAt("Up", io, ior.X + 10, ior.Bottom + 40);
                Check("reorder", "dragging below the last card appends to that column",
                    d.OverviewOrder == "cpu,net|disk,ram" &&
                    d.BoxOf(io).Bottom < d.BoxOf(ram).Y && d.BoxOf(io).X == d.BoxOf(ram).X, d.OverviewOrder);

                // One column retains the saved order and pairs.
                d.Width = 400;
                d.SetCards(list);
                Check("reorder", "one column retains the saved pairs", d.BoxOf(cpu).Bottom < d.BoxOf(apps).Y &&
                    d.BoxOf(apps).Bottom < d.BoxOf(net).Y && d.BoxOf(net).Bottom < d.BoxOf(disk).Y &&
                    d.BoxOf(disk).Bottom < d.BoxOf(io).Y && d.BoxOf(io).Bottom < d.BoxOf(ram).Y, "");

                // Reset restores the default order.
                d.Width = 1600;
                d.SetOrder("");
                Check("reorder", "reset restores the default order", d.BoxOf(cpu).X < d.BoxOf(disk).X &&
                    d.BoxOf(disk).X < d.BoxOf(net).X, "");

                // Ghost view and cancel on capture loss.
                mouse("Down", disk);
                mouse("Move", apps);
                int ghostDiff = 0;
                using (Bitmap dragBmp = new Bitmap(d.Width, Math.Max(1, d.Height)))
                {
                    d.DrawToBitmap(dragBmp, new Rectangle(0, 0, dragBmp.Width, dragBmp.Height));
                    d.Capture = false;
                    mouse("Up", apps);
                    using (Bitmap restBmp = new Bitmap(d.Width, Math.Max(1, d.Height)))
                    {
                        d.DrawToBitmap(restBmp, new Rectangle(0, 0, restBmp.Width, restBmp.Height));
                        Rectangle dr = d.BoxOf(disk);
                        int cx = dr.X + dr.Width / 2, cy = dr.Y + dr.Height / 2;
                        for (int ox = -20; ox <= 20; ox += 4)
                            if (dragBmp.GetPixel(cx + ox, cy) != restBmp.GetPixel(cx + ox, cy)) ghostDiff++;
                    }
                }
                Check("reorder", "dragging shows a ghost view and dims the source card", ghostDiff > 0, ghostDiff.ToString());
                Check("reorder", "losing capture cancels the move", d.OverviewOrder == "", "");

                // Legacy flat swap order stays compatible and tolerates absent hardware.
                d.SetOrder("disk,missing,cpu");
                Check("reorder", "saved order tolerates absent hardware", d.BoxOf(io).Bottom < d.BoxOf(ram).Y, d.OverviewOrder);
            }
    }

    static void TestHover()
    {
        Ui(delegate { form.Size = new Size(1920, 1040); form.SelectMachine(""); SelectTab(0); });
        Thread.Sleep(2500);   // a few points in the graphs
        // walk down the middle of each card, find the first graph, strip and bars
        Dashboard.HoverInfo graph = null, strip = null, bars = null;
        Point gp = Point.Empty, sp = Point.Empty;
        Ui(delegate
        {
            foreach (Card c in form.Dash.Cards)
            {
                Rectangle r = form.Dash.BoxOf(c);
                for (int y = r.Y; y < r.Bottom; y += 2)
                {
                    Point pt = new Point(r.Right - 30, y);   // graphs fill from the right
                    Dashboard.HoverInfo h = form.Dash.HoverAt(pt);
                    if (h == null) continue;
                    string first = h.Lines[0].Text;
                    if (graph == null && c.Key == "cpu" && first.StartsWith("CPU")) { graph = h; gp = pt; }
                    else if (strip == null && c.Key == "disk" && first.StartsWith("R ")) { strip = h; sp = pt; }
                    else if (bars == null && first.StartsWith("core #")) bars = h;
                }
            }
        });
        Func<Dashboard.HoverInfo, string> text = delegate(Dashboard.HoverInfo h) { if (h == null) return "none"; string r = ""; foreach (Span x in h.Lines) r += x.Text + " | "; return r; };
        Check("hover", "a graph shows its value and when", graph != null && graph.Lines[0].Text.EndsWith("%") && graph.GuideX >= 0 &&
              (graph.Lines[graph.Lines.Count - 1].Text.EndsWith("ago") || graph.Lines[graph.Lines.Count - 1].Text == "now"), text(graph));
        Check("hover", "a disk strip shows reads and writes in that tick, and when", strip != null && strip.Lines.Count == 3 && strip.Lines[1].Text.StartsWith("W ") &&
              strip.Lines[2].Text.StartsWith("100 ms"), text(strip));
        Check("hover", "the per-core bars show the core and its load", bars != null && bars.Lines[0].Text.EndsWith("%"), text(bars));

        // the readout follows the mouse: drawn on the next paint, gone when the mouse leaves
        Stopwatch sw = Stopwatch.StartNew();
        Ui(delegate { form.Dash.SetHover(gp); form.Dash.Update(); });
        long ms = sw.ElapsedMilliseconds;
        Ui(delegate { Picture("hover-graph"); });
        Ui(delegate { form.Dash.SetHover(sp); form.Dash.Update(); });
        Ui(delegate { Picture("hover-strip"); });
        Check("hover", "the readout draws fast enough to follow the mouse", ms < 50, ms + " ms");
        Ui(delegate { form.Dash.SetHover(null); });
        Check("hover", "it goes away when the mouse leaves", Ui(delegate { return !form.Dash.HoverPoint.HasValue; }), "");

        // and on a shared Overview read back from JSON
        string m;
        List<Card> back = CardJson.Read(form.OverviewJson(), out m);
        Card net = back.Find(delegate(Card c) { return c.Key == "net"; });
        Check("hover", "a shared Overview keeps the graph labels", net != null && net.GraphLabel == "↓" && net.Graph2Label == "↑", net == null ? "no net card" : net.GraphLabel + net.Graph2Label);
        Ui(delegate { form.Size = new Size(1180, 780); });
    }

    // Sharing: this PC's Overview served as JSON, read back as another machine's.
    static void TestShare()
    {
        Ui(delegate { form.Size = new Size(1920, 1040); form.SelectMachine(""); SelectTab(0); });
        Thread.Sleep(1500);
        using (ShareServer server = new ShareServer(System.Net.IPAddress.Loopback, 0, form.OverviewJson, false))
        {
            string error;
            Stopwatch sw = Stopwatch.StartNew();
            string json = TrackerClient.Fetch("http://127.0.0.1:" + server.LocalPort + "/overview", out error);
            long ms = sw.ElapsedMilliseconds;
            string machine = "";
            List<Card> cards = json != null ? CardJson.Read(json, out machine) : new List<Card>();
            int localCount = Ui(delegate { return form.Dash.Cards.Count; });
            string titles = Ui(delegate { string r = ""; foreach (Card c in form.Dash.Cards) r += c.Title + "|"; return r; });
            string got = "";
            foreach (Card c in cards) got += c.Title + "|";
            Check("share", "the Overview goes out and comes back the same: every card, title, figure, graph", json != null && cards.Count == localCount && got == titles &&
                  cards.Exists(delegate(Card c) { return c.Graph != null && c.Graph.Count > 0; }) && cards.Exists(delegate(Card c) { return c.Facts.Count > 0; }),
                  (json ?? error).Length + " bytes, " + cards.Count + "/" + localCount + " cards, " + ms + " ms");
            Check("share", "a reading takes under 300 ms", ms < 300, ms + " ms");
            Check("share", "anything else than /overview: not found", TrackerClient.Fetch("http://127.0.0.1:" + server.LocalPort + "/secret", out error) == null, error);

            Peer loop = new Peer { Name = "loopbox", Host = "loopbox", Ip = "127.0.0.1", Os = "windows", Online = true };
            TrackerClient client = new TrackerClient(loop) { Port = server.LocalPort };
            Ui(delegate { form.Trackers["loopbox"] = client; client.Updated += delegate { }; client.Start(); });
            Stopwatch wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 8000 && Ui(delegate { lock (client) return client.Cards == null; })) Thread.Sleep(100);
            Ui(delegate { form.FillMachineBar(); form.SelectMachine("loopbox"); });
            Thread.Sleep(500);
            Ui(delegate { Picture("machine-tracker"); });
            Check("share", "another tracker's machine shows its whole Overview", Ui(delegate { return form.MachinesDash.Cards.Count == localCount && form.machinesPage.Visible && !form.Dash.Visible; }),
                  Ui(delegate { return form.MachinesDash.Cards.Count + " cards"; }));
            client.Stop();
            Ui(delegate { form.Trackers.Remove("loopbox"); form.SelectMachine(""); form.FillMachineBar(); });
        }
        using (ShareServer strict = new ShareServer(System.Net.IPAddress.Loopback, 0, form.OverviewJson, true))
        {
            string error;
            string json = TrackerClient.Fetch("http://127.0.0.1:" + strict.LocalPort + "/overview", out error);
            Check("share", "a device that isn't signed in as you gets nothing", json == null && strict.Served == 0, error);
        }
        Ui(delegate { form.Size = new Size(1180, 780); });
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_BASIC_INFORMATION { public IntPtr Reserved1, PebBaseAddress, Reserved2_0, Reserved2_1, UniqueProcessId, InheritedFromUniqueProcessId; }
    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr process, int infoClass, ref PROCESS_BASIC_INFORMATION info, int size, out int returned);

    static int ParentPid(int pid)
    {
        using (Process p = Process.GetProcessById(pid))
        {
            PROCESS_BASIC_INFORMATION pbi = new PROCESS_BASIC_INFORMATION();
            int ret;
            NtQueryInformationProcess(p.Handle, 0, ref pbi, Marshal.SizeOf(pbi), out ret);
            return pbi.InheritedFromUniqueProcessId.ToInt32();
        }
    }

    // The debug copy's "a new build is in place" check (the restart itself opens a window: not run here).
    static void TestDebugBuildWatch()
    {
        string exe = Path.Combine(outDir, "fake-debug.exe");
        File.WriteAllText(exe, "x");
        DateTime written = DateTime.UtcNow.AddSeconds(-10);
        File.SetLastWriteTimeUtc(exe, written);
        DateTime now = DateTime.UtcNow;
        bool same = MainForm.NewBuildReady(exe, written, now, false);
        bool newer = MainForm.NewBuildReady(exe, written.AddMinutes(-5), now, false);
        bool building = MainForm.NewBuildReady(exe, written.AddMinutes(-5), now, true);
        bool fresh = MainForm.NewBuildReady(exe, written.AddMinutes(-5), written.AddSeconds(1), false);
        bool missing = MainForm.NewBuildReady(exe + ".none", written.AddMinutes(-5), now, false);
        Check("debug copy", "restarts only for a newer exe, settled for 2 s, with no build running", !same && newer && !building && !fresh && !missing,
              same + " " + newer + " " + building + " " + fresh + " " + missing);
    }

    // The Startup page on made-up Run keys and a folder under tests\out (never the real ones),
    // then a read of the real list without changing it.
    static void TestStartupApps()
    {
        // the program a command starts
        string sys = Environment.SystemDirectory;
        Check("startup apps", "the program in a command line", StartupApps.FileOf("\"C:\\Program Files\\X\\x.exe\" --tray") == "C:\\Program Files\\X\\x.exe" &&
              StartupApps.FileOf(sys + "\\notepad.exe /a b") == sys + "\\notepad.exe" &&
              StartupApps.FileOf("rundll32.exe shell32.dll,Foo").Equals(sys + "\\rundll32.exe", StringComparison.OrdinalIgnoreCase) &&
              StartupApps.FileOf("%SystemRoot%\\System32\\notepad.exe") == Environment.ExpandEnvironmentVariables("%SystemRoot%\\System32\\notepad.exe"),
              StartupApps.FileOf("rundll32.exe shell32.dll,Foo"));
        Check("startup apps", "on/off marks read as Task Manager writes them", StartupApps.IsOn(null) && StartupApps.IsOn(new byte[] { 2, 0, 0, 0 }) &&
              StartupApps.IsOn(new byte[] { 6, 0 }) && !StartupApps.IsOn(new byte[] { 3, 0, 0, 0, 1, 2 }) && !StartupApps.IsOn(new byte[] { 7 }), "");

        // a real read of this computer's list, untouched
        Stopwatch sw = Stopwatch.StartNew();
        List<StartupEntry> real = StartupApps.Read();
        long realMs = sw.ElapsedMilliseconds;
        Check("startup apps", "this computer's list read within 300 ms", realMs < 300, realMs + " ms, " + real.Count + " entries: " +
              string.Join(", ", real.ConvertAll(delegate(StartupEntry e) { return e.Name + (e.On ? "" : " (off)"); }).ToArray()));

        const string testKey = @"Software\BarkBark System Tracker tests";
        string folder = Path.Combine(outDir, "startup-folder");
        Directory.CreateDirectory(folder);
        string lnk = Path.Combine(folder, "Pad.lnk");
        Type ws = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(ws);
        object sc = ws.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
        sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { sys + "\\notepad.exe" });
        sc.GetType().InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { "/tray" });
        sc.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
        List<StartupSource> was = StartupApps.Sources;
        Microsoft.Win32.RegistryKey root = Microsoft.Win32.Registry.CurrentUser;
        try
        {
            using (Microsoft.Win32.RegistryKey run = root.CreateSubKey(testKey + @"\Run"))
            {
                run.SetValue("Notes", "\"" + sys + "\\notepad.exe\" /min");
                run.SetValue("Gone", "\"C:\\Nowhere\\gone.exe\"");
            }
            using (Microsoft.Win32.RegistryKey ap = root.CreateSubKey(testKey + @"\Approved\Run"))
                ap.SetValue("Gone", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, Microsoft.Win32.RegistryValueKind.Binary);
            StartupApps.Sources = new List<StartupSource>
            {
                new StartupSource { Where = "Registry, this user", Hive = Microsoft.Win32.RegistryHive.CurrentUser, RunKey = testKey + @"\Run",
                                    ApprovedHive = Microsoft.Win32.RegistryHive.CurrentUser, ApprovedKey = testKey + @"\Approved\Run" },
                new StartupSource { Where = "Startup folder, this user", Folder = folder,
                                    ApprovedHive = Microsoft.Win32.RegistryHive.CurrentUser, ApprovedKey = testKey + @"\Approved\StartupFolder" },
            };
            Ui(delegate { form.Size = new Size(1180, 780); SelectTab(4); });
            Thread.Sleep(200);
            Ui(delegate { Picture("startup"); });
            string rows = Ui(delegate
            {
                StringBuilder sb = new StringBuilder();
                foreach (DataGridViewRow r in form.StartupGrid.Rows) sb.Append(r.Cells[0].Value).Append('/').Append(r.Cells[1].Value).Append('/').Append(r.Cells[2].Value).Append("; ");
                return sb.ToString();
            });
            Check("startup apps", "the page lists Run entries and the Startup folder, with on/off and publisher",
                  rows == "Gone/Off/File not found; Notes/On/Microsoft Corporation; Pad/On/Microsoft Corporation; ", rows);
            StartupEntry pad = Ui(delegate { return form.StartupEntries.Find(delegate(StartupEntry e) { return e.Name == "Pad"; }); });
            Check("startup apps", "a shortcut shows what it starts", pad != null && pad.Command.Equals(sys + "\\notepad.exe /tray", StringComparison.OrdinalIgnoreCase) && pad.ValueName == "Pad.lnk", pad != null ? pad.Command : "missing");

            // off, then on again: only the approved mark changes, the entry stays
            StartupEntry notes = Ui(delegate { return form.StartupEntries.Find(delegate(StartupEntry e) { return e.Name == "Notes"; }); });
            Ui(delegate { form.PrepareStartupMenu(notes); });
            Check("startup apps", "the menu offers Turn off for an app that is on", Ui(delegate { return form.StartupToggleItem.Text; }) == "Turn off", "");
            Ui(delegate { form.StartupToggleItem.PerformClick(); });
            byte[] mark;
            using (Microsoft.Win32.RegistryKey ap = root.OpenSubKey(testKey + @"\Approved\Run")) mark = ap.GetValue("Notes") as byte[];
            long when = mark != null && mark.Length == 12 ? BitConverter.ToInt64(mark, 4) : 0;
            bool stays;
            using (Microsoft.Win32.RegistryKey run = root.OpenSubKey(testKey + @"\Run")) stays = run.GetValue("Notes") != null;
            Check("startup apps", "Turn off writes Task Manager's mark (03 and the time) and keeps the entry",
                  mark != null && mark[0] == 3 && Math.Abs((DateTime.UtcNow - DateTime.FromFileTimeUtc(when)).TotalMinutes) < 2 && stays &&
                  Ui(delegate { return LogText(); }).Contains("Startup|Notes"), mark == null ? "no mark" : BitConverter.ToString(mark));
            string notesRow = Ui(delegate { foreach (DataGridViewRow r in form.StartupGrid.Rows) if ((string)r.Cells[0].Value == "Notes") return (string)r.Cells[1].Value; return ""; });
            Check("startup apps", "the page shows it off", notesRow == "Off", notesRow);
            notes = Ui(delegate { return form.StartupEntries.Find(delegate(StartupEntry e) { return e.Name == "Notes"; }); });
            Ui(delegate { form.SetStartupOn(notes, true); });
            using (Microsoft.Win32.RegistryKey ap = root.OpenSubKey(testKey + @"\Approved\Run")) mark = ap.GetValue("Notes") as byte[];
            Check("startup apps", "Turn on writes 02", mark != null && mark[0] == 2 && BitConverter.ToInt64(mark, 4) == 0, BitConverter.ToString(mark));

            // a shortcut in the folder, turned off by its file name
            pad = Ui(delegate { return form.StartupEntries.Find(delegate(StartupEntry e) { return e.Name == "Pad"; }); });
            Ui(delegate { form.SetStartupOn(pad, false); });
            using (Microsoft.Win32.RegistryKey ap = root.OpenSubKey(testKey + @"\Approved\StartupFolder")) mark = ap == null ? null : ap.GetValue("Pad.lnk") as byte[];
            Check("startup apps", "a Startup folder shortcut is turned off by its file name", mark != null && mark[0] == 3, "");

            // Open file location, and a missing file can't be opened
            string shown = null;
            MainForm.ShowFile = delegate(string p) { shown = p; };
            Ui(delegate { form.PrepareStartupMenu(notes); form.StartupFolderItem.PerformClick(); });
            Check("startup apps", "Open file location shows the program's file", shown == sys + "\\notepad.exe", shown ?? "nothing");
            StartupEntry gone = Ui(delegate { return form.StartupEntries.Find(delegate(StartupEntry e) { return e.Name == "Gone"; }); });
            Ui(delegate { form.PrepareStartupMenu(gone); });
            Check("startup apps", "a missing file: Turn on offered, Open file location greyed out",
                  Ui(delegate { return form.StartupToggleItem.Text == "Turn on" && !form.StartupFolderItem.Enabled; }), "");
        }
        finally
        {
            StartupApps.Sources = was;
            root.DeleteSubKeyTree(testKey, false);   // the test's own made-up keys
            Ui(delegate { form.StartupEntries.Clear(); });
        }
    }

    // Shows a dialog fully transparent (never in front, never focused), draws it, hides it.
    static void HiddenPicture(Form d, string name, IWin32Window owner)
    {
        d.StartPosition = FormStartPosition.Manual;
        d.Location = form.Location;
        d.Opacity = 0;
        d.Show(owner);
        d.Refresh();
        using (Bitmap b = new Bitmap(d.Width, d.Height)) { d.DrawToBitmap(b, new Rectangle(Point.Empty, d.Size)); b.Save(Path.Combine(outDir, name + ".png")); }
        d.Hide();
    }

    // ---- helpers ----

    static void SelectTab(int i)
    {
        foreach (Control c in form.Controls)
            if (c is TabBar) ((TabBar)c).Selected = i;
    }

    static void Picture(string name)
    {
        using (Bitmap b = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
        {
            // each part at its own place: Form.DrawToBitmap adds the title bar and shifts what's under it
            using (Graphics g = Graphics.FromImage(b)) g.Clear(Theme.Back);
            for (int i = form.Controls.Count - 1; i >= 0; i--)
            {
                Control c = form.Controls[i];
                if (c.Visible && c.Width > 0 && c.Height > 0) c.DrawToBitmap(b, c.Bounds);
            }
            b.Save(Path.Combine(outDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    static void TestInternetWatchdog()
    {
        // 32-bit GetTickCount wraparound
        double idle = Native.ComputeIdleSeconds(0x00000100u, 0xFFFFFF00u);
        Check("internet watchdog", "idle seconds handles 32-bit tick wraparound", Math.Abs(idle - 0.512) < 0.005, idle.ToString(CultureInfo.InvariantCulture));

        InternetWatchdog w = new InternetWatchdog();
        DateTime t0 = new DateTime(2026, 12, 17, 12, 0, 0);
        Check("internet watchdog", "skips when user is active", !w.ShouldRunNow(t0, 60), "");
        Check("internet watchdog", "runs when idle >= afk minutes", w.ShouldRunNow(t0, 300), "");
        w.LastRunTime = t0;
        Check("internet watchdog", "respects interval between runs", !w.ShouldRunNow(t0.AddMinutes(10), 600) && w.ShouldRunNow(t0.AddMinutes(15), 600), "");

        // Healthy run -> no alerts
        WatchdogRun healthy = MakeWatchdogRun(500, 220, 280, 240, 160, 20000000, 1.0);
        Check("internet watchdog", "healthy run raises no alerts", w.Evaluate(healthy).Count == 0, "");

        // Offline baseline -> no false throttle alert
        WatchdogRun offline = MakeWatchdogRun(0, 0, 0, 0, 0, 0, 0);
        offline.Baseline.Ok = false;
        Check("internet watchdog", "offline baseline raises no selective throttle alert", w.Evaluate(offline).Count == 0, "");

        // Tiny 1.66 MB clip finishing in 0.6s -> suppressed as insufficient sample (not throttling)
        WatchdogRun tinyClip = MakeWatchdogRun(400, 200, 250, 230, 22.1, 1660000, 0.6);
        Check("internet watchdog", "tiny 1.66 MB clip does not trigger false throttle alert", w.Evaluate(tinyClip).Count == 0, "");

        // Genuine site-specific throttling (20 MB sustained)
        WatchdogRun siteSlow = MakeWatchdogRun(400, 200, 250, 15.0, 180, 20000000, 7.0);
        List<InternetAlert> aSite = w.Evaluate(siteSlow);
        Check("internet watchdog", "site-specific throttling detected", aSite.Count == 1 && aSite[0].Target == "x" && aSite[0].Kind == "throttled" && aSite[0].Scope == "site_specific",
              aSite.Count > 0 ? aSite[0].Summary : "none");

        // International transit collapse (intl control also tanked; remote Netflix OCA with 50ms RTT)
        WatchdogRun intlCollapse = MakeWatchdogRun(340, 7.5, 196, 14.6, 24.0, 20000000, 7.0);
        intlCollapse.Targets["netflix"].Syn.RttAvgMs = 50.0;
        List<InternetAlert> aIntl = w.Evaluate(intlCollapse);
        Check("internet watchdog", "international transit collapse classified as intl_transit",
              aIntl.Count == 2 && aIntl[0].Scope == "intl_transit" && aIntl[1].Scope == "intl_transit", aIntl.Count + " alerts");

        // Blocked + SYN loss
        WatchdogRun blkSyn = MakeWatchdogRun(400, 200, 250, 220, 150, 20000000, 1.5);
        blkSyn.Targets["netflix"].Ok = false;
        blkSyn.Targets["netflix"].Error = "RST";
        blkSyn.Targets["x"].Syn.SynDropPct = 30.0;
        List<InternetAlert> aBlk = w.Evaluate(blkSyn);
        Check("internet watchdog", "blocked and SYN loss alerts detected",
              aBlk.Count == 2 && aBlk.Exists(delegate(InternetAlert a) { return a.Target == "netflix" && a.Kind == "blocked"; }) &&
              aBlk.Exists(delegate(InternetAlert a) { return a.Target == "x" && a.Kind == "syn_loss"; }), aBlk.Count + " alerts");

        // Fast.com v2 JSON parsing (JavaScriptSerializer returns ArrayList for JSON arrays, not object[])
        string fastJson = "{\"targets\":[{\"url\":\"https://ipv4-c001.1.oca.nflxvideo.net/speedtest/range/0-0?c=tr\"},{\"url\":\"https://ipv4-c002.1.oca.nflxvideo.net/speedtest/range/0-0?c=tr\"}]}";
        List<string> nfUrls = InternetWatchdog.ParseNetflixTargetUrls(fastJson, 4);
        Check("internet watchdog", "ParseNetflixTargetUrls reads ArrayList from JavaScriptSerializer",
              nfUrls.Count == 2 && nfUrls[0].Contains("oca.nflxvideo.net"), nfUrls.Count + " urls");

        // Cooldown deduplication
        List<InternetAlert> f1 = w.FilterCooldown(aSite, t0);
        List<InternetAlert> f2 = w.FilterCooldown(aSite, t0.AddMinutes(30));
        List<InternetAlert> f3 = w.FilterCooldown(aSite, t0.AddMinutes(61));
        Check("internet watchdog", "cooldown suppresses duplicate alerts for 60 min", f1.Count == 1 && f2.Count == 0 && f3.Count == 1,
              f1.Count + "/" + f2.Count + "/" + f3.Count);

        // Settings save/load roundtrip under Turkish culture
        CultureInfo prevCulture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("tr-TR");
            w.Enabled = true; w.IntervalMinutes = 20; w.AfkMinutes = 7;
            w.YouTube.MinMbps = 55.5; w.X.Enabled = false; w.Netflix.MinMbps = 45;
            w.Save();
            InternetWatchdog back = new InternetWatchdog();
            back.Load();
            Check("internet watchdog", "settings roundtrip under tr-TR culture",
                  back.Enabled && back.IntervalMinutes == 20 && back.AfkMinutes == 7 &&
                  Math.Abs(back.YouTube.MinMbps - 55.5) < 0.1 && !back.X.Enabled && Math.Abs(back.Netflix.MinMbps - 45) < 0.1,
                  back.Summary());
        }
        finally { Thread.CurrentThread.CurrentCulture = prevCulture; }

        // Hidden dialog & MainForm wiring (no real MessageBoxW or network calls)
        List<InternetAlertBatch> popped = new List<InternetAlertBatch>();
        Action<InternetAlertBatch> prevPop = MainForm.ShowInternetAlert;
        Func<InternetWatchdogDialog, IWin32Window, DialogResult> prevDlg = MainForm.ShowInternetWatchdogDialog;
        try
        {
            MainForm.ShowInternetAlert = delegate(InternetAlertBatch b) { lock (popped) popped.Add(b); };
            MainForm.ShowInternetWatchdogDialog = delegate(InternetWatchdogDialog d, IWin32Window owner)
            {
                d.Interval.Value = 15;
                d.Afk.Value = 5;
                d.XOn.Checked = true;
                d.YtMin.Value = 50;
                d.StartPosition = FormStartPosition.Manual;
                d.Location = form.Location;
                d.Opacity = 0;
                d.Show(owner);
                d.Refresh();
                using (Bitmap b = new Bitmap(d.Width, d.Height)) { d.DrawToBitmap(b, new Rectangle(Point.Empty, d.Size)); b.Save(Path.Combine(outDir, "internet-watchdog-dialog.png")); }
                d.Hide();
                return DialogResult.OK;
            };
            Ui(delegate { form.EditInternetWatchdog(); });
            Check("internet watchdog", "dialog updates MainForm.Watchdog",
                  Ui(delegate { return form.Watchdog.IntervalMinutes == 15 && form.Watchdog.AfkMinutes == 5 && form.Watchdog.X.Enabled; }), "");

            WatchdogRun alertRun = MakeWatchdogRun(400, 200, 250, 12.0, 180, 20000000, 6.0);
            alertRun.Alerts = form.Watchdog.Evaluate(alertRun);
            Ui(delegate { form.OnWatchdogRun(alertRun, true); });
            Check("internet watchdog", "OnWatchdogRun triggers alert hook with error text",
                  popped.Count == 1 && popped[0].Text.Contains("X throttled at 12.0 Mbps"), popped.Count + " popups");
        }
        finally
        {
            MainForm.ShowInternetAlert = prevPop;
            MainForm.ShowInternetWatchdogDialog = prevDlg;
        }
    }

    static WatchdogRun MakeWatchdogRun(double cf, double intl, double yt, double x, double ph, long bytes, double wall)
    {
        WatchdogRun r = new WatchdogRun
        {
            Timestamp = new DateTime(2026, 12, 17, 12, 0, 0),
            Baseline = new ProbeResult { Ok = cf > 0, Mbps = cf, Bytes = 50000000, WallSeconds = 1.0, Syn = new SynProbeResult { SynDropPct = 0 } },
            IntlControl = new ProbeResult { Ok = intl > 0, Mbps = intl, Bytes = 32000000, WallSeconds = 1.5, Syn = new SynProbeResult { SynDropPct = 0 } }
        };
        r.Targets["youtube"] = new ProbeResult { Ok = yt > 0, Mbps = yt, Bytes = bytes, WallSeconds = wall, Syn = new SynProbeResult { SynDropPct = 0 } };
        r.Targets["x"] = new ProbeResult { Ok = x > 0, Mbps = x, Bytes = bytes, WallSeconds = wall, Syn = new SynProbeResult { SynDropPct = 0 } };
        r.Targets["netflix"] = new ProbeResult { Ok = ph > 0, Mbps = ph, Bytes = bytes, WallSeconds = wall, Syn = new SynProbeResult { SynDropPct = 0 } };
        return r;
    }

    static void TestTrayIcons()
    {
        // 1. Default state: minimize to tray enabled, AppIcon active, settings persisted
        bool minOn = Ui(delegate { return form.Tray != null && form.Tray.MinimizeToTray && form.Tray.IsEnabled(TrayStat.AppIcon); });
        Check("tray", "minimize to tray enabled and app icon active by default", minOn, "");

        // 2. Minimize hides to tray, Restore brings it back without taking focus
        bool hidAndRestored = Ui(delegate
        {
            form.HideToTray();
            bool hidden = form.InTray && !form.Visible;
            form.RestoreFromTray();
            bool restored = !form.InTray && form.Visible;
            return hidden && restored;
        });
        Check("tray", "HideToTray hides window and RestoreFromTray brings it back", hidAndRestored, "");

        // 3. Toggle stat icons on/off: temps, usage, RAM/VRAM graph & text, network graph & alerts
        bool toggledOk = Ui(delegate
        {
            TrayManager tm = form.Tray;
            tm.SetEnabled(TrayStat.CpuTemp, true);
            tm.SetEnabled(TrayStat.GpuTemp, true);
            tm.SetEnabled(TrayStat.RamGraph, true);
            tm.SetEnabled(TrayStat.VramGraph, true);
            tm.SetEnabled(TrayStat.NetGraph, true);
            tm.SetEnabled(TrayStat.NetAlerts, true);
            bool allOn = tm.ActiveIconCount == 7 && Settings.Get("tray.icons").Contains("cputemp") && Settings.Get("tray.icons").Contains("vramgraph");
            // Turning off AppIcon keeps the stat icons; turning off everything falls back to AppIcon.
            foreach (TrayStatDef def in TrayManager.AllDefs) tm.SetEnabled(def.Stat, false);
            bool fallback = tm.ActiveIconCount == 1 && tm.IsEnabled(TrayStat.AppIcon);
            return allOn && fallback;
        });
        Check("tray", "toggling stat icons persists and falls back to AppIcon when all off", toggledOk, "");

        // 4. Snapshot + network feed renders non-blank bitmaps for every stat icon and <= 63 char tooltips
        string renderErr = Ui(delegate
        {
            TrayManager tm = form.Tray;
            tm.ClearAlerts();
            Snapshot snap = new Snapshot
            {
                CpuLoad = 37f, CpuTemp = 61f, RamUsedGb = 14.5f, RamTotalGb = 32f,
                Gpus = new List<GpuFigures> { new GpuFigures { Name = "RTX", Discrete = true, Load = 58f, Temp = 72f, HotSpot = 83f, VramUsedMb = 4096f, VramTotalMb = 12288f } }
            };
            tm.UpdateSnapshot(snap);
            tm.UpdateNetwork(4.5 * 1024 * 1024, 220 * 1024);
            tm.RecordAlert("Bandwidth", "chrome.exe ↓ 18.2 MB/s");
            tm.RefreshMenuBeforeOpen();

            foreach (TrayStatDef def in TrayManager.AllDefs)
            {
                string tip = TrayManager.ClipTip(tm.TooltipFor(def.Stat));
                if (tip.Length == 0 || tip.Length > 63) return "bad tip for " + def.Key + ": " + tip.Length;
                if (def.Stat == TrayStat.AppIcon) continue;
                using (Bitmap bmp = tm.RenderStatBitmap(def.Stat, 16))
                {
                    int nonBg = 0;
                    int bg = Color.FromArgb(255, 0x10, 0x11, 0x13).ToArgb();
                    int border = Color.FromArgb(255, 0x2A, 0x2C, 0x31).ToArgb();
                    for (int y = 1; y < 15; y++)
                        for (int x = 1; x < 15; x++)
                        {
                            int c = bmp.GetPixel(x, y).ToArgb();
                            if (c != bg && c != border) nonBg++;
                        }
                    if (nonBg == 0) return "blank bitmap for " + def.Key;
                }
            }
            if (tm.UnreadAlertCount != 1) return "expected 1 unread alert";
            if (!tm.SummaryCpuGpuItem.Text.Contains("61 °C") || !tm.SummaryCpuGpuItem.Text.Contains("72 °C"))
                return "unexpected summary: " + tm.SummaryCpuGpuItem.Text;
            if (!tm.SummaryMemNetItem.Text.Contains("RAM") || !tm.SummaryMemNetItem.Text.Contains("VRAM"))
                return "unexpected mem/net summary: " + tm.SummaryMemNetItem.Text;
            tm.ClearAlerts();
            if (tm.UnreadAlertCount != 0) return "ClearAlerts did not reset count";
            return "";
        });
        Check("tray", "all stat icons render pixels, tooltips <= 63 chars, menu summary & alerts work", renderErr == "", renderErr);

        // 5. Latency budget: rendering 14 icons at 16x16 stays well under 100 ms
        long renderMs = Ui(delegate
        {
            Stopwatch sw = Stopwatch.StartNew();
            foreach (TrayStatDef def in TrayManager.AllDefs)
                if (def.Stat != TrayStat.AppIcon)
                    using (Bitmap b = form.Tray.RenderStatBitmap(def.Stat, 16)) { }
            return sw.ElapsedMilliseconds;
        });
        Check("tray", "rendering all stat icons completes within 100 ms", renderMs < 100, renderMs + " ms");
    }

    static void Step(string name, Action test)
    {
        try { test(); }
        catch (Exception ex) { Check(name, "ran without an error", false, ex.ToString()); }
    }

    static void Check(string area, string what, bool ok, string detail)
    {
        if (!ok) failures++;
        Line((ok ? "PASS " : "FAIL ") + area + ": " + what + (detail.Length > 0 ? "  [" + detail + "]" : ""));
    }

    static void Line(string s)
    {
        lock (report) report.AppendLine(s);
        Console.WriteLine(s);
    }

    static void Save()
    {
        lock (report) File.WriteAllText(Path.Combine(outDir, "results.txt"), report.ToString());
    }

    static T Ui<T>(Func<T> f) { return (T)form.Invoke(f); }
    static void Ui(Action a) { form.Invoke(a); }

    static bool WaitFor(Func<bool> cond, int ms)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            if (cond()) return true;
            Thread.Sleep(50);
        }
        return cond();
    }
}
