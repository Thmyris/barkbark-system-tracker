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

    public sealed class BandwidthAlerts
    {
        public float DownMBps, UpMBps;        // 0: off
        public int Seconds = 5;
        public TimeSpan Cooldown = TimeSpan.FromMinutes(5);

        sealed class State { public int Over; public bool Armed = true; public DateTime Last = DateTime.MinValue; }
        readonly Dictionary<string, State> states = new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase);

        public bool On { get { return DownMBps > 0 || UpMBps > 0; } }

        public void Load()
        {
            DownMBps = Number("alert.down");
            UpMBps = Number("alert.up");
            int s;
            Seconds = int.TryParse(Settings.Get("alert.seconds"), NumberStyles.Integer, CultureInfo.InvariantCulture, out s) && s >= 1 ? s : 5;
        }

        public void Save()
        {
            Settings.Set("alert.down", DownMBps.ToString(CultureInfo.InvariantCulture));
            Settings.Set("alert.up", UpMBps.ToString(CultureInfo.InvariantCulture));
            Settings.Set("alert.seconds", Seconds.ToString(CultureInfo.InvariantCulture));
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
                for (int dir = 0; dir < 2; dir++)
                {
                    float limit = (dir == 0 ? DownMBps : UpMBps) * 1024 * 1024;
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

    // Options > Bandwidth alerts...
    public sealed class AlertsDialog : Form
    {
        public readonly CheckBox DownOn = new CheckBox(), UpOn = new CheckBox();
        public readonly NumericUpDown Down = new NumericUpDown(), Up = new NumericUpDown(), Seconds = new NumericUpDown();

        public AlertsDialog(BandwidthAlerts a)
        {
            Text = "Bandwidth alerts";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            Font = Theme.Ui(9.5f);
            AutoScaleMode = AutoScaleMode.None;
            int pad = Theme.Px(18), y = pad, line = Theme.Px(36);

            Label intro = new Label
            {
                Text = "Show an alert when any app goes over:", AutoSize = true, ForeColor = Theme.SubText, Location = new Point(pad, y)
            };
            Controls.Add(intro);
            y += Theme.Px(30);
            Row(DownOn, "Download", Down, a.DownMBps, ref y, line, pad);
            Row(UpOn, "Upload", Up, a.UpMBps, ref y, line, pad);

            Label forL = new Label { Text = "for at least", AutoSize = true, Location = new Point(pad + Theme.Px(22), y + Theme.Px(4)) };
            Controls.Add(forL);
            Seconds.Minimum = 1; Seconds.Maximum = 600; Seconds.Value = Math.Max(1, Math.Min(600, a.Seconds));
            Style(Seconds, new Point(pad + Theme.Px(130), y));
            Label secL = new Label { Text = "seconds", AutoSize = true, Location = new Point(pad + Theme.Px(220), y + Theme.Px(4)) };
            Controls.Add(secL);
            y += line + Theme.Px(10);

            Button ok = MakeButton("Save", DialogResult.OK, true), cancel = MakeButton("Cancel", DialogResult.Cancel, false);
            ClientSize = new Size(Theme.Px(340), y + Theme.Px(36) + pad);
            cancel.Location = new Point(ClientSize.Width - pad - cancel.Width, y);
            ok.Location = new Point(cancel.Left - Theme.Px(8) - ok.Width, y);
            AcceptButton = ok;
            CancelButton = cancel;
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
            Label unit = new Label { Text = "MB/s", AutoSize = true, Location = new Point(pad + Theme.Px(220), y + Theme.Px(4)) };
            Controls.Add(unit);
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

        // What the dialog says now, into the rule.
        public void ApplyTo(BandwidthAlerts a)
        {
            a.DownMBps = DownOn.Checked ? (float)Down.Value : 0;
            a.UpMBps = UpOn.Checked ? (float)Up.Value : 0;
            a.Seconds = (int)Seconds.Value;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(Handle);
        }
    }
}
