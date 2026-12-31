using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace LoadView
{
    // One target's row in the CONNECTION section, as the overlay fills it in.
    internal sealed class ConnRow
    {
        public bool Shown;
        public string Label = "";
        public string Value = "";       // "14 ms", or "no reply"
        public bool Word;               // the value is a word ("no reply"), not a ping: it takes the number columns
        public string Jitter = "";      // "±2"; "" when not known
        public string Loss = "";        // "0%"
        public bool ValueRed, LossRed;
        public bool Quiet;              // no reply, and that is not news (a router that never answers pings): dim
        public readonly double[] Rtt = new double[PingSeries.Capacity];   // oldest first; below 0 = lost
        public int Count;
    }

    // CONNECTION: the router and the internet target, each with its latest ping, jitter, loss and the
    // last two minutes as a small graph; under them the link (Wi-Fi or Ethernet) and one status line -
    // today's outages, or what is wrong right now. The heading carries a VPN badge while the internet
    // traffic goes through one.
    internal sealed class ConnPanel : InfoPanelBase
    {
        public string Header = "CONNECTION";
        public readonly ConnRow Router = new ConnRow(), Internet = new ConnRow();
        public bool Vpn;
        public string Note;              // at the right of the heading, dim: why the pings go slower ("metered: every 10 s")
        public string Link;              // null: no line
        public string Status;            // null: no line
        public string StatusRight;       // the duration, at the right end of the status line; never cut
        public Color StatusInk = Color.Empty;   // Empty: dim
        public double GraphTopMs = 20;   // ms at the top of the graphs, the same for both rows
        public float TextSize = 10f;

        private Font _hdr, _row, _badge, _detail;
        private float _builtRow = -1, _builtDetail = -1;

        // Painted once a tick like every section, so what can be kept is: the widths of the row texts
        // (most come back every second - "14 ms", "±2", "0%"), the badge's size, the pens and brushes
        // of the graphs, and their point arrays (GDI+ wants them exactly as long as the line, and the
        // line is the full 60 points almost always).
        private readonly Dictionary<string, int> _widths = new Dictionary<string, int>(StringComparer.Ordinal);
        private Size _badgeSize;
        private Pen _framePen, _linePen, _lostPen;
        private SolidBrush _fillBrush;
        private readonly PointF[] _run = new PointF[PingSeries.Capacity];
        private readonly PointF[][] _pts = new PointF[PingSeries.Capacity + 1][];
        private readonly PointF[][] _poly = new PointF[PingSeries.Capacity + 1][];

        // A blue of its own, apart from the graphs' colours: a latency, not a load.
        internal static Color Line { get { return Theme.IsDark ? Color.FromArgb(0x5A, 0xC8, 0xFA) : Color.FromArgb(0x1A, 0x7F, 0xC0); } }

        private Font Hdr() { if (_hdr == null) _hdr = new Font(Font, FontStyle.Bold); return _hdr; }
        private Font Badge() { if (_badge == null) _badge = new Font(Font.FontFamily, 7f, FontStyle.Bold); return _badge; }
        private Font Row()
        {
            if (_row == null || _builtRow != SafeFont.Size(TextSize))
            {
                if (_row != null) _row.Dispose();
                _row = new Font(Font.FontFamily, SafeFont.Size(TextSize), FontStyle.Regular);
                _builtRow = SafeFont.Size(TextSize);
                _widths.Clear();
            }
            return _row;
        }

        // The link line is a detail, a step smaller - like the battery line under the battery tiles - so
        // that "Wi-Fi 6 · 5 GHz · −54 dBm · 1201 Mb/s" fits the overlay's usual width.
        private Font Detail()
        {
            float size = SafeFont.Size(Math.Max(7f, TextSize - 1.5f));
            if (_detail == null || _builtDetail != size)
            {
                if (_detail != null) _detail.Dispose();
                _detail = new Font(Font.FontFamily, size, FontStyle.Regular);
                _builtDetail = size;
            }
            return _detail;
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (_hdr != null) { _hdr.Dispose(); _hdr = null; }
            if (_badge != null) { _badge.Dispose(); _badge = null; }
            if (_row != null) { _row.Dispose(); _row = null; }
            if (_detail != null) { _detail.Dispose(); _detail = null; }
            _badgeSize = Size.Empty;
        }

        // The width of a row text in the row font, kept.
        private int W(Graphics g, string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int w;
            if (_widths.TryGetValue(s, out w)) return w;
            w = TextRenderer.MeasureText(g, s, Row(), Size.Empty, TextFormatFlags.NoPadding).Width;
            if (_widths.Count >= 256) _widths.Clear();   // durations and odd values do not repeat: kept bounded
            _widths[s] = w;
            return w;
        }

        private static Pen PenOf(ref Pen p, Color c, float width)
        {
            if (p == null || p.Color != c || p.Width != width)
            {
                if (p != null) p.Dispose();
                p = new Pen(c, width);
            }
            return p;
        }

        public int PreferredHeight()
        {
            int rows = (Router.Shown ? 1 : 0) + (Internet.Shown ? 1 : 0) + (Status != null ? 1 : 0);
            return LineH(Hdr()) + rows * LineH(Row()) + (Link != null ? LineH(Detail()) : 0) + Pad();
        }

        // Which lines there are: what the section's height depends on.
        public string LinesKey()
        {
            return (Router.Shown ? "r" : "") + (Internet.Shown ? "i" : "") + (Link != null ? "l" : "") + (Status != null ? "s" : "");
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            int pad = Math.Max(4, Width / 24);
            int contentW = Width - 2 * pad;
            int hh = LineH(Hdr()), lh = LineH(Row());
            // Centred in a band taller than its lines; 0 when stacked.
            int y = Math.Max(0, (Height - PreferredHeight()) / 2);

            TextRenderer.DrawText(g, Header, Hdr(), new Rectangle(pad, y, contentW, hh), DimColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            int headRight = pad + contentW;
            if (Vpn) headRight = DrawBadge(g, headRight, y, hh) - Math.Max(4, hh / 4);
            if (!string.IsNullOrEmpty(Note))
            {
                // Only where it fits beside the heading: it is a remark, the tooltip says it too.
                int nw = TextRenderer.MeasureText(g, Note, Detail(), Size.Empty, TextFormatFlags.NoPadding).Width;
                int headW = TextRenderer.MeasureText(g, Header, Hdr(), Size.Empty, TextFormatFlags.NoPadding).Width;
                if (headRight - nw >= pad + headW + Math.Max(6, hh / 2))
                    TextRenderer.DrawText(g, Note, Detail(), new Rectangle(headRight - nw, y, nw, hh), DimColor,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            y += hh;

            Font f = Row();
            Columns cols = Measure(g, contentW, lh);
            if (Router.Shown) { DrawRow(g, Router, pad, y, cols, lh); y += lh; }
            if (Internet.Shown) { DrawRow(g, Internet, pad, y, cols, lh); y += lh; }
            const TextFormatFlags line = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding
                                         | TextFormatFlags.EndEllipsis;
            if (Link != null)
            {
                int dh = LineH(Detail());
                TextRenderer.DrawText(g, Link, Detail(), new Rectangle(pad, y, contentW, dh), DimColor, line);
                y += dh;
            }
            if (Status != null)
            {
                Color ink = StatusInk.IsEmpty ? DimColor : StatusInk;
                int right = 0;
                if (!string.IsNullOrEmpty(StatusRight))
                {
                    right = W(g, StatusRight);
                    TextRenderer.DrawText(g, StatusRight, f, new Rectangle(pad + contentW - right, y, right, lh), ink,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    right += Math.Max(6, lh / 3);
                }
                TextRenderer.DrawText(g, Status, f, new Rectangle(pad, y, Math.Max(0, contentW - right), lh), ink, line);
            }
        }

        // The columns: label, latest ping, jitter, loss, and the graph in what is left - as wide as the
        // widest each can get ("999 ms", "±99", "100%"), so nothing shifts as the numbers change. Short
        // of room the graph goes first, then the jitter.
        private struct Columns { public int Label, Value, Jitter, Loss, Graph, Gap; }

        private Columns Measure(Graphics g, int contentW, int lh)
        {
            Columns c = new Columns();
            c.Gap = Math.Max(4, lh / 3);
            c.Label = Math.Max(W(g, Router.Label), W(g, Internet.Label));
            c.Value = Math.Max(W(g, "999 ms"), Math.Max(Router.Word ? 0 : W(g, Router.Value), Internet.Word ? 0 : W(g, Internet.Value)));
            c.Jitter = Math.Max(W(g, "\u00B199"), Math.Max(W(g, Router.Jitter), W(g, Internet.Jitter)));
            c.Loss = W(g, "100%");
            int used = c.Label + c.Value + c.Jitter + c.Loss + 3 * c.Gap;
            int left = contentW - used - c.Gap;
            if (left >= 2 * lh) c.Graph = left;
            else if (contentW - (c.Label + c.Value + c.Loss + 2 * c.Gap) >= 0) c.Jitter = 0;
            return c;
        }


        private void DrawRow(Graphics g, ConnRow r, int x, int y, Columns c, int lh)
        {
            Font f = Row();
            const TextFormatFlags left = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            const TextFormatFlags right = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            Color alert = Theme.Alert;
            TextRenderer.DrawText(g, r.Label, f, new Rectangle(x, y, c.Label, lh), DimColor, left | TextFormatFlags.EndEllipsis);
            int vx = x + c.Label + c.Gap;
            Color vInk = r.ValueRed ? alert : (r.Quiet ? DimColor : TextColor);
            int lx = vx + c.Value + c.Gap + (c.Jitter > 0 ? c.Jitter + c.Gap : 0);
            if (r.Word)
                // "no reply" and the like: a word, not a number - over the jitter's and the loss's columns
                // too (the graph beside it shows the losses).
                TextRenderer.DrawText(g, r.Value, f, new Rectangle(vx, y, lx + c.Loss - vx, lh), vInk, left | TextFormatFlags.EndEllipsis);
            else
            {
                TextRenderer.DrawText(g, r.Value, f, new Rectangle(vx, y, c.Value, lh), vInk, right);
                if (c.Jitter > 0 && r.Jitter.Length > 0)
                    TextRenderer.DrawText(g, r.Jitter, f, new Rectangle(vx + c.Value + c.Gap, y, c.Jitter, lh), DimColor, right);
                if (r.Loss.Length > 0)
                    TextRenderer.DrawText(g, r.Loss, f, new Rectangle(lx, y, c.Loss, lh), r.LossRed ? alert : DimColor, right);
            }
            if (c.Graph > 0) DrawGraph(g, r, new Rectangle(lx + c.Loss + c.Gap, y + lh / 6, c.Graph, lh - lh / 3));
        }

        // The last two minutes, the way the big graphs draw theirs: a frame, the ping as a line over a
        // faded fill, a lost ping as a red stroke from top to bottom. The same scale for both rows, so
        // the router's few milliseconds sit low under the internet's.
        private void DrawGraph(Graphics g, ConnRow r, Rectangle box)
        {
            if (box.Width < 8 || box.Height < 4) return;
            g.DrawRectangle(PenOf(ref _framePen, Theme.Grid, 1f), box.X, box.Y, box.Width - 1, box.Height - 1);
            if (r.Count < 1) return;
            double top = GraphTopMs > 0 ? GraphTopMs : 1;
            float step = (box.Width - 2) / (float)(PingSeries.Capacity - 1);
            float x0 = box.Right - 1 - step * (r.Count - 1);   // newest at the right edge, like the big graphs
            Color ink = r.ValueRed ? Theme.Alert : Line;
            SmoothingMode was = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Pen lost = PenOf(ref _lostPen, Color.FromArgb(170, Theme.Alert), Math.Max(1f, step * 0.6f));
            for (int i = 0; i < r.Count; i++)
                if (r.Rtt[i] < 0)
                {
                    float x = x0 + step * i;
                    g.DrawLine(lost, x, box.Top + 1, x, box.Bottom - 2);
                }
            Pen pen = PenOf(ref _linePen, ink, 1.2f);
            Color faded = Color.FromArgb(70, ink);
            if (_fillBrush == null || _fillBrush.Color != faded)
            {
                if (_fillBrush != null) _fillBrush.Dispose();
                _fillBrush = new SolidBrush(faded);
            }
            int n = 0;
            for (int i = 0; i <= r.Count; i++)
            {
                if (i < r.Count && r.Rtt[i] >= 0)
                {
                    double frac = Math.Min(1.0, r.Rtt[i] / top);
                    _run[n++] = new PointF(x0 + step * i, box.Bottom - 2 - (float)(frac * (box.Height - 3)));
                    continue;
                }
                // A lost ping breaks the line: each stretch of replies on its own.
                if (n >= 2)
                {
                    PointF[] pts = _pts[n] ?? (_pts[n] = new PointF[n]);
                    PointF[] poly = _poly[n] ?? (_poly[n] = new PointF[n + 2]);
                    Array.Copy(_run, pts, n);
                    Array.Copy(_run, poly, n);
                    poly[n] = new PointF(pts[n - 1].X, box.Bottom - 1);
                    poly[n + 1] = new PointF(pts[0].X, box.Bottom - 1);
                    g.FillPolygon(_fillBrush, poly);
                    g.DrawLines(pen, pts);
                }
                else if (n == 1) g.FillEllipse(_fillBrush, _run[0].X - 1.5f, _run[0].Y - 1.5f, 3f, 3f);
                n = 0;
            }
            g.SmoothingMode = was;
        }

        // "VPN" in a small filled tag at the right end of the heading; returns where it starts.
        private int DrawBadge(Graphics g, int right, int y, int hh)
        {
            string t = "VPN";
            Font f = Badge();
            if (_badgeSize.IsEmpty) _badgeSize = TextRenderer.MeasureText(g, t, f, Size.Empty, TextFormatFlags.NoPadding);
            Size sz = _badgeSize;
            int padX = Math.Max(3, sz.Height / 3), h = Math.Min(hh - 2, sz.Height + 2);
            Rectangle r = new Rectangle(right - sz.Width - 2 * padX, y + (hh - h) / 2, sz.Width + 2 * padX, h);
            SmoothingMode was = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = RoundRect(r, Math.Max(2, h / 3)))
            using (SolidBrush b = new SolidBrush(Theme.Accent)) g.FillPath(b, p);
            g.SmoothingMode = was;
            TextRenderer.DrawText(g, t, f, r, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return r.Left;
        }

        private static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_hdr != null) _hdr.Dispose();
                if (_row != null) _row.Dispose();
                if (_badge != null) _badge.Dispose();
                if (_detail != null) _detail.Dispose();
                if (_framePen != null) _framePen.Dispose();
                if (_linePen != null) _linePen.Dispose();
                if (_lostPen != null) _lostPen.Dispose();
                if (_fillBrush != null) _fillBrush.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // The words the connection is shown in - the section, the notifications, the log - in one place.
    internal static class ConnText
    {
        // "<1 ms", "14 ms", "1350 ms".
        public static string Ms(double ms)
        {
            if (ms < 1) return "<1 ms";
            return Math.Round(ms).ToString("0", CultureInfo.InvariantCulture) + " ms";
        }

        // "42 s", "4 min 12 s", "1 h 5 min": as precise as is useful for how long it is.
        public static string Duration(double seconds)
        {
            long s = (long)Math.Max(0, Math.Round(seconds));
            if (s < 60) return Lang.F("{0} s", s);
            if (s < 3600) return s % 60 == 0 ? Lang.F("{0} min", s / 60) : Lang.F("{0} min {1} s", s / 60, s % 60);
            long m = s / 60;
            return m % 60 == 0 ? Lang.F("{0} h", m / 60) : Lang.F("{0} h {1} min", m / 60, m % 60);
        }

        // The short form, for the section's status line: short enough to leave room for how long, at the
        // overlay's usual width. The whole sentence is in its tooltip.
        public static string KindShort(OutageKind k)
        {
            switch (k)
            {
                case OutageKind.Router: return Lang.T("Router unreachable");
                case OutageKind.Provider: return Lang.T("Outage at the provider");
                case OutageKind.Vpn: return Lang.T("VPN or provider down");
            }
            return Lang.T("Internet down");
        }

        // The whole sentence: the tooltip, and what failed in the log.
        public static string KindLong(OutageKind k)
        {
            switch (k)
            {
                case OutageKind.Router:
                    return Lang.T("No connection to the router: neither the router nor the internet answers. The problem is at home - the Wi-Fi, a cable or the router itself.");
                case OutageKind.Provider:
                    return Lang.T("Internet outage at the provider: the router answers, the internet does not. The problem is beyond the router - the provider, or the router's own line to it.");
                case OutageKind.Vpn:
                    return Lang.T("No internet through the VPN: the router answers, the internet does not. The VPN's server or the provider - from here there is no telling which.");
            }
            return Lang.T("No internet connection. The router does not answer pings at all, so it cannot tell whether the problem is at home or at the provider.");
        }

        // A word for the log's list.
        public static string KindWord(OutageKind k)
        {
            switch (k)
            {
                case OutageKind.Router: return Lang.T("router");
                case OutageKind.Provider: return Lang.T("provider");
                case OutageKind.Vpn: return Lang.T("VPN or provider");
            }
            return Lang.T("internet");
        }

        // How an outage ended, for the log, when it was not the connection coming back: null for that,
        // and for an entry the next one continues.
        public static string EndWord(OutageEnd e)
        {
            switch (e)
            {
                case OutageEnd.Offline: return Lang.T("network went away");
                case OutageEnd.Network: return Lang.T("network changed");
                case OutageEnd.Target: return Lang.T("target changed");
                case OutageEnd.Stopped: return Lang.T("no longer watched");
                case OutageEnd.Asleep: return Lang.T("PC asleep");
                case OutageEnd.Clock: return Lang.T("clock changed");
            }
            return null;
        }

        // "Wi-Fi 6 · 5 GHz · −54 dBm · 1201 Mb/s", "Ethernet · 1 Gb/s"; null when there is nothing to say
        // (another kind of link, or nothing known about it).
        public static string Link(NetEnv e)
        {
            if (e == null || e.Router == null || !e.RouterAdapter.Known) return null;
            AdapterFacts a = e.RouterAdapter;
            List<string> parts = new List<string>();
            if (ConnEnv.IsWifi(a))
            {
                WifiFacts w = e.Wifi;
                parts.Add(ConnEnv.WifiName(w != null ? w.Phy : 0, w != null ? w.FrequencyMhz : 0));
                if (w != null)
                {
                    string band = ConnEnv.Band(w.FrequencyMhz, w.Channel, w.Phy);
                    if (band != null) parts.Add(band);
                    if (w.Rssi < 0) parts.Add("\u2212" + (-w.Rssi).ToString(CultureInfo.InvariantCulture) + " dBm");
                }
            }
            else if (ConnEnv.IsEthernet(a)) parts.Add(Lang.T("Ethernet"));
            else if (ConnEnv.IsMobile(a)) parts.Add(Lang.T("Mobile broadband"));
            else return null;
            string speed = ConnEnv.Speed(a.LinkBitsPerSec);
            if (speed != null) parts.Add(speed);
            return string.Join(" \u00B7 ", parts.ToArray());
        }
    }
}
