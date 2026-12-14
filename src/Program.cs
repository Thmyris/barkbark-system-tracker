// Entry point. The exe's manifest asks Windows for administrator rights (UAC), which the sensor
// driver needs for CPU temperatures, fans and voltages.
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace BarkBarkTracker
{
    public static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolveFromAppDir;
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Write(e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.Write(e.ExceptionObject as Exception); };
            // A debug restart: wait for the old copy to close (it holds the single-instance lock).
            int at = Array.IndexOf(args, "/after");
            int oldPid;
            if (at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out oldPid))
            {
                try { System.Diagnostics.Process.GetProcessById(oldPid).WaitForExit(15000); }
                catch (ArgumentException) { }   // already gone
            }
            int behind = Array.IndexOf(args, "/behind");
            long hwnd;
            if (behind >= 0 && behind + 1 < args.Length && long.TryParse(args[behind + 1], out hwnd))
            {
                MainForm.ShowQuietly = true;
                MainForm.ShowBehind = new IntPtr(hwnd);
            }
            bool created;
            using (Mutex one = new Mutex(true, App.IsDebug ? "BarkBarkSystemTracker.Debug.SingleInstance" : "BarkBarkSystemTracker.SingleInstance", out created))
            {
                if (!created)
                {
                    MainForm.ShowRunningCopy();
                    return;
                }
                MainForm.StartMinimized = Array.Exists(args, delegate(string a) { return string.Equals(a, Startup.Argument, StringComparison.OrdinalIgnoreCase); });
                // set up from another PC: share over Tailscale and start with Windows, quietly
                MainForm.ShareSetup = Array.Exists(args, delegate(string a) { return string.Equals(a, "/share-setup", StringComparison.OrdinalIgnoreCase); });
                if (MainForm.ShareSetup) MainForm.StartMinimized = true;
                Run();
            }
        }

        // Kept apart from Main so the JIT loads LibreHardwareMonitorLib only after the resolver is in.
        static void Run()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }

        // The NuGet packages next to the exe were built against slightly different versions of each
        // other (System.Memory and friends). Without binding redirects .NET Framework would refuse
        // them; this hands back whatever version is in the app's folder.
        public static Assembly ResolveFromAppDir(object sender, ResolveEventArgs e)
        {
            string name = new AssemblyName(e.Name).Name;
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        }
    }

    // log.txt in the data folder: errors only, kept short.
    public static class Log
    {
        public static void Write(Exception ex)
        {
            if (ex == null) return;
            Write(ex.ToString());
        }

        public static void Write(string text)
        {
            try
            {
                string path = Path.Combine(App.DataDir, "log.txt");
                Directory.CreateDirectory(App.DataDir);
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
