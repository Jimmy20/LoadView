using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace LoadView
{
    // BATTERIES: one tile per battery - the device's name on top, its charge under it, and a thin bar
    // along the bottom of the tile - and, for the computer's own battery, one line under the tiles
    // with the charge rate, time left and wear. Tiles are as tall as the temperature tiles and as wide
    // as the name needs (up to two and a half tiles), because "MOMENTUM 4" is not "CPU".
    internal sealed class BatteryPanel : InfoPanelBase
    {
        public string Header = "BATTERIES";
        public BatteryReading[] Items = new BatteryReading[0];
        public string Detail = "";      // the lines under the tiles, '\n' between them; "" = none
        public int LowPct = 20;         // red at or below this when not on charge; 0 = never
        public int TilePx = 46;
        public float LabelSize = 8f;
        public float ValueSize = 13f;
        public bool ShowHeader = true;

        // > 0 while docked at the top or bottom: the tiles fill this many rows and take as many
        // columns as they need. Set by BandWidth; the vertical layout sets it back to 0.
        public int BandRows;

        private Font _labelFont, _valueFont, _headerFont;
        private float _builtLabel, _builtValue;

        internal static Color Charge { get { return Theme.IsDark ? Color.FromArgb(0x4C, 0xC3, 0x6E) : Color.FromArgb(0x2E, 0x9E, 0x4F); } }
        internal static Color Bolt { get { return Theme.IsDark ? Color.FromArgb(0xF5, 0xC5, 0x18) : Color.FromArgb(0xC0, 0x84, 0x00); } }

        private Font LabelFont()
        {
            if (_labelFont == null || _builtLabel != SafeFont.Size(LabelSize))
            {
                if (_labelFont != null) _labelFont.Dispose();
                _labelFont = new Font(Font.FontFamily, SafeFont.Size(LabelSize));
                _builtLabel = SafeFont.Size(LabelSize);
            }
            return _labelFont;
        }

        private Font ValueFont()
        {
            if (_valueFont == null || _builtValue != SafeFont.Size(ValueSize))
            {
                if (_valueFont != null) _valueFont.Dispose();
                _valueFont = new Font(Font.FontFamily, SafeFont.Size(ValueSize), FontStyle.Bold);
                _builtValue = SafeFont.Size(ValueSize);
            }
            return _valueFont;
        }

        private Font HeaderFont()
        {
            if (_headerFont == null) _headerFont = new Font(Font.FontFamily, 7.5f, FontStyle.Bold);
            return _headerFont;
        }

        private float S { get { return DeviceDpi / 96f; } }
        private int TilePad() { return (int)(6 * S); }
        private int SideMargin() { return (int)(4 * S); }
        private int Gap() { return (int)(3 * S); }
        private int TileH() { return (int)(TilePx * S); }
        private int HeaderH() { return ShowHeader ? LineH(HeaderFont()) + (int)(2 * S) : 0; }
        private string[] DetailLines() { return string.IsNullOrEmpty(Detail) ? new string[0] : Detail.Split('\n'); }

        // The lines under the tiles as drawn in a panel this wide: one wider than the panel is broken at
        // its " · " ("AirPods Pro: L ~70 % · R ~70 % · case ~60 % (12 min ago)" does not fit 250 px). Not
        // in a band, which takes the width its lines need, within reason, and ends a longer one in "...";
        // width 0 = not broken either.
        // A line takes more rows at once, but goes back to fewer only when they fit with an em to spare:
        // a number that gains a digit and loses it again (9.6 W, 10.4 W, 9.6 W) would otherwise make the
        // whole overlay jump up and down. Worked out once per text and width, so that the height the
        // layout asked for and the rows drawn always agree.
        internal List<string> DetailRows(int width)
        {
            string key = (BandRows > 0 ? "band " : "") + width + "|" + LabelSize + "|" + DeviceDpi + "|" + Font.Name + "|" + Detail;
            if (key == _rowsKey) return _rows;
            string[] lines = DetailLines();
            List<string> rows = new List<string>();
            List<int> counts = new List<int>();
            int room = width - 2 * TilePad(), em = Measure("M");
            for (int i = 0; i < lines.Length; i++)
            {
                List<string> r;
                if (BandRows > 0 || width <= 0) { r = new List<string>(); r.Add(lines[i]); }
                else
                {
                    r = Pack(lines[i], room);
                    int before = _rowCounts.Count == lines.Length ? _rowCounts[i] : 0;
                    if (r.Count < before)
                    {
                        // Kept at as many rows as before while an em less would still need them; should an
                        // em less need even more rows, the fewer that fit are taken (no growing here).
                        List<string> spare = Pack(lines[i], room - em);
                        if (spare.Count == before) r = spare;
                    }
                }
                counts.Add(r.Count);
                rows.AddRange(r);
            }
            _rowsKey = key;
            _rows = rows;
            _rowCounts = counts;
            return rows;
        }

        private string _rowsKey;
        private List<string> _rows = new List<string>();
        private List<int> _rowCounts = new List<int>();

        // One line in as few rows as fit, broken only at its " · ".
        private List<string> Pack(string line, int room)
        {
            List<string> rows = new List<string>();
            if (Measure(line) <= room) { rows.Add(line); return rows; }
            string[] parts = line.Split(new string[] { " · " }, StringSplitOptions.None);
            string row = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string longer = row + " · " + parts[i];
                if (Measure(longer) <= room) row = longer;
                else { rows.Add(row); row = parts[i]; }
            }
            rows.Add(row);
            return rows;
        }

        private int Measure(string s) { return TextRenderer.MeasureText(s, LabelFont(), Size.Empty, TextFormatFlags.NoPadding).Width; }

        private int DetailH(int width)
        {
            int n = DetailRows(width).Count;
            return n == 0 ? 0 : n * LineH(LabelFont()) + Gap();
        }

        // The name a tile shows: the computer's battery and XInput slots are named by LoadView, in
        // the user's language; every other name is the device's own.
        internal static string DisplayName(BatteryReading r)
        {
            if (r.Id == "sys") return Lang.T("Battery");
            if (r.Id != null && r.Id.StartsWith("xinput:", StringComparison.Ordinal))
            {
                int slot;
                int.TryParse(r.Id.Substring(7), NumberStyles.Integer, CultureInfo.InvariantCulture, out slot);
                return Lang.F("Controller {0}", slot + 1);
            }
            return r.Name ?? "";
        }

        internal static string ValueText(BatteryReading r)
        {
            return (r.Approx ? "~" : "") + r.Percent.ToString(CultureInfo.InvariantCulture) + "%";
        }

        // Zero when there is nothing to show, so the section is left out (as on a desktop with no
        // wireless devices).
        public int ContentHeight(int width)
        {
            int n = Items == null ? 0 : Items.Length;
            if (n == 0) return 0;
            int rows;
            Place(width, out rows);
            return TilePad() + HeaderH() + rows * TileH() + (rows - 1) * Gap() + DetailH(width);
        }

        // The width this section needs in a band of the given height (and switches it to band mode).
        public int BandWidth(int height)
        {
            int n = Items == null ? 0 : Items.Length;
            if (n == 0) { BandRows = 0; return 0; }
            int room = height - TilePad() - HeaderH() - DetailH(0);
            BandRows = Math.Max(1, Math.Min(n, (room + Gap()) / (TileH() + Gap())));
            int rows;
            Rectangle[] r = Place(0, out rows);
            int right = 0;
            foreach (Rectangle t in r) right = Math.Max(right, t.Right);
            int w = right + 2 * SideMargin();
            if (ShowHeader)
                w = Math.Max(w, TextRenderer.MeasureText(Header, HeaderFont(), Size.Empty, TextFormatFlags.NoPadding).Width + 2 * TilePad());
            foreach (string line in DetailLines())   // the lines under the tiles: room for them, within reason
                w = Math.Max(w, Math.Min(TextRenderer.MeasureText(line, LabelFont(), Size.Empty, TextFormatFlags.NoPadding).Width
                    + 2 * TilePad(), 3 * TileH()));
            return w;
        }

        private int TileW(BatteryReading r)
        {
            int min = TileH(), max = 5 * TileH() / 2 + Gap();
            int name = TextRenderer.MeasureText(DisplayName(r), LabelFont(), Size.Empty, TextFormatFlags.NoPadding).Width;
            int value = TextRenderer.MeasureText(ValueText(r), ValueFont(), Size.Empty, TextFormatFlags.NoPadding).Width
                + (r.State == ChargeState.Charging ? BoltW() + (int)(2 * S) : 0);
            return Math.Max(min, Math.Min(max, Math.Max(name, value) + (int)(10 * S)));
        }

        private int BoltW() { return Math.Max(5, (int)(LineH(ValueFont()) * 0.45)); }

        // Tile rectangles relative to the top-left of the tile area. Stacked: rows that wrap at the
        // panel's width, each row centred. Band: BandRows rows, filled column by column, each column
        // as wide as its widest tile.
        private Rectangle[] Place(int width, out int rows)
        {
            int n = Items.Length, gap = Gap(), th = TileH();
            Rectangle[] r = new Rectangle[n];
            if (BandRows > 0)
            {
                rows = Math.Min(BandRows, n);
                int x = 0;
                for (int c = 0; c * rows < n; c++)
                {
                    int colW = 0;
                    for (int i = c * rows; i < Math.Min(n, (c + 1) * rows); i++) colW = Math.Max(colW, TileW(Items[i]));
                    for (int i = c * rows; i < Math.Min(n, (c + 1) * rows); i++)
                        r[i] = new Rectangle(x, (i - c * rows) * (th + gap), colW, th);
                    x += colW + gap;
                }
                return r;
            }

            int usable = Math.Max(th, width - 2 * SideMargin());
            rows = 0;
            int start = 0;
            while (start < n)
            {
                int end = start, rowW = 0;
                while (end < n)
                {
                    int w = Math.Min(TileW(Items[end]), usable);
                    int need = rowW == 0 ? w : rowW + gap + w;
                    if (need > usable && end > start) break;
                    rowW = need;
                    end++;
                }
                int x = Math.Max(0, (usable - rowW) / 2);
                for (int i = start; i < end; i++)
                {
                    int w = Math.Min(TileW(Items[i]), usable);
                    r[i] = new Rectangle(x, rows * (th + gap), w, th);
                    x += w + gap;
                }
                rows++;
                start = end;
            }
            return r;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            int n = Items == null ? 0 : Items.Length;
            if (n == 0) return;

            int y = BandRows > 0 ? Math.Max(0, (Height - ContentHeight(Width)) / 2) : 0;
            if (ShowHeader)
            {
                TextRenderer.DrawText(g, Header, HeaderFont(), new Point(TilePad(), y), DimColor, TextFormatFlags.NoPadding);
                y += HeaderH();
            }

            int rows;
            Rectangle[] r = Place(Width, out rows);
            int x0 = SideMargin();
            if (BandRows > 0)
            {
                int right = 0;
                foreach (Rectangle t in r) right = Math.Max(right, t.Right);
                x0 = Math.Max(SideMargin(), (Width - right) / 2);
            }
            int bottom = y;
            for (int i = 0; i < n; i++)
            {
                Rectangle t = r[i];
                t.Offset(x0, y);
                DrawTile(g, t, Items[i]);
                bottom = Math.Max(bottom, t.Bottom);
            }

            int ly = bottom + Gap(), lh = LineH(LabelFont());
            foreach (string line in DetailRows(Width))
            {
                Rectangle dr = new Rectangle(TilePad(), ly, Width - 2 * TilePad(), lh);
                TextRenderer.DrawText(g, line, LabelFont(), dr, DimColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                ly += lh;
            }
        }

        private void DrawTile(Graphics g, Rectangle r, BatteryReading b)
        {
            using (SolidBrush back = new SolidBrush(Theme.TileBack)) g.FillRectangle(back, r);

            bool low = b.IsLow(LowPct);
            Font lf = LabelFont(), vf = ValueFont();
            int lh = LineH(lf), vh = LineH(vf);
            int barH = Math.Max(2, (int)(3 * S));
            int top = r.Top + Math.Max(1, (r.Height - barH - lh - vh) / 2);

            Rectangle lr = new Rectangle(r.Left + 2, top, r.Width - 4, lh);
            TextRenderer.DrawText(g, DisplayName(b), lf, lr, DimColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

            string value = ValueText(b);
            bool bolt = b.State == ChargeState.Charging;
            int vw = TextRenderer.MeasureText(g, value, vf, Size.Empty, TextFormatFlags.NoPadding).Width;
            int boltW = bolt ? BoltW() : 0, boltGap = bolt ? (int)(2 * S) : 0;
            int vx = r.Left + Math.Max(2, (r.Width - vw - boltW - boltGap) / 2);
            Rectangle vr = new Rectangle(vx, top + lh, Math.Min(vw + 2, r.Right - vx - 2), vh);
            TextRenderer.DrawText(g, value, vf, vr, low ? Theme.Alert : TextColor, TextFormatFlags.NoPadding);
            if (bolt) DrawBolt(g, new Rectangle(vx + vw + boltGap, top + lh + vh / 6, boltW, vh * 2 / 3));

            // The level as a bar along the bottom of the tile.
            int inset = (int)(4 * S);
            Rectangle track = new Rectangle(r.Left + inset, r.Bottom - barH - inset / 2, r.Width - 2 * inset, barH);
            using (SolidBrush tb = new SolidBrush(Theme.BarTrack)) g.FillRectangle(tb, track);
            int fill = (int)Math.Round(track.Width * Math.Max(0, Math.Min(100, b.Percent)) / 100.0);
            if (fill > 0)
                using (SolidBrush fb = new SolidBrush(low ? Theme.Alert : Charge))
                    g.FillRectangle(fb, new Rectangle(track.Left, track.Top, fill, barH));
        }

        // A small lightning bolt: drawn, not a glyph, because Segoe UI has none and the fallback font
        // differs from machine to machine.
        internal static void DrawBolt(Graphics g, Rectangle box)
        {
            float[] xs = { 0.62f, 0.10f, 0.46f, 0.30f, 0.92f, 0.54f, 0.74f };
            float[] ys = { 0.00f, 0.58f, 0.58f, 1.00f, 0.38f, 0.38f, 0.00f };
            PointF[] pts = new PointF[xs.Length];
            for (int i = 0; i < xs.Length; i++) pts[i] = new PointF(box.Left + xs[i] * box.Width, box.Top + ys[i] * box.Height);
            SmoothingMode was = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush b = new SolidBrush(Bolt)) g.FillPolygon(b, pts);
            g.SmoothingMode = was;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_labelFont != null) _labelFont.Dispose();
                if (_valueFont != null) _valueFont.Dispose();
                if (_headerFont != null) _headerFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
