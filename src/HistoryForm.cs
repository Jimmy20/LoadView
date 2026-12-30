using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LoadView
{
    // The history of one reading (see HistoryRecorder): the last hour, day, week or month as a graph in
    // the overlay's colours, its lowest, average and highest, and under the mouse what it was at that
    // time and which apps were busiest. Opened by a click on a graph or History... in the menu; one at a
    // time, Esc closes it. Drag across the graph to zoom in, right-click to go back out; ◀ ▶ step through
    // time by a whole range ("yesterday"). Copy puts every reading of the time shown on the clipboard, for
    // a spreadsheet's cells; Save as CSV... writes it to a file.
    //
    // Laid out from the font's size rather than in fixed pixels, and the font follows the monitor the
    // window is on, so it reads the same at any scaling.
    internal sealed class HistoryForm : Form
    {
        private const int WM_DPICHANGED = 0x02E0;
        [DllImport("user32.dll")] private static extern int GetDpiForWindow(IntPtr hwnd);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int left, top, right, bottom; }

        // The ranges: an hour, a day, a week, a month, and three months when that much is kept.
        internal static readonly long[] Ranges = { 3600, 86400, 7 * 86400L, 30 * 86400L, 90 * 86400L };

        private readonly HistoryRecorder _rec;
        private Settings _st;
        private readonly Func<DateTime> _clock;
        internal TimeZoneInfo Zone = TimeZoneInfo.Local;

        private readonly ComboBox _views = new ComboBox();
        private readonly List<HistoryView> _offered = new List<HistoryView>();
        private readonly Button[] _rangeBtn = new Button[Ranges.Length];
        private readonly Button _back = new Button(), _fwd = new Button(), _copy = new Button(), _save = new Button();
        private readonly Label _stats = new Label(), _note = new Label();
        private readonly HistoryGraph _graph = new HistoryGraph();
        private readonly ToolTip _tips = new ToolTip();
        private bool _filling;   // the chooser is being filled: not a choice

        private HistoryView _view = HistoryView.All[0];
        private int _range = 1;              // the range button that is lit; -1 while zoomed in
        private long _span = Ranges[1];      // how much time the graph shows
        private bool _follow = true;         // the right edge is now, and moves with it
        private long _from, _to;
        private readonly Stack<long[]> _zooms = new Stack<long[]>();   // { from, to, span, range, follow } to go back to
        private bool _ready;                 // shown: from here on changes read the history again
        private bool _laying;

        // What is on screen, read at _readAt.
        internal List<HistoryRecord> Records = new List<HistoryRecord>();
        internal int Tier;
        private DateTime _readAt = DateTime.MinValue;
        private int _readVersion = -1, _readEpoch = -1, _readConfig = -1;
        private string _noteText = "";

        private int _dpi;   // what the font was made for; 0 = the system's
        private static int _systemDpi;

        public HistoryForm(HistoryRecorder rec, Settings st, Func<DateTime> clock)
        {
            _rec = rec;
            _st = st;
            _clock = clock ?? delegate { return DateTime.UtcNow; };

            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            Font = MakeFont(9f);

            _views.DropDownStyle = ComboBoxStyle.DropDownList;
            _views.FlatStyle = FlatStyle.Flat;
            _views.SelectedIndexChanged += delegate
            {
                if (_filling || _views.SelectedIndex < 0 || _views.SelectedIndex >= _offered.Count) return;
                _view = _offered[_views.SelectedIndex];
                Reload(true);
            };
            Controls.Add(_views);
            for (int i = 0; i < Ranges.Length; i++)
            {
                int idx = i;
                Button b = new Button();
                b.Click += delegate { SetRange(idx); };
                _rangeBtn[i] = b;
                Controls.Add(b);
            }
            _back.Text = "◀";
            _fwd.Text = "▶";
            _back.Click += delegate { Step(-1); };
            _fwd.Click += delegate { Step(1); };
            _copy.Click += delegate { CopyTable(); };
            _save.Click += delegate { SaveCsv(); };
            Controls.Add(_back);
            Controls.Add(_fwd);
            Controls.Add(_copy);
            Controls.Add(_save);
            _stats.UseMnemonic = false;
            _note.UseMnemonic = false;
            _note.AutoEllipsis = true;
            Controls.Add(_stats);
            Controls.Add(_note);
            _graph.ZoomRequested += ZoomTo;
            _graph.ZoomOut += delegate { ZoomBack(); };
            Controls.Add(_graph);

            ApplySettings(st);
        }

        // The window's starting point: which reading, and from when on (the day by default).
        public void Start(string key, int range)
        {
            _view = HistoryView.For(key);
            if (range >= 0 && range < Ranges.Length) { _range = range; _span = Ranges[range]; }
            _ready = true;
            FillViews();
            LayoutAll();
            Reload(true);
        }

        // The settings the overlay runs with: colours, units, theme, language. Called again when they
        // change while the window is open.
        public void ApplySettings(Settings st)
        {
            _st = st;
            BackColor = Theme.DialogBack;
            ForeColor = Theme.Text;
            foreach (Button b in Buttons()) Style(b);
            _views.BackColor = Theme.FieldBack;
            _views.ForeColor = Theme.Text;
            _stats.ForeColor = Theme.Text;
            Relabel();
            if (!_ready) return;
            // What is recorded or kept changed: read again. Anything else tried in the Settings dialog -
            // colours, units, the theme - only shows what was read another way.
            if (_rec.ConfigVersion != _readConfig || _rec.Epoch != _readEpoch) Reload(_follow);
            else ShowRecords(HistoryCodec.Unix(_clock()));
        }

        private IEnumerable<Button> Buttons()
        {
            foreach (Button b in _rangeBtn) yield return b;
            yield return _back;
            yield return _fwd;
            yield return _copy;
            yield return _save;
        }

        private void Relabel()
        {
            for (int i = 0; i < Ranges.Length; i++) _rangeBtn[i].Text = RangeName(i);
            _copy.Text = Lang.T("Copy");
            _save.Text = Lang.T("Save as CSV...");
            _tips.SetToolTip(_back, Lang.T("Earlier"));
            _tips.SetToolTip(_fwd, Lang.T("Later"));
            _tips.SetToolTip(_copy, Lang.T("Copies every reading of the time shown, one row per period: pasted into a spreadsheet it fills the cells."));
            _tips.SetToolTip(_save, Lang.T("Saves every reading of the time shown as a CSV file, one row per period."));
            _graph.Names = Lang.DayCulture(DayLanguage.App);
            if (_ready) FillViews();
            LayoutAll();
        }

        internal static string RangeName(int i)
        {
            long s = Ranges[i];
            return s < 86400 ? Lang.F("{0} h", s / 3600) : (s == 86400 ? Lang.F("{0} h", 24) : Lang.F("{0} d", s / 86400));
        }

        // The readings there is anything of within the days kept, and the one asked for in any case.
        private void FillViews()
        {
            bool[] has = _rec.Recorded(HistoryCodec.Unix(_clock()));
            _filling = true;
            try
            {
                _offered.Clear();
                _views.Items.Clear();
                foreach (HistoryView v in HistoryView.All)
                {
                    bool any = false;
                    foreach (int c in v.Channels) if (has[c]) any = true;
                    if (!any && v != _view) continue;
                    _offered.Add(v);
                    _views.Items.Add(v.Name);
                }
                _views.SelectedIndex = Math.Max(0, _offered.IndexOf(_view));
            }
            finally { _filling = false; }
        }

        // Shows a reading: the one a click on its graph asked for, over the same time.
        public void ShowView(string key)
        {
            _view = HistoryView.For(key);
            FillViews();
            LayoutAll();
            Reload(_follow);
        }

        internal HistoryView View { get { return _view; } }
        internal long From { get { return _from; } }
        internal long To { get { return _to; } }
        internal HistoryGraph Graph { get { return _graph; } }
        internal string StatsText { get { return _stats.Text; } }

        internal void SetRange(int i)
        {
            _zooms.Clear();
            _range = i;
            _span = Ranges[i];
            _follow = true;
            Reload(true);
        }

        // ◀ ▶: a whole range earlier or later (the day before, the week before); forward as far as now,
        // where it follows the time again.
        internal void Step(int dir)
        {
            long now = HistoryCodec.Unix(_clock());
            long to = _to + dir * _span;
            if (to >= now) { _follow = true; Reload(true); return; }
            _follow = false;
            _from = to - _span;
            _to = to;
            Reload(false);
        }

        internal void ZoomTo(long a, long b)
        {
            long min = MinSpan(a);
            if (b - a < min) { long mid = a + (b - a) / 2; a = mid - min / 2; b = a + min; }
            _zooms.Push(new long[] { _from, _to, _span, _range, _follow ? 1 : 0 });
            _range = -1;
            _span = b - a;
            _follow = false;
            _from = a;
            _to = b;
            Reload(false);
        }

        internal void ZoomBack()
        {
            if (_zooms.Count == 0) return;
            long[] z = _zooms.Pop();
            _from = z[0]; _to = z[1]; _span = z[2]; _range = (int)z[3]; _follow = z[4] != 0;
            Reload(_follow);
        }

        // As close as a zoom goes: ten minutes where there is 10-second detail, an hour of minutes, six
        // hours of quarter hours.
        private long MinSpan(long from)
        {
            int tier = _rec.TierFor(from, HistoryCodec.Unix(_clock()));
            return tier == 0 ? 600 : (tier == 1 ? 3600 : 6 * 3600);
        }

        // Every tick of the overlay: while the window follows the time, it reads again once the ring it
        // shows has a new period (every 10 s for the last hour, every minute for a day) - only the newest
        // few periods, unless what was read may have gone meanwhile (deleted, a new file).
        public void LiveTick(DateTime utc)
        {
            if (IsDisposed) return;
            // Deleted, or a new file: what is shown may be gone - read again, looking back as well.
            if (_rec.Epoch != _readEpoch) { Reload(_follow); return; }
            if (!_follow) return;
            double since = (utc - _readAt).TotalSeconds;
            if (since < 0) Reload(true);
            else if (since >= HistoryStore.Period[Tier] || _rec.Version != _readVersion) Reload(true, true);
        }

        private void Reload(bool now) { Reload(now, false); }

        // Reads the history for the range and shows it. now: the range ends now (following). tail: only the
        // last periods are read again (two of them, the one under way and the one before), and joined to
        // what is already there.
        private void Reload(bool now, bool tail)
        {
            DateTime utc = _clock();
            long t = HistoryCodec.Unix(utc);
            // A range longer than what is kept: the longest that is.
            if (_range >= RangesShown()) { _range = RangesShown() - 1; _span = Ranges[_range]; }
            if (_follow || now)
            {
                _follow = true;
                _to = t;
                _from = t - _span;
            }
            int tier = _rec.TierFor(_from, t);
            int period = HistoryStore.Period[tier];
            if (tail && tier == Tier && Records.Count > 0)
            {
                long since = Records[Records.Count - 1].Stamp - period;
                List<HistoryRecord> fresh = _rec.Read(tier, since, _to);
                Records.RemoveAll(delegate(HistoryRecord r) { return r.Stamp >= since || r.Stamp < _from - period; });
                Records.AddRange(fresh);
            }
            else Records = _rec.Read(tier, _from, _to);
            Tier = tier;
            _readAt = utc;
            _readVersion = _rec.Version;
            _readEpoch = _rec.Epoch;
            _readConfig = _rec.ConfigVersion;
            ShowRecords(t);
        }

        // What was read, shown: the points, the scale, the figures, the title, the buttons.
        private void ShowRecords(long t)
        {
            int period = HistoryStore.Period[Tier];
            int w = Math.Max(1, _graph.PlotWidth());
            List<HistoryPoint> pts = HistoryMath.Points(Records, period, _from, _to, w);
            double peak = double.NaN;
            int shown = 0;   // points with this reading in them: the others are other readings' periods
            foreach (HistoryPoint p in pts)
            {
                bool any = false;
                foreach (int c in _view.Channels)
                    if (p.Rec.Has(c))
                    {
                        any = true;
                        double a = _view.ToAxis(p.Rec.Max[c], _st);
                        if (double.IsNaN(peak) || a > peak) peak = a;
                    }
                if (any) shown++;
            }
            _graph.Set(_view, _st, Zone, _from, _to, period, pts, _view.AxisMax(peak, _st), EmptyText(shown));
            _stats.Text = StatsFor(period);
            Text = Lang.F("LoadView history — {0}", _view.Name);
            UpdateButtons(t);
            ShowNote();
        }

        private string EmptyText(int points)
        {
            if (points > 0) return null;
            if (!_rec.On) return Lang.T("History is switched off (Settings, History).");
            bool wanted = false;
            foreach (int c in _view.Channels) if (_rec.Wants(HistoryCh.Item(c))) wanted = true;
            if (!wanted) return Lang.T("Not recorded: switched off in Settings, History.");
            if (_rec.ClockBehind) return _rec.Status();
            return Lang.T("Nothing recorded for this time.");
        }

        // "Average 18% · highest 100% · lowest 2%" for each series, then the range, how much of it was
        // recorded and the busiest app.
        private string StatsFor(int period)
        {
            List<string> lines = new List<string>();
            for (int i = 0; i < _view.Channels.Length; i++)
            {
                HistoryStat s = HistoryMath.Stat(Records, _view.Channels[i]);
                string mark = _view.SeriesMark(i);
                string text = s.Any
                    ? Lang.F("average {0} · highest {1} · lowest {2}", _view.Text(s.Avg, _st), _view.Text(s.Max, _st), _view.Text(s.Min, _st))
                    : Lang.T("nothing recorded");
                lines.Add((mark.Length > 0 ? mark + "  " : "") + Capital(text));
            }
            CultureInfo names = Lang.DayCulture(DayLanguage.App);
            string range = HistoryMath.Local(_from, Zone).ToString("ddd d.M. HH:mm", names) + " – "
                + (_follow ? Lang.T("now") : HistoryMath.Local(_to, Zone).ToString("ddd d.M. HH:mm", names));
            List<string> last = new List<string>();
            last.Add(range);
            last.Add(Lang.F("recorded {0} of {1}", HistoryMath.Span(HistoryMath.Watched(Records, period, _from, _to)),
                HistoryMath.Span(_to - _from)));
            string busiest = HistoryMath.Busiest(Records, _view.TopKind);
            if (busiest != null) last.Add(Lang.F(BusiestFormat(_view.TopKind), busiest));
            lines.Add(string.Join("  ·  ", last.ToArray()));
            return string.Join(Environment.NewLine, lines.ToArray());
        }

        internal static string BusiestFormat(int kind)
        {
            return kind == HistoryCh.TopRam ? "most memory: {0}" : (kind == HistoryCh.TopDisk ? "most disk: {0}" : "most CPU: {0}");
        }

        // What a POWER figure was of, for the hover: the chips, the chips and the estimate for the rest, or
        // a laptop's battery drain.
        internal static string PowerOf(int kind)
        {
            switch (kind)
            {
                case HistoryCh.PowerChips: return Lang.T("CPU and graphics, as measured");
                case HistoryCh.PowerEstimated: return Lang.T("whole PC, estimated");
                case HistoryCh.PowerBattery: return Lang.T("whole PC, from the battery's drain");
            }
            return null;
        }

        private static string Capital(string s)
        {
            return string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0], CultureInfo.InvariantCulture) + s.Substring(1);
        }

        // The ranges no longer than the days kept: a week with 7, a month with 30, three with 90.
        private int RangesShown()
        {
            int n = 0;
            while (n < Ranges.Length && Ranges[n] <= _rec.Days * 86400L) n++;
            return Math.Max(1, n);
        }

        private void UpdateButtons(long now)
        {
            int shown = RangesShown();
            for (int i = 0; i < Ranges.Length; i++)
            {
                _rangeBtn[i].Visible = i < shown;
                bool on = i == _range;
                _rangeBtn[i].BackColor = on ? Theme.Accent : Theme.ButtonBack;
                _rangeBtn[i].ForeColor = on ? Color.White : Theme.Text;
            }
            _fwd.Enabled = !_follow;
            _back.Enabled = _from > now - HistoryStore.Retention(2, _rec.Days);
        }

        // On the clipboard twice: as text with tabs, which a spreadsheet pastes into its cells, and as CSV
        // for whatever asks for that format.
        private void CopyTable()
        {
            try
            {
                DataObject d = new DataObject();
                d.SetData(DataFormats.UnicodeText, HistoryMath.Table(Records, Zone, true));
                d.SetData(DataFormats.CommaSeparatedValue,
                    new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(HistoryMath.Table(Records, Zone, false))));
                Clipboard.SetDataObject(d, true);
                SetNote(Lang.F("Copied {0} rows.", Records.Count));
            }
            catch (Exception ex)
            {
                Log.Write("history: clipboard", ex);
                SetNote(Lang.T("The clipboard is busy. Try again."));
            }
        }

        // Asks where to save (a file dialog); the checks put their own answer in instead.
        internal Func<string, string> AskSavePath;

        private void SaveCsv()
        {
            DateTime a = HistoryMath.Local(_from, Zone);
            string suggested = "LoadView-" + _view.Key + "-" + a.ToString("yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture) + ".csv";
            string path = AskSavePath != null ? AskSavePath(suggested) : AskPath(suggested);
            if (path == null) return;
            SaveCsvTo(path);
        }

        private string AskPath(string suggested)
        {
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.FileName = suggested;
                d.DefaultExt = "csv";
                d.Filter = "CSV (*.csv)|*.csv";
                d.OverwritePrompt = true;
                return d.ShowDialog(this) == DialogResult.OK ? d.FileName : null;
            }
        }

        // UTF-8 with its mark, so a spreadsheet reads the apps' names right whatever their letters.
        internal bool SaveCsvTo(string path)
        {
            try
            {
                System.IO.File.WriteAllText(path, HistoryMath.Table(Records, Zone, false), new System.Text.UTF8Encoding(true));
                SetNote(Lang.F("Saved {0} rows.", Records.Count));
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("history: saving CSV", ex);
                SetNote(Lang.F("Could not save: {0}", ex.Message));
                return false;
            }
        }

        private void SetNote(string s)
        {
            _noteText = s;
            ShowNote();
        }

        // The line under the graph: what was just done, or how to use the graph - or, while the clock keeps
        // anything from being recorded, that (the whole story is under Settings, History).
        private void ShowNote()
        {
            bool clock = string.IsNullOrEmpty(_noteText) && _rec.ClockBehind;
            _note.Text = !string.IsNullOrEmpty(_noteText) ? _noteText
                : (clock ? Lang.T("Not recording now: the clock is earlier than the newest record (see Settings, History).") : Hint());
            _note.ForeColor = clock ? Theme.Alert : Theme.Dim;
        }

        private static string Hint()
        {
            return Lang.T("Drag across the graph to zoom in, right-click to zoom out. A gap: LoadView was not running or the PC was asleep.");
        }

        // ---------- layout ----------

        private static void Style(Button b)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = Theme.ButtonBack;
            b.ForeColor = Theme.Text;
            b.FlatAppearance.BorderColor = Theme.Border;
            b.UseMnemonic = false;
        }

        private int Unit() { return TextRenderer.MeasureText("Ag", Font).Height; }

        // Rows from the font's height: the choices on top, the figures under them, the graph, a hint.
        private void LayoutAll()
        {
            if (_laying) return;
            _laying = true;
            try
            {
                int u = Unit(), pad = u * 2 / 3, bh = u + u / 2 + 4, gap = Math.Max(4, u / 3);
                int x = pad, y = pad;
                int widest = 0;
                foreach (object o in _views.Items) widest = Math.Max(widest, TextRenderer.MeasureText(o.ToString(), Font).Width);
                _views.SetBounds(x, y + Math.Max(0, (bh - _views.Height) / 2), widest + u * 2 + 8, _views.Height);
                x = _views.Right + gap * 2;
                int shown = RangesShown();
                for (int i = 0; i < _rangeBtn.Length; i++)
                {
                    Button b = _rangeBtn[i];
                    b.SetBounds(x, y, TextRenderer.MeasureText(b.Text, Font).Width + u, bh);
                    if (i < shown) x = b.Right + 2;
                }
                x += gap * 2;
                _back.SetBounds(x, y, bh + 4, bh);
                _fwd.SetBounds(_back.Right + 2, y, bh + 4, bh);
                int cw = TextRenderer.MeasureText(_copy.Text, Font).Width + u;
                int sw = TextRenderer.MeasureText(_save.Text, Font).Width + u;
                int rowW = _fwd.Right + gap * 2 + cw + 2 + sw + pad;
                _save.SetBounds(Math.Max(_fwd.Right + gap * 2 + cw + 2, ClientSize.Width - pad - sw), y, sw, bh);
                _copy.SetBounds(_save.Left - 2 - cw, y, cw, bh);
                y += bh + pad / 2;
                // A line per series and one for the range, with room for that one to wrap once.
                int lines = _view.Channels.Length + 2;
                _stats.SetBounds(pad, y, Math.Max(10, ClientSize.Width - 2 * pad), lines * u + 2);
                y = _stats.Bottom + pad / 2;
                int noteH = u + 4;
                _note.SetBounds(pad, ClientSize.Height - pad / 2 - noteH, Math.Max(10, ClientSize.Width - 2 * pad), noteH);
                _graph.SetBounds(pad, y, Math.Max(10, ClientSize.Width - 2 * pad), Math.Max(u * 4, _note.Top - pad / 2 - y));
                ShowNote();
                MinimumSize = SizeFromClientSize(new Size(rowW, u * 22));
            }
            finally { _laying = false; }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutAll();
            if (_ready) RepointOnly();
        }

        // A new width puts a different number of periods under each pixel: the points again, no new read.
        private void RepointOnly()
        {
            int period = HistoryStore.Period[Tier];
            List<HistoryPoint> pts = HistoryMath.Points(Records, period, _from, _to, Math.Max(1, _graph.PlotWidth()));
            _graph.Repoint(pts);
        }

        // Where it opens: beside the overlay if there is room on its screen, else over the middle of it -
        // or of the screen with the mouse, with the overlay hidden. The window is made there first, so its
        // font is the size that monitor needs before anything is measured.
        public void PlaceNear(Rectangle overlay, bool overlayShown)
        {
            Screen sc = overlayShown ? Screen.FromRectangle(overlay) : Screen.FromPoint(Cursor.Position);
            Rectangle wa = sc.WorkingArea;
            Location = new Point(wa.Left + wa.Width / 4, wa.Top + wa.Height / 4);
            if (!IsHandleCreated) CreateHandle();
            int u = Unit();
            Size sz = new Size(Math.Min(wa.Width - 20, u * 52), Math.Min(wa.Height - 20, u * 30));
            Size = sz;
            Point at;
            if (overlayShown && overlay.Left - wa.Left >= sz.Width + 8)
                at = new Point(overlay.Left - sz.Width - 8, overlay.Top);
            else if (overlayShown && wa.Right - overlay.Right >= sz.Width + 8)
                at = new Point(overlay.Right + 8, overlay.Top);
            else at = new Point(wa.Left + (wa.Width - sz.Width) / 2, wa.Top + (wa.Height - sz.Height) / 2);
            at.X = Math.Max(wa.Left, Math.Min(at.X, wa.Right - sz.Width));
            at.Y = Math.Max(wa.Top, Math.Min(at.Y, wa.Bottom - sz.Height));
            Location = at;
        }

        // ---------- DPI ----------

        private static int SystemDpi()
        {
            if (_systemDpi == 0)
            {
                try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) _systemDpi = (int)Math.Round(g.DpiY); }
                catch { _systemDpi = 96; }
            }
            return _systemDpi;
        }

        // Points are measured at the system's DPI however the monitor is scaled (this is a per-monitor
        // aware program): the font is made to match the monitor the window is on. Every control in the
        // window takes the window's font (none is given one of its own), so they all follow it.
        internal void ApplyDpi(int dpi)
        {
            if (dpi <= 0) dpi = SystemDpi();
            if (dpi == _dpi) return;
            _dpi = dpi;
            float size = 9f * dpi / SystemDpi();
            if (Math.Abs(size - Font.Size) < 0.01f) return;
            Font = MakeFont(size);
            LayoutAll();
            if (_ready) RepointOnly();
        }

        // The window's fonts, kept until it is disposed: a control may still hold the one before a DPI
        // change (WinForms compares fonts by size and name, not by which object, and keeps its own if
        // they look alike), and a font disposed under a control is a crash the next time it draws.
        private readonly List<Font> _fonts = new List<Font>();

        private Font MakeFont(float size)
        {
            Font f = new Font("Segoe UI", size);
            _fonts.Add(f);
            return f;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dpi = 0;
            try { dpi = GetDpiForWindow(Handle); } catch { }   // Windows 10 1607 and later
            if (dpi > 0) ApplyDpi(dpi);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DPICHANGED)
            {
                int dpi = m.WParam.ToInt32() & 0xFFFF;
                RECT r = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
                ApplyDpi(dpi);
                Bounds = Rectangle.FromLTRB(r.left, r.top, r.right, r.bottom);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        // ---------- keys ----------

        // Esc closes, ← → step through time, Backspace zooms back out, Ctrl+C copies - except where the
        // reading chooser needs the key itself (its arrows, Esc on its open list).
        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            bool chooser = _views.Focused || _views.DroppedDown;
            switch (keys)
            {
                case Keys.Escape: if (_views.DroppedDown) break; Close(); return true;
                case Keys.Left: if (chooser) break; if (_back.Enabled) Step(-1); return true;
                case Keys.Right: if (chooser) break; if (_fwd.Enabled) Step(1); return true;
                case Keys.Control | Keys.C: CopyTable(); return true;
                case Keys.Control | Keys.S: SaveCsv(); return true;
                case Keys.Back: ZoomBack(); return true;
            }
            return base.ProcessCmdKey(ref msg, keys);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _tips.Dispose();
                foreach (Font f in _fonts) f.Dispose();   // after the controls that used them
                _fonts.Clear();
            }
        }
    }

    // The graph in the history window, drawn like the overlay's: the average as a filled area under a
    // line, the peaks as a paler band above it, a second series (upload, writes) as lines. Where nothing
    // was recorded it is blank - no line is drawn across a gap, nor across a change in what POWER measures.
    //
    // All but the mouse's part is drawn once into a picture kept for the next paints - again only when the
    // data, the size, the font or the theme changes - so moving the mouse over a week of minutes only
    // puts that picture back and draws the line and the box, and only where they were and are.
    internal sealed class HistoryGraph : Control
    {
        public event Action<long, long> ZoomRequested;
        public event EventHandler ZoomOut;

        internal CultureInfo Names = CultureInfo.InvariantCulture;
        private HistoryView _view = HistoryView.All[0];
        private Settings _st = new Settings();
        private TimeZoneInfo _zone = TimeZoneInfo.Local;
        private long _from, _to = 1;
        private int _period = 60;
        private List<HistoryPoint> _pts = new List<HistoryPoint>();
        private double _top = 100;
        private string _empty;
        private Font _bold;

        private Bitmap _cache;            // everything but the mouse's line, box and selection
        private bool _cacheDark;
        private int _hover = -1;
        private Rectangle _hoverArea;     // where the line and the box are now: put back when they move
        private Point _mouse;
        private bool _selecting;
        private int _selA, _selB;

        // Where the last paint put things, for the checks.
        internal Rectangle LastPlot { get; private set; }
        internal Rectangle LastBox { get; private set; }
        internal int Hovered { get { return _hover; } }
        internal List<HistoryPoint> Points { get { return _pts; } }
        internal int CacheBuilds { get; private set; }

        public HistoryGraph()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public void Set(HistoryView view, Settings st, TimeZoneInfo zone, long from, long to, int period,
            List<HistoryPoint> pts, double top, string empty)
        {
            _view = view; _st = st; _zone = zone; _from = from; _to = Math.Max(from + 1, to); _period = period;
            _pts = pts; _top = top; _empty = empty;
            _hover = -1;
            Redraw();
        }

        public void Repoint(List<HistoryPoint> pts)
        {
            _pts = pts;
            _hover = -1;
            Redraw();
        }

        // The data or its look changed: the picture is made again at the next paint.
        private void Redraw()
        {
            DropCache();
            _hoverArea = Rectangle.Empty;
            Invalidate();
        }

        private void DropCache()
        {
            if (_cache != null) { _cache.Dispose(); _cache = null; }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            DropCache();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (_bold != null) { _bold.Dispose(); _bold = null; }
            DropCache();
        }

        private Font Bold()
        {
            if (_bold == null) _bold = new Font(Font, FontStyle.Bold);
            return _bold;
        }

        private int U() { return TextRenderer.MeasureText("Ag", Font).Height; }

        // The plot area: room on the left for the scale's labels, under it for the times.
        private Rectangle Plot()
        {
            int u = U();
            int lw = 0;
            foreach (double f in new double[] { 1, 0.5, 0 })
                lw = Math.Max(lw, TextRenderer.MeasureText(_view.AxisText(_top * f, _st), Font).Width);
            int left = lw + u / 2, top = u / 2 + 2, bottom = u + u / 2;
            return new Rectangle(left, top, Math.Max(1, Width - left - u / 2), Math.Max(1, Height - top - bottom));
        }

        public int PlotWidth() { return Plot().Width; }

        private float X(long t, Rectangle p)
        {
            return p.Left + (float)((double)(t - _from) / (_to - _from) * (p.Width - 1));
        }

        private long T(float x, Rectangle p)
        {
            return _from + (long)Math.Round((x - p.Left) / Math.Max(1.0, p.Width - 1) * (_to - _from));
        }

        private float Y(double raw, Rectangle p)
        {
            double f = _top > 0 ? _view.ToAxis(raw, _st) / _top : 0;
            if (f < 0) f = 0; else if (f > 1) f = 1;
            return p.Bottom - 1 - (float)(f * (p.Height - 2));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle p = Plot();
            LastPlot = p;
            LastBox = Rectangle.Empty;
            if (Width <= 0 || Height <= 0) return;
            if (_cache == null || _cache.Width != Width || _cache.Height != Height || _cacheDark != Theme.IsDark)
            {
                DropCache();
                // Drawn without alpha - GDI's text would come out see-through in a picture with it - then kept
                // in the format the screen's buffer has, which is what makes putting it back cheap.
                using (Bitmap still = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                {
                    using (Graphics cg = Graphics.FromImage(still)) DrawStill(cg, p);
                    _cache = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (Graphics cg = Graphics.FromImage(_cache)) cg.DrawImageUnscaled(still, 0, 0);
                }
                _cacheDark = Theme.IsDark;
                CacheBuilds++;
            }
            g.DrawImageUnscaled(_cache, 0, 0);

            if (_selecting && _selA != _selB)
            {
                int a = Math.Max(p.Left, Math.Min(_selA, _selB)), b = Math.Min(p.Right, Math.Max(_selA, _selB));
                using (SolidBrush sel = new SolidBrush(Color.FromArgb(60, Theme.Accent))) g.FillRectangle(sel, a, p.Top, b - a, p.Height);
            }
            else if (_hover >= 0 && _hover < _pts.Count) DrawHover(g, p, _pts[_hover]);
        }

        // The grid, the times, the scale and the series.
        private void DrawStill(Graphics g, Rectangle p)
        {
            g.Clear(Theme.PanelBack);
            int u = U();
            using (Pen grid = new Pen(Theme.Grid))
            {
                for (int i = 1; i < 4; i++) g.DrawLine(grid, p.Left, p.Top + p.Height * i / 4, p.Right - 1, p.Top + p.Height * i / 4);
                List<HistoryTick> ticks = HistoryMath.Ticks(_from, _to, p.Width, MaxLabel(g) + u, _zone, Names);
                foreach (HistoryTick t in ticks)
                {
                    int x = (int)X(t.At, p);
                    g.DrawLine(grid, x, p.Top, x, p.Bottom - 1);
                    int w = TextRenderer.MeasureText(g, t.Label, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
                    int lx = Math.Max(0, Math.Min(Width - w, x - w / 2));
                    TextRenderer.DrawText(g, t.Label, Font, new Point(lx, p.Bottom + 3), t.Day ? Theme.Text : Theme.Dim,
                        TextFormatFlags.NoPadding);
                }
                g.DrawRectangle(grid, p.Left, p.Top, p.Width - 1, p.Height - 1);
            }
            foreach (double f in new double[] { 1, 0.5, 0 })
            {
                string s = _view.AxisText(_top * f, _st);
                int w = TextRenderer.MeasureText(g, s, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
                int y = p.Bottom - 1 - (int)(f * (p.Height - 2)) - Font.Height / 2;
                TextRenderer.DrawText(g, s, Font, new Point(p.Left - u / 4 - w, Math.Max(0, y)), Theme.Dim, TextFormatFlags.NoPadding);
            }

            if (_empty != null)
            {
                if (_empty.Length > 0)
                    TextRenderer.DrawText(g, _empty, Font, p, Theme.Dim,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            GraphicsState saved = g.Save();
            g.SetClip(p);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color[] colors = _view.Colors(_st);
            for (int s = 0; s < _view.Channels.Length; s++) DrawSeries(g, p, _view.Channels[s], colors[s], s == 0);
            g.Restore(saved);
        }

        private int MaxLabel(Graphics g)
        {
            DateTime d = new DateTime(2026, 12, 28, 23, 59, 0);
            return Math.Max(TextRenderer.MeasureText(g, d.ToString("ddd d.M.", Names), Font).Width,
                TextRenderer.MeasureText(g, "00:00", Font).Width);
        }

        // One reading: each stretch without a gap on its own, from the start of its first period to the
        // end of its last, through the middle of each.
        private void DrawSeries(Graphics g, Rectangle p, int ch, Color color, bool filled)
        {
            int i = 0;
            using (Pen line = new Pen(color, Math.Max(1.5f, Font.Height / 10f)))
            using (Pen peak = new Pen(Color.FromArgb(150, color), 1f))
            using (SolidBrush area = new SolidBrush(Color.FromArgb(85, color)))
            using (SolidBrush band = new SolidBrush(Color.FromArgb(45, color)))
                while (i < _pts.Count)
                {
                    if (!_pts[i].Rec.Has(ch)) { i++; continue; }
                    int n = 1;
                    while (i + n < _pts.Count && _pts[i + n].Rec.Has(ch) && _pts[i + n].Start == _pts[i + n - 1].End
                           && !(ch == HistoryCh.Power && OtherKind(_pts[i + n - 1].Rec, _pts[i + n].Rec))) n++;
                    PointF[] avg = new PointF[n + 2], max = new PointF[n + 2];
                    for (int k = 0; k < n; k++)
                    {
                        HistoryPoint q = _pts[i + k];
                        float x = X(q.Start + (q.End - q.Start) / 2, p);
                        avg[k + 1] = new PointF(x, Y(q.Rec.Avg[ch], p));
                        max[k + 1] = new PointF(x, Y(q.Rec.Max[ch], p));
                    }
                    avg[0] = new PointF(X(_pts[i].Start, p), avg[1].Y);
                    max[0] = new PointF(avg[0].X, max[1].Y);
                    avg[n + 1] = new PointF(X(_pts[i + n - 1].End, p), avg[n].Y);
                    max[n + 1] = new PointF(avg[n + 1].X, max[n].Y);
                    if (filled)
                    {
                        // The band between the average and the peaks, then the area under the average.
                        PointF[] b = new PointF[2 * (n + 2)];
                        for (int k = 0; k < n + 2; k++) { b[k] = max[k]; b[2 * (n + 2) - 1 - k] = avg[k]; }
                        // With a point every pixel or two, smoothing the areas' edges shows nothing and costs most
                        // of the drawing; the lines on top keep it.
                        SmoothingMode was = g.SmoothingMode;
                        if (n * 2 > p.Width) g.SmoothingMode = SmoothingMode.None;
                        g.FillPolygon(band, b);
                        PointF[] a = new PointF[n + 4];
                        Array.Copy(avg, a, n + 2);
                        a[n + 2] = new PointF(avg[n + 1].X, p.Bottom - 1);
                        a[n + 3] = new PointF(avg[0].X, p.Bottom - 1);
                        g.FillPolygon(area, a);
                        g.SmoothingMode = was;
                    }
                    else g.DrawLines(peak, max);
                    g.DrawLines(line, avg);
                    i += n;
                }
        }

        // Plugged in or unplugged: the chips' figure and the battery's drain are not one line.
        private static bool OtherKind(HistoryRecord a, HistoryRecord b)
        {
            return a.PowerKind != b.PowerKind && a.PowerKind != HistoryCh.PowerUnknown && b.PowerKind != HistoryCh.PowerUnknown;
        }

        // What the box beside the mouse says, line by line, in what colour, and where it goes.
        private sealed class Hover
        {
            public float X;
            public string Head;
            public readonly List<string> Rows = new List<string>();
            public readonly List<Color> Inks = new List<Color>();
            public Rectangle Box;
            public int Pad, Line;
            // All of it on the screen: the line through the point and the box.
            public Rectangle Area(Rectangle p)
            {
                return Rectangle.Union(new Rectangle((int)X - 2, p.Top, 5, p.Height), Rectangle.Inflate(Box, 1, 1));
            }
        }

        private Hover HoverFor(Rectangle p, HistoryPoint q)
        {
            Hover h = new Hover();
            h.X = X(q.Start + (q.End - q.Start) / 2, p);
            Color[] colors = _view.Colors(_st);
            for (int i = 0; i < _view.Channels.Length; i++)
            {
                int ch = _view.Channels[i];
                if (!q.Rec.Has(ch)) continue;
                string mark = _view.SeriesMark(i);
                h.Rows.Add((mark.Length > 0 ? mark + " " : "") + Lang.F("average {0} · peak {1}",
                    _view.Text(q.Rec.Avg[ch], _st), _view.Text(q.Rec.Max[ch], _st)));
                h.Inks.Add(colors[i]);
                string of = ch == HistoryCh.Power ? HistoryForm.PowerOf(q.Rec.PowerKind) : null;
                if (of != null) { h.Rows.Add(of); h.Inks.Add(Theme.Dim); }
            }
            string[] kinds = { "CPU", "RAM", Lang.T("DISK") };
            for (int k = 0; k < HistoryCh.Tops; k++)
            {
                if (q.Rec.Top[k] == null) continue;
                h.Rows.Add(kinds[k] + ":  " + q.Rec.Top[k] + "  " + HistoryMath.TopText(k, q.Rec.TopValue[k]));
                h.Inks.Add(Theme.Text);
            }
            h.Head = HistoryMath.When(q.Start, q.End, _period, _zone, Names);

            int u = U();
            h.Line = u;
            h.Pad = u / 3;
            TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            int w = TextRenderer.MeasureText(h.Head, Bold(), Size.Empty, f).Width;
            foreach (string r in h.Rows) w = Math.Max(w, TextRenderer.MeasureText(r, Font, Size.Empty, f).Width);
            w = Math.Min(w + 2 * h.Pad, Math.Max(40, p.Width - 4));
            int ht = u * (h.Rows.Count + 1) + 2 * h.Pad;
            int bx = (int)h.X + u;
            if (bx + w > p.Right - 2) bx = (int)h.X - u - w;
            if (bx < p.Left + 2) bx = p.Left + 2;
            int by = Math.Max(p.Top + 2, Math.Min(_mouse.Y - ht / 2, p.Bottom - ht - 2));
            h.Box = new Rectangle(bx, by, w, ht);
            return h;
        }

        // The point under the mouse: a line through it, and beside it what it was and who was busiest.
        private void DrawHover(Graphics g, Rectangle p, HistoryPoint q)
        {
            Hover h = HoverFor(p, q);
            using (Pen line = new Pen(Theme.Dim)) g.DrawLine(line, h.X, p.Top, h.X, p.Bottom - 1);
            Rectangle box = h.Box;
            LastBox = box;
            using (SolidBrush b = new SolidBrush(Theme.TileBack)) g.FillRectangle(b, box);
            using (Pen border = new Pen(Theme.Border)) g.DrawRectangle(border, box.X, box.Y, box.Width - 1, box.Height - 1);
            TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            int pad = h.Pad, u = h.Line;
            TextRenderer.DrawText(g, h.Head, Bold(), new Rectangle(box.X + pad, box.Y + pad, box.Width - 2 * pad, u), Theme.Text, f);
            for (int i = 0; i < h.Rows.Count; i++)
                TextRenderer.DrawText(g, h.Rows[i], Font, new Rectangle(box.X + pad, box.Y + pad + u * (i + 1), box.Width - 2 * pad, u),
                    i < h.Inks.Count ? h.Inks[i] : Theme.Text, f);
        }

        // Only where the line and the box were, and where they go: the rest is the picture as it was.
        private void InvalidateHover()
        {
            Rectangle p = Plot();
            Rectangle now = _hover >= 0 && _hover < _pts.Count ? HoverFor(p, _pts[_hover]).Area(p) : Rectangle.Empty;
            if (!_hoverArea.IsEmpty) Invalidate(_hoverArea);
            if (!now.IsEmpty) Invalidate(now);
            _hoverArea = now;
        }

        // ---------- mouse ----------

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mouse = e.Location;
            if (_selecting) { _selB = e.X; Invalidate(); return; }
            int was = _hover;
            _hover = Nearest(e.X);
            if (_hover != was || _hover >= 0) InvalidateHover();
        }

        // The point whose stretch of time is under x, or the nearest within a few pixels - one with this
        // reading in it.
        internal int Nearest(int x)
        {
            Rectangle p = Plot();
            if (_pts.Count == 0 || _empty != null || x < p.Left - 4 || x > p.Right + 4) return -1;
            long t = T(x, p);
            int lo = 0, hi = _pts.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (_pts[mid].End <= t) lo = mid + 1; else hi = mid;
            }
            int best = -1;
            float bestD = Math.Max(6f, U() / 2f);
            for (int i = Math.Max(0, lo - 1); i <= Math.Min(_pts.Count - 1, lo + 1); i++)
            {
                HistoryPoint q = _pts[i];
                bool has = false;
                foreach (int c in _view.Channels) if (q.Rec.Has(c)) has = true;
                if (!has) continue;
                float a = X(q.Start, p), b = X(q.End, p);
                float d = x < a ? a - x : (x > b ? x - b : 0);
                if (d <= bestD) { best = i; bestD = d; }
            }
            return best;
        }

        internal string EmptyText { get { return _empty; } }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover >= 0) { _hover = -1; InvalidateHover(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _selecting = true;
            _selA = _selB = e.X;
            Capture = true;
        }

        // The mouse taken away mid-drag (Alt+Tab, a window that came up): the selection ends there, rather
        // than following the mouse with no button held.
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (_selecting && !Capture)
            {
                _selecting = false;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right) { if (ZoomOut != null) ZoomOut(this, EventArgs.Empty); return; }
            if (e.Button != MouseButtons.Left || !_selecting) return;
            _selecting = false;
            Capture = false;
            Rectangle p = Plot();
            int a = Math.Max(p.Left, Math.Min(_selA, e.X)), b = Math.Min(p.Right, Math.Max(_selA, e.X));
            Invalidate();
            if (b - a >= Math.Max(6, U() / 2) && ZoomRequested != null) ZoomRequested(T(a, p), T(b, p));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_bold != null) _bold.Dispose();
                DropCache();
            }
            base.Dispose(disposing);
        }
    }
}
