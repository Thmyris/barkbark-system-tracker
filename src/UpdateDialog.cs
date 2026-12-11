// The update offer: the new version, what's new in it, "Update now", "Later", "Skip this version",
// and the switch for the daily check. (From BarkBark Better Volume Mixer, in this app's colours.)
using System;
using System.Drawing;
using System.Windows.Forms;
using BarkBark;

namespace BarkBarkTracker
{
    public sealed class UpdateDialog : Form
    {
        public string Choice = "later";   // "update", "later" or "skip"
        readonly CheckBox auto = new CheckBox();

        public bool AutoCheck { get { return auto.Checked; } }

        public UpdateDialog(Updater.Release release, bool autoCheck)
        {
            Text = "Update available";
            Font = SystemFonts.MessageBoxFont;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Card;
            ForeColor = Theme.Text;
            int w = Theme.Px(460), pad = Theme.Px(16), y = pad;

            Label title = new Label { Text = "Version " + release.Version + " is available", AutoSize = false, ForeColor = Theme.Text,
                                      Font = new Font(Font.FontFamily, Font.SizeInPoints + 3, FontStyle.Bold) };
            title.SetBounds(pad, y, w - 2 * pad, title.Font.Height + Theme.Px(4));
            y = title.Bottom + Theme.Px(2);
            Label have = new Label { Text = "You have version " + App.Version + ".", AutoSize = false, ForeColor = Theme.SubText };
            have.SetBounds(pad, y, w - 2 * pad, Font.Height + Theme.Px(2));
            y = have.Bottom + Theme.Px(10);
            Controls.Add(title);
            Controls.Add(have);

            if (release.Notes.Length > 0)
            {
                Label head = new Label { Text = "What's new", AutoSize = false, ForeColor = Theme.Text, Font = new Font(Font, FontStyle.Bold) };
                head.SetBounds(pad, y, w - 2 * pad, Font.Height + Theme.Px(2));
                y = head.Bottom + Theme.Px(4);
                TextBox notes = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle,
                                              BackColor = Theme.Back, ForeColor = Theme.Text, Text = release.Notes.Replace("\r\n", "\n").Replace("\n", "\r\n"),
                                              TabStop = false };
                int lines = Math.Min(12, Math.Max(3, notes.Text.Split('\n').Length + 1));
                notes.SetBounds(pad, y, w - 2 * pad, lines * Font.Height + Theme.Px(8));
                y = notes.Bottom + Theme.Px(10);
                Controls.Add(head);
                Controls.Add(notes);
            }

            auto.Text = "Check for updates automatically";
            auto.Checked = autoCheck;
            auto.ForeColor = Theme.Text;
            auto.AutoSize = true;
            auto.Location = new Point(pad, y);
            Controls.Add(auto);
            y += auto.PreferredSize.Height + Theme.Px(12);

            Button now = MakeButton("Update now", "update");
            Button later = MakeButton("Later", "later");
            Button skip = MakeButton("Skip this version", "skip");
            later.Location = new Point(w - pad - later.Width, y);
            now.Location = new Point(later.Left - Theme.Px(8) - now.Width, y);
            skip.Location = new Point(pad, y);
            Controls.Add(now);
            Controls.Add(later);
            Controls.Add(skip);
            AcceptButton = now;
            CancelButton = later;
            ClientSize = new Size(w, y + now.Height + pad);
            HandleCreated += delegate { Theme.DarkTitleBar(Handle); };
        }

        Button MakeButton(string text, string choice)
        {
            Button b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = Theme.CardHover, ForeColor = Theme.Text, AutoSize = true,
                                    Padding = new Padding(Theme.Px(8), Theme.Px(2), Theme.Px(8), Theme.Px(2)) };
            b.FlatAppearance.BorderColor = Theme.Line;
            b.Size = b.PreferredSize;
            b.Click += delegate { Choice = choice; Close(); };
            return b;
        }
    }
}
