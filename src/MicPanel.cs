using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LoadView
{
    // One line of the microphone and camera section: its badge (MIC, CAM, or both for one app filming
    // and listening), a word about the mute, and the apps.
    internal sealed class MicLine
    {
        public bool Mic, Cam;
        public bool Live;        // red: the microphone is heard, the camera films
        public string Word;      // "muted", "not muted" (already in the user's language), or null
        public string Names;     // the apps, or null
    }

    // Who is listening and who is filming - and whether the microphone is muted. One line for each, only
    // while something uses them: an empty section asks for no height, and the overlay hides it (see
    // OverlayForm.HeightFor), so day to day it is not there at all.
    //
    // MIC and CAM read the same in every language, as they are printed on headsets and cameras.
    internal sealed class MicPanel : InfoPanelBase
    {
        public const string MicBadge = "MIC", CamBadge = "CAM";

        public MicLine[] Lines = new MicLine[0];
        public float TextSize = 11f;
        // A click on the microphone's line mutes or unmutes it (Settings > Microphone & camera) - set only
        // while there is a microphone to mute.
        public bool Clickable;
        public event EventHandler MuteClicked;

        private Font _hdr, _row;
        private float _builtRow = -1;
        private bool _press;
        private Point _at;

        public MicPanel()
        {
            MouseDown += delegate(object s, MouseEventArgs e)
            {
                _press = e.Button == MouseButtons.Left && OverMute(e.Location);
                _at = e.Location;
            };
            // A click: pressed and released on the line without moving further than Windows' own drag
            // threshold. The line starts no drag of the overlay while clicks mute (see OverlayForm.DragDown).
            MouseUp += delegate(object s, MouseEventArgs e)
            {
                Size slop = SystemInformation.DragSize;
                bool click = _press && e.Button == MouseButtons.Left && OverMute(e.Location)
                             && Math.Abs(e.X - _at.X) <= slop.Width / 2 && Math.Abs(e.Y - _at.Y) <= slop.Height / 2;
                _press = false;
                if (click && MuteClicked != null) MuteClicked(this, EventArgs.Empty);
            };
            MouseMove += delegate(object s, MouseEventArgs e)
            {
                Cursor want = OverMute(e.Location) ? Cursors.Hand : Cursors.Default;
                if (Cursor != want) Cursor = want;
            };
        }

        // What the section says, from what the watch saw: the microphone while something listens (or,
        // with always, whenever there is one), then the camera while something films. A video call - the
        // same apps on both, the microphone on - is one line with both badges.
        public static MicLine[] Build(MicState st, bool cam, bool always)
        {
            List<MicLine> lines = new List<MicLine>();
            if (st == null) return lines.ToArray();
            bool camShown = cam && st.CamInUse;
            string camNames = MicState.Names(st.Cam);
            if (st.MicInUse || (always && st.HasMic))
            {
                MicLine m = new MicLine();
                m.Mic = true;
                if (st.MicInUse)
                {
                    m.Live = st.Mute != MicMute.Muted;
                    m.Word = st.Mute == MicMute.Muted ? Lang.T("muted") : null;
                    m.Names = MicState.Names(st.Mic);
                }
                else
                    m.Word = st.Mute == MicMute.Muted ? Lang.T("muted")
                        : (st.Mute == MicMute.NotMuted ? Lang.T("not muted") : null);
                if (camShown && m.Live && camNames == m.Names) { m.Cam = true; camShown = false; }
                lines.Add(m);
            }
            if (camShown)
            {
                MicLine c = new MicLine();
                c.Cam = true;
                c.Live = true;
                c.Names = camNames;
                lines.Add(c);
            }
            return lines.ToArray();
        }

        // A row per line, and nothing at all with none.
        public int ContentHeight() { return Lines.Length == 0 ? 0 : Lines.Length * RowH() + Pad(); }

        // Docked in a band at the top or bottom: as wide as its longest line, at most a column.
        public int BandWidth(int max)
        {
            if (Lines.Length == 0) return 0;
            int pad = Math.Max(4, max / 24), widest = 0;
            foreach (MicLine l in Lines) widest = Math.Max(widest, LineWidth(l));
            return Math.Min(max, widest + 2 * pad);
        }

        // Over the microphone's line while a click there mutes it.
        public bool OverMute(Point p)
        {
            if (!Clickable || Lines.Length == 0 || !Lines[0].Mic) return false;
            int y0 = Top0();
            return p.Y >= y0 && p.Y < y0 + RowH() && p.X >= 0 && p.X < Width;
        }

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

        private int S(int px) { return Math.Max(1, (int)Math.Round(px * DeviceDpi / 96f)); }

        private int RowH() { return Math.Max(LineH(Hdr()) + S(4), LineH(Row())) + S(2); }

        // Where the first line starts: centred in a band taller than the lines; stacked, at the top.
        private int Top0() { return Pad() / 2 + Math.Max(0, (Height - ContentHeight()) / 2); }

        private Size BadgeSize(string text)
        {
            Size t = TextRenderer.MeasureText(text, Hdr(), Size.Empty, TextFormatFlags.NoPadding);
            return new Size(t.Width + 2 * S(5), LineH(Hdr()) + S(2));
        }

        private int LineWidth(MicLine l)
        {
            int gap = S(6), w = 0;
            if (l.Mic) w += BadgeSize(MicBadge).Width + gap;
            if (l.Cam) w += BadgeSize(CamBadge).Width + gap;
            w += TextRenderer.MeasureText(Tail(l), Row(), Size.Empty, TextFormatFlags.NoPadding).Width;
            return w;
        }

        // The word and the apps: "muted · Microsoft Teams".
        private static string Tail(MicLine l)
        {
            if (string.IsNullOrEmpty(l.Word)) return l.Names ?? "";
            if (string.IsNullOrEmpty(l.Names)) return l.Word;
            return l.Word + " \u00B7 " + l.Names;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            int pad = Math.Max(4, Width / 24), rh = RowH(), gap = S(6);
            int y = Top0();
            foreach (MicLine l in Lines)
            {
                int x = pad;
                if (l.Mic) x = Badge(g, MicBadge, l.Live, x, y, rh) + gap;
                if (l.Cam) x = Badge(g, CamBadge, l.Live, x, y, rh) + gap;
                Rectangle r = new Rectangle(x, y, Math.Max(0, Width - pad - x), rh);
                TextRenderer.DrawText(g, Tail(l), Row(), r, l.Live ? TextColor : DimColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                y += rh;
            }
        }

        // A capsule: filled red with white letters while live, an outline in the dim colour otherwise.
        // Returns where it ends.
        private int Badge(Graphics g, string text, bool live, int x, int y, int rh)
        {
            Size sz = BadgeSize(text);
            Rectangle b = new Rectangle(x, y + (rh - sz.Height) / 2, sz.Width, sz.Height);
            SmoothingMode was = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Capsule(b))
            {
                if (live) using (SolidBrush f = new SolidBrush(Theme.Alert)) g.FillPath(f, p);
                else using (Pen pen = new Pen(DimColor)) g.DrawPath(pen, p);
            }
            g.SmoothingMode = was;
            TextRenderer.DrawText(g, text, Hdr(), b, live ? Color.White : DimColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return b.Right;
        }

        private static GraphicsPath Capsule(Rectangle r)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(2, Math.Min(r.Height, r.Width) - 1);
            Rectangle q = new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1);
            p.AddArc(q.X, q.Y, d, d, 90, 180);
            p.AddArc(q.Right - d, q.Y, d, d, 270, 180);
            p.CloseFigure();
            return p;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { if (_hdr != null) _hdr.Dispose(); if (_row != null) _row.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
