// Battery, name and kind of Logitech devices, asked over HID++ 2.0, Logitech's own protocol (the one
// Logitech G HUB, Options+ and Solaar speak), because Windows doesn't know their battery.
//
// HID++ goes through a vendor-defined HID collection (usage page 0xFF00 on USB receivers and wired
// devices, 0xFF43 over Bluetooth). A request is a report:
//     [0x10 short (7 bytes) | 0x11 long (20 bytes)] [device index] [feature index] [function << 4 | sw id] [params...]
// Device index 1-6 is a device paired to a receiver; 0xFF is the device itself (wired, Bluetooth).
// Feature index 0 is the root feature: function 0 finds a feature's index by its id, function 1 pings.
// Used here, all read-only:
//     0x0005 DEVICE_NAME       function 0 length, 1 name chunk, 2 device type
//     0x1004 UNIFIED_BATTERY   function 1 status: percent, level, charging
//     0x1000 BATTERY_STATUS    function 0: percent, next level, charging
//     0x1001 BATTERY_VOLTAGE   function 0: millivolts, flags (percent estimated from a Li-ion curve)
// Old HID++ 1.0 devices answer the ping with an error and are left out.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BarkBarkTracker
{
    public sealed class LogiDevice
    {
        public string Path = "";              // the HID collection it was reached through
        public List<string> Parents = new List<string>();   // PnP ids above that collection, nearest first
        public int Index;                     // 1-6 on a receiver, 0xFF direct
        public string Name = "", Type = "";
        public int? Battery;
        public bool Charging, Estimated;      // Estimated: from the voltage
        public bool OnReceiver { get { return Index != 0xFF; } }
        public bool Answering = true;         // false: seen before, silent now (asleep, off, out of range)
        // stable across scans: the USB/Bluetooth device above the collection, and the slot
        public string Key { get { return (Parents.Count > 1 ? Parents[1] : Path).ToUpperInvariant() + "#" + Index; } }

        public LogiDevice Silent()
        {
            LogiDevice d = (LogiDevice)MemberwiseClone();
            d.Answering = false;
            return d;
        }
    }

    public static class Logitech
    {
        const ushort LogitechVid = 0x046D;
        const byte SwId = 0x0B;
        public static int TimeoutMs = 400;

        // Every Logitech device that answers. Takes up to a few seconds (each offline receiver slot
        // costs a short wait); run it off the window's thread.
        public static List<LogiDevice> Scan()
        {
            List<LogiDevice> found = new List<LogiDevice>();
            foreach (Endpoint ep in Endpoints())
            {
                try
                {
                    using (HidPair hid = HidPair.Open(ep.Path, ep.OtherPath))
                    {
                        if (hid == null) continue;
                        if (ep.Receiver)
                            for (int i = 1; i <= 6; i++) Probe(hid, ep, i, found);
                        else
                            Probe(hid, ep, 0xFF, found);
                    }
                }
                catch (Exception ex) { Log.Write("HID++ " + ep.Path + ": " + ex.Message); }
            }
            return found;
        }

        // Puts what HID++ found into the device list (a new list; rows it changes are copies):
        //   behind a receiver: a "Wireless" row "via <receiver>, <its port>", while the receiver is there;
        //   direct (Bluetooth, cable): the battery on that device's own row.
        public static List<Device> Merge(List<Device> devices, List<LogiDevice> logi)
        {
            List<Device> list = new List<Device>(devices);
            foreach (LogiDevice ld in logi)
            {
                Device owner = null;
                int at = -1;
                for (int i = 0; i < list.Count && owner == null; i++)
                {
                    Device d = list[i];
                    if (d.Kind == "USB" && ld.Parents.Exists(delegate(string p) { return string.Equals(p, d.Key, StringComparison.OrdinalIgnoreCase); }))
                    { owner = d; at = i; }
                    else if (d.Kind == "Bluetooth" && !ld.OnReceiver)
                    {
                        string addr = BluetoothAddress(ld.Parents);
                        if (addr != null && d.Detail.ToUpperInvariant().Contains(addr)) { owner = d; at = i; }
                    }
                }
                if (owner == null) continue;   // its receiver or device row is gone
                if (ld.OnReceiver)
                {
                    StringBuilder note = new StringBuilder();
                    if (ld.Charging) note.Append("Charging\n");
                    if (ld.Estimated) note.Append("Battery estimated from its voltage\n");
                    note.Append("Logitech HID++ device " + ld.Index + " on " + owner.Key);
                    list.Add(new Device
                    {
                        Key = "LOGI:" + ld.Key, Kind = "Wireless", Name = ld.Name, Type = ld.Type.Length > 0 ? ld.Type : "Device",
                        Where = "via " + owner.Name + ", " + owner.Where + (ld.Answering ? "" : "  ·  not answering"),
                        Battery = ld.Battery, Connected = ld.Answering, Detail = note.ToString()
                    });
                }
                else if (ld.Answering && ld.Battery.HasValue)
                {
                    Device copy = owner.Copy();
                    copy.Battery = ld.Battery;
                    list[at] = copy;
                }
            }
            return list;
        }

        // The 12 hex digits after "DEV_" in a Bluetooth LE instance id above the collection, or null.
        static string BluetoothAddress(List<string> parents)
        {
            foreach (string p in parents)
            {
                string u = p.ToUpperInvariant();
                if (!u.StartsWith("BTHLE\\DEV_") && !u.StartsWith("BTHENUM\\")) continue;
                int i = u.IndexOf("DEV_", StringComparison.Ordinal);
                if (i >= 0 && i + 16 <= u.Length) return u.Substring(i + 4, 12);
            }
            return null;
        }

        static void Probe(HidPair hid, Endpoint ep, int index, List<LogiDevice> found)
        {
            byte[] r = Request(hid, ep, index, 0, 1, 0, 0, 0xAA);   // ping
            if (r == null || r[0] < 2) return;                       // offline, empty slot, or HID++ 1.0
            LogiDevice d = new LogiDevice { Path = ep.Path, Parents = ep.Parents, Index = index };
            int nameIdx = Feature(hid, ep, index, 0x0005);
            if (nameIdx > 0)
            {
                byte[] len = Request(hid, ep, index, nameIdx, 0);
                if (len != null)
                {
                    StringBuilder name = new StringBuilder();
                    int n = len[0];
                    while (name.Length < n)
                    {
                        byte[] chunk = Request(hid, ep, index, nameIdx, 1, (byte)name.Length);
                        if (chunk == null) break;
                        int before = name.Length;
                        for (int k = 0; k < chunk.Length && name.Length < n; k++) if (chunk[k] != 0) name.Append((char)chunk[k]);
                        if (name.Length == before) break;
                    }
                    d.Name = name.ToString().Trim();
                }
                byte[] type = Request(hid, ep, index, nameIdx, 2);
                if (type != null) d.Type = TypeName(type[0]);
            }
            int idx;
            if ((idx = Feature(hid, ep, index, 0x1004)) > 0)
            {
                byte[] s = Request(hid, ep, index, idx, 1);
                if (s != null)
                {
                    d.Battery = s[0] > 0 ? Math.Min(100, (int)s[0]) : LevelPercent(s[1]);
                    d.Charging = s[2] == 1 || s[2] == 2;
                }
            }
            else if ((idx = Feature(hid, ep, index, 0x1000)) > 0)
            {
                byte[] s = Request(hid, ep, index, idx, 0);
                if (s != null && s[0] > 0) { d.Battery = Math.Min(100, (int)s[0]); d.Charging = s[2] >= 1 && s[2] <= 4; }
            }
            else if ((idx = Feature(hid, ep, index, 0x1001)) > 0)
            {
                byte[] s = Request(hid, ep, index, idx, 0);
                if (s != null)
                {
                    int mv = (s[0] << 8) | s[1];
                    d.Battery = VoltagePercent(mv);
                    d.Estimated = true;
                    d.Charging = (s[2] & 0x80) != 0;
                }
            }
            if (d.Name.Length == 0) d.Name = "Logitech device";
            found.Add(d);
        }

        static int Feature(HidPair hid, Endpoint ep, int index, int id)
        {
            byte[] r = Request(hid, ep, index, 0, 0, (byte)(id >> 8), (byte)id);
            return r != null ? r[0] : 0;
        }

        // Sends one request and waits for its answer: its parameters, or null (error, no answer).
        static byte[] Request(HidPair hid, Endpoint ep, int index, int feature, int function, params byte[] args)
        {
            int len = ep.Long ? 20 : 7;
            byte[] report = new byte[Math.Max(len, hid.OutputLength)];
            report[0] = (byte)(ep.Long ? 0x11 : 0x10);
            report[1] = (byte)index;
            report[2] = (byte)feature;
            report[3] = (byte)((function << 4) | SwId);
            for (int i = 0; i < args.Length && 4 + i < len; i++) report[4 + i] = args[i];
            if (!hid.Write(report)) return null;
            DateTime end = DateTime.UtcNow.AddMilliseconds(TimeoutMs);
            while (DateTime.UtcNow < end)
            {
                byte[] r = hid.Read((int)Math.Max(1, (end - DateTime.UtcNow).TotalMilliseconds));
                if (r == null) return null;
                if (r.Length < 7 || (r[0] != 0x10 && r[0] != 0x11) || r[1] != index) continue;
                if (r[2] == feature && r[3] == report[3])
                {
                    byte[] p = new byte[r.Length - 4];
                    Array.Copy(r, 4, p, 0, p.Length);
                    return p;
                }
                // HID++ 2.0 error (0xFF) or HID++ 1.0 error (0x8F) about this request
                if ((r[2] == 0xFF || r[2] == 0x8F) && r[3] == feature && r[4] == report[3]) return null;
            }
            return null;
        }

        static int LevelPercent(byte level)
        {
            if ((level & 8) != 0) return 90;   // full
            if ((level & 4) != 0) return 50;   // good
            if ((level & 2) != 0) return 20;   // low
            if ((level & 1) != 0) return 5;    // critical
            return 0;
        }

        // A single Li-ion cell, resting: millivolts to percent (the curve Solaar uses, simplified).
        static readonly int[] Mv = { 4186, 4067, 3989, 3922, 3859, 3811, 3778, 3751, 3717, 3671, 3500 };
        internal static int VoltagePercent(int mv)
        {
            if (mv >= Mv[0]) return 100;
            if (mv <= Mv[Mv.Length - 1]) return 0;
            for (int i = 1; i < Mv.Length; i++)
                if (mv >= Mv[i])
                {
                    double t = (double)(mv - Mv[i]) / (Mv[i - 1] - Mv[i]);
                    return (int)Math.Round(100 - i * 10 + t * 10);
                }
            return 0;
        }

        static string TypeName(byte t)
        {
            switch (t)
            {
                case 0: return "Keyboard";
                case 1: return "Remote";
                case 2: return "Numpad";
                case 3: return "Mouse";
                case 4: return "Touchpad";
                case 5: return "Trackball";
                case 6: return "Presenter";
                case 7: return "Receiver";
                case 8: return "Headset";
                case 9: return "Webcam";
                case 10: return "Steering wheel";
                case 11: return "Joystick";
                case 12: return "Gamepad";
                case 13: return "Dock";
                case 14: return "Speaker";
                case 15: return "Microphone";
                default: return "Device";
            }
        }

        // ---- finding the HID++ collections ----

        sealed class Endpoint
        {
            public string Path = "";          // where requests go: the long collection when there is one
            public string OtherPath;          // the short one beside it, also read: errors come back short
            public bool Long, Receiver;
            public List<string> Parents = new List<string>();
        }

        static List<Endpoint> Endpoints()
        {
            // One per physical HID++ interface (the collections share a parent node).
            Dictionary<string, string> shortOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, Endpoint> byParent = new Dictionary<string, Endpoint>(StringComparer.OrdinalIgnoreCase);
            foreach (HidInfo h in Hid.List())
            {
                if (h.Vid != LogitechVid || (h.UsagePage != 0xFF00 && h.UsagePage != 0xFF43)) continue;
                bool isLong = h.OutputLength == 20, isShort = h.OutputLength == 7;
                if (!isLong && !isShort) continue;
                string key = h.Parents.Count > 0 ? h.Parents[0] : h.Path;
                if (isShort) shortOf[key] = h.Path;
                Endpoint e;
                if (byParent.TryGetValue(key, out e) && e.Long) continue;
                // Receivers: Unifying, Bolt, Lightspeed. Their USB product ids sit in 0xC52x-0xC54x;
                // slot 0xFF there is the receiver itself, not a device.
                bool receiver = h.Pid >= 0xC520 && h.Pid <= 0xC54F;
                byParent[key] = new Endpoint { Path = h.Path, Long = isLong, Receiver = receiver, Parents = h.Parents };
            }
            foreach (KeyValuePair<string, Endpoint> kv in byParent)
            {
                string s;
                if (kv.Value.Long && shortOf.TryGetValue(kv.Key, out s)) kv.Value.OtherPath = s;
            }
            return new List<Endpoint>(byParent.Values);
        }
    }

    // Writes to one HID collection and reads reports from it and, when given, a second one of the
    // same interface. Reads stay posted between calls, so no report is lost to a cancel.
    public sealed class HidPair : IDisposable
    {
        [DllImport("kernel32.dll")] static extern uint WaitForMultipleObjects(int count, IntPtr[] handles, bool all, uint ms);

        Hid main, other;
        public int OutputLength { get { return main.OutputLength; } }

        public static HidPair Open(string path, string otherPath)
        {
            Hid m = Hid.Open(path);
            if (m == null) return null;
            return new HidPair { main = m, other = otherPath != null ? Hid.Open(otherPath) : null };
        }

        public bool Write(byte[] report) { return main.Write(report); }

        public byte[] Read(int timeoutMs)
        {
            byte[] r;
            if ((r = main.Post()) != null) return r;
            if (other != null && (r = other.Post()) != null) return r;
            IntPtr[] events = other != null ? new[] { main.ReadEvent, other.ReadEvent } : new[] { main.ReadEvent };
            uint w = WaitForMultipleObjects(events.Length, events, false, (uint)timeoutMs);
            if (w == 0) return main.Complete();
            if (w == 1 && other != null) return other.Complete();
            return null;
        }

        public void Dispose()
        {
            main.Dispose();
            if (other != null) other.Dispose();
        }
    }

    // ---- HID access ----

    public sealed class HidInfo
    {
        public string Path = "";
        public ushort Vid, Pid, UsagePage, Usage;
        public int InputLength, OutputLength;
        public List<string> Parents = new List<string>();
    }

    public sealed class Hid : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID, ProductID, VersionNumber; }
        [StructLayout(LayoutKind.Sequential)]
        struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                          NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
                          NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr pp);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr pp);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr pp, out HIDP_CAPS caps);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsW(ref Guid g, IntPtr enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, int index, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int needed, ref SP_DEVINFO_DATA info);
        [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out uint parent, uint devInst, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_IDW(uint devInst, StringBuilder buf, int len, int flags);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(IntPtr h, IntPtr buf, int len, IntPtr read, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(IntPtr h, byte[] buf, int len, IntPtr written, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetOverlappedResult(IntPtr h, IntPtr ov, out int bytes, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CancelIoEx(IntPtr h, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateEventW(IntPtr sa, bool manual, bool initial, IntPtr name);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] static extern bool ResetEvent(IntPtr h);

        const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000, FILE_SHARE_RW = 3, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
        const int DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10, ERROR_IO_PENDING = 997;
        static readonly IntPtr Invalid = new IntPtr(-1);

        // OVERLAPPED is 32 bytes on x64: Internal, InternalHigh, Offset+OffsetHigh, hEvent.
        const int OverlappedSize = 32, EventOffset = 24;

        IntPtr handle, readOv, readEvent, readBuf, writeOv, writeEvent;
        public int InputLength { get; private set; }
        public int OutputLength { get; private set; }

        // Every present HID collection, with its ids and report sizes.
        public static List<HidInfo> List()
        {
            List<HidInfo> list = new List<HidInfo>();
            Guid g;
            HidD_GetHidGuid(out g);
            IntPtr set = SetupDiGetClassDevsW(ref g, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == Invalid) return list;
            try
            {
                SP_DEVICE_INTERFACE_DATA data = new SP_DEVICE_INTERFACE_DATA();
                data.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref data); i++)
                {
                    SP_DEVINFO_DATA info = new SP_DEVINFO_DATA();
                    info.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                    int needed;
                    SetupDiGetDeviceInterfaceDetailW(set, ref data, IntPtr.Zero, 0, out needed, ref info);
                    if (needed <= 0) continue;
                    IntPtr detail = Marshal.AllocHGlobal(needed);
                    string path;
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);   // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W
                        if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, detail, needed, out needed, ref info)) continue;
                        path = Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                    // Only Logitech is asked: vid_046d over USB, vid&02046d over Bluetooth LE.
                    if (path == null || path.IndexOf("046d", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    HidInfo h = Describe(path);
                    if (h == null) continue;
                    uint node = info.DevInst;
                    for (int up = 0; up < 3; up++)
                    {
                        uint parent;
                        if (CM_Get_Parent(out parent, node, 0) != 0) break;
                        StringBuilder sb = new StringBuilder(400);
                        if (CM_Get_Device_IDW(parent, sb, sb.Capacity, 0) != 0) break;
                        h.Parents.Add(sb.ToString());
                        node = parent;
                    }
                    list.Add(h);
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }
            return list;
        }

        static HidInfo Describe(string path)
        {
            // Opened with no access rights: enough for attributes and caps, even for a collection
            // Windows keeps for itself (keyboards, mice).
            IntPtr h = CreateFileW(path, 0, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == Invalid) return null;
            try
            {
                HIDD_ATTRIBUTES a = new HIDD_ATTRIBUTES();
                a.Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES));
                if (!HidD_GetAttributes(h, ref a)) return null;
                IntPtr pp;
                if (!HidD_GetPreparsedData(h, out pp)) return null;
                try
                {
                    HIDP_CAPS caps;
                    if (HidP_GetCaps(pp, out caps) != 0x110000) return null;   // HIDP_STATUS_SUCCESS
                    return new HidInfo
                    {
                        Path = path, Vid = a.VendorID, Pid = a.ProductID, UsagePage = caps.UsagePage, Usage = caps.Usage,
                        InputLength = caps.InputReportByteLength, OutputLength = caps.OutputReportByteLength
                    };
                }
                finally { HidD_FreePreparsedData(pp); }
            }
            finally { CloseHandle(h); }
        }

        public static Hid Open(string path)
        {
            HidInfo info = Describe(path);
            if (info == null) return null;
            IntPtr h = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (h == Invalid) return null;
            Hid hid = new Hid { handle = h, InputLength = info.InputLength, OutputLength = info.OutputLength };
            hid.readOv = Marshal.AllocHGlobal(OverlappedSize);
            hid.writeOv = Marshal.AllocHGlobal(OverlappedSize);
            hid.readEvent = CreateEventW(IntPtr.Zero, true, false, IntPtr.Zero);
            hid.writeEvent = CreateEventW(IntPtr.Zero, true, false, IntPtr.Zero);
            hid.readBuf = Marshal.AllocHGlobal(Math.Max(64, info.InputLength));
            return hid;
        }

        static void Reset(IntPtr ov, IntPtr ev)
        {
            for (int i = 0; i < OverlappedSize; i += 8) Marshal.WriteInt64(ov, i, 0);
            ResetEvent(ev);
            Marshal.WriteIntPtr(ov, EventOffset, ev);
        }

        public bool Write(byte[] report)
        {
            byte[] r = report;
            if (r.Length != OutputLength && OutputLength > 0) { r = new byte[OutputLength]; Array.Copy(report, r, Math.Min(report.Length, r.Length)); }
            Reset(writeOv, writeEvent);
            if (!WriteFile(handle, r, r.Length, IntPtr.Zero, writeOv))
            {
                if (Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return false;
                if (WaitForSingleObject(writeEvent, 1000) != 0) { CancelIoEx(handle, writeOv); int dummy; GetOverlappedResult(handle, writeOv, out dummy, true); return false; }
            }
            int n;
            return GetOverlappedResult(handle, writeOv, out n, false);
        }

        bool pending;
        public IntPtr ReadEvent { get { return readEvent; } }

        // Makes sure a read is posted. Returns a report when one is already there, else null (then
        // ReadEvent is signalled when one arrives, and Complete takes it).
        public byte[] Post()
        {
            if (pending) return WaitForSingleObject(readEvent, 0) == 0 ? Complete() : null;
            Reset(readOv, readEvent);
            if (ReadFile(handle, readBuf, InputLength, IntPtr.Zero, readOv)) { pending = true; return Complete(); }
            if (Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return null;
            pending = true;
            return null;
        }

        public byte[] Complete()
        {
            int n;
            pending = false;
            if (!GetOverlappedResult(handle, readOv, out n, false) || n <= 0) return null;
            byte[] r = new byte[n];
            Marshal.Copy(readBuf, r, 0, n);
            return r;
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero && handle != Invalid)
            {
                if (pending)
                {
                    // the posted read must be finished before its buffer and OVERLAPPED are freed
                    int n;
                    CancelIoEx(handle, readOv);
                    GetOverlappedResult(handle, readOv, out n, true);
                    pending = false;
                }
                CloseHandle(handle);
            }
            handle = IntPtr.Zero;
            if (readEvent != IntPtr.Zero) CloseHandle(readEvent);
            if (writeEvent != IntPtr.Zero) CloseHandle(writeEvent);
            if (readOv != IntPtr.Zero) Marshal.FreeHGlobal(readOv);
            if (writeOv != IntPtr.Zero) Marshal.FreeHGlobal(writeOv);
            if (readBuf != IntPtr.Zero) Marshal.FreeHGlobal(readBuf);
            readEvent = writeEvent = readOv = writeOv = readBuf = IntPtr.Zero;
        }
    }
}
