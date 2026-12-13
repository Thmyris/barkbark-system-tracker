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
        public const string Version = "0.22";
        public const string Short = "BBSystemTracker";

        // %LOCALAPPDATA%\BBSystemTracker: settings and log. Tests point it elsewhere.
        public static string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Short);
    }
}
