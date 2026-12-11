// Probe: prints every property of the present devices whose instance id contains the argument.
// Used to find which properties Windows keeps for a device (battery, connected, arrival...).
using System;
using System.Text;
using BarkBarkTracker;

static class DumpKeys
{
    static void Main(string[] args)
    {
        string match = args.Length > 0 ? args[0].ToUpperInvariant() : "BTHLE";
        IntPtr set = Native.SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, Native.DIGCF_ALLCLASSES | Native.DIGCF_PRESENT);
        SP_DEVINFO_DATA d = new SP_DEVINFO_DATA();
        d.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
        for (int i = 0; Native.SetupDiEnumDeviceInfo(set, i, ref d); i++)
        {
            StringBuilder sb = new StringBuilder(512);
            int n;
            Native.SetupDiGetDeviceInstanceIdW(set, ref d, sb, sb.Capacity, out n);
            string id = sb.ToString();
            if (!id.ToUpperInvariant().Contains(match)) continue;
            Console.WriteLine("== " + id);
            DEVPROPKEY[] keys = new DEVPROPKEY[300];
            if (!Native.SetupDiGetDevicePropertyKeys(set, ref d, keys, keys.Length, out n, 0)) continue;
            for (int k = 0; k < n; k++)
            {
                DEVPROPKEY key = keys[k];
                uint type; int need;
                byte[] buf = new byte[4096];
                if (!Native.SetupDiGetDevicePropertyW(set, ref d, ref key, out type, buf, buf.Length, out need, 0)) continue;
                string v;
                if (type == Native.DEVPROP_TYPE_STRING) v = Encoding.Unicode.GetString(buf, 0, Math.Max(0, need - 2));
                else if (type == Native.DEVPROP_TYPE_BOOLEAN) v = buf[0] != 0 ? "TRUE" : "FALSE";
                else if (type == Native.DEVPROP_TYPE_UINT32) v = BitConverter.ToUInt32(buf, 0).ToString();
                else if (type == Native.DEVPROP_TYPE_BYTE) v = buf[0].ToString();
                else if (type == Native.DEVPROP_TYPE_FILETIME) v = DateTime.FromFileTime(BitConverter.ToInt64(buf, 0)).ToString("u");
                else v = "type 0x" + type.ToString("X") + " len " + need;
                Console.WriteLine("  " + key + " = " + v);
            }
        }
        Native.SetupDiDestroyDeviceInfoList(set);
    }
}
