using System;
using System.Drawing;
using System.Windows.Forms;

namespace LoadView
{
    // DATA: the data used this billing period (see DataUsage). Its own section rather than more lines in
    // NET totals: those count this session, this counts the plan's period, and the two side by side
    // under one heading would be read as one figure. It looks like its neighbours - the bar of a drive in
    // DRIVES, the rows of a TOP list:
    //
    //   DATA                          resets in 9 days
    //   412 / 500 GB                               82%
    //   [██████████████████████░░░░░]
    //   Today 3.1 GB            on track for 560 GB
    //   Last period 498 GB
    //   Firefox                                  90 GB
    //
    // Without a limit there is no bar, and the first line says since when it counts. Every line under
    // the first two is an option, and the section is as tall as what it shows - none of it before
    // anything is known but a line saying so, and nothing at all when nothing can be known. The figure
    // and the apps are in the section's text size; today, the projection and the last period are
    // remarks, in the smaller size of the headings' notes, which keeps today and the projection on one
    // line at the default width in every language.
    internal sealed class DataPanel : InfoPanelBase
    {
        public DataSnapshot Data = new DataSnapshot();
        public float TextSize = 11f;
        public Color Accent = Color.FromArgb(0x57, 0xD0, 0x6F);   // the NET graph's download colour
        public int AppRows = 3;

        private Font _hdr, _row;
        private float _builtRow = -1;

        private Font Hdr() { if (_hdr == null) _hdr = new Font(Font, FontStyle.Bold); return _hdr; }
        private Font Row()
        {
            if (_row == null || _builtRow != TextSize)
            {
                if (_row != null) _row.Dispose();
                _row = new Font(Font.FontFamily, TextSize, FontStyle.Regular);
                _builtRow = TextSize;
            }
            return _row;
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (_hdr != null) { _hdr.Dispose(); _hdr = null; }
        }

        private int BarH() { return Math.Max(4, (int)Math.Round(LineH(Row()) * 0.4)); }
        private int Gap() { return Math.Max(1, (int)(2 * DeviceDpi / 96f)); }

        private bool HasDetail { get { return Data.Today >= 0 || Data.Projected >= 0 || NoMetered; } }
        private bool NoMetered { get { return Data.MeteredOnly && Data.Used <= 0; } }
        private int Apps { get { return Math.Max(0, Math.Min(AppRows, Data.Apps == null ? 0 : Data.Apps.Length)); } }

        // 0 when there is nothing to show, which the overlay treats as hidden.
        public int ContentHeight()
        {
            if (!Data.Ready && string.IsNullOrEmpty(Data.Message)) return 0;
            int hh = LineH(Hdr()), lh = LineH(Row());
            if (!Data.Ready) return hh + lh + Pad();
            int h = hh + lh;
            if (Data.Cap > 0) h += BarH() + 2 * Gap();
            int nh = LineH(Font);
            if (HasDetail) h += nh;
            if (Data.Last >= 0) h += nh;
            h += Apps * lh;
            return h + Pad();
        }

        // What the height depends on, so the overlay lays out again only when that changes.
        public string LayoutKey()
        {
            return (Data.Ready ? "r" : (string.IsNullOrEmpty(Data.Message) ? "-" : "m")) + (Data.Cap > 0 ? "c" : "")
                + (HasDetail ? "d" : "") + (Data.Last >= 0 ? "l" : "") + Apps + "|" + TextSize + "|" + DeviceDpi;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            int pad = Math.Max(4, Width / 24);
            int contentW = Width - 2 * pad;
            int hh = LineH(Hdr()), lh = LineH(Row()), nh = LineH(Font);
            const TextFormatFlags L = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            const TextFormatFlags R = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            DataSnapshot d = Data;
            // Centred in a band taller than its lines; 0 when stacked.
            int y = Math.Max(0, (Height - ContentHeight()) / 2);

            // The heading, and when the period resets at its right end (if there is room for both).
            string head = Lang.T("DATA");
            TextRenderer.DrawText(g, head, Hdr(), new Rectangle(pad, y, contentW, hh), d.Ready ? Accent : DimColor, L);
            if (d.Ready)
            {
                string resets = DataText.Resets(d.DaysLeft);
                int headW = TextRenderer.MeasureText(g, head, Hdr(), Size.Empty, TextFormatFlags.NoPadding).Width;
                int rw = TextRenderer.MeasureText(g, resets, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
                if (headW + Math.Max(6, hh / 2) + rw <= contentW)
                    TextRenderer.DrawText(g, resets, Font, new Rectangle(pad + contentW - rw, y, rw, hh), DimColor, L);
            }
            y += hh;

            if (!d.Ready)
            {
                TextRenderer.DrawText(g, d.Message ?? "", Row(), new Rectangle(pad, y, contentW, lh), DimColor,
                    L | TextFormatFlags.EndEllipsis);
                return;
            }

            // Used, against the limit: the share at the right in amber or red once it gets there. With no
            // limit, since when it counts instead.
            DataLevel level = d.Level;
            Color levelInk = level == DataLevel.Over ? Theme.Alert : (level == DataLevel.Warn ? Theme.Warn : TextColor);
            string main = d.Cap > 0 ? DataText.OfCap(d.Used, d.Cap, false) : DataText.Amount(d.Used);
            string right = d.Cap > 0 ? DataText.Percent(d.Fraction) : Lang.F("since {0}", DataText.Day(d.CountedSince));
            Pair(g, Row(), main, TextColor, right, d.Cap > 0 ? levelInk : DimColor, pad, y, contentW, lh);
            y += lh;

            if (d.Cap > 0)
            {
                int barH = BarH();
                y += Gap();
                Rectangle track = new Rectangle(pad, y, contentW, barH);
                using (SolidBrush tb = new SolidBrush(Theme.BarTrack)) g.FillRectangle(tb, track);
                int fill = (int)(contentW * Math.Min(1.0, d.Fraction));
                if (fill > 0)
                    using (SolidBrush fb = new SolidBrush(level == DataLevel.Ok ? Accent : levelInk))
                        g.FillRectangle(fb, new Rectangle(pad, y, fill, barH));
                using (Pen bp = new Pen(Theme.BarEdge))
                    g.DrawRectangle(bp, track.X, track.Y, track.Width - 1, track.Height - 1);
                y += barH + Gap();
            }

            if (HasDetail && y + nh <= Height)
            {
                if (NoMetered)
                    TextRenderer.DrawText(g, Lang.T("no metered connection yet"), Font, new Rectangle(pad, y, contentW, nh),
                        DimColor, L | TextFormatFlags.EndEllipsis);
                else
                {
                    string today = d.Today >= 0 ? Lang.F("Today {0}", DataText.Amount(d.Today)) : "";
                    string proj = d.Projected >= 0 ? Lang.F("on track for {0}", DataText.Amount(d.Projected)) : "";
                    bool over = d.Cap > 0 && d.Projected > d.Cap;
                    Pair(g, Font, today, DimColor, proj, over ? Theme.Warn : DimColor, pad, y, contentW, nh);
                }
                y += nh;
            }

            if (d.Last >= 0 && y + nh <= Height)
            {
                TextRenderer.DrawText(g, Lang.F("Last period {0}", DataText.Amount(d.Last)), Font,
                    new Rectangle(pad, y, contentW, nh), DimColor, L | TextFormatFlags.EndEllipsis);
                y += nh;
            }

            // The apps that used the most, as the TOP lists show theirs.
            for (int i = 0; i < Apps; i++)
            {
                if (y + lh > Height) break;   // a band shows as many whole rows as fit
                DataApp a = d.Apps[i];
                string val = DataText.Amount(a.Bytes);
                Size vsz = TextRenderer.MeasureText(g, val, Row());
                TextRenderer.DrawText(g, val, Row(), new Rectangle(pad + contentW - vsz.Width, y, vsz.Width, lh), TextColor, R);
                TextRenderer.DrawText(g, a.Display, Row(), new Rectangle(pad, y, Math.Max(0, contentW - vsz.Width - 6), lh),
                    TextColor, L | TextFormatFlags.EndEllipsis);
                y += lh;
            }
        }

        // A line with a left and a right part. The right one goes when both do not fit: the left one
        // is the figure, the right one the remark.
        private static void Pair(Graphics g, Font f, string left, Color leftInk, string right, Color rightInk, int x, int y, int w, int h)
        {
            const TextFormatFlags L = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            int rw = string.IsNullOrEmpty(right) ? 0 : TextRenderer.MeasureText(g, right, f, Size.Empty, TextFormatFlags.NoPadding).Width;
            int lw = string.IsNullOrEmpty(left) ? 0 : TextRenderer.MeasureText(g, left, f, Size.Empty, TextFormatFlags.NoPadding).Width;
            bool both = rw > 0 && lw + 8 + rw <= w;
            if (!string.IsNullOrEmpty(left))
                TextRenderer.DrawText(g, left, f, new Rectangle(x, y, both ? w - rw - 8 : w, h), leftInk, L | TextFormatFlags.EndEllipsis);
            if (both || (lw == 0 && rw > 0 && rw <= w))
                TextRenderer.DrawText(g, right, f, new Rectangle(x + w - rw, y, rw, h), rightInk, L);
        }

        // The hover text: the period, where the figure comes from, what it counts.
        public static string Tip(DataSnapshot d)
        {
            if (d == null || !d.Ready) return null;
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(Lang.F("Billing period {0} – {1}.", DataText.Date(d.PeriodStart), DataText.Date(d.PeriodEnd.AddDays(-1))));
            sb.Append('\n');
            if (d.Source == DataSource.Windows)
                sb.Append(d.WindowsReadUtc == DateTime.MinValue
                    ? Lang.T("Windows' own count, as last read, and what LoadView has counted since.")
                    : Lang.F("Windows' own count (read at {0}) and what LoadView has counted since.",
                        d.WindowsReadUtc.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)));
            else
                sb.Append(Lang.F("LoadView's own count since {0}: Windows' figures are not available.", DataText.Date(d.CountedSince)));
            sb.Append('\n');
            sb.Append(d.MeteredOnly ? Lang.T("Metered connections only.") : Lang.T("All connections."));
            if (d.MeteredUnknown) sb.Append(' ').Append(Lang.T("Windows has not said which connections are metered yet."));
            if (d.Projected >= 0)
            {
                sb.Append('\n');
                sb.Append(Lang.T("On track for: where the period ends up if the rest of it goes like the days so far."));
            }
            return sb.ToString();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { if (_hdr != null) _hdr.Dispose(); if (_row != null) _row.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
