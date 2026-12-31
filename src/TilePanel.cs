using System;
using System.Collections.Generic;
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
        // A dim line under the tiles about a reading that is not coming the way it should - the
        // accurate CPU temperature's helper not starting, say. Null for none. Not drawn in a band,
        // which has no room for it (TOP NET and Settings say the same).
        public string Note;
        // A disk's health on its tile (see DiskHealth), by sensor id: the hover text, and a red label while
        // the drive reports a problem. Null for none - the fans, or drive health switched off.
        public Dictionary<string, string> Tips;
        public HashSet<string> Flagged;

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

        // Where each tile was last drawn, so the mouse can be matched to one (the moon's tooltip).
        private Rectangle[] _tileRects = new Rectangle[0];
        private ToolTip _tip;
        private string _tipText = "";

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
            int note = NoteHeight(width);
            if (n == 0 && note == 0) return 0;

            int h = 0;
            if (n > 0)
            {
                int gap = Gap();
                int cols = Columns(n, width);
                int rows = (n + cols - 1) / cols;
                h = rows * TileScaled() + (rows - 1) * gap;
            }
            if (ShowHeader) h += HeaderH();
            return h + note + TilePad();
        }

        // The note's height at this width, wrapped; 0 without one, and in a band.
        private int NoteHeight(int width)
        {
            if (string.IsNullOrEmpty(Note) || BandRows > 0) return 0;
            int w = Math.Max(20, width - 2 * TilePad());
            return TextRenderer.MeasureText(Note, HeaderFont(), new Size(w, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Height
                + (int)(2 * DeviceDpi / 96f);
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
            if (n == 0 && NoteHeight(Width) == 0) return;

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

            if (_tileRects.Length != n) _tileRects = new Rectangle[n];
            if (n > 0)
            {
                int cols = Columns(n, Width);
                int usable = Width - 2 * margin;

                int tileW = TileWidth(cols, usable);

                int rowW = cols * tileW + (cols - 1) * gap;
                int x0 = margin + Math.Max(0, (usable - rowW) / 2);

                for (int i = 0; i < n; i++)
                {
                    int col = i % cols, row = i / cols;
                    Rectangle r = new Rectangle(x0 + col * (tileW + gap), y + row * (tile + gap), tileW, tile);
                    _tileRects[i] = r;
                    DrawTile(g, r, Items[i]);
                }
                int rows = (n + cols - 1) / cols;
                y += rows * tile + (rows - 1) * gap;
            }

            int nh = NoteHeight(Width);
            if (nh > 0)
            {
                Rectangle nr = new Rectangle(TilePad(), y + (int)(2 * DeviceDpi / 96f),
                    Math.Max(20, Width - 2 * TilePad()), nh);
                TextRenderer.DrawText(g, Note, HeaderFont(), nr, DimColor,
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
        }

        // The moon says "asleep" only to someone who already knows the symbol: hovering it says what
        // is going on. A disk's tile says what the drive reports of its health. Nothing for the other
        // tiles, whose reading speaks for itself.
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string want = "";
            SensorReading[] items = Items;
            Dictionary<string, string> tips = Tips;
            int n = Math.Min(_tileRects.Length, items == null ? 0 : items.Length);
            for (int i = 0; i < n; i++)
            {
                if (!_tileRects[i].Contains(e.Location)) continue;
                string tip;
                if (items[i].IsAsleep) want = AsleepTip(items[i]);
                if (tips != null && items[i].Id != null && tips.TryGetValue(items[i].Id, out tip) && !string.IsNullOrEmpty(tip))
                    want = want.Length > 0 ? want + "\n\n" + tip : tip;
                break;
            }
            if (want == _tipText) return;
            _tipText = want;
            if (_tip == null)
            {
                if (want.Length == 0) return;
                _tip = NewTip();
            }
            _tip.SetToolTip(this, want);
        }

        internal static string AsleepTip()
        {
            return Lang.T("The graphics card is asleep. LoadView does not wake it just to read its temperature.");
        }

        // A hard disk's moon: it has spun down (see DiskTemp.LeaveAlone).
        internal static string AsleepTip(SensorReading s)
        {
            if (s.Class != SensorClass.Disk) return AsleepTip();
            return Lang.T("The disk has spun down. LoadView does not spin it up just to read its temperature.");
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
            HashSet<string> flagged = Flagged;
            bool sick = flagged != null && s.Id != null && flagged.Contains(s.Id);
            TextRenderer.DrawText(g, s.Label, lf, lr, sick ? HotColor : DimColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

            Rectangle vr = new Rectangle(r.Left + 2, top + lh, r.Width - 4, vh);
            if (s.IsAsleep) { DrawMoon(g, vr, r); return; }
            TextRenderer.DrawText(g, Format(s), vf, vr, hot ? HotColor : TextColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }

        // In place of the reading of a component that is asleep (a laptop's discrete GPU while nothing
        // uses it): a crescent moon, the symbol Windows itself uses for Sleep, in the label's dim
        // colour. A word would have to fit a 46 px tile in six languages; the moon needs none. Drawn
        // as a disc with a second disc of the tile's colour over it, which keeps both edges smooth;
        // the second one is clipped to the tile, which it would otherwise overhang on a small one.
        private static void DrawMoon(Graphics g, Rectangle vr, Rectangle tile)
        {
            int d = Math.Max(6, Math.Min(vr.Height, vr.Width) * 3 / 4);
            Rectangle disc = new Rectangle(vr.Left + (vr.Width - d) / 2, vr.Top + (vr.Height - d) / 2, d, d);
            Rectangle bite = new Rectangle(disc.Left + d * 3 / 8, disc.Top - d / 6, d, d);
            System.Drawing.Drawing2D.GraphicsState was = g.Save();
            g.SetClip(tile);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (SolidBrush ink = new SolidBrush(DimColor)) g.FillEllipse(ink, disc);
            using (SolidBrush back = new SolidBrush(TileBack)) g.FillEllipse(back, bite);
            g.Restore(was);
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
                if (_tip != null) _tip.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
