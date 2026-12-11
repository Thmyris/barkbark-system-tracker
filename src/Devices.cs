// The peripherals list: what is plugged in (USB, and where), what is paired and connected over
// Bluetooth, monitors, and the battery level Windows knows for each.
//
// Everything comes from the Plug and Play tree (SetupAPI), read in one pass:
//   - USB: devices whose parent is a hub; "where" is the hub port Windows reports
//     (DEVPKEY_Device_LocationInfo, "Port_#0003.Hub_#0004"); "since" is when Windows last saw it
//     arrive (DEVPKEY_Device_LastArrivalDate), which is the boot time for things plugged in before.
//   - Bluetooth: one row per device address (BTHENUM\DEV_<addr>, BTHLE\DEV_<addr>). A paired
//     device's node is always present; it is connected when DN_DEVICE_DISCONNECTED is not set in
//     its DevNodeStatus.
//   - Battery: DEVPKEY_Bluetooth_Battery ({104EA319-...} 2), set by Windows for Bluetooth devices
//     that report it (hands-free profile, BLE battery service). Taken from any node of the device.
//   - Monitors: DISPLAY\ nodes, under the graphics card they hang off.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace BarkBarkTracker
{
    public sealed class Device
    {
        public string Key = "";        // stable across scans: the instance id, or "BT:" + name for Bluetooth
        public string Kind = "";       // "USB", "Bluetooth", "Monitor"
        public string Name = "";
        public string Type = "";       // mouse, keyboard, audio, storage...
        public string Where = "";      // "Port 3 on USB Root Hub (USB 3.0)"
        public int? Battery;           // percent
        public bool Connected = true;
        public DateTime? Since;         // plugged in / connected at (null: not known)
        public string Detail = "";     // instance id(s), for the tooltip

        public Device Copy() { return (Device)MemberwiseClone(); }
    }

    public static class Devices
    {
        static readonly DEVPROPKEY KeyFriendlyName = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
        static readonly DEVPROPKEY KeyDeviceDesc = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
        static readonly DEVPROPKEY KeyClass = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 9);
        static readonly DEVPROPKEY KeyLocationInfo = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 15);
        static readonly DEVPROPKEY KeyBusDesc = new DEVPROPKEY("540b947e-8b40-45bc-a8a2-6a0b894cbda2", 4);
        static readonly DEVPROPKEY KeyParent = new DEVPROPKEY("4340a6c5-93fa-4706-972c-7b648008a5a7", 8);
        static readonly DEVPROPKEY KeyStatus = new DEVPROPKEY("4340a6c5-93fa-4706-972c-7b648008a5a7", 2);
        static readonly DEVPROPKEY KeyArrival = new DEVPROPKEY("83da6326-97a6-4088-9453-a1923f573b29", 102);
        static readonly DEVPROPKEY KeyBattery = new DEVPROPKEY("104ea319-6ee2-4701-bd47-8ddbf425bbe5", 2);

        const uint DN_DEVICE_DISCONNECTED = 0x02000000;

        sealed class Node
        {
            public string Id = "", Name = "", Class = "", Location = "", BusDesc = "", Parent = "";
            public uint Status;
            public DateTime? Arrival;
            public int? Battery;
            public string Upper { get { return Id.ToUpperInvariant(); } }
        }

        // One scan of the PnP tree. Takes 50-300 ms; call it off the window's thread.
        public static List<Device> Scan()
        {
            Dictionary<string, Node> nodes = ReadNodes();
            List<Device> list = new List<Device>();
            AddUsb(nodes, list);
            AddBluetooth(nodes, list);
            AddMonitors(nodes, list);
            return list;
        }

        static Dictionary<string, Node> ReadNodes()
        {
            Dictionary<string, Node> nodes = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
            IntPtr set = Native.SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, Native.DIGCF_ALLCLASSES | Native.DIGCF_PRESENT);
            if (set == Native.INVALID_HANDLE_VALUE) return nodes;
            try
            {
                SP_DEVINFO_DATA d = new SP_DEVINFO_DATA();
                d.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                StringBuilder sb = new StringBuilder(512);
                byte[] buf = new byte[2048];
                for (int i = 0; Native.SetupDiEnumDeviceInfo(set, i, ref d); i++)
                {
                    int n;
                    sb.Length = 0;
                    if (!Native.SetupDiGetDeviceInstanceIdW(set, ref d, sb, sb.Capacity, out n)) continue;
                    Node node = new Node { Id = sb.ToString() };
                    string u = node.Upper;
                    // Only the parts of the tree this list looks at (and hubs/adapters for "where").
                    if (!(u.StartsWith("USB") || u.StartsWith("BTH") || u.StartsWith("DISPLAY\\") || u.StartsWith("PCI\\") ||
                          u.StartsWith("HID\\") || u.StartsWith("SWD\\"))) continue;
                    node.Name = Str(set, ref d, KeyFriendlyName, buf);
                    if (node.Name.Length == 0) node.Name = Str(set, ref d, KeyDeviceDesc, buf);
                    node.Class = Str(set, ref d, KeyClass, buf);
                    node.Location = Str(set, ref d, KeyLocationInfo, buf);
                    node.BusDesc = Str(set, ref d, KeyBusDesc, buf);
                    node.Parent = Str(set, ref d, KeyParent, buf);
                    node.Status = UInt(set, ref d, KeyStatus, buf) ?? 0;
                    node.Arrival = FileTime(set, ref d, KeyArrival, buf);
                    uint? bat = Byte(set, ref d, KeyBattery, buf);
                    if (bat.HasValue && bat.Value <= 100) node.Battery = (int)bat.Value;
                    nodes[node.Id] = node;
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }
            return nodes;
        }

        static bool IsHub(Node n)
        {
            return n != null && (n.Upper.Contains("ROOT_HUB") || (n.Class == "USB" && n.Name.IndexOf("hub", StringComparison.OrdinalIgnoreCase) >= 0));
        }

        static void AddUsb(Dictionary<string, Node> nodes, List<Device> list)
        {
            // children per parent, to find batteries further down (a wireless dongle's HID nodes)
            Dictionary<string, List<Node>> kids = Children(nodes);
            foreach (Node n in nodes.Values)
            {
                if (!n.Upper.StartsWith("USB\\") || IsHub(n)) continue;
                Node parent;
                if (!nodes.TryGetValue(n.Parent, out parent) || !IsHub(parent)) continue;
                Device dev = new Device { Key = n.Id, Kind = "USB", Connected = true, Since = n.Arrival, Detail = n.Id };
                dev.Name = Nice(n.BusDesc.Length > 0 ? n.BusDesc : n.Name);
                dev.Type = TypeOf(n, kids);
                dev.Where = UsbWhere(n, parent);
                dev.Battery = FirstBattery(n, kids, 0);
                list.Add(dev);
            }
        }

        static string UsbWhere(Node n, Node hub)
        {
            int port = 0, hubNo = 0;
            // "Port_#0003.Hub_#0004"
            string loc = n.Location;
            int p = loc.IndexOf("Port_#", StringComparison.OrdinalIgnoreCase);
            if (p >= 0) int.TryParse(Digits(loc.Substring(p + 6)), out port);
            int h = loc.IndexOf("Hub_#", StringComparison.OrdinalIgnoreCase);
            if (h >= 0) int.TryParse(Digits(loc.Substring(h + 5)), out hubNo);
            string hubName = Nice(hub.BusDesc.Length > 0 && !hub.Upper.Contains("ROOT_HUB") ? hub.BusDesc : hub.Name);
            string s = port > 0 ? "Port " + port + " on " : "";
            s += hubName;
            if (hubNo > 0) s += " #" + hubNo;
            return s;
        }

        static string Digits(string s)
        {
            int i = 0;
            while (i < s.Length && char.IsDigit(s[i])) i++;
            return s.Substring(0, i);
        }

        static Dictionary<string, List<Node>> Children(Dictionary<string, Node> nodes)
        {
            Dictionary<string, List<Node>> kids = new Dictionary<string, List<Node>>(StringComparer.OrdinalIgnoreCase);
            foreach (Node n in nodes.Values)
            {
                if (n.Parent.Length == 0) continue;
                List<Node> l;
                if (!kids.TryGetValue(n.Parent, out l)) kids[n.Parent] = l = new List<Node>();
                l.Add(n);
            }
            return kids;
        }

        static int? FirstBattery(Node n, Dictionary<string, List<Node>> kids, int depth)
        {
            if (n.Battery.HasValue) return n.Battery;
            List<Node> l;
            if (depth > 4 || !kids.TryGetValue(n.Id, out l)) return null;
            foreach (Node k in l)
            {
                int? b = FirstBattery(k, kids, depth + 1);
                if (b.HasValue) return b;
            }
            return null;
        }

        // What kind of thing it is, from its own class or its children's (a composite device).
        static string TypeOf(Node n, Dictionary<string, List<Node>> kids)
        {
            HashSet<string> classes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Collect(n, kids, classes, 0);
            string name = (n.Name + " " + n.BusDesc).ToLowerInvariant();
            if (classes.Contains("Mouse")) return classes.Contains("Keyboard") ? "Keyboard / mouse" : "Mouse";
            if (classes.Contains("Keyboard")) return "Keyboard";
            if (classes.Contains("Media") || classes.Contains("AudioEndpoint")) return "Audio";
            if (classes.Contains("Camera") || classes.Contains("Image")) return "Camera";
            if (classes.Contains("DiskDrive") || classes.Contains("USBSTOR") || classes.Contains("WPD")) return "Storage";
            if (classes.Contains("Bluetooth")) return "Bluetooth adapter";
            if (classes.Contains("Net")) return "Network";
            if (classes.Contains("Ports")) return "Serial";
            if (classes.Contains("XnaComposite") || classes.Contains("XboxComposite") || name.Contains("controller") || name.Contains("gamepad")) return "Controller";
            if (classes.Contains("HIDClass")) return "Input (HID)";
            if (classes.Contains("Monitor") || classes.Contains("Display")) return "Display";
            if (classes.Contains("Printer")) return "Printer";
            return n.Class.Length > 0 ? n.Class : "Device";
        }

        static void Collect(Node n, Dictionary<string, List<Node>> kids, HashSet<string> classes, int depth)
        {
            if (n.Class.Length > 0) classes.Add(n.Class);
            List<Node> l;
            if (depth > 4 || !kids.TryGetValue(n.Id, out l)) return;
            foreach (Node k in l) Collect(k, kids, classes, depth + 1);
        }

        static void AddBluetooth(Dictionary<string, Node> nodes, List<Device> list)
        {
            // address -> its nodes
            Dictionary<string, List<Node>> byAddr = new Dictionary<string, List<Node>>(StringComparer.OrdinalIgnoreCase);
            List<Node> devNodes = new List<Node>();
            foreach (Node n in nodes.Values)
            {
                string u = n.Upper;
                if (!u.StartsWith("BTH")) continue;
                string addr = Address(u);
                if (addr == null) continue;
                List<Node> l;
                if (!byAddr.TryGetValue(addr, out l)) byAddr[addr] = l = new List<Node>();
                l.Add(n);
                if (u.StartsWith("BTHENUM\\DEV_") || u.StartsWith("BTHLE\\DEV_")) devNodes.Add(n);
            }
            // One row per name: a device can have a classic and an LE address, or one per host slot
            // (Logitech's Easy-Switch keyboards).
            Dictionary<string, Device> byName = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
            foreach (Node n in devNodes)
            {
                string addr = Address(n.Upper);
                bool connected = (n.Status & DN_DEVICE_DISCONNECTED) == 0;
                int? battery = null;
                string type = "";
                foreach (Node k in byAddr[addr])
                {
                    if (k.Battery.HasValue && (!battery.HasValue || k.Battery.Value > battery.Value)) battery = k.Battery;
                    if (type.Length == 0) type = BtType(k);
                }
                string name = Nice(n.Name);
                Device dev;
                if (!byName.TryGetValue(name, out dev))
                {
                    dev = new Device { Key = "BT:" + name, Kind = "Bluetooth", Name = name, Connected = false };
                    byName[name] = dev;
                    list.Add(dev);
                }
                if (connected) dev.Connected = true;
                // A connected address's battery is live; a disconnected one's is the last known.
                if (battery.HasValue && (connected || !dev.Battery.HasValue)) dev.Battery = battery;
                if (dev.Type.Length == 0 || connected) { if (type.Length > 0) dev.Type = type; }
                dev.Detail += (dev.Detail.Length > 0 ? "\n" : "") + n.Id;
            }
            foreach (Device d in byName.Values)
            {
                d.Where = d.Connected ? "Bluetooth" : "Bluetooth (paired, not connected)";
                if (d.Type.Length == 0) d.Type = "Device";
            }
        }

        // The 12 hex digits of a Bluetooth address in an instance id, or null.
        static string Address(string upperId)
        {
            int i = upperId.IndexOf("DEV_", StringComparison.Ordinal);
            if (i >= 0 && IsHex(upperId, i + 4, 12)) return upperId.Substring(i + 4, 12);
            // BTHENUM\{uuid}_...\B&...&0&<addr>_C00000000 and BTHLEDEVICE\{uuid}_<addr>\...
            for (int j = upperId.Length - 12; j >= 0; j--)
                if (IsHex(upperId, j, 12) && (j == 0 || !IsHexChar(upperId[j - 1])) &&
                    (j + 12 == upperId.Length || !IsHexChar(upperId[j + 12]))) return upperId.Substring(j, 12);
            return null;
        }

        static bool IsHexChar(char c) { return (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F'); }

        static bool IsHex(string s, int at, int len)
        {
            if (at + len > s.Length) return false;
            for (int i = at; i < at + len; i++) if (!IsHexChar(s[i])) return false;
            return true;
        }

        // From the Bluetooth service a node stands for.
        static string BtType(Node n)
        {
            string u = n.Upper;
            if (u.Contains("{00001812-")) return "Input (HID)";          // HID over GATT
            if (u.Contains("{00001124-")) return "Input (HID)";          // classic HID
            if (u.Contains("{0000110B-") || u.Contains("{0000111E-") || u.Contains("{00001108-")) return "Audio";
            if (u.Contains("{0000111F-") || u.Contains("{0000112F-") || u.Contains("{00001132-")) return "Phone";
            if (n.Class == "Keyboard") return "Keyboard";
            if (n.Class == "Mouse") return "Mouse";
            return "";
        }

        static void AddMonitors(Dictionary<string, Node> nodes, List<Device> list)
        {
            foreach (Node n in nodes.Values)
            {
                if (!n.Upper.StartsWith("DISPLAY\\")) continue;
                Node gpu;
                nodes.TryGetValue(n.Parent, out gpu);
                list.Add(new Device
                {
                    Key = n.Id, Kind = "Monitor", Name = Nice(EdidName(n.Id) ?? n.Name), Type = "Monitor", Connected = true, Since = n.Arrival,
                    Where = gpu != null ? Nice(gpu.Name) : "", Detail = n.Id
                });
            }
        }

        // The model name the monitor reports in its EDID (descriptor 0xFC), which Windows keeps in the
        // registry; its own name is usually "Generic PnP Monitor".
        static string EdidName(string instanceId)
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Enum\" + instanceId + @"\Device Parameters"))
                {
                    byte[] edid = k != null ? k.GetValue("EDID") as byte[] : null;
                    if (edid == null || edid.Length < 128) return null;
                    for (int at = 54; at <= 108; at += 18)
                    {
                        if (edid[at] != 0 || edid[at + 1] != 0 || edid[at + 2] != 0 || edid[at + 3] != 0xFC) continue;
                        string name = Encoding.ASCII.GetString(edid, at + 5, 13);
                        int end = name.IndexOf((char)10);
                        if (end >= 0) name = name.Substring(0, end);
                        name = name.Trim();
                        return name.Length > 0 ? name : null;
                    }
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.IO.IOException) { }
            return null;
        }

        static string Nice(string s)
        {
            s = (s ?? "").Trim();
            return s.Length == 0 ? "Unknown device" : s;
        }

        // ---- property reading ----

        static string Str(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key, byte[] buf)
        {
            uint type; int need;
            if (!Native.SetupDiGetDevicePropertyW(set, ref d, ref key, out type, buf, buf.Length, out need, 0)) return "";
            if (type == Native.DEVPROP_TYPE_STRING) return Encoding.Unicode.GetString(buf, 0, Math.Max(0, need - 2)).TrimEnd('\0');
            return "";
        }

        static uint? UInt(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key, byte[] buf)
        {
            uint type; int need;
            if (!Native.SetupDiGetDevicePropertyW(set, ref d, ref key, out type, buf, buf.Length, out need, 0)) return null;
            if (type == Native.DEVPROP_TYPE_UINT32) return BitConverter.ToUInt32(buf, 0);
            return null;
        }

        static uint? Byte(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key, byte[] buf)
        {
            uint type; int need;
            if (!Native.SetupDiGetDevicePropertyW(set, ref d, ref key, out type, buf, buf.Length, out need, 0)) return null;
            if (type == Native.DEVPROP_TYPE_BYTE) return buf[0];
            if (type == Native.DEVPROP_TYPE_UINT32) return BitConverter.ToUInt32(buf, 0);
            return null;
        }

        static DateTime? FileTime(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key, byte[] buf)
        {
            uint type; int need;
            if (!Native.SetupDiGetDevicePropertyW(set, ref d, ref key, out type, buf, buf.Length, out need, 0)) return null;
            if (type != Native.DEVPROP_TYPE_FILETIME) return null;
            long ft = BitConverter.ToInt64(buf, 0);
            if (ft <= 0) return null;
            try { return DateTime.FromFileTime(ft); } catch (ArgumentOutOfRangeException) { return null; }
        }
    }
}
