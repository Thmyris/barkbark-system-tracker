// Probe: lists Logitech HID collections and what HID++ says about each device (name, kind,
// battery), with the time it took. Read-only requests.
using System;
using System.Diagnostics;
using BarkBarkTracker;

static class LogiProbe
{
    static void Main()
    {
        foreach (HidInfo h in Hid.List())
            Console.WriteLine(string.Format("{0:X4}:{1:X4} page {2:X4} usage {3:X4} in {4} out {5}  {6}\n      parents: {7}",
                h.Vid, h.Pid, h.UsagePage, h.Usage, h.InputLength, h.OutputLength, h.Path, string.Join(" < ", h.Parents.ToArray())));
        // raw: a ping to slot 0xFF and 1 on every long HID++ collection, and what comes back
        foreach (HidInfo h in Hid.List())
        {
            if ((h.UsagePage != 0xFF00 && h.UsagePage != 0xFF43) || h.OutputLength != 20) continue;
            using (HidPair p = HidPair.Open(h.Path, null))
            {
                if (p == null) { Console.WriteLine("RAW cannot open " + h.Path); continue; }
                foreach (int idx in new[] { 0xFF, 1 })
                {
                    byte[] req = new byte[20];
                    req[0] = 0x11; req[1] = (byte)idx; req[2] = 0; req[3] = 0x1B; req[6] = 0xAA;
                    bool ok = p.Write(req);
                    Console.Write(string.Format("RAW {0:X4} slot {1:X2} write {2}: ", h.Pid, idx, ok ? "ok" : "FAILED " + System.Runtime.InteropServices.Marshal.GetLastWin32Error()));
                    for (int k = 0; k < 4; k++)
                    {
                        byte[] r = p.Read(300);
                        if (r == null) break;
                        Console.Write(BitConverter.ToString(r, 0, Math.Min(8, r.Length)) + " | ");
                    }
                    Console.WriteLine();
                }
            }
        }
        Stopwatch sw = Stopwatch.StartNew();
        foreach (LogiDevice d in Logitech.Scan())
            Console.WriteLine(string.Format("DEVICE index {0:X2}  {1} ({2})  battery {3}{4}{5}\n      via {6}",
                d.Index, d.Name, d.Type, d.Battery.HasValue ? d.Battery + "%" : "-", d.Charging ? " charging" : "", d.Estimated ? " (from voltage)" : "",
                d.Parents.Count > 1 ? d.Parents[1] : ""));
        Console.WriteLine("scan: " + sw.ElapsedMilliseconds + " ms");
    }
}
