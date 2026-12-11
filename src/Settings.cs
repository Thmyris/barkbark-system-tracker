// settings.txt in the data folder, one "key=value" per line:
//   window=x,y,w,h,maximized     where the window was
//   tab=<name>                   the page it was on
//   update.auto=on|off, update.checked=<ticks>, update.skipped=<tag>   the update check
// Read once, written whole on every change. Used from the window's thread only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BarkBarkTracker
{
    public static class Settings
    {
        static Dictionary<string, string> values;

        static string FilePath { get { return Path.Combine(App.DataDir, "settings.txt"); } }

        static Dictionary<string, string> All()
        {
            if (values != null) return values;
            values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(FilePath))
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0) values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
            }
            catch (Exception ex) { Log.Write(ex); }
            return values;
        }

        public static string Get(string key)
        {
            string v;
            return All().TryGetValue(key, out v) ? v : null;
        }

        public static void Set(string key, string value)
        {
            Dictionary<string, string> all = All();
            string old;
            if (all.TryGetValue(key, out old) && old == value) return;
            all[key] = value;
            try
            {
                Directory.CreateDirectory(App.DataDir);
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, string> kv in all) sb.Append(kv.Key).Append('=').Append(kv.Value).AppendLine();
                File.WriteAllText(FilePath, sb.ToString());
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        // Tests start from a clean slate in their own folder.
        internal static void Reset() { values = null; }
    }
}
