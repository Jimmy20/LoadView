using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace LoadView
{
    // While LoadView downloads what the temperature's one-time setup installs (see
    // OverlayForm.PromptAndSetup): a small window that says so and can be cancelled. The downloads
    // run on a worker thread, so nothing freezes, and this window's own message loop keeps the
    // overlay's timers - the helper's heartbeat among them - going.
    //
    // It also keeps LoadView in front, which matters for what comes next: Windows shows an
    // administrator prompt asked for by a program in the background only as a flashing taskbar
    // button, and the program waits on it meanwhile. So when the downloads are done, Fetched - the
    // prompt - runs while this window is still the one in front, and the window closes after.
    internal sealed class SetupFetchForm : Form
    {
        private const int Pad = 18, TextW = 380;
        private readonly bool _needZip, _needDriver;
        private volatile bool _cancelled;
        private readonly Label _text, _next;
        private readonly Button _cancel;

        // When everything arrived: the paths to hand to the setup ("" for what was not needed).
        public bool Ok { get; private set; }
        public string Zip { get; private set; }
        public string Installer { get; private set; }
        // Runs on the UI thread when everything arrived, before this window closes.
        public MethodInvoker Fetched;

        public SetupFetchForm(string title, bool needZip, bool needDriver)
        {
            _needZip = needZip;
            _needDriver = needDriver;
            Zip = "";
            Installer = "";

            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;   // the overlay itself may be hidden (meter only)
            TopMost = true;
            BackColor = Theme.DialogBack;
            ForeColor = Theme.Text;
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Font;

            int y = Pad;
            _text = Wrapped("Downloading what the setup needs…", Theme.Text, ref y);
            ProgressBar bar = new ProgressBar();
            bar.Style = ProgressBarStyle.Marquee;
            bar.MarqueeAnimationSpeed = 30;
            bar.SetBounds(Pad, y, TextW, 14);
            Controls.Add(bar);
            y += 24;
            _next = Wrapped("When it is done, Windows asks for administrator permission.", Theme.Dim, ref y);

            _cancel = new Button();
            _cancel.Text = Lang.T("Cancel");
            _cancel.DialogResult = DialogResult.Cancel;
            _cancel.FlatStyle = FlatStyle.Flat;
            _cancel.BackColor = Theme.ButtonBack;
            _cancel.ForeColor = Theme.Text;
            _cancel.FlatAppearance.BorderColor = Theme.Border;
            int w = Math.Max(100, TextRenderer.MeasureText(_cancel.Text, Font).Width + 24);
            _cancel.SetBounds(Pad + TextW - w, y, w, 30);
            _cancel.Click += delegate { _cancelled = true; };
            Controls.Add(_cancel);
            CancelButton = _cancel;
            y += 30 + Pad;

            ClientSize = new Size(TextW + 2 * Pad, y);
        }

        // For the test harness: the texts and whether each fits its place.
        internal Label[] Texts { get { return new Label[] { _text, _next }; } }
        internal Button CancelBox { get { return _cancel; } }

        private Label Wrapped(string english, Color color, ref int y)
        {
            Label l = new Label();
            l.UseMnemonic = false;
            l.Text = Lang.T(english);
            l.ForeColor = color;
            int h = TextRenderer.MeasureText(l.Text, Font, new Size(TextW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            l.SetBounds(Pad, y, TextW, h + 2);
            Controls.Add(l);
            y += h + 10;
            return l;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Thread t = new Thread(Fetch);
            t.IsBackground = true;
            t.Name = "LoadView setup downloads";
            t.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (DialogResult != DialogResult.OK) _cancelled = true;   // Cancel, Esc or the window's X
            base.OnFormClosing(e);
        }

        // The worker: only what is not installed yet, into a folder the elevated side will take files
        // from (see TempIpc.SetupDownloadDir). A cancelled window gets no answer; what has arrived by
        // then stays where it is, for the next try.
        private void Fetch()
        {
            string zip = "", installer = "";
            bool ok;
            try
            {
                string dir = TempIpc.SetupDownloadDir();
                ok = dir != null;
                if (ok && _needZip && !_cancelled) { zip = TempIpc.DownloadLhmZipAsUser(dir); ok = zip != null; }
                if (ok && _needDriver && !_cancelled) { installer = PawnIoSetup.DownloadInstallerAsUser(dir); ok = installer != null; }
            }
            catch (Exception ex) { Log.Write("setup downloads", ex); ok = false; }
            try
            {
                if (!_cancelled && !IsDisposed)
                    BeginInvoke(new MethodInvoker(delegate { Done(ok, zip, installer); }));
            }
            catch { }   // closed meanwhile
        }

        private void Done(bool ok, string zip, string installer)
        {
            if (_cancelled || IsDisposed) return;
            Ok = ok;
            Zip = zip ?? "";
            Installer = installer ?? "";
            if (ok && Fetched != null)
            {
                try { Fetched(); }
                catch (Exception ex) { Log.Write("setup after downloads", ex); }
            }
            DialogResult = DialogResult.OK;   // closes it
        }
    }
}
