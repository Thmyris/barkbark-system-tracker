// Probe: lists every hardware sensor LibreHardwareMonitor finds, with its value, and how long
// opening and one update take. Run elevated to see what admin adds (CPU temps, fans).
using System;
using System.Diagnostics;
using LibreHardwareMonitor.Hardware;

static class SensorProbe
{
    static void Main()
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object o, ResolveEventArgs e) { string p = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, new System.Reflection.AssemblyName(e.Name).Name + ".dll"); return System.IO.File.Exists(p) ? System.Reflection.Assembly.LoadFrom(p) : null; };
        Run();
    }

    static void Run()
    {
        Stopwatch sw = Stopwatch.StartNew();
        Computer c = new Computer
        {
            IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true, IsMotherboardEnabled = true,
            IsStorageEnabled = true, IsNetworkEnabled = true, IsControllerEnabled = true, IsBatteryEnabled = true, IsPsuEnabled = true
        };
        c.Open();
        Console.WriteLine("open: " + sw.ElapsedMilliseconds + " ms");
        sw.Restart();
        foreach (IHardware h in c.Hardware) { h.Update(); foreach (IHardware s in h.SubHardware) s.Update(); }
        Console.WriteLine("update: " + sw.ElapsedMilliseconds + " ms");
        sw.Restart();
        foreach (IHardware h in c.Hardware) { h.Update(); foreach (IHardware s in h.SubHardware) s.Update(); }
        Console.WriteLine("update 2: " + sw.ElapsedMilliseconds + " ms");
        foreach (IHardware h in c.Hardware) Dump(h, "");
        c.Close();
    }

    static void Dump(IHardware h, string indent)
    {
        Console.WriteLine(indent + "[" + h.HardwareType + "] " + h.Name + "  " + h.Identifier);
        foreach (ISensor s in h.Sensors)
            Console.WriteLine(indent + "   " + s.SensorType + " | " + s.Name + " = " + (s.Value.HasValue ? s.Value.Value.ToString("0.##") : "-") + "   " + s.Identifier);
        foreach (IHardware sub in h.SubHardware) Dump(sub, indent + "    ");
    }
}
