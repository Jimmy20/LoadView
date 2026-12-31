using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace LoadView
{
    internal struct DriveLine
    {
        public string Label;
        public double UsedGB;
        public double TotalGB;
        public double FreeGB;
        public double Pct;
        // An internal (or external USB) disk, as opposed to a removable stick or a network share:
        // only these are watched for running out of space (see Notifier).
        public bool Fixed;
    }

    internal abstract class InfoPanelBase : Control
    {
        // From Theme at paint time, so a theme switch is a repaint (see Theme).
        protected static Color PanelBack { get { return Theme.PanelBack; } }
        protected static Color TextColor { get { return Theme.Text; } }
        protected static Color DimColor { get { return Theme.Dim; } }

        protected InfoPanelBase()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = PanelBack;
        }

        protected int Pad() { return (int)(8 * DeviceDpi / 96f); }
        protected int LineH(Font f) { return (int)Math.Ceiling(f.GetHeight(DeviceDpi)); }

        // Takes a value and repaints the section only when it differs from the one it has: most of what
        // the overlay hands a section each tick is what it shows already, and a repaint costs far more
        // than a look. Whatever changes the look without changing a value - the theme, the language, the
        // scaling, the layout, the window coming back - repaints every section from the overlay instead
        // (see OverlayForm.RepaintPanels).
        protected bool Set<T>(ref T field, T value)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Invalidate();
            return true;
        }

        // A section's own hover texts. The overlay is seldom the active window, and without ShowAlways a
        // hover text would only appear after a click on it; long enough to read a few lines.
        protected static ToolTip NewTip()
        {
            ToolTip t = new ToolTip();
            t.ShowAlways = true;
            t.AutoPopDelay = 20000;
            return t;
        }

        protected static string CapShort(double gb)
        {
            return gb >= 1024.0
                ? string.Format(CultureInfo.InvariantCulture, "{0:0.0} TB", gb / 1024.0)
                : string.Format(CultureInfo.InvariantCulture, "{0:0} GB", gb);
        }

        protected static string Bytes(double b)
        {
            if (b >= 1024.0 * 1024 * 1024) return string.Format(CultureInfo.InvariantCulture, "{0:0.0} GB", b / (1024.0 * 1024 * 1024));
            if (b >= 1024.0 * 1024) return string.Format(CultureInfo.InvariantCulture, "{0:0} MB", b / (1024.0 * 1024));
            return string.Format(CultureInfo.InvariantCulture, "{0:0} KB", b / 1024.0);
        }
    }

    // Big centered clock (HH:mm:ss or HH:mm). Size + color configurable. Without the seconds it is
    // painted once a minute, when the text changes.
    internal sealed class ClockPanel : InfoPanelBase
    {
        private string _time = "";
        private float _size = 20f;
        private Color _ink = Color.FromArgb(232, 232, 237);

        public string TimeText { get { return _time; } set { Set(ref _time, value); } }
        public float SizePt { get { return _size; } set { Set(ref _size, value); } }
        public Color Ink { get { return _ink; } set { Set(ref _ink, value); } }

        private Font _font;
        private float _builtSize;

        private Font F()
        {
            if (_font == null || _builtSize != SafeFont.Size(SizePt))
            {
                if (_font != null) _font.Dispose();
                _font = new Font(Font.FontFamily, SafeFont.Size(SizePt), FontStyle.Bold);
                _builtSize = SafeFont.Size(SizePt);
            }
            return _font;
        }

        public int PreferredHeight() { return LineH(F()) + Pad(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            TextRenderer.DrawText(g, TimeText, F(), ClientRectangle, Ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _font != null) _font.Dispose();
            base.Dispose(disposing);
        }
    }

    // Date on top, weekday below — both centered, size/color/bold configurable.
    internal sealed class FooterPanel : InfoPanelBase
    {
        private string _dateText = "", _dayText = "";
        private float _dateSize = 13f, _daySize = 10f;
        private bool _dateBold = true, _dayBold;
        private Color _dateInk = Color.FromArgb(232, 232, 237), _dayInk = Color.FromArgb(150, 150, 158);

        public string DateText { get { return _dateText; } set { Set(ref _dateText, value); } }
        public string DayText { get { return _dayText; } set { Set(ref _dayText, value); } }
        public float DateSizePt { get { return _dateSize; } set { Set(ref _dateSize, value); } }
        public float DaySizePt { get { return _daySize; } set { Set(ref _daySize, value); } }
        public bool DateBold { get { return _dateBold; } set { Set(ref _dateBold, value); } }
        public bool DayBold { get { return _dayBold; } set { Set(ref _dayBold, value); } }
        public Color DateInk { get { return _dateInk; } set { Set(ref _dateInk, value); } }
        public Color DayInk { get { return _dayInk; } set { Set(ref _dayInk, value); } }

        private Font _date, _day;
        private float _bDateSize, _bDaySize;
        private bool _bDateBold, _bDayBold;

        private Font DateFont()
        {
            if (_date == null || _bDateSize != SafeFont.Size(DateSizePt) || _bDateBold != DateBold)
            {
                if (_date != null) _date.Dispose();
                _date = new Font(Font.FontFamily, SafeFont.Size(DateSizePt), DateBold ? FontStyle.Bold : FontStyle.Regular);
                _bDateSize = SafeFont.Size(DateSizePt); _bDateBold = DateBold;
            }
            return _date;
        }

        private Font DayFont()
        {
            if (_day == null || _bDaySize != SafeFont.Size(DaySizePt) || _bDayBold != DayBold)
            {
                if (_day != null) _day.Dispose();
                _day = new Font(Font.FontFamily, SafeFont.Size(DaySizePt), DayBold ? FontStyle.Bold : FontStyle.Regular);
                _bDaySize = SafeFont.Size(DaySizePt); _bDayBold = DayBold;
            }
            return _day;
        }

        public int PreferredHeight() { return LineH(DateFont()) + LineH(DayFont()) + Pad(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            int dateH = LineH(DateFont());
            // Centred when the section is taller than the two lines (a band docked at the top or
            // bottom); stacked, it is exactly their height and this adds nothing.
            int pad = Pad() / 2 + Math.Max(0, (Height - PreferredHeight()) / 2);
            Rectangle top = new Rectangle(0, pad, Width, dateH);
            Rectangle bot = new Rectangle(0, top.Bottom, Width, Height - top.Bottom);
            TextRenderer.DrawText(g, DateText, DateFont(), top, DateInk,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, DayText, DayFont(), bot, DayInk,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPadding);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { if (_date != null) _date.Dispose(); if (_day != null) _day.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // Drives as "This PC"-style rows: label (left) + free space (right) + usage bar. Under them, the
    // health lines the overlay hands over (see DiskHealth, OverlayForm.RefreshDiskHealth): dim while all
    // is well, orange for wear, red for a fault, and everything the drive said on hover.
    internal sealed class DrivesPanel : InfoPanelBase
    {
        private DriveLine[] _drives = new DriveLine[0];
        private string _rowsShown = "";
        private DiskHealthLine[] _healthLines = new DiskHealthLine[0];
        private int _headerPx = 18, _driveRowPx = 30, _rowsPerColumn, _columnWidth;
        private Color _accent = Color.FromArgb(0x4F, 0x8C, 0xFF);
        private float _labelSize = 9f;
        private bool _labelBold;

        // New readings come every few seconds, and the free space on a drive in use moves all the time,
        // but a row only looks different at the next whole GB or percent, or a pixel of its bar: the
        // section is repainted then (see RowsKey).
        public DriveLine[] Drives
        {
            get { return _drives; }
            set
            {
                _drives = value;
                string key = RowsKey();
                if (key == _rowsShown) return;
                _rowsShown = key;
                Invalidate();
            }
        }

        // Worded again only when a reading or a setting changed, which is seldom: always repainted (the
        // hover texts are what was painted last, see OnMouseMove).
        public DiskHealthLine[] Health { get { return _healthLines; } set { _healthLines = value; Invalidate(); } }

        public int HeaderPx { get { return _headerPx; } set { Set(ref _headerPx, value); } }
        public int DriveRowPx { get { return _driveRowPx; } set { Set(ref _driveRowPx, value); } }
        public Color Accent { get { return _accent; } set { Set(ref _accent, value); } }
        public float LabelSize { get { return _labelSize; } set { Set(ref _labelSize, value); } }
        public bool LabelBold { get { return _labelBold; } set { Set(ref _labelBold, value); } }

        private static Color Track { get { return Theme.BarTrack; } }
        private static Color NearFull { get { return Theme.Alert; } }

        private Font _hdr, _lbl;
        private float _bLblSize;
        private bool _bLblBold;

        // The health lines last drawn and where, for their hover texts.
        private DiskHealthLine[] _shown = new DiskHealthLine[0];
        private Rectangle[] _healthRects = new Rectangle[0];
        private ToolTip _tip;
        private string _tipText = "";

        private Font HeaderFont()
        {
            if (_hdr == null) _hdr = new Font(Font, FontStyle.Bold);
            return _hdr;
        }

        private Font LabelFont()
        {
            if (_lbl == null || _bLblSize != SafeFont.Size(LabelSize) || _bLblBold != LabelBold)
            {
                if (_lbl != null) _lbl.Dispose();
                _lbl = new Font(Font.FontFamily, SafeFont.Size(LabelSize), LabelBold ? FontStyle.Bold : FontStyle.Regular);
                _bLblSize = SafeFont.Size(LabelSize); _bLblBold = LabelBold;
            }
            return _lbl;
        }

        // The health lines' text: the labels' size, never bold - Label bold is for the drives themselves,
        // and a line that is only remarking on them should not shout louder than they do.
        private Font _health;
        private float _bHealthSize;

        private Font HealthFont()
        {
            if (_health == null || _bHealthSize != SafeFont.Size(LabelSize))
            {
                if (_health != null) _health.Dispose();
                _health = new Font(Font.FontFamily, SafeFont.Size(LabelSize), FontStyle.Regular);
                _bHealthSize = SafeFont.Size(LabelSize);
            }
            return _health;
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (_hdr != null) { _hdr.Dispose(); _hdr = null; }
        }

        // The health lines drawn: all of them stacked; docked in a band, where each takes a whole drive
        // slot and the band has no room to spare, only those of drives with a problem.
        private DiskHealthLine[] ShownHealth(bool band)
        {
            DiskHealthLine[] all = Health ?? new DiskHealthLine[0];
            if (!band) return all;
            List<DiskHealthLine> some = new List<DiskHealthLine>();
            foreach (DiskHealthLine l in all) if (l.Level != DiskHealthLevel.Fine) some.Add(l);
            return some.Count == all.Length ? all : some.ToArray();
        }

        // A health line: one line of text and a little air, much less than a drive row.
        public int HealthRowPx() { return LineH(HealthFont()) + Math.Max(2, (int)(4 * DeviceDpi / 96f)); }

        public int ContentHeight(int driveCount) { return HeaderPx + driveCount * DriveRowPx + ShownHealth(false).Length * HealthRowPx(); }

        // Docked at the top or bottom the section is a band of fixed height: drives flow into columns
        // of RowsPerColumn, each ColumnWidth wide. 0 = one column as wide as the panel (stacked).
        public int RowsPerColumn { get { return _rowsPerColumn; } set { if (Set(ref _rowsPerColumn, value)) _rowsShown = RowsKey(); } }
        public int ColumnWidth { get { return _columnWidth; } set { if (Set(ref _columnWidth, value)) _rowsShown = RowsKey(); } }

        // A new width repaints the section (ResizeRedraw), bars and all: what it shows is then the drives at
        // this width.
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            _rowsShown = RowsKey();
        }

        // The width needed in a band of this height, with columns of colW (and switches to band mode).
        // A health line takes a drive row's place there, so the columns stay even.
        public int BandWidth(int height, int driveCount, int colW)
        {
            RowsPerColumn = Math.Max(1, (height - HeaderPx) / Math.Max(1, DriveRowPx));
            ColumnWidth = colW;
            int slots = driveCount + ShownHealth(true).Length;
            int cols = slots <= 0 ? 1 : (slots + RowsPerColumn - 1) / RowsPerColumn;
            return cols * colW;
        }

        // A column's width: the panel's when stacked, a band's column when docked at the top or bottom.
        private int ColumnW() { return RowsPerColumn > 0 && ColumnWidth > 0 ? ColumnWidth : Width; }
        private static int PadFor(int colW) { return Math.Max(4, colW / 24); }

        // What a drive's row says at the left, "C:  120 GB / 476 GB  (25%)", and how long its bar is.
        private static string RowText(DriveLine d)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}  {1} / {2}  ({3:0}%)",
                d.Label, CapShort(d.UsedGB), CapShort(d.TotalGB), d.Pct);
        }

        private static double Clamped(double pct) { return pct < 0 ? 0 : (pct > 100 ? 100 : pct); }
        private static int FillWidth(double pct, int contentW) { return (int)(contentW * Clamped(pct) / 100.0); }

        // Everything about the drives that a row shows at the current width: its texts (the free space
        // without the translated word, which changes only with the language - and that repaints
        // everything anyway), its bar's length and whether the bar is red. Lengths first, so no name can
        // pass for two.
        private string RowsKey()
        {
            DriveLine[] d = _drives ?? new DriveLine[0];
            int colW = ColumnW();
            int contentW = colW - 2 * PadFor(colW);
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(d.Length).Append('|');
            for (int i = 0; i < d.Length; i++)
            {
                string left = RowText(d[i]), free = CapShort(d[i].FreeGB);
                sb.Append(left.Length).Append(':').Append(left).Append(free.Length).Append(':').Append(free)
                  .Append(FillWidth(d[i].Pct, contentW)).Append(Clamped(d[i].Pct) >= 90 ? '!' : '.');
            }
            return sb.ToString();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);

            DriveLine[] d = Drives == null ? new DriveLine[0] : Drives;
            bool band = RowsPerColumn > 0 && ColumnWidth > 0;
            int perCol = band ? RowsPerColumn : Math.Max(1, d.Length);
            int colW = ColumnW();
            int pad = PadFor(colW);
            int contentW = colW - 2 * pad;

            Rectangle hr = new Rectangle(pad, 0, contentW, HeaderPx);
            TextRenderer.DrawText(g, Lang.T("DRIVES"), HeaderFont(), hr, DimColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            Font lf = LabelFont();
            int lh = LineH(lf);
            int barH = Math.Max(4, (int)(DriveRowPx * 0.26));
            int gap = Math.Max(1, (int)(2 * DeviceDpi / 96f));
            int groupH = lh + gap + barH;
            for (int i = 0; i < d.Length; i++)
            {
                int x0 = (i / perCol) * colW;     // its column; always 0 when stacked
                int rowY = HeaderPx + (i % perCol) * DriveRowPx;
                int top = rowY + Math.Max(0, (DriveRowPx - groupH) / 2); // center label+bar in the row

                string left = RowText(d[i]);
                string free = Lang.F("{0} free", CapShort(d[i].FreeGB));

                Size freeSz = TextRenderer.MeasureText(g, free, lf);
                Rectangle freeRect = new Rectangle(x0 + pad + contentW - freeSz.Width, top, freeSz.Width, lh);
                Rectangle leftRect = new Rectangle(x0 + pad, top, contentW - freeSz.Width - 6, lh);

                TextRenderer.DrawText(g, left, lf, leftRect, TextColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, free, lf, freeRect, DimColor,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                int barY = top + lh + gap;
                Rectangle track = new Rectangle(x0 + pad, barY, contentW, barH);
                using (SolidBrush tb = new SolidBrush(Track)) g.FillRectangle(tb, track);

                double pct = Clamped(d[i].Pct);
                int fillW = FillWidth(d[i].Pct, contentW);
                if (fillW > 0)
                {
                    Color fc = pct >= 90 ? NearFull : Accent;
                    using (SolidBrush fb = new SolidBrush(fc)) g.FillRectangle(fb, new Rectangle(x0 + pad, barY, fillW, barH));
                }
                using (Pen bp = new Pen(Theme.BarEdge))
                    g.DrawRectangle(bp, track.X, track.Y, track.Width - 1, track.Height - 1);
            }

            // The health lines: stacked, one under another below the last drive; in a band, each in the
            // next drive slot, centred in it.
            DiskHealthLine[] hl = ShownHealth(band);
            _shown = hl;
            if (_healthRects.Length != hl.Length) _healthRects = new Rectangle[hl.Length];
            int hrow = HealthRowPx();
            Font hf = HealthFont();
            for (int j = 0; j < hl.Length; j++)
            {
                Rectangle r;
                if (band)
                {
                    int k = d.Length + j;
                    r = new Rectangle((k / perCol) * colW + pad,
                        HeaderPx + (k % perCol) * DriveRowPx + Math.Max(0, (DriveRowPx - hrow) / 2), contentW, hrow);
                }
                else r = new Rectangle(pad, HeaderPx + d.Length * DriveRowPx + j * hrow, contentW, hrow);
                _healthRects[j] = r;
                DrawHealth(g, hl[j], r, hf);
            }
        }

        // "C:  wear 22 %" at the left - dim, orange for wear past 90 %, red for a fault the drive reports or
        // errors that have just risen - and at the right as many of the details as fit beside it:
        // "51.7 TB written  ·  3 210 h", then fewer, then none.
        private const TextFormatFlags HealthFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        private void DrawHealth(Graphics g, DiskHealthLine line, Rectangle r, Font f)
        {
            const TextFormatFlags flags = HealthFlags;
            string left = line.Left ?? "";
            int gap = Math.Max(6, LineH(f) / 2);
            int rightW;
            string right = FitRight(g, line, f, r.Width, gap, out rightW);
            int leftRoom = right == null ? r.Width : r.Width - rightW - gap;
            Color ink = line.Level == DiskHealthLevel.Fault ? NearFull
                : (line.Level == DiskHealthLevel.Worn ? Theme.Warn : DimColor);
            TextRenderer.DrawText(g, left, f, new Rectangle(r.X, r.Y, Math.Max(0, leftRoom), r.Height),
                ink, flags | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            if (right != null)
                TextRenderer.DrawText(g, right, f, new Rectangle(r.Right - rightW, r.Y, rightW, r.Height), DimColor,
                    flags | TextFormatFlags.Right);
        }

        // The longest of the line's details that fits beside the whole left part; null when none does.
        internal static string FitRight(Graphics g, DiskHealthLine line, Font f, int width, int gap, out int rightW)
        {
            rightW = 0;
            if (line.Right == null) return null;
            int leftW = TextRenderer.MeasureText(g, line.Left ?? "", f, Size.Empty, HealthFlags).Width;
            foreach (string cand in line.Right)
            {
                int w = TextRenderer.MeasureText(g, cand, f, Size.Empty, HealthFlags).Width;
                if (leftW + gap + w <= width) { rightW = w; return cand; }
            }
            return null;
        }

        // A health line's hover text: everything the drive reported.
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string want = "";
            DiskHealthLine[] hl = _shown;
            int n = Math.Min(_healthRects.Length, hl == null ? 0 : hl.Length);
            for (int i = 0; i < n; i++)
                if (_healthRects[i].Contains(e.Location)) { want = hl[i].Tip ?? ""; break; }
            if (want == _tipText) return;
            _tipText = want;
            if (_tip == null)
            {
                if (want.Length == 0) return;
                _tip = NewTip();
            }
            _tip.SetToolTip(this, want);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_hdr != null) _hdr.Dispose();
                if (_lbl != null) _lbl.Dispose();
                if (_health != null) _health.Dispose();
                if (_tip != null) _tip.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // One-line section, e.g. session network totals. The form sets the full text; while the network is
    // quiet it stays the same, and so does the picture.
    internal sealed class NetTotalsPanel : InfoPanelBase
    {
        private string _down = "", _up = "";
        private Color _downColor = Color.FromArgb(0x57, 0xD0, 0x6F), _upColor = Color.FromArgb(0xE0, 0x5A, 0x5A);
        private float _textSize = 9f;

        public string DownText { get { return _down; } set { Set(ref _down, value); } }
        public string UpText { get { return _up; } set { Set(ref _up, value); } }
        public Color DownColor { get { return _downColor; } set { Set(ref _downColor, value); } }
        public Color UpColor { get { return _upColor; } set { Set(ref _upColor, value); } }
        public float TextSize { get { return _textSize; } set { Set(ref _textSize, value); } }

        private Font _f;
        private float _built = -1;
        private Font F()
        {
            if (_f == null || _built != SafeFont.Size(TextSize))
            {
                if (_f != null) _f.Dispose();
                _f = new Font(Font.FontFamily, SafeFont.Size(TextSize), FontStyle.Regular);
                _built = SafeFont.Size(TextSize);
            }
            return _f;
        }

        public int PreferredHeight() { return LineH(F()) + Pad(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            Font f = F();
            int pad = Math.Max(4, Width / 24);
            int y = Math.Max(0, (Height - LineH(f)) / 2);
            int x = pad;
            x += Seg(g, Lang.T("Total") + "   ", f, x, y, DimColor);
            x += Seg(g, DownText + "    ", f, x, y, DownColor);
            Seg(g, UpText, f, x, y, UpColor);
        }

        private static int Seg(Graphics g, string s, Font f, int x, int y, Color c)
        {
            TextRenderer.DrawText(g, s, f, new Point(x, y), c, TextFormatFlags.NoPadding);
            return TextRenderer.MeasureText(g, s, f, Size.Empty, TextFormatFlags.NoPadding).Width;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _f != null) _f.Dispose();
            base.Dispose(disposing);
        }
    }

    internal enum ListValue { Percent, Bytes, Rate, Net }

    internal static class Units
    {
        // A transfer rate the way the NET graph shows it: bytes (MB/s) or bits (Mbps), per the
        // setting under Network.
        public static string Rate(double bytesPerSec, bool bits)
        {
            if (!bits)
            {
                double b = bytesPerSec;
                if (b >= 1e6) return string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB/s", b / 1e6);
                if (b >= 1e3) return string.Format(CultureInfo.InvariantCulture, "{0:0} kB/s", b / 1e3);
                return string.Format(CultureInfo.InvariantCulture, "{0:0} B/s", b);
            }
            double v = bytesPerSec * 8.0;
            if (v >= 1e6) return string.Format(CultureInfo.InvariantCulture, "{0:0.0} Mbps", v / 1e6);
            if (v >= 1e3) return string.Format(CultureInfo.InvariantCulture, "{0:0} Kbps", v / 1e3);
            return string.Format(CultureInfo.InvariantCulture, "{0:0} bps", v);
        }
    }

    // Header + "name   value" rows. Used for the top-process lists: CPU, RAM, GPU, disk and network.
    internal sealed class ListPanel : InfoPanelBase
    {
        private string _header = "", _message, _note;
        private ProcEntry[] _rows = new ProcEntry[0];
        private ListValue _kind = ListValue.Percent;
        private float _textSize = 9f;
        private int _maxRows = 5;
        private bool _bits, _noteWarn, _showCounts;
        private Color _headerInk = Color.Empty;

        public string Header { get { return _header; } set { Set(ref _header, value); } }
        // The sampler hands over a new list every two seconds, the overlay asks for it every tick: repainted
        // only when a row would read differently (see TakeRows).
        public ProcEntry[] Rows
        {
            get { return _rows; }
            set
            {
                _rows = value;
                if (TakeRows(value)) Invalidate();
            }
        }
        // CPU and GPU %, RAM bytes, disk and network bytes per second
        public ListValue Kind { get { return _kind; } set { if (Set(ref _kind, value)) RewordTaken(); } }
        public float TextSize { get { return _textSize; } set { Set(ref _textSize, value); } }
        // Settings -> Drives & processes -> Processes shown
        public int MaxRows { get { return _maxRows; } set { Set(ref _maxRows, value); } }
        // Net: Mbps rather than MB/s, like the NET graph
        public bool Bits { get { return _bits; } set { if (Set(ref _bits, value)) RewordTaken(); } }
        // Shown instead of the rows while there is nothing to list for a reason worth saying - TOP NET
        // waiting for its setup, say. Null for an ordinary empty list.
        public string Message { get { return _message; } set { Set(ref _message, value); } }
        // The heading in the colour of the matching graph (TOP CPU like the CPU graph), as the graphs'
        // own titles are; empty = dim. Dim as well while the list has nothing to show, like a graph
        // without readings.
        public Color HeaderInk { get { return _headerInk; } set { Set(ref _headerInk, value); } }
        // A word at the right end of the heading row - TOP RAM's "enough" or "tight", TOP VRAM's
        // "shared" - dim, or orange (Theme.Warn) with NoteWarn. Left out when folded, or when it would run into the
        // heading.
        public string Note { get { return _note; } set { Set(ref _note, value); } }
        public bool NoteWarn { get { return _noteWarn; } set { Set(ref _noteWarn, value); } }
        // The memory lists, grouped: how many processes a line adds up, dim after its name
        // ("Microsoft Teams (10)"), when more than one.
        public bool ShowCounts { get { return _showCounts; } set { Set(ref _showCounts, value); } }

        // The rows last taken in, and their values as written: what the list shows of them.
        private ProcEntry[] _rowsTaken = new ProcEntry[0];
        private string[] _valuesTaken = new string[0];

        // Another kind or unit: the rows taken in, written the new way - what the repaint the change has
        // just asked for shows - so the next list is compared with that, whatever the formats have in common.
        private void RewordTaken()
        {
            string[] values = new string[_rowsTaken.Length];
            for (int i = 0; i < values.Length; i++) values[i] = Value(_rowsTaken[i]);
            _valuesTaken = values;
        }

        // Takes in a new list; true when it reads differently from the last - a name, a value as written
        // (TOP RAM's working sets move by the kilobyte, its rows by the megabyte), a count, or whether a
        // line is an app at all (which picks the folded row). Copied: a list handed over again with other
        // figures in it is still news.
        private bool TakeRows(ProcEntry[] rows)
        {
            ProcEntry[] r = rows ?? new ProcEntry[0];
            string[] values = new string[r.Length];
            bool same = r.Length == _rowsTaken.Length;
            for (int i = 0; i < r.Length; i++)
            {
                values[i] = Value(r[i]);
                if (same && (r[i].Name != _rowsTaken[i].Name || r[i].Count != _rowsTaken[i].Count
                             || r[i].Aggregate != _rowsTaken[i].Aggregate || values[i] != _valuesTaken[i]))
                    same = false;
            }
            if (same) return false;
            _rowsTaken = (ProcEntry[])r.Clone();
            _valuesTaken = values;
            return true;
        }

        // Folding (see Fold): the list shrinks to one row - its heading, then the busiest process and
        // its value, "TOP CPU  chrome  23%".
        public readonly Fold Fold;
        public bool Collapsed { get { return Fold.Collapsed; } set { Fold.Collapsed = value; } }
        public bool Collapsible { get { return Fold.Collapsible; } set { Fold.Collapsible = value; } }
        public event EventHandler ToggleRequested { add { Fold.ToggleRequested += value; } remove { Fold.ToggleRequested -= value; } }
        public bool OverChevron(Point p) { return Fold.OverChevron(p); }

        public ListPanel()
        {
            Fold = new Fold(this, delegate
            {
                int hh = LineH(Hdr());
                return new Rectangle(0, 0, Math.Max(4, Width / 24) + hh, hh + 2);
            });
        }

        private Font _hdr, _row;
        private float _builtRow = -1;

        // Header stays a fixed size (matches the other section titles); only rows scale.
        private Font Hdr() { if (_hdr == null) _hdr = new Font(Font, FontStyle.Bold); return _hdr; }
        private Font Row()
        {
            if (_row == null || _builtRow != SafeFont.Size(TextSize))
            {
                if (_row != null) _row.Dispose();
                _row = new Font(Font.FontFamily, SafeFont.Size(TextSize), FontStyle.Regular);
                _builtRow = SafeFont.Size(TextSize);
            }
            return _row;
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (_hdr != null) { _hdr.Dispose(); _hdr = null; }
        }

        public int PreferredHeight() { return LineH(Hdr()) + MaxRows * LineH(Row()) + Pad(); }

        // One row: the heading and the busiest process side by side.
        public int CollapsedHeight() { return Math.Max(LineH(Hdr()), LineH(Row())) + Pad() / 2; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            int pad = Math.Max(4, Width / 24);
            int contentW = Width - 2 * pad;
            int hh = LineH(Hdr());
            int lh = LineH(Row());
            ProcEntry[] rows = Rows == null ? new ProcEntry[0] : Rows;
            bool folded = Collapsed && Collapsible;
            int rowH = folded ? Math.Max(hh, lh) : hh;

            int cx = Fold.DrawChevron(g, pad, (rowH - hh) / 2, hh, DimColor);
            Rectangle hr = new Rectangle(pad + cx, 0, contentW - cx, rowH);

            // The note in the heading's size, not bold, so it sits in the heading's row whatever the
            // rows' size - when it fits. A warning that does not (folded, or too narrow) is not lost:
            // the heading itself turns orange instead.
            bool noteShown = false;
            if (!folded && Message == null && !string.IsNullOrEmpty(Note))
            {
                int headW = TextRenderer.MeasureText(g, Header, Hdr(), Size.Empty, TextFormatFlags.NoPadding).Width;
                Size nsz = TextRenderer.MeasureText(g, Note, Font, Size.Empty, TextFormatFlags.NoPadding);
                int nx = pad + contentW - nsz.Width;
                if (nx >= pad + cx + headW + Math.Max(6, hh / 2))
                {
                    TextRenderer.DrawText(g, Note, Font, new Rectangle(nx, 0, nsz.Width, rowH),
                        NoteWarn ? Theme.Warn : DimColor,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    noteShown = true;
                }
            }
            Color headInk = Message != null || HeaderInk.IsEmpty ? DimColor : HeaderInk;
            if (Message == null && NoteWarn && !string.IsNullOrEmpty(Note) && !noteShown) headInk = Theme.Warn;
            TextRenderer.DrawText(g, Header, Hdr(), hr, headInk,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            if (Message != null)
            {
                Row();
                if (folded)
                {
                    int x0 = pad + cx + TextRenderer.MeasureText(g, Header, Hdr(), Size.Empty, TextFormatFlags.NoPadding).Width
                             + Math.Max(6, hh / 2);
                    TextRenderer.DrawText(g, Message, _row, new Rectangle(x0, 0, Math.Max(0, pad + contentW - x0), rowH),
                        DimColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding
                                  | TextFormatFlags.EndEllipsis);
                    return;
                }
                // Whole lines only, like the rows, so a short band shows less rather than half a line.
                int lines = Math.Max(1, Math.Min(MaxRows, (Height - hh) / Math.Max(1, lh)));
                TextRenderer.DrawText(g, Message, _row, new Rectangle(pad, hh, contentW, lines * lh), DimColor,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding
                    | TextFormatFlags.EndEllipsis);
                return;
            }

            if (folded)
            {
                // The busiest app after the heading, its value at the right edge - an app, not the
                // Windows line or Compressed memory, which are there in every list and say nothing new.
                if (rows.Length == 0 || Row() == null) return;
                ProcEntry first = rows[0];
                for (int i = 0; i < rows.Length; i++) if (!rows[i].Aggregate) { first = rows[i]; break; }
                int after = pad + cx + TextRenderer.MeasureText(g, Header, Hdr(), Size.Empty, TextFormatFlags.NoPadding).Width
                            + Math.Max(6, hh / 2);
                string top = Value(first);
                Size tsz = TextRenderer.MeasureText(g, top, _row);
                Rectangle tv = new Rectangle(pad + contentW - tsz.Width, 0, tsz.Width, rowH);
                Rectangle tn = new Rectangle(after, 0, Math.Max(0, tv.Left - 6 - after), rowH);
                TextRenderer.DrawText(g, first.Name, _row, tn, TextColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, top, _row, tv, TextColor,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                return;
            }

            for (int i = 0; i < MaxRows && i < rows.Length; i++)
            {
                int y = hh + i * lh;
                if (y + lh > Height) break;   // a band shorter than five rows shows as many as fit, whole
                string val = Value(rows[i]);
                Size vsz = TextRenderer.MeasureText(g, val, _row);
                Rectangle vr = new Rectangle(pad + contentW - vsz.Width, y, vsz.Width, lh);
                Rectangle nr = new Rectangle(pad, y, contentW - vsz.Width - 6, lh);
                DrawName(g, rows[i], nr);
                TextRenderer.DrawText(g, val, _row, vr, TextColor,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        // The name, ellipsised to fit - and with ShowCounts the count right after it, but only while
        // both fit whole: the name matters more, so the count is what goes first.
        private void DrawName(Graphics g, ProcEntry e, Rectangle r)
        {
            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            string name = e.Name ?? "";
            if (ShowCounts && e.Count > 1)
            {
                string count = " (" + e.Count.ToString(CultureInfo.InvariantCulture) + ")";
                int cw = TextRenderer.MeasureText(g, count, _row, Size.Empty, TextFormatFlags.NoPadding).Width;
                int nw = TextRenderer.MeasureText(g, name, _row, Size.Empty, TextFormatFlags.NoPadding).Width;
                if (nw + cw <= r.Width)
                {
                    TextRenderer.DrawText(g, name, _row, new Rectangle(r.X, r.Y, r.Width - cw, r.Height), TextColor, flags);
                    TextRenderer.DrawText(g, count, _row, new Rectangle(r.X + nw, r.Y, cw, r.Height), DimColor, flags);
                    return;
                }
            }
            TextRenderer.DrawText(g, name, _row, r, TextColor, flags | TextFormatFlags.EndEllipsis);
        }

        private string Value(ProcEntry e)
        {
            double v = e.Value;
            switch (Kind)
            {
                case ListValue.Bytes: return Bytes(v);
                case ListValue.Rate: return Units.Rate(v, false);
                // The total, with an arrow for the direction most of it went: a download is "↓",
                // a backup upload "↑".
                case ListValue.Net: return (e.Up * 2 > v ? "↑ " : "↓ ") + Units.Rate(v, Bits);
            }
            return string.Format(CultureInfo.InvariantCulture, "{0:0}%", v);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { if (_hdr != null) _hdr.Dispose(); if (_row != null) _row.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // Header + LAN IP + (optional) external/WAN IP. The addresses seldom change, and the section is only
    // repainted when one does.
    internal sealed class IpPanel : InfoPanelBase
    {
        private string _lan = "—", _wan = "—", _country = "";
        private bool _showWan = true, _showCountry, _showFlag;
        private Image _flag;
        private float _textSize = 9f;

        public string Lan { get { return _lan; } set { Set(ref _lan, value); } }
        public string Wan { get { return _wan; } set { Set(ref _wan, value); } }
        public bool ShowWan { get { return _showWan; } set { Set(ref _showWan, value); } }
        public bool ShowCountry { get { return _showCountry; } set { Set(ref _showCountry, value); } }   // the WAN IP's country under WAN
        public bool ShowFlag { get { return _showFlag; } set { Set(ref _showFlag, value); } }            // the country flag next to it
        public string Country { get { return _country; } set { Set(ref _country, value); } }
        // Owned by the caller (not disposed here), and never drawn into: the same picture is the same flag.
        public Image Flag { get { return _flag; } set { Set(ref _flag, value); } }
        public float TextSize { get { return _textSize; } set { Set(ref _textSize, value); } }

        private Font _hdr, _row;
        private float _builtRow = -1;

        // Header stays a fixed size (matches other section titles); only LAN/WAN scale.
        private Font Hdr() { if (_hdr == null) _hdr = new Font(Font, FontStyle.Bold); return _hdr; }
        private Font Row()
        {
            if (_row == null || _builtRow != SafeFont.Size(TextSize))
            {
                if (_row != null) _row.Dispose();
                _row = new Font(Font.FontFamily, SafeFont.Size(TextSize), FontStyle.Regular);
                _builtRow = SafeFont.Size(TextSize);
            }
            return _row;
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (_hdr != null) { _hdr.Dispose(); _hdr = null; }
        }

        public int PreferredHeight()
        {
            int rows = 1 + (ShowWan ? 1 : 0) + ((ShowWan && (ShowCountry || ShowFlag)) ? 1 : 0);
            return LineH(Hdr()) + rows * LineH(Row()) + Pad();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            int pad = Math.Max(4, Width / 24);
            int contentW = Width - 2 * pad;
            int hh = LineH(Hdr());
            int lh = LineH(Row());
            // Centred in a band taller than its lines; 0 when stacked.
            int oy = Math.Max(0, (Height - PreferredHeight()) / 2);

            TextRenderer.DrawText(g, Lang.T("IP"), Hdr(), new Rectangle(pad, oy, contentW, hh), DimColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "LAN:  " + Lan, Row(), new Rectangle(pad, oy + hh, contentW, lh), TextColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (ShowWan)
                TextRenderer.DrawText(g, "WAN:  " + Wan, Row(), new Rectangle(pad, oy + hh + lh, contentW, lh), TextColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // Optional country name + flag under WAN, centred as a group.
            if (ShowWan && (ShowCountry || ShowFlag))
            {
                int gy = oy + hh + 2 * lh;
                string name = ShowCountry ? (Country ?? "") : "";
                Image flag = ShowFlag ? Flag : null;

                int gap = (flag != null && name.Length > 0) ? Math.Max(4, lh / 6) : 0;
                int flagH = 0, flagW = 0;
                if (flag != null)
                {
                    flagH = Math.Max(8, lh - 6);
                    flagW = (int)Math.Round((double)flagH * flag.Width / flag.Height);
                }
                Size tsz = name.Length > 0
                    ? TextRenderer.MeasureText(g, name, Row(), new Size(contentW, lh), TextFormatFlags.NoPadding)
                    : Size.Empty;
                int total = flagW + gap + tsz.Width;
                int sx = pad + Math.Max(0, (contentW - total) / 2);
                if (flag != null)
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(flag, new Rectangle(sx, gy + (lh - flagH) / 2, flagW, flagH));
                    sx += flagW + gap;
                }
                if (name.Length > 0)
                    TextRenderer.DrawText(g, name, Row(), new Rectangle(sx, gy, tsz.Width + 4, lh), TextColor,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { if (_hdr != null) _hdr.Dispose(); if (_row != null) _row.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
