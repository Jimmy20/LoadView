using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LoadView
{
    // A single Task-Manager-style metric row: a title, a live numeric readout and a
    // scrolling graph. Supports one series (CPU/GPU/RAM/Disk/power) or two (network down/up),
    // and either a fixed 0..100 scale or an auto-scaled rate scale. Optionally a badge after the
    // title (the CPU's "limited") and a dim second line under the header (the running cost of power).
    internal sealed class GraphPanel : Control
    {
        private const int Capacity = 60; // ~1 minute of history at 1s

        private readonly double[] _a = new double[Capacity];
        private readonly double[] _b = new double[Capacity];
        private int _count;
        private readonly bool _two;

        private Font _titleFont;

        // Painted once a second per panel, five panels: creating a pen, a brush and two point
        // arrays every time meant a steady stream of GDI handle churn and garbage for a picture
        // that mostly doesn't change. All of it is cached and only rebuilt when the colour (or the
        // sample count, which stops changing after the first minute) actually differs.
        // Cached, but rebuilt when the theme changes it — a pen created once at static init would
        // keep drawing the dark grid on a light background.
        private static Pen _gridPen;
        private static Color _gridPenColor;

        private static Pen GridPen()
        {
            Color want = Theme.Grid;
            if (_gridPen == null || _gridPenColor != want)
            {
                if (_gridPen != null) _gridPen.Dispose();
                _gridPen = new Pen(want);
                _gridPenColor = want;
            }
            return _gridPen;
        }
        private readonly Pen[] _pens = new Pen[2];
        private readonly Color[] _penColors = new Color[2];
        private readonly SolidBrush[] _brushes = new SolidBrush[2];
        private readonly Color[] _brushColors = new Color[2];
        private PointF[] _ptsBuf;
        private PointF[] _polyBuf;

        private Pen SeriesPen(int slot, Color c)
        {
            if (_pens[slot] == null || _penColors[slot] != c)
            {
                if (_pens[slot] != null) _pens[slot].Dispose();
                _pens[slot] = new Pen(c, 1.5f);
                _penColors[slot] = c;
            }
            return _pens[slot];
        }

        private SolidBrush FillBrush(int slot, Color c)
        {
            Color faded = Color.FromArgb(85, c);
            if (_brushes[slot] == null || _brushColors[slot] != faded)
            {
                if (_brushes[slot] != null) _brushes[slot].Dispose();
                _brushes[slot] = new SolidBrush(faded);
                _brushColors[slot] = faded;
            }
            return _brushes[slot];
        }

        public string Title = "";
        public string ValueText = "";
        public Color Accent = Color.FromArgb(0x4F, 0x8C, 0xFF);
        public Color Accent2 = Color.FromArgb(0x55, 0xD6, 0xFF);
        public bool Percent = true;  // true: 0..100; false: auto-scaled rate
        public bool Available = true;
        public double MinScale = 1;  // floor for auto-scale
        public double FixedMax = 0;          // 0 = auto (or 100 for percent graphs)
        public double AlertThreshold = 0;    // 0 = off; when latest sample >= this, the graph turns red

        // The readout in shorter forms, longest first ("23% · 2.47 GHz", "23%"): the longest that fits
        // beside the title is drawn. Null = ValueText alone. However narrow the panel, the readout never
        // runs into the title: the shortest form is cut short with "…" first.
        public string[] ValueForms;
        // The badge after the title, longest form first: drawn in the longest form that fits between the
        // title and the readout - which drops to a shorter form itself to make room for it - and not at
        // all if even the shortest does not. Null or empty = no badge. Muted: grey, not orange (a limit
        // that is the user's own choice).
        public string[] Badge;
        public bool BadgeMuted;
        // A dim line under the header, in the longest of its forms that fits (longest first); the last is
        // cut short with "…" if even it does not. Left out when it would leave the graph less than a line
        // of text in height, and while folded. Null or empty = none, and the graph has the room.
        public string[] SubText;

        // Where the last paint put each part of the header (empty when not drawn), so the checks can see
        // that nothing overlaps at any width, in any language.
        internal Rectangle LastTitle { get; private set; }
        internal Rectangle LastValue { get; private set; }
        internal Rectangle LastBadge { get; private set; }
        internal Rectangle LastPicture { get; private set; }
        internal Rectangle LastSub { get; private set; }

        // Folding (see Fold): the graph shrinks to its title row - title, a small pie of the current
        // value (a mini line for the network, which has no percentage), and the value. Folded, the
        // history keeps being recorded, so unfolding shows the last minute as usual. Not offered in a
        // band docked at the top or bottom, where every section is as tall as the band anyway.
        public readonly Fold Fold;
        public bool Collapsed { get { return Fold.Collapsed; } set { Fold.Collapsed = value; } }
        public bool Collapsible { get { return Fold.Collapsible; } set { Fold.Collapsible = value; } }
        public event EventHandler ToggleRequested { add { Fold.ToggleRequested += value; } remove { Fold.ToggleRequested -= value; } }
        public bool OverChevron(Point p) { return Fold.OverChevron(p); }
        // Read from Theme at paint time: a theme switch is then a repaint, not a restart.
        private static Color PanelBack { get { return Theme.PanelBack; } }
        private static Color GridColor { get { return Theme.Grid; } }
        public static Color NormalValueColor { get { return Theme.Value; } }
        private static Color ValueColor { get { return Theme.Value; } }
        private static Color DimColor { get { return Theme.Dim; } }
        private Color AlertColor { get { return Theme.Alert; } }

        public GraphPanel(bool twoSeries)
        {
            _two = twoSeries;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = PanelBack;
            // The target is the whole corner left of the title, bigger than the chevron drawn in it.
            Fold = new Fold(this, delegate
            {
                int pad = Pad(), h = TitleFont().Height;
                return new Rectangle(0, 0, pad + h, pad + h + 2);
            });
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (_titleFont != null) { _titleFont.Dispose(); _titleFont = null; }
            _titleWFor = null;
        }

        // The title's width, measured again only when the title, the font or the DPI changes: the title
        // of every graph is painted every second and is almost always the same.
        private string _titleWFor;
        private float _titleWDpi;
        private int _titleW;

        private int TitleWidth(Graphics g)
        {
            if (_titleWFor != Title || _titleWDpi != g.DpiX)
            {
                _titleW = TextRenderer.MeasureText(g, Title, TitleFont(), Size.Empty, TextFormatFlags.NoPadding).Width;
                _titleWFor = Title;
                _titleWDpi = g.DpiX;
            }
            return _titleW;
        }

        private Font TitleFont()
        {
            if (_titleFont == null) _titleFont = new Font(Font, FontStyle.Bold);
            return _titleFont;
        }

        private int Pad() { return Math.Max(4, Width / 40); }

        // Title row plus its padding: all a collapsed graph keeps. width is the width it is about to get.
        public int CollapsedHeight(int width)
        {
            int pad = Math.Max(4, width / 40);
            return TitleFont().Height + 2 + 2 * pad;
        }


        public void Add(double value) { Add(value, 0); }

        public void Add(double a, double b)
        {
            Array.Copy(_a, 1, _a, 0, Capacity - 1);
            Array.Copy(_b, 1, _b, 0, Capacity - 1);
            _a[Capacity - 1] = a;
            _b[Capacity - 1] = b;
            if (_count < Capacity) _count++;
            Invalidate();
        }

        // Drop all history (used when the network unit changes, to avoid mixed-unit data).
        public void ClearHistory()
        {
            Array.Clear(_a, 0, Capacity);
            Array.Clear(_b, 0, Capacity);
            _count = 0;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);

            Rectangle r = ClientRectangle;
            int pad = Math.Max(4, r.Width / 40);
            int headerH = TitleFont().Height + 2;

            bool alert = Available && AlertThreshold > 0 && LatestPeak() >= AlertThreshold;
            Color seriesA = alert ? AlertColor : Accent;
            Color seriesB = alert ? AlertColor : Accent2;

            // Under the mouse the title makes room for the chevron: ▾ to fold, ▸ to unfold.
            int th = TitleFont().Height;
            int tx = pad + Fold.DrawChevron(g, pad, pad, th, DimColor);
            TextRenderer.DrawText(g, Title, TitleFont(), new Point(tx, pad),
                Available ? seriesA : DimColor, TextFormatFlags.NoPadding);
            int titleEnd = tx + TitleWidth(g);
            LastTitle = new Rectangle(tx, pad, titleEnd - tx, th);
            LastValue = Rectangle.Empty; LastBadge = Rectangle.Empty; LastPicture = Rectangle.Empty; LastSub = Rectangle.Empty;

            // Value readout, right-aligned, in the longest form that fits beside the title (and the badge,
            // if one is up). Temperatures used to be appended here as a suffix; they have their own tile
            // section now, so showing them twice was just noise.
            int right = r.Right - pad;
            int gap = Math.Max(4, th / 3);
            int padX = Math.Max(3, th / 4);
            string[] values = ValueForms != null && ValueForms.Length > 0 ? ValueForms : new string[] { ValueText };
            int[] vw = new int[values.Length];
            for (int i = 0; i < values.Length; i++)
                vw[i] = string.IsNullOrEmpty(values[i]) ? 0 : TextRenderer.MeasureText(g, values[i], Font).Width;
            int[] bw = new int[Badge == null ? 0 : Badge.Length];
            for (int i = 0; i < bw.Length; i++)
                bw[i] = string.IsNullOrEmpty(Badge[i]) ? int.MaxValue
                    : TextRenderer.MeasureText(g, Badge[i], Font, Size.Empty, TextFormatFlags.NoPadding).Width + 2 * padX;
            bool folded = Collapsed && Collapsible;
            int picW = folded ? FoldedWidth() : 0;
            int vi, bi;
            bool pic;
            FitHeader(right - titleEnd, vw, bw, picW, gap, out vi, out bi, out pic);

            string value = values[vi];
            if (!string.IsNullOrEmpty(value))
            {
                if (vw[vi] + gap <= right - titleEnd)
                {
                    LastValue = new Rectangle(right - vw[vi], pad, vw[vi], Font.Height);
                    TextRenderer.DrawText(g, value, Font, new Point(LastValue.X, pad), ValueColor, TextFormatFlags.NoPadding);
                }
                else if (right - titleEnd - gap > 0)
                {
                    LastValue = new Rectangle(titleEnd + gap, pad, right - titleEnd - gap, Font.Height);
                    TextRenderer.DrawText(g, value, Font, LastValue, ValueColor,
                        TextFormatFlags.NoPadding | TextFormatFlags.Right | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }
            }

            int x = titleEnd;
            if (pic)
            {
                LastPicture = DrawFolded(g, x + gap, pad, seriesA, seriesB);
                x = LastPicture.Right;
            }
            if (bi >= 0) LastBadge = DrawBadge(g, Badge[bi], new Rectangle(x + gap, pad, bw[bi], th));
            if (folded) return;

            int subH = 0;
            if (SubText != null && SubText.Length > 0
                && r.Height - headerH - (Font.Height + 1) - 2 * pad >= Font.Height + 4)
            {
                subH = Font.Height + 1;
                int room = r.Width - 2 * pad;
                string sub = SubText[SubText.Length - 1];
                for (int i = 0; i < SubText.Length - 1; i++)
                    if (TextRenderer.MeasureText(g, SubText[i], Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width <= room)
                    { sub = SubText[i]; break; }
                LastSub = new Rectangle(pad, pad + headerH, room, Font.Height);
                TextRenderer.DrawText(g, sub, Font, LastSub,
                    DimColor, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }

            Rectangle gr = new Rectangle(pad, pad + headerH + subH, r.Width - 2 * pad, r.Height - headerH - subH - 2 * pad);
            if (gr.Width < 4 || gr.Height < 4) return;

            for (int i = 1; i < 4; i++)
            {
                int y = gr.Top + gr.Height * i / 4;
                g.DrawLine(GridPen(), gr.Left, y, gr.Right, y);
            }
            g.DrawRectangle(GridPen(), gr.Left, gr.Top, gr.Width - 1, gr.Height - 1);

            if (!Available)
            {
                TextRenderer.DrawText(g, "n/a", Font, gr, DimColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            double max = FixedMax > 0 ? FixedMax : (Percent ? 100.0 : NiceMax(VisibleMax()));

            g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawSeries(g, gr, _a, max, seriesA, true, 0);
            if (_two) DrawSeries(g, gr, _b, max, seriesB, false, 1);
            // Nothing is drawn inside the plot area itself — the title/value live in the header above.
        }

        // Which forms of the readout and the badge to draw in a title line with this much room after the
        // title, and whether a folded graph's little picture fits as well. The readout comes first, the
        // badge second - taking a shorter readout if that makes room for it - and the picture last, only
        // if everything else still fits. vi is the readout's form (the shortest, to be cut short, when
        // none fits); bi the badge's, -1 for none. Pure, so it is tested.
        internal static void FitHeader(int room, int[] vw, int[] bw, int picW, int gap,
            out int vi, out int bi, out bool pic)
        {
            vi = -1; bi = -1; pic = false;
            if (bw.Length > 0)
                for (int i = 0; i < vw.Length && bi < 0; i++)
                    for (int j = 0; j < bw.Length; j++)
                        if (bw[j] != int.MaxValue && vw[i] + bw[j] + 2 * gap <= room) { vi = i; bi = j; break; }
            if (vi < 0)
                for (int i = 0; i < vw.Length; i++)
                    if (vw[i] + gap <= room) { vi = i; break; }
            if (vi < 0) { vi = vw.Length - 1; return; }
            int used = vw[vi] + gap + (bi >= 0 ? bw[bi] + gap : 0);
            pic = picW > 0 && used + picW + gap <= room;
        }

        // The width of a folded graph's picture: a pie, or a short line three pies wide; 0 with nothing
        // to draw yet.
        private int FoldedWidth()
        {
            if (!Available || _count < 1) return 0;
            int d = Math.Max(8, TitleFont().Height - 3);
            return !_two && Percent ? d : d * 3;
        }

        // The picture a folded graph keeps, right after its title ("MEM ◔"): a pie of the current share
        // of the scale for a percentage graph, or the last minute as a small line for the network and
        // power graphs, whose figures have no 100 % to be a share of. Returns where it went.
        private Rectangle DrawFolded(Graphics g, int left, int top, Color seriesA, Color seriesB)
        {
            int th = TitleFont().Height;
            int d = Math.Max(8, th - 3);
            if (!_two && Percent)
            {
                double max = FixedMax > 0 ? FixedMax : 100.0;
                Rectangle pie = new Rectangle(left, top + (th - d) / 2, d, d);
                Fold.DrawPie(g, pie, _a[Capacity - 1] / max, seriesA, Theme.BarTrack);
                return pie;
            }
            int w = d * 3;
            Rectangle box = new Rectangle(left, top + (th - d) / 2, w, d);
            double top2 = FixedMax > 0 ? FixedMax : NiceMax(VisibleMax());
            int start = Capacity - _count;
            float denom = (_count > 1) ? (_count - 1) : 1f;
            SmoothingMode was = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int series = _two ? 1 : 0; series >= 0; series--)
            {
                double[] data = series == 0 ? _a : _b;
                PointF[] pts = new PointF[_count];
                for (int i = start; i < Capacity; i++)
                {
                    double f = top2 > 0 ? data[i] / top2 : 0;
                    if (f < 0) f = 0; else if (f > 1) f = 1;
                    pts[i - start] = new PointF(box.Left + (box.Width - 1) * (i - start) / denom,
                                                box.Bottom - 1 - (float)(f * (box.Height - 1)));
                }
                if (pts.Length >= 2)
                    using (Pen pen = new Pen(series == 0 ? seriesA : seriesB, 1.2f)) g.DrawLines(pen, pts);
            }
            g.SmoothingMode = was;
            return box;
        }

        // A pill in the warning orange - or grey, muted - with the text on it. Never cut in half: the
        // header layout only hands it a form that fits whole (FitHeader).
        private Rectangle DrawBadge(Graphics g, string text, Rectangle pill)
        {
            SmoothingMode was = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Pill(pill))
            using (SolidBrush b = new SolidBrush(BadgeMuted ? Theme.Muted : Theme.Warn)) g.FillPath(b, path);
            g.SmoothingMode = was;
            TextRenderer.DrawText(g, text, Font, pill, Theme.OnWarn,
                TextFormatFlags.NoPadding | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPrefix);
            return pill;
        }

        private static GraphicsPath Pill(Rectangle r)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Min(r.Height, Math.Max(4, r.Height * 2 / 3));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // The most recent sample (max of both series for the two-series network graph).
        private double LatestPeak()
        {
            if (_count < 1) return 0;
            double v = _a[Capacity - 1];
            if (_two && _b[Capacity - 1] > v) v = _b[Capacity - 1];
            return v;
        }

        private double VisibleMax()
        {
            double m = MinScale;
            int start = Capacity - _count;
            for (int i = start; i < Capacity; i++)
            {
                if (_a[i] > m) m = _a[i];
                if (_two && _b[i] > m) m = _b[i];
            }
            return m;
        }

        // slot selects which cached pen/brush pair to use (0 = series A, 1 = the upload series).
        // GDI+ has no count-limited DrawLines/FillPolygon overload, so the buffers must be exactly
        // as long as the data — but _count stops changing once the history fills, so in steady
        // state these are allocated once and reused forever.
        private void DrawSeries(Graphics g, Rectangle gr, double[] data, double max, Color color,
            bool fill, int slot)
        {
            if (_count < 1 || max <= 0) return;
            int start = Capacity - _count;
            float denom = (_count > 1) ? (_count - 1) : 1f;

            if (_ptsBuf == null || _ptsBuf.Length != _count) _ptsBuf = new PointF[_count];
            PointF[] pts = _ptsBuf;
            for (int i = start; i < Capacity; i++)
            {
                double frac = data[i] / max;
                if (frac < 0) frac = 0; else if (frac > 1) frac = 1;
                float x = gr.Left + (gr.Width - 1) * (i - start) / denom;
                float y = gr.Bottom - 1 - (float)(frac * (gr.Height - 2));
                pts[i - start] = new PointF(x, y);
            }

            if (_count >= 2)
            {
                if (fill)
                {
                    if (_polyBuf == null || _polyBuf.Length != _count + 2) _polyBuf = new PointF[_count + 2];
                    PointF[] poly = _polyBuf;
                    Array.Copy(pts, poly, _count);
                    poly[_count] = new PointF(pts[_count - 1].X, gr.Bottom - 1);
                    poly[_count + 1] = new PointF(pts[0].X, gr.Bottom - 1);
                    g.FillPolygon(FillBrush(slot, color), poly);
                }
                g.DrawLines(SeriesPen(slot, color), pts);
            }
        }

        // Round a value up to a "nice" 1/2/5 x 10^n axis maximum.
        private static double NiceMax(double max)
        {
            if (max <= 0) return 1;
            double exp = Math.Floor(Math.Log10(max));
            double f = max / Math.Pow(10, exp);
            double nice;
            if (f <= 1) nice = 1;
            else if (f <= 2) nice = 2;
            else if (f <= 5) nice = 5;
            else nice = 10;
            return nice * Math.Pow(10, exp);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_titleFont != null) _titleFont.Dispose();
                for (int i = 0; i < 2; i++)
                {
                    if (_pens[i] != null) _pens[i].Dispose();
                    if (_brushes[i] != null) _brushes[i].Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }
}
