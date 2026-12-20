using System;
using System.Drawing;
using System.Windows.Forms;

namespace LoadView
{
    // Asked once, before LoadView makes any request of its own: which of its internet connections
    // the user wants. The answer is kept in settings.ini (NetworkAsked) and from then on lives in
    // Settings like any other option. A portable exe has no installer to ask this in, so the first
    // start is where it goes - and an update that adds a connection asks again by the same route.
    //
    // Closing the window keeps the ticks it shows; that is the answer on screen.
    internal sealed class NetworkPrompt : Form
    {
        public const string PrivacyUrl = "https://github.com/Jimmy20/LoadView#privacy";

        private const int Pad = 18, Indent = 24, TextW = 470;
        private readonly CheckBox _ip, _geo, _updates;
        private readonly bool _geoBefore;
        private int _y;

        public NetworkPrompt(Settings s)
        {
            Text = Lang.T("LoadView - internet connections");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;   // at logon nothing else of LoadView is on screen yet
            TopMost = true;
            BackColor = Theme.DialogBack;
            ForeColor = Theme.Text;
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Font;

            _y = Pad;
            Wrapped("LoadView can use the internet for the things below. Choose what you want; you can "
                + "change it any time in Settings.", 0, Theme.Text);
            _y += 6;

            _ip = Check("Show my public IP address", s.ExternalIpEnabled, 0);
            Wrapped("Asks api.ipify.org every 10 minutes. Off: only your local network address is shown.", Indent, Theme.Dim);

            _geoBefore = s.ShowWanCountry || s.ShowWanFlag;
            _geo = Check("Also show its country and flag", _geoBefore, Indent);
            Wrapped("Asks ipwho.is once per address and fetches the flag from flagcdn.com.", Indent * 2, Theme.Dim);
            _geo.Enabled = _ip.Checked;
            _ip.CheckedChanged += delegate { _geo.Enabled = _ip.Checked; };

            _updates = Check("Check for new versions", s.CheckUpdates, 0);
            Wrapped("Asks GitHub (api.github.com) a little after start and twice a day. Nothing is "
                + "downloaded or installed by itself.", Indent, Theme.Dim);
            _y += 6;

            Wrapped("Nothing about you or your PC is sent, and there is no telemetry. The optional accurate "
                + "CPU temperature downloads its driver only when you turn it on, and asks first.", 0, Theme.Dim);

            LinkLabel link = new LinkLabel();
            link.Text = Lang.T("Privacy details");
            link.AutoSize = true;
            link.Location = new Point(Pad, _y);
            link.LinkColor = Theme.Accent;
            link.ActiveLinkColor = Theme.Accent;
            link.VisitedLinkColor = Theme.Accent;
            link.LinkClicked += delegate
            {
                try { System.Diagnostics.Process.Start(PrivacyUrl); }
                catch (Exception ex) { Log.Write("open privacy page", ex); }
            };
            Controls.Add(link);

            Button ok = new Button();
            ok.Text = Lang.T("OK");
            ok.DialogResult = DialogResult.OK;
            ok.FlatStyle = FlatStyle.Flat;
            ok.BackColor = Theme.ButtonBack;
            ok.ForeColor = Theme.Text;
            ok.FlatAppearance.BorderColor = Theme.Border;
            ok.SetBounds(Pad + TextW - 100, _y - 4, 100, 30);
            Controls.Add(ok);
            AcceptButton = ok;
            _y += 40;

            ClientSize = new Size(TextW + 2 * Pad, _y);
        }

        // Applies what is ticked - also when the window was closed rather than confirmed.
        public void ApplyTo(Settings s)
        {
            s.ExternalIpEnabled = _ip.Checked;
            if (!_ip.Checked) { s.ShowWanCountry = false; s.ShowWanFlag = false; }
            else if (_geo.Checked != _geoBefore) { s.ShowWanCountry = _geo.Checked; s.ShowWanFlag = _geo.Checked; }
            s.CheckUpdates = _updates.Checked;
            s.NetworkAsked = true;
        }

        private CheckBox Check(string english, bool value, int indent)
        {
            CheckBox c = new CheckBox();
            c.Text = Lang.T(english);
            c.Checked = value;
            c.FlatStyle = FlatStyle.Flat;
            c.ForeColor = Theme.Text;
            // Measured, with the same allowance for the box as the Settings dialog: AutoSize left it 2 px
            // short of that, which is how a translation ends up with its last letter cut.
            c.SetBounds(Pad + indent, _y, TextRenderer.MeasureText(c.Text, Font).Width + 24, 22);
            Controls.Add(c);
            _y += 26;
            return c;
        }

        private void Wrapped(string english, int indent, Color color)
        {
            Label l = new Label();
            l.UseMnemonic = false;
            l.Text = Lang.T(english);
            l.ForeColor = color;
            int w = TextW - indent;
            int h = TextRenderer.MeasureText(l.Text, Font, new Size(w, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            l.SetBounds(Pad + indent, _y, w, h + 2);
            Controls.Add(l);
            _y += h + 8;
        }
    }
}
