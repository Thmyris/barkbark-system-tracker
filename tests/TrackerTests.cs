// The tracker's window with the real sensors and the real device list, run hidden: QuietWindows
// keeps every window transparent, off-screen and unable to take the focus. Settings and the log
// go to tests\out\data. Results: tests\out\results.txt; pictures of each page: tests\out\*.png.
//
// TrackerTests.exe [out folder]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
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
        string[] names = { "overview", "sensors", "devices", "log" };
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

    static void TestUpdates()
    {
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
            form.DrawToBitmap(b, new Rectangle(Point.Empty, form.ClientSize));
            b.Save(Path.Combine(outDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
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
