using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace LoadView
{
    // A row (or several) of small labelled squares, one per sensor: the label on top, the reading
    // under it. Used for temperatures and for fan speeds, which is why the unit is a property.
    //
    // Temperatures used to be a suffix tacked onto the CPU and GPU graph headers, where they were
    // easy to miss entirely - this gives them a section of their own.
    internal sealed class TilePanel : InfoPanelBase
    {
        public string Header = "TEMPERATURES";
        public SensorReading[] Items = new SensorReading[0];

        public float LabelSize = 8f;
        public float ValueSize = 13f;
        public int TilePx = 46;          // tile height; auto columns aim for roughly square tiles
        public int ColumnsWanted = 0;    // 0 = as many as fit
        // One threshold per component kind, 0 = never highlight that kind. The panel asks the reading
        // what it is rather than being told per tile, so nothing has to be kept in step with Items.
        public double HotCpuC, HotGpuC, HotDiskC, HotOtherC;
        public bool Fahrenheit;
        public bool ShowHeader = true;
        // Stretch the tiles to fill the row instead of keeping them square (Settings -> Temperatures ->
        // Fill the row; shared with Fans).
        public bool FillRow;

        // > 0 while the overlay is docked at the top or bottom: the section is a band of fixed height,
        // so the tiles fill this many rows and take as many columns as they need, instead of the other
        // way round. Set by BandWidth; the vertical layout sets it back to 0.
        public int BandRows;

        // The width this section needs in a band of the given height (and switches it to band mode).
        // Zero when there is nothing to show.
        public int BandWidth(int height)
        {
            int n = Items == null ? 0 : Items.Length;
            if (n == 0) { BandRows = 0; return 0; }
            int gap = Gap(), tile = TileScaled();
            int room = height - TilePad() - (ShowHeader ? HeaderH() : 0);
            int rows = Math.Max(1, Math.Min(n, (room + gap) / (tile + gap)));
            int cols = (n + rows - 1) / rows;
            BandRows = rows;
            int w = 2 * SideMargin() + cols * tile + (cols - 1) * gap;
            // At least as wide as the heading: one or two tiles alone made "TEMPERATURES" "TEMPERAT".
            // The tiles are centred in whatever is left over.
            if (ShowHeader)
                w = Math.Max(w, TextRenderer.MeasureText(Header, HeaderFont(), Size.Empty,
                    TextFormatFlags.NoPadding).Width + 2 * TilePad());
            return w;
        }

        private static Color TileBack { get { return Theme.TileBack; } }
        private static Color HotColor { get { return Theme.Alert; } }

        private Font _labelFont, _valueFont, _headerFont;
        private float _builtLabel, _builtValue;

        private Font LabelFont()
        {
            if (_labelFont == null || _builtLabel != LabelSize)
            {
                if (_labelFont != null) _labelFont.Dispose();
                _labelFont = new Font(Font.FontFamily, LabelSize);
                _builtLabel = LabelSize;
            }
            return _labelFont;
        }

        private Font ValueFont()
        {
            if (_valueFont == null || _builtValue != ValueSize)
            {
                if (_valueFont != null) _valueFont.Dispose();
                _valueFont = new Font(Font.FontFamily, ValueSize, FontStyle.Bold);
                _builtValue = ValueSize;
            }
            return _valueFont;
        }

        private Font HeaderFont()
        {
            if (_headerFont == null) _headerFont = new Font(Font.FontFamily, 7.5f, FontStyle.Bold);
            return _headerFont;
        }

        // Zero when there is nothing to show, so OverlayForm can leave the section out altogether
        // rather than drawing an empty frame -- which is what a machine with no readable sensor gets.
        //
        // width is the width this section is about to be given, in device pixels, and it is a
        // parameter rather than this.Width on purpose. A section with nothing to show gets no bounds
        // at all (see OverlayForm.DoLayout), so the first time it has something, its own Width is
        // still 0 - and a height measured from that reserved one row per sensor while the paint that
        // followed drew a single row, leaving ~150 px of dead space under the fan tiles.
        public int ContentHeight(int width)
        {
            int n = Items == null ? 0 : Items.Length;
            if (n == 0) return 0;

            int gap = Gap();
            int cols = Columns(n, width);
            int rows = (n + cols - 1) / cols;
            int h = rows * TileScaled() + (rows - 1) * gap;
            if (ShowHeader) h += HeaderH();
            return h + TilePad();
        }

        private int TilePad() { return (int)(6 * DeviceDpi / 96f); }
        // Left and right margin for the row of tiles, deliberately smaller than TilePad: six tiles of
        // 46 px in a 300 px window need 276 px, and margins plus gaps were eating the 24 px left over,
        // so a row that plainly fits was wrapping.
        private int SideMargin() { return (int)(4 * DeviceDpi / 96f); }
        private int Gap() { return (int)(3 * DeviceDpi / 96f); }
        private int TileScaled() { return (int)(TilePx * DeviceDpi / 96f); }
        private int HeaderH() { return LineH(HeaderFont()) + (int)(2 * DeviceDpi / 96f); }

        // Tiles keep the size they were configured with and wrap when the row is full. Squeezing them
        // narrower to gain a column was tried and dropped: at the default 46 px a reading like "2412"
        // or "100" already uses 40 of the 42 px inside a tile, so the squeeze buys a place in the row
        // at the price of "24..." in it.
        private int Columns(int n, int width)
        {
            if (BandRows > 0) return (n + BandRows - 1) / BandRows;   // the band's height decides
            if (ColumnsWanted > 0) return Math.Min(ColumnsWanted, n);
            int gap = Gap(), tile = TileScaled();
            int usable = width - 2 * SideMargin();
            if (usable < tile) return 1;
            // Aim for tiles about as wide as they are tall, so they read as squares.
            int fit = (usable + gap) / (tile + gap);
            if (fit < 1) fit = 1;
            return Math.Min(fit, n);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            int n = Items == null ? 0 : Items.Length;
            if (n == 0) return;

            int margin = SideMargin(), gap = Gap(), tile = TileScaled();
            // In a band the section is taller than its tiles: centre them rather than leave the gap
            // underneath. Stacked, the section is exactly as tall as its content and this is 0.
            int y = BandRows > 0 ? Math.Max(0, (Height - ContentHeight(Width)) / 2) : 0;
            if (ShowHeader)
            {
                TextRenderer.DrawText(g, Header, HeaderFont(), new Point(TilePad(), y), DimColor,
                    TextFormatFlags.NoPadding);
                y += HeaderH();
            }

            int cols = Columns(n, Width);
            int usable = Width - 2 * margin;

            int tileW = TileWidth(cols, usable);

            int rowW = cols * tileW + (cols - 1) * gap;
            int x0 = margin + Math.Max(0, (usable - rowW) / 2);

            for (int i = 0; i < n; i++)
            {
                int col = i % cols, row = i / cols;
                Rectangle r = new Rectangle(x0 + col * (tileW + gap), y + row * (tile + gap), tileW, tile);
                DrawTile(g, r, Items[i]);
            }
        }

        // Square tiles by default, not stretched to fill the row: with two sensors on a narrow overlay,
        // filling the width turns them into wide rectangles rather than the little squares this is
        // meant to be. They are as wide as they are tall, and the row is centred - which also means a
        // row of 2 and a row of 4 look like the same component. FillRow is the user's choice of the
        // other look: the columns share the row, and the tiles are as wide as their column.
        internal int TileWidth(int cols, int usable)
        {
            int maxW = (usable - (cols - 1) * Gap()) / Math.Max(1, cols);
            int w = FillRow ? maxW : Math.Min(TileScaled(), maxW);   // very narrow window: fitting wins
            return Math.Max(8, w);
        }

        private void DrawTile(Graphics g, Rectangle r, SensorReading s)
        {
            using (SolidBrush b = new SolidBrush(TileBack)) g.FillRectangle(b, r);

            double limit = HotLimit(s);
            bool hot = s.Kind == SensorKind.Temperature && limit > 0 && s.Value >= limit;
            Font lf = LabelFont(), vf = ValueFont();
            int lh = LineH(lf), vh = LineH(vf);
            int top = r.Top + Math.Max(1, (r.Height - lh - vh) / 2);

            Rectangle lr = new Rectangle(r.Left + 2, top, r.Width - 4, lh);
            TextRenderer.DrawText(g, s.Label, lf, lr, DimColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

            Rectangle vr = new Rectangle(r.Left + 2, top + lh, r.Width - 4, vh);
            TextRenderer.DrawText(g, Format(s), vf, vr, hot ? HotColor : TextColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }

        private double HotLimit(SensorReading s)
        {
            SensorClass c = s.Class;
            if (c == SensorClass.Cpu) return HotCpuC;
            if (c == SensorClass.Gpu) return HotGpuC;
            if (c == SensorClass.Disk) return HotDiskC;
            return HotOtherC;
        }

        private string Format(SensorReading s)
        {
            if (s.Kind == SensorKind.Fan)
                return s.Value.ToString("0", CultureInfo.InvariantCulture);
            double v = Fahrenheit ? s.Value * 9.0 / 5.0 + 32.0 : s.Value;
            return v.ToString("0", CultureInfo.InvariantCulture) + "°";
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
