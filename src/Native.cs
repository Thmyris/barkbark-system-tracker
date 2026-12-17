// Windows calls the tracker needs: SetupAPI for the device list and its properties, and a few
// small ones.
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace BarkBarkTracker
{
    [StructLayout(LayoutKind.Sequential)]
    public struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
        public DEVPROPKEY(string guid, uint pid) { fmtid = new Guid(guid); this.pid = pid; }
        public override string ToString() { return "{" + fmtid.ToString().ToUpperInvariant() + "} " + pid; }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    public static class Native
    {
        public const int DIGCF_PRESENT = 0x2, DIGCF_ALLCLASSES = 0x4;
        public const uint DEVPROP_TYPE_STRING = 0x12, DEVPROP_TYPE_BYTE = 0x3, DEVPROP_TYPE_UINT32 = 0x7,
                          DEVPROP_TYPE_FILETIME = 0x10, DEVPROP_TYPE_BOOLEAN = 0x11, DEVPROP_TYPE_GUID = 0xD;

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int needed);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint type,
                                                            byte[] buffer, int size, out int needed, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiGetDevicePropertyKeys(IntPtr set, ref SP_DEVINFO_DATA data, [Out] DEVPROPKEY[] keys, int count, out int needed, int flags);

        [DllImport("kernel32.dll")]
        public static extern ulong GetTickCount64();

        [DllImport("kernel32.dll")]
        public static extern uint GetTickCount();

        [StructLayout(LayoutKind.Sequential)]
        struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll")]
        static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        public static double ComputeIdleSeconds(uint tickNowMs, uint lastInputMs)
        {
            return unchecked(tickNowMs - lastInputMs) / 1000.0;
        }

        public static double GetIdleSeconds()
        {
            LASTINPUTINFO lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            if (!GetLastInputInfo(ref lii)) return 0;
            return ComputeIdleSeconds(GetTickCount(), lii.dwTime);
        }

        public static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        public static bool IsAdmin()
        {
            using (System.Security.Principal.WindowsIdentity id = System.Security.Principal.WindowsIdentity.GetCurrent())
                return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
    }
}
