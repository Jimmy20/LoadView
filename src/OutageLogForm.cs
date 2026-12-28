using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace LoadView
{
    // The outage log as a list, newest first, in local time - and Copy, which puts the same list on
    // the clipboard with a line saying what it is, ready to paste into a message to the provider.
    internal sealed class OutageLogForm : Form
    {
        private const int Pad = 16, TextW = 540;
        private readonly TextBox _list;
        private readonly Label _copied;
        private readonly string _text;

        public OutageLogForm(List<Outage> entries, string path)
        {
            Text = Lang.T("LoadView - outage log");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Theme.DialogBack;
            ForeColor = Theme.Text;
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Font;

            int y = Pad;
            y = Wrapped(Summary(entries), y, Theme.Text);
            _text = Lines(entries);

            _list = new TextBox();
            _list.Multiline = true;
            _list.ReadOnly = true;
            _list.WordWrap = false;
            _list.ScrollBars = ScrollBars.Both;
            _list.BorderStyle = BorderStyle.FixedSingle;
            _list.BackColor = Theme.FieldBack;
            _list.ForeColor = Theme.Text;
            _list.Font = new Font("Consolas", 9.5f);
            _list.Text = entries.Count == 0 ? "" : _text;
            _list.SetBounds(Pad, y, TextW, 240);
            Controls.Add(_list);
            y += _list.Height + 8;

            y = Wrapped(Lang.F("Times are local ({0}). Router: neither the router nor the internet answered - the problem was at home. "
                + "Provider: the router answered, the internet did not. VPN or provider: the same behind a VPN. Internet: the "
                + "router does not answer pings, so it is not known which.", Offset()), y, Theme.Dim);
            y = Wrapped(Lang.F("Sleep, the first seconds after waking up and a change of network are not counted. The log is kept in {0}.", DisplayPath(path)),
                y, Theme.Dim);

            Button copy = new Button();
            copy.Text = Lang.T("Copy to clipboard");
            copy.SetBounds(Pad, y + 4, Math.Max(160, TextRenderer.MeasureText(copy.Text, Font).Width + 24), 30);
            Style(copy);
            copy.Enabled = entries.Count > 0;
            copy.Click += delegate { Copy(); };
            Controls.Add(copy);

            Button close = new Button();
            close.Text = Lang.T("Close");
            close.DialogResult = DialogResult.Cancel;
            int cw = Math.Max(100, TextRenderer.MeasureText(close.Text, Font).Width + 24);
            close.SetBounds(Pad + TextW - cw, y + 4, cw, 30);
            Style(close);
            Controls.Add(close);
            CancelButton = close;
            AcceptButton = close;
            ActiveControl = close;   // not the list, which would open with all of it selected
            y += 40;

            // What Copy did, under the buttons: room for it whatever the language.
            _copied = new Label();
            _copied.UseMnemonic = false;
            _copied.ForeColor = Theme.Dim;
            _copied.SetBounds(Pad, y, TextW, 20);
            Controls.Add(_copied);
            y += 26;

            ClientSize = new Size(TextW + 2 * Pad, y);
        }

        // "12 outages in the last 90 days, 1 h 4 min in all." - or that there were none.
        internal static string Summary(List<Outage> entries)
        {
            if (entries.Count == 0) return Lang.F("No outages recorded in the last {0} days.", OutageLog.MaxDays);
            double total = 0;
            foreach (Outage o in entries) total += o.Seconds;
            return Lang.F("Outages in the last {0} days: {1}, {2} in all.", OutageLog.MaxDays, OutageLog.Count(entries), ConnText.Duration(total));
        }

        // One line each, newest first: "2026-12-27 10:15:02 - 10:16:40   1 min 38 s   provider", dates as
        // ISO writes them, so that nobody reads 03.04 the wrong way round. The end carries its date only
        // when it differs from the start's; an outage that ended without the connection coming back
        // says how it did end ("network went away").
        internal static string Lines(List<Outage> entries)
        {
            StringBuilder sb = new StringBuilder();
            List<string> durations = new List<string>();
            int dw = 0;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                string d = ConnText.Duration(entries[i].Seconds);
                durations.Add(d);
                dw = Math.Max(dw, d.Length);
            }
            for (int i = entries.Count - 1, k = 0; i >= 0; i--, k++)
            {
                Outage o = entries[i];
                DateTime s = o.StartUtc.ToLocalTime(), e = o.EndUtc.ToLocalTime();
                string end = e.Date == s.Date
                    ? e.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "           "
                    : e.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                if (sb.Length > 0) sb.Append("\r\n");
                sb.Append(s.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(" - ").Append(end)
                  .Append("   ").Append(durations[k].PadRight(dw)).Append("   ").Append(ConnText.KindWord(o.Kind));
                string how = ConnText.EndWord(o.End);
                if (how != null) sb.Append(" (").Append(how).Append(')');
            }
            return sb.ToString();
        }

        // The folder as %APPDATA%, not as the user's own profile path: a picture of this window may well
        // be sent to the provider.
        internal static string DisplayPath(string path)
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(roaming) && path != null && path.StartsWith(roaming, StringComparison.OrdinalIgnoreCase))
                return "%APPDATA%" + path.Substring(roaming.Length);
            return path;
        }

        private static string Offset()
        {
            TimeSpan off = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
            return "UTC" + (off < TimeSpan.Zero ? "-" : "+") + off.ToString("hh\\:mm", CultureInfo.InvariantCulture);
        }

        private void Copy()
        {
            string all = Lang.F("Internet outages recorded by LoadView (times {0}):", Offset()) + "\r\n" + _text + "\r\n";
            try
            {
                Clipboard.SetText(all);
                _copied.Text = Lang.T("Copied.");
            }
            catch (Exception ex)
            {
                Log.Write("outage log: clipboard", ex);
                _copied.Text = Lang.T("The clipboard is busy. Try again.");
            }
        }

        private int Wrapped(string text, int y, Color color)
        {
            Label l = new Label();
            l.UseMnemonic = false;
            l.Text = text;
            l.ForeColor = color;
            int h = TextRenderer.MeasureText(text, Font, new Size(TextW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            l.SetBounds(Pad, y, TextW, h + 2);
            Controls.Add(l);
            return y + h + 8;
        }

        private static void Style(Button b)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = Theme.ButtonBack;
            b.ForeColor = Theme.Text;
            b.FlatAppearance.BorderColor = Theme.Border;
        }

        protected override void Dispose(bool disposing)
        {
            Font mono = disposing && _list != null ? _list.Font : null;
            base.Dispose(disposing);
            if (mono != null) mono.Dispose();   // after the list it was given to has gone
        }
    }
}
