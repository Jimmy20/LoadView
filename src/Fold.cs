using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LoadView
{
    // The fold chevron shared by the graphs and the top-process lists. It is drawn only while the
    // mouse is over the panel, so the overlay looks the same as ever until you reach for it; a click
    // on it folds the panel down to a single row and back. The overlay owns the folded state and
    // remembers it, and never starts a drag from the chevron (OverChevron).
    internal sealed class Fold
    {
        // Each changes what the owner draws, so a change repaints it: a section is otherwise repainted
        // only when what it shows changes (see InfoPanelBase.Set).
        public bool Collapsed { get { return _collapsed; } set { if (_collapsed != value) { _collapsed = value; _owner.Invalidate(); } } }
        public bool Collapsible { get { return _collapsible; } set { if (_collapsible != value) { _collapsible = value; _owner.Invalidate(); } } }   // off in a band docked at the top or bottom
        public bool Hover { get { return _hover; } set { if (_hover != value) { _hover = value; _owner.Invalidate(); } } }
        public event EventHandler ToggleRequested;

        private readonly Control _owner;
        private readonly Func<Rectangle> _zone;   // where a press counts as "fold"
        private bool _collapsed, _collapsible = true, _hover;
        private bool _press;
        private Point _at;

        public Fold(Control owner, Func<Rectangle> zone)
        {
            _owner = owner;
            _zone = zone;
            owner.MouseEnter += delegate { Hover = true; };
            owner.MouseLeave += delegate { Hover = false; };
            owner.MouseDown += delegate(object s, MouseEventArgs e)
            {
                _press = e.Button == MouseButtons.Left && OverChevron(e.Location);
                _at = e.Location;
            };
            // A click: pressed and released on the chevron without moving off it. A press that moves
            // is a drag of the overlay, not a fold.
            owner.MouseUp += delegate(object s, MouseEventArgs e)
            {
                bool click = _press && e.Button == MouseButtons.Left && _zone().Contains(e.Location)
                             && Math.Abs(e.X - _at.X) <= 4 && Math.Abs(e.Y - _at.Y) <= 4;
                _press = false;
                if (click && ToggleRequested != null) ToggleRequested(_owner, EventArgs.Empty);
            };
        }

        public bool OverChevron(Point p) { return Collapsible && Hover && _zone().Contains(p); }

        // Draws ▾ (fold) or ▸ (unfold) at x, centred on a text line of height lineH starting at y,
        // and returns how far the title has to move right to make room - 0 when nothing is drawn.
        public int DrawChevron(Graphics g, int x, int y, int lineH, Color color)
        {
            if (!Collapsible || !Hover) return 0;
            float half = Math.Max(3f, lineH / 4f), cx = x + half, cy = y + lineH / 2f;
            PointF[] tri = Collapsed
                ? new PointF[] { new PointF(cx - half * 0.6f, cy - half), new PointF(cx + half * 0.7f, cy), new PointF(cx - half * 0.6f, cy + half) }
                : new PointF[] { new PointF(cx - half, cy - half * 0.6f), new PointF(cx + half, cy - half * 0.6f), new PointF(cx, cy + half * 0.7f) };
            SmoothingMode was = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush b = new SolidBrush(color)) g.FillPolygon(b, tri);
            g.SmoothingMode = was;
            return (int)(half * 2) + Math.Max(3, lineH / 4);
        }

        // A small pie of fraction (0..1): the track as a full disc, the share on top from 12 o'clock.
        public static void DrawPie(Graphics g, Rectangle r, double fraction, Color fill, Color track)
        {
            if (fraction < 0) fraction = 0; else if (fraction > 1) fraction = 1;
            SmoothingMode was = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush t = new SolidBrush(track)) g.FillEllipse(t, r);
            if (fraction > 0.004)
                using (SolidBrush f = new SolidBrush(fill))
                {
                    if (fraction >= 0.996) g.FillEllipse(f, r);
                    else g.FillPie(f, r, -90f, (float)(360.0 * fraction));
                }
            g.SmoothingMode = was;
        }
    }
}
