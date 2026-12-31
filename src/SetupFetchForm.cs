using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace LoadView
{
    // While LoadView downloads what the temperature's one-time setup installs (see
    // OverlayForm.PromptAndSetup): a small window that says so and can be cancelled. The downloads
    // run on a worker thread, so nothing freezes, and this window's own message loop keeps the
    // overlay's timers - the helper's heartbeat among them - going.
    //
    // What comes next matters too: Windows shows an administrator prompt asked for by a program in
    // the background only as a flashing taskbar button, and the program waits on it meanwhile. So
    // when the downloads are done and this window is still the one in front, Fetched - the prompt -
    // runs at once and the window closes after; when the user has gone to another program meanwhile,
    // the window says it is ready, flashes, and the prompt comes with a click on Continue, which
    // brings LoadView to the front again.
    internal sealed class SetupFetchForm : Form
    {
        private const int Pad = 18, TextW = 380;
        private readonly bool _needZip, _needDriver;
        private volatile bool _cancelled;
        private readonly Label _text, _next;
        private readonly ProgressBar _bar;
        private readonly Button _cancel, _continue;
        // One download at a time: a new try waits for a cancelled one to stop, rather than meet its
        // half-written file.
        private static readonly object FetchLock = new object();

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool FlashWindowEx(ref FlashInfo info);

        [StructLayout(LayoutKind.Sequential)]
        private struct FlashInfo
        {
            public int cbSize;
            public IntPtr hwnd;
            public int dwFlags;
            public int uCount;
            public int dwTimeout;
        }
        private const int FlashAll = 3, FlashUntilForeground = 0x0C;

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
            _text = Wrapped("Downloading what the setup needs…", "Everything is downloaded.", Theme.Text, ref y);
            _bar = new ProgressBar();
            _bar.Style = ProgressBarStyle.Marquee;
            _bar.MarqueeAnimationSpeed = 30;
            _bar.SetBounds(Pad, y, TextW, 14);
            Controls.Add(_bar);
            y += 24;
            _next = Wrapped("When it is done, Windows asks for administrator permission.",
                "Click Continue: Windows then asks for administrator permission.", Theme.Dim, ref y);

            _cancel = MakeButton("Cancel");
            _cancel.DialogResult = DialogResult.Cancel;
            _cancel.SetBounds(Pad + TextW - _cancel.Width, y, _cancel.Width, 30);
            _cancel.Click += delegate { _cancelled = true; };
            CancelButton = _cancel;
            _continue = MakeButton("Continue");
            _continue.SetBounds(_cancel.Left - 8 - _continue.Width, y, _continue.Width, 30);
            _continue.Visible = false;   // until it is ready while another program is in front
            _continue.Click += delegate { Launch(); };
            y += 30 + Pad;

            ClientSize = new Size(TextW + 2 * Pad, y);
        }

        // For the test harness: the texts and buttons, and the ready state.
        internal Label[] Texts { get { return new Label[] { _text, _next }; } }
        internal Button CancelBox { get { return _cancel; } }
        internal Button ContinueBox { get { return _continue; } }
        internal void ShowReadyForTest() { ShowReady(); }
        internal bool IsReady { get; private set; }

        private Button MakeButton(string english)
        {
            Button b = new Button();
            b.Text = Lang.T(english);
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = Theme.ButtonBack;
            b.ForeColor = Theme.Text;
            b.FlatAppearance.BorderColor = Theme.Border;
            b.Width = Math.Max(100, TextRenderer.MeasureText(b.Text, Font).Width + 24);
            Controls.Add(b);
            return b;
        }

        // A label tall enough for either of its two texts (the first shown now, the second once ready).
        private Label Wrapped(string english, string readyEnglish, Color color, ref int y)
        {
            Label l = new Label();
            l.UseMnemonic = false;
            l.Text = Lang.T(english);
            l.Tag = Lang.T(readyEnglish);
            l.ForeColor = color;
            int h = 0;
            foreach (string t in new string[] { l.Text, (string)l.Tag })
                h = Math.Max(h, TextRenderer.MeasureText(t, Font, new Size(TextW, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height);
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
                Func<bool> stop = delegate { return _cancelled; };
                lock (FetchLock)
                {
                    string dir = TempIpc.SetupDownloadDir();
                    ok = dir != null;
                    if (ok && _needZip && !_cancelled) { zip = TempIpc.DownloadLhmZipAsUser(dir, stop); ok = zip != null; }
                    if (ok && _needDriver && !_cancelled) { installer = PawnIoSetup.DownloadInstallerAsUser(dir, stop); ok = installer != null; }
                }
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
            if (!ok || Fetched == null) { DialogResult = DialogResult.OK; return; }
            bool inFront = false;
            try { inFront = GetForegroundWindow() == Handle; }
            catch { }
            if (inFront) Launch();
            else ShowReady();
        }

        // Ready while another program is in front: the prompt waits for a click on Continue.
        private void ShowReady()
        {
            IsReady = true;
            _text.Text = (string)_text.Tag;
            _next.Text = (string)_next.Tag;
            _bar.Visible = false;
            _continue.Visible = true;
            AcceptButton = _continue;
            if (!IsHandleCreated) return;
            try
            {
                FlashInfo f = new FlashInfo();
                f.cbSize = Marshal.SizeOf(typeof(FlashInfo));
                f.hwnd = Handle;
                f.dwFlags = FlashAll | FlashUntilForeground;
                FlashWindowEx(ref f);
            }
            catch { }
        }

        // The prompt (Fetched), from this window while it is in front, then the window closes.
        private void Launch()
        {
            if (_cancelled || IsDisposed) return;
            _continue.Enabled = false;
            if (Fetched != null)
            {
                try { Fetched(); }
                catch (Exception ex) { Log.Write("setup after downloads", ex); }
            }
            DialogResult = DialogResult.OK;   // closes it
        }
    }
}
