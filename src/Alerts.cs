// Bandwidth alerts: one rule for every app. An app that downloads (or uploads) more than the limit
// for the set number of seconds in a row raises an alert. It can raise the next one once it has
// gone back under the limit, and not sooner than five minutes after the last.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace BarkBarkTracker
{
    public sealed class BandwidthAlert
    {
        public string App = "";
        public bool Upload;
        public float Bps, LimitBps;
        public int Seconds;

        public string Text
        {
            get
            {
                return App + " is " + (Upload ? "uploading " : "downloading ") + Fmt.Rate(Bps) + ".\n\n" +
                       "Your alert: " + (Upload ? "upload" : "download") + " over " + Fmt.Rate(LimitBps) + " for " + Seconds + " s.";
            }
        }
    }

    // An app's own rule: never alert, or its own limits (0: that direction not watched).
    public sealed class AppRule
    {
        public bool Never;
        public float DownMBps, UpMBps;

        // For the list in the dialog: "↓ 1.5 MB/s  ↑ 0.5 MB/s", or "never".
        public string Short()
        {
            if (Never || (DownMBps <= 0 && UpMBps <= 0)) return "never";
            string s = "";
            if (DownMBps > 0) s += "↓ " + DownMBps.ToString("0.#", CultureInfo.InvariantCulture) + " MB/s";
            if (UpMBps > 0) s += (s.Length > 0 ? "   " : "") + "↑ " + UpMBps.ToString("0.#", CultureInfo.InvariantCulture) + " MB/s";
            return s;
        }

        public string Describe()
        {
            if (Never) return "never";
            List<string> parts = new List<string>();
            if (DownMBps > 0) parts.Add("download over " + DownMBps.ToString("0.#", CultureInfo.InvariantCulture) + " MB/s");
            if (UpMBps > 0) parts.Add("upload over " + UpMBps.ToString("0.#", CultureInfo.InvariantCulture) + " MB/s");
            return parts.Count > 0 ? string.Join(" or ", parts.ToArray()) : "never";
        }
    }

    public sealed class BandwidthAlerts
    {
        public float DownMBps, UpMBps;        // the rule for every app; 0: off
        public int Seconds = 5;
        public TimeSpan Cooldown = TimeSpan.FromMinutes(5);
        public readonly Dictionary<string, AppRule> PerApp = new Dictionary<string, AppRule>(StringComparer.OrdinalIgnoreCase);

        sealed class State { public int Over; public bool Armed = true; public DateTime Last = DateTime.MinValue; }
        readonly Dictionary<string, State> states = new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase);

        public bool On
        {
            get
            {
                if (DownMBps > 0 || UpMBps > 0) return true;
                foreach (AppRule r in PerApp.Values) if (!r.Never && (r.DownMBps > 0 || r.UpMBps > 0)) return true;
                return false;
            }
        }

        public void Load()
        {
            DownMBps = Number("alert.down");
            UpMBps = Number("alert.up");
            int s;
            Seconds = int.TryParse(Settings.Get("alert.seconds"), NumberStyles.Integer, CultureInfo.InvariantCulture, out s) && s >= 1 ? s : 5;
            // "steam.exe=never|chrome.exe=50/0": app=never or app=download/upload
            PerApp.Clear();
            string apps = Settings.Get("alert.apps") ?? "";
            foreach (string item in apps.Split('|'))
            {
                int eq = item.LastIndexOf('=');
                if (eq <= 0) continue;
                string name = item.Substring(0, eq), v = item.Substring(eq + 1);
                if (v == "never") { PerApp[name] = new AppRule { Never = true }; continue; }
                string[] du = v.Split('/');
                float d, u;
                if (du.Length == 2 && float.TryParse(du[0], NumberStyles.Float, CultureInfo.InvariantCulture, out d) &&
                    float.TryParse(du[1], NumberStyles.Float, CultureInfo.InvariantCulture, out u))
                    PerApp[name] = new AppRule { DownMBps = Math.Max(0, d), UpMBps = Math.Max(0, u) };
            }
        }

        public void Save()
        {
            Settings.Set("alert.down", DownMBps.ToString(CultureInfo.InvariantCulture));
            Settings.Set("alert.up", UpMBps.ToString(CultureInfo.InvariantCulture));
            Settings.Set("alert.seconds", Seconds.ToString(CultureInfo.InvariantCulture));
            List<string> items = new List<string>();
            foreach (KeyValuePair<string, AppRule> kv in PerApp)
                items.Add(kv.Key + "=" + (kv.Value.Never ? "never" :
                    kv.Value.DownMBps.ToString(CultureInfo.InvariantCulture) + "/" + kv.Value.UpMBps.ToString(CultureInfo.InvariantCulture)));
            Settings.Set("alert.apps", string.Join("|", items.ToArray()));
        }

        // The limits that apply to an app, MB/s (0: not watched).
        public void LimitsFor(string app, out float down, out float up)
        {
            AppRule r;
            if (PerApp.TryGetValue(app, out r)) { down = r.Never ? 0 : r.DownMBps; up = r.Never ? 0 : r.UpMBps; }
            else { down = DownMBps; up = UpMBps; }
        }

        static float Number(string key)
        {
            float f;
            return float.TryParse(Settings.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out f) && f > 0 ? f : 0;
        }

        // Call once a second with the latest figures; returns the alerts to show now.
        public List<BandwidthAlert> Check(ProcessSnapshot s, DateTime now)
        {
            List<BandwidthAlert> alerts = new List<BandwidthAlert>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AppUsage a in s.Apps)
            {
                float downL, upL;
                LimitsFor(a.Name, out downL, out upL);
                for (int dir = 0; dir < 2; dir++)
                {
                    float limit = (dir == 0 ? downL : upL) * 1024 * 1024;
                    if (limit <= 0) continue;
                    float bps = dir == 0 ? a.DownBps : a.UpBps;
                    string key = a.Name + (dir == 0 ? "|down" : "|up");
                    seen.Add(key);
                    State st;
                    if (!states.TryGetValue(key, out st)) states[key] = st = new State();
                    if (bps <= limit) { st.Over = 0; st.Armed = true; continue; }
                    st.Over++;
                    if (st.Over >= Seconds && st.Armed && now - st.Last >= Cooldown)
                    {
                        st.Armed = false;
                        st.Last = now;
                        alerts.Add(new BandwidthAlert { App = a.Name, Upload = dir == 1, Bps = bps, LimitBps = limit, Seconds = Seconds });
                    }
                }
            }
            // an app that ended starts again from zero
            foreach (KeyValuePair<string, State> kv in states)
                if (!seen.Contains(kv.Key)) { kv.Value.Over = 0; kv.Value.Armed = true; }
            return alerts;
        }
    }


    // Options > Bandwidth alerts... (every app), or Apps page > right-click > Own alert limit... (one app).
    public sealed class AlertsDialog : Form
    {
        public readonly CheckBox DownOn = new CheckBox(), UpOn = new CheckBox();
        public readonly NumericUpDown Down = new NumericUpDown(), Up = new NumericUpDown(), Seconds = new NumericUpDown();
        public readonly ListBox OwnRules = new ListBox();     // every-app mode: apps with their own rule
        public readonly string App;                           // null: the rule for every app
        readonly List<string> removed = new List<string>();
        readonly Dictionary<string, AppRule> rules;

        public AlertsDialog(BandwidthAlerts a) : this(a, null) { }

        public AlertsDialog(BandwidthAlerts a, string app)
        {
            App = app;
            rules = new Dictionary<string, AppRule>(a.PerApp, StringComparer.OrdinalIgnoreCase);
            Text = app == null ? "Bandwidth alerts" : "Alert for " + app;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            Font = Theme.Ui(9.5f);
            AutoScaleMode = AutoScaleMode.None;
            int pad = Theme.Px(18), y = pad, line = Theme.Px(36), width = Theme.Px(360);

            float down = a.DownMBps, up = a.UpMBps;
            AppRule own;
            if (app != null && rules.TryGetValue(app, out own) && !own.Never) { down = own.DownMBps; up = own.UpMBps; }

            Controls.Add(new Label
            {
                Text = app == null ? "Show an alert when any app goes over:" : "Show an alert when " + app + " goes over:",
                AutoSize = true, ForeColor = Theme.SubText, Location = new Point(pad, y)
            });
            y += Theme.Px(30);
            Row(DownOn, "Download", Down, down, ref y, line, pad);
            Row(UpOn, "Upload", Up, up, ref y, line, pad);

            Seconds.Minimum = 1; Seconds.Maximum = 600; Seconds.Value = Math.Max(1, Math.Min(600, a.Seconds));
            if (app == null)
            {
                Controls.Add(new Label { Text = "for at least", AutoSize = true, Location = new Point(pad + Theme.Px(22), y + Theme.Px(4)) });
                Style(Seconds, new Point(pad + Theme.Px(130), y));
                Controls.Add(new Label { Text = "seconds", AutoSize = true, Location = new Point(pad + Theme.Px(220), y + Theme.Px(4)) });
                y += line + Theme.Px(6);

                Controls.Add(new Label { Text = "Apps with their own rule (right-click an app on the Apps page):", AutoSize = false,
                                         Size = new Size(width - 2 * pad, Theme.Px(36)), ForeColor = Theme.SubText, Location = new Point(pad, y) });
                y += Theme.Px(38);
                OwnRules.Location = new Point(pad, y);
                OwnRules.Size = new Size(width - 2 * pad, Theme.Px(92));
                OwnRules.BackColor = Theme.Card;
                OwnRules.ForeColor = Theme.Text;
                OwnRules.BorderStyle = BorderStyle.FixedSingle;
                OwnRules.IntegralHeight = false;
                FillOwnRules();
                Controls.Add(OwnRules);
                Button remove = MakeButton("Remove", DialogResult.None, false);
                remove.Location = new Point(pad, y + OwnRules.Height + Theme.Px(8));
                remove.Click += delegate { RemoveSelected(); };
                y += OwnRules.Height + Theme.Px(8);   // Remove sits on the left of Save / Cancel's row
            }
            else
            {
                Controls.Add(new Label { Text = "Untick both: never alert for this app.\nIt must stay over for " + a.Seconds + " s, as for every app.",
                                         AutoSize = false, Size = new Size(width - 2 * pad, Theme.Px(40)), ForeColor = Theme.SubText, Location = new Point(pad, y) });
                y += Theme.Px(48);
            }

            Button ok = MakeButton("Save", DialogResult.OK, true), cancel = MakeButton("Cancel", DialogResult.Cancel, false);
            ClientSize = new Size(width, y + Theme.Px(32) + pad);
            cancel.Location = new Point(ClientSize.Width - pad - cancel.Width, y);
            ok.Location = new Point(cancel.Left - Theme.Px(8) - ok.Width, y);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        void FillOwnRules()
        {
            OwnRules.Items.Clear();
            List<string> names = new List<string>(rules.Keys);
            names.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (string n in names) OwnRules.Items.Add(n + ":   " + rules[n].Short());
            if (names.Count == 0) OwnRules.Items.Add("(none)");
        }

        // Removes the app on the selected line (or the first, when none is selected).
        public void RemoveSelected()
        {
            List<string> names = new List<string>(rules.Keys);
            names.Sort(StringComparer.OrdinalIgnoreCase);
            if (names.Count == 0) return;
            int i = Math.Max(0, Math.Min(names.Count - 1, OwnRules.SelectedIndex));
            removed.Add(names[i]);
            rules.Remove(names[i]);
            FillOwnRules();
        }

        void Row(CheckBox on, string label, NumericUpDown n, float value, ref int y, int line, int pad)
        {
            on.Text = label;
            on.AutoSize = true;
            on.Checked = value > 0;
            on.Location = new Point(pad, y + Theme.Px(4));
            on.ForeColor = Theme.Text;
            Controls.Add(on);
            n.DecimalPlaces = 1;
            n.Minimum = 0.1m;
            n.Maximum = 10000;
            n.Increment = 1;
            n.Value = value > 0 ? Math.Max(0.1m, Math.Min(10000m, (decimal)value)) : 10;
            Style(n, new Point(pad + Theme.Px(130), y));
            n.Enabled = on.Checked;
            on.CheckedChanged += delegate { n.Enabled = on.Checked; };
            Controls.Add(new Label { Text = "MB/s", AutoSize = true, Location = new Point(pad + Theme.Px(220), y + Theme.Px(4)) });
            y += line;
        }

        void Style(NumericUpDown n, Point at)
        {
            n.Location = at;
            n.Width = Theme.Px(80);
            n.BackColor = Theme.Card;
            n.ForeColor = Theme.Text;
            n.BorderStyle = BorderStyle.FixedSingle;
            n.TextAlign = HorizontalAlignment.Right;
            Controls.Add(n);
        }

        Button MakeButton(string text, DialogResult result, bool primary)
        {
            Button b = new Button
            {
                Text = text, DialogResult = result, FlatStyle = FlatStyle.Flat, Size = new Size(Theme.Px(84), Theme.Px(32)),
                BackColor = primary ? Theme.Cpu : Theme.Card, ForeColor = Theme.Text
            };
            b.FlatAppearance.BorderColor = primary ? Theme.Cpu : Theme.Line;
            Controls.Add(b);
            return b;
        }

        // What the dialog says now, into the rules.
        public void ApplyTo(BandwidthAlerts a)
        {
            float down = DownOn.Checked ? (float)Down.Value : 0, up = UpOn.Checked ? (float)Up.Value : 0;
            if (App != null)
            {
                a.PerApp[App] = down > 0 || up > 0 ? new AppRule { DownMBps = down, UpMBps = up } : new AppRule { Never = true };
                return;
            }
            a.DownMBps = down;
            a.UpMBps = up;
            a.Seconds = (int)Seconds.Value;
            foreach (string r in removed) a.PerApp.Remove(r);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(Handle);
        }
    }
}
