// The app's name and version: written here once. The updater reads the BarkBark.* attributes.
using System;
using System.IO;

[assembly: System.Reflection.AssemblyTitle(BarkBarkTracker.App.Name)]
[assembly: System.Reflection.AssemblyProduct(BarkBarkTracker.App.Name)]
[assembly: System.Reflection.AssemblyVersion(BarkBarkTracker.App.Version + ".0.0")]
[assembly: System.Reflection.AssemblyMetadata("BarkBark.Name", BarkBarkTracker.App.Name)]
[assembly: System.Reflection.AssemblyMetadata("BarkBark.Version", BarkBarkTracker.App.Version)]
[assembly: System.Reflection.AssemblyMetadata("BarkBark.Repo", "Thmyris/barkbark-system-tracker")]
[assembly: System.Reflection.AssemblyMetadata("BarkBark.Short", "BBSystemTracker")]

namespace BarkBarkTracker
{
    public static class App
    {
        public const string Name = "BarkBark System Tracker";
        public const string Version = "0.25";
#if DEBUGBUILD
        // The debug copy (build.ps1 -Debug, rebuilt after every commit): its own exe, data folder,
        // network session and lock, so it runs beside the installed one. No installer, no Start with
        // Windows, no updates.
        public const bool IsDebug = true;
        public const string Short = "BBSystemTrackerDebug";
        public static readonly string Build = DebugInfo.Commit + ", built " + DebugInfo.Built;
#else
        public const bool IsDebug = false;
        public const string Short = "BBSystemTracker";
        public static readonly string Build = "";
#endif
        // The window's title: "BarkBark System Tracker (debug 84686cb, built 13 Dec 21:40)" in the debug copy.
        public static string Title { get { return IsDebug ? Name + " (debug " + Build + ")" : Name; } }

        // %LOCALAPPDATA%\BBSystemTracker: settings and log. Tests point it elsewhere.
        public static string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Short);
    }
}
