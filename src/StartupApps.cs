// The programs Windows starts when you sign in, as Task Manager's Startup tab lists them: the Run
// keys (this user, all users, 32-bit) and the two Startup folders. Turning one off works the way
// Task Manager does it: a value under Explorer\StartupApproved, so the entry itself is never
// touched and Task Manager shows the same state.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace BarkBarkTracker
{
    public sealed class StartupSource
    {
        public string Where = "";
        public RegistryHive Hive;
        public RegistryView View = RegistryView.Registry64;
        public string RunKey;               // a Run key; null for a folder
        public string Folder;               // a Startup folder; null for a Run key
        public RegistryHive ApprovedHive;   // where on/off is kept
        public string ApprovedKey = "";
    }

    public sealed class StartupEntry
    {
        public string Name = "", Command = "", File = "", Publisher = "";
        public bool On = true, Missing;
        public StartupSource Source;
        public string ValueName = "";       // the Run value, or the file's name in the folder
    }

    public static class StartupApps
    {
        const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static List<StartupSource> Sources = Defaults();

        static List<StartupSource> Defaults()
        {
            return new List<StartupSource>
            {
                new StartupSource { Where = "Registry, this user", Hive = RegistryHive.CurrentUser, RunKey = Run, ApprovedHive = RegistryHive.CurrentUser, ApprovedKey = Approved + "Run" },
                new StartupSource { Where = "Registry, all users", Hive = RegistryHive.LocalMachine, RunKey = Run, ApprovedHive = RegistryHive.LocalMachine, ApprovedKey = Approved + "Run" },
                new StartupSource { Where = "Registry, all users (32-bit)", Hive = RegistryHive.LocalMachine, View = RegistryView.Registry32, RunKey = Run, ApprovedHive = RegistryHive.LocalMachine, ApprovedKey = Approved + "Run32" },
                new StartupSource { Where = "Startup folder, this user", Folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup), ApprovedHive = RegistryHive.CurrentUser, ApprovedKey = Approved + "StartupFolder" },
                new StartupSource { Where = "Startup folder, all users", Folder = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), ApprovedHive = RegistryHive.LocalMachine, ApprovedKey = Approved + "StartupFolder" },
            };
        }

        public static List<StartupEntry> Read()
        {
            List<StartupEntry> list = new List<StartupEntry>();
            foreach (StartupSource s in Sources)
            {
                try
                {
                    if (s.RunKey != null) ReadRun(s, list);
                    else ReadFolder(s, list);
                }
                catch (Exception ex) { Log.Write(ex); }
            }
            list.Sort(delegate(StartupEntry a, StartupEntry b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            return list;
        }

        static void ReadRun(StartupSource s, List<StartupEntry> list)
        {
            using (RegistryKey root = RegistryKey.OpenBaseKey(s.Hive, s.View))
            using (RegistryKey k = root.OpenSubKey(s.RunKey))
            {
                if (k == null) return;
                foreach (string name in k.GetValueNames())
                {
                    if (name.Length == 0) continue;   // the key's default value
                    string cmd = Convert.ToString(k.GetValue(name)) ?? "";
                    list.Add(Finish(new StartupEntry { Name = name, ValueName = name, Command = cmd, File = FileOf(cmd), Source = s }));
                }
            }
        }

        static void ReadFolder(StartupSource s, List<StartupEntry> list)
        {
            if (string.IsNullOrEmpty(s.Folder) || !Directory.Exists(s.Folder)) return;
            foreach (string path in Directory.GetFiles(s.Folder))
            {
                string file = Path.GetFileName(path);
                if (file.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                StartupEntry e = new StartupEntry { Name = Path.GetFileNameWithoutExtension(file), ValueName = file, Command = path, File = path, Source = s };
                if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    string target, args;
                    if (Shortcut(path, out target, out args) && target.Length > 0)
                    {
                        e.File = target;
                        e.Command = Quote(target) + (args.Length > 0 ? " " + args : "");
                    }
                }
                list.Add(Finish(e));
            }
        }

        static StartupEntry Finish(StartupEntry e)
        {
            e.On = IsOn(ApprovedValue(e));
            e.Missing = e.File.Length > 0 && Path.IsPathRooted(e.File) && !System.IO.File.Exists(e.File);
            if (!e.Missing && System.IO.File.Exists(e.File))
            {
                try { e.Publisher = FileVersionInfo.GetVersionInfo(e.File).CompanyName ?? ""; }
                catch (Exception) { }
            }
            e.Publisher = e.Publisher.Trim();
            return e;
        }

        static byte[] ApprovedValue(StartupEntry e)
        {
            using (RegistryKey root = RegistryKey.OpenBaseKey(e.Source.ApprovedHive, RegistryView.Registry64))
            using (RegistryKey k = root.OpenSubKey(e.Source.ApprovedKey))
                return k == null ? null : k.GetValue(e.ValueName) as byte[];
        }

        // Task Manager's mark: first byte even (2) = on, odd (3) = off. None = on.
        public static bool IsOn(byte[] v) { return v == null || v.Length == 0 || (v[0] & 1) == 0; }

        // On: 02 and zeros. Off: 03, then when it was turned off (a FILETIME), as Task Manager writes it.
        public static void SetOn(StartupEntry e, bool on)
        {
            byte[] v = new byte[12];
            v[0] = (byte)(on ? 2 : 3);
            if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(v, 4);
            using (RegistryKey root = RegistryKey.OpenBaseKey(e.Source.ApprovedHive, RegistryView.Registry64))
            using (RegistryKey k = root.CreateSubKey(e.Source.ApprovedKey))
                k.SetValue(e.ValueName, v, RegistryValueKind.Binary);
            e.On = on;
        }

        // The program a command line starts: the quoted part, or the longest start that is a file.
        public static string FileOf(string command)
        {
            string c = Environment.ExpandEnvironmentVariables(command ?? "").Trim();
            if (c.Length == 0) return "";
            if (c[0] == '"')
            {
                int end = c.IndexOf('"', 1);
                return end > 0 ? c.Substring(1, end - 1) : c.Substring(1);
            }
            string[] words = c.Split(' ');
            string found = null, sofar = "";
            for (int i = 0; i < words.Length; i++)
            {
                sofar = i == 0 ? words[0] : sofar + " " + words[i];
                if (System.IO.File.Exists(sofar)) found = sofar;
                else if (System.IO.File.Exists(sofar + ".exe")) found = sofar + ".exe";
            }
            if (found != null) return found;
            string first = words[0];
            if (!Path.IsPathRooted(first))   // rundll32.exe, ctfmon: Windows finds them in System32
            {
                string sys = Path.Combine(Environment.SystemDirectory, first.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? first : first + ".exe");
                if (System.IO.File.Exists(sys)) return sys;
            }
            return first;
        }

        static string Quote(string s) { return s.IndexOf(' ') >= 0 ? "\"" + s + "\"" : s; }

        // A shortcut's target and arguments, through the shell's own reader.
        static bool Shortcut(string lnk, out string target, out string args)
        {
            target = args = "";
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return false;
            object shell = null, sc = null;
            try
            {
                shell = Activator.CreateInstance(t);
                sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                Type st = sc.GetType();
                target = Convert.ToString(st.InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null)) ?? "";
                args = Convert.ToString(st.InvokeMember("Arguments", BindingFlags.GetProperty, null, sc, null)) ?? "";
                return true;
            }
            catch (Exception) { return false; }
            finally
            {
                if (sc != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(sc);
                if (shell != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
            }
        }
    }
}
