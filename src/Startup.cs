// "Start with Windows": a Task Scheduler task that starts the tracker when the user signs in, with
// administrator rights and no UAC prompt (RunLevel HighestAvailable). Only an elevated process can
// make such a task, which the tracker is. The task runs the exe with /minimized.
//
// schtasks.exe does the work, with no window. The uninstaller deletes the task (installer.iss).
using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;

namespace BarkBarkTracker
{
    public static class Startup
    {
        public static string TaskName = App.IsDebug ? "BarkBark System Tracker (debug)" : "BarkBark System Tracker";   // tests use their own
        public const string Argument = "/minimized";

        public static bool IsOn()
        {
            string output;
            return Run("/Query /TN " + Quote(TaskName), out output) == 0;
        }

        // The exe the task starts, or null when there is no task.
        public static string TaskExe()
        {
            string xml;
            if (Run("/Query /TN " + Quote(TaskName) + " /XML", out xml) != 0) return null;
            int a = xml.IndexOf("<Command>", StringComparison.Ordinal), b = xml.IndexOf("</Command>", StringComparison.Ordinal);
            if (a < 0 || b < a) return null;
            string cmd = xml.Substring(a + 9, b - a - 9).Trim().Trim('"');
            return System.Net.WebUtility.HtmlDecode(cmd);
        }

        // Throws with schtasks' message when it fails (no admin rights, for one).
        public static void TurnOn(string exe)
        {
            string file = Path.Combine(Path.GetTempPath(), App.Short + "-task.xml");
            File.WriteAllText(file, TaskXml(exe, CurrentUser()), Encoding.Unicode);
            try
            {
                string output;
                if (Run("/Create /TN " + Quote(TaskName) + " /XML " + Quote(file) + " /F", out output) != 0)
                    throw new IOException(output.Trim().Length > 0 ? output.Trim() : "schtasks could not create the task.");
            }
            finally { try { File.Delete(file); } catch (IOException) { } }
        }

        public static void TurnOff()
        {
            string output;
            if (Run("/Delete /TN " + Quote(TaskName) + " /F", out output) != 0 && IsOn())
                throw new IOException(output.Trim().Length > 0 ? output.Trim() : "schtasks could not delete the task.");
        }

        // A task left from an older place of the exe (a portable copy moved) is pointed here again.
        public static void Repair(string exe)
        {
            string now = TaskExe();
            if (now != null && !string.Equals(Path.GetFullPath(now), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase)) TurnOn(exe);
        }

        public static string CurrentUser()
        {
            using (System.Security.Principal.WindowsIdentity id = System.Security.Principal.WindowsIdentity.GetCurrent())
                return id.Name;
        }

        public static string TaskXml(string exe, string user)
        {
            string e = SecurityElement.Escape(exe), u = SecurityElement.Escape(user), dir = SecurityElement.Escape(Path.GetDirectoryName(exe) ?? "");
            return
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo>\r\n" +
"    <Description>Starts " + SecurityElement.Escape(App.Name) + " when you sign in, with administrator rights, without asking.</Description>\r\n" +
"  </RegistrationInfo>\r\n" +
"  <Triggers>\r\n" +
"    <LogonTrigger>\r\n" +
"      <Enabled>true</Enabled>\r\n" +
"      <UserId>" + u + "</UserId>\r\n" +
"      <Delay>PT5S</Delay>\r\n" +
"    </LogonTrigger>\r\n" +
"  </Triggers>\r\n" +
"  <Principals>\r\n" +
"    <Principal id=\"Author\">\r\n" +
"      <UserId>" + u + "</UserId>\r\n" +
"      <LogonType>InteractiveToken</LogonType>\r\n" +
"      <RunLevel>HighestAvailable</RunLevel>\r\n" +
"    </Principal>\r\n" +
"  </Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
"    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
"    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
"    <IdleSettings>\r\n" +
"      <StopOnIdleEnd>false</StopOnIdleEnd>\r\n" +
"      <RestartOnIdle>false</RestartOnIdle>\r\n" +
"    </IdleSettings>\r\n" +
"    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
"    <Enabled>true</Enabled>\r\n" +
"    <Hidden>false</Hidden>\r\n" +
"    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Priority>4</Priority>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\">\r\n" +
"    <Exec>\r\n" +
"      <Command>\"" + e + "\"</Command>\r\n" +
"      <Arguments>" + Argument + "</Arguments>\r\n" +
"      <WorkingDirectory>" + dir + "</WorkingDirectory>\r\n" +
"    </Exec>\r\n" +
"  </Actions>\r\n" +
"</Task>\r\n";
        }

        static string Quote(string s) { return "\"" + s.Replace("\"", "") + "\""; }

        static int Run(string args, out string output)
        {
            ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Default, StandardErrorEncoding = Encoding.Default
            };
            using (Process p = Process.Start(psi))
            {
                System.Threading.Tasks.Task<string> err = p.StandardError.ReadToEndAsync();
                output = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(15000)) { try { p.Kill(); } catch (InvalidOperationException) { } output = "schtasks did not answer."; return -1; }
                output += err.Result;
                return p.ExitCode;
            }
        }
    }
}
