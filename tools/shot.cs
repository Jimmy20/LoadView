using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Reflection;
using System.Windows.Forms;
using LoadView;

// Product shot for the store listings: the real overlay panels, laid out in the real order, with
// illustrative readings. Rendered offscreen rather than captured from the screen, so nothing from
// the desktop (or a real IP) ends up in a picture that lives on the internet.
//
// Not part of the app - build.ps1 only compiles src\*.cs. Run it from the repo root:
//
//   & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /main:Shot ^
//       /platform:x64 /codepage:65001 /out:shot.exe /r:System.dll /r:System.Drawing.dll ^
//       /r:System.Windows.Forms.dll /r:System.Management.dll /r:System.IO.Compression.dll ^
//       /r:System.IO.Compression.FileSystem.dll tools\shot.cs src\*.cs
//   .\shot.exe docs
//
// writes, all from the real drawing code:
//   Screenshot.png, Screenshot-light.png   the overlay (dark / light)
//   meter-graphic.png, meter-text.png      the taskbar meter in both styles, on a Windows 11-like taskbar
//   band.png                               the overlay docked at the bottom: graphs above the taskbar
//
// Then tools\make-social.ps1 rebuilds the link card from docs\Screenshot.png.
internal static class Shot
{
    private const int W = 300;

    [STAThread]
    private static void Main(string[] a)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string dir = a.Length > 0 ? a[0] : ".";

        Render(dir + "\\Screenshot.png", ThemeMode.Dark);
        Render(dir + "\\Screenshot-light.png", ThemeMode.Light);
        Theme.Apply(ThemeMode.Dark);
        Meter(dir + "\\meter-graphic.png", MeterStyle.Graphic);
        Meter(dir + "\\meter-text.png", MeterStyle.Text);
        Band(dir + "\\band.png");
        Console.WriteLine("done");
    }

    private static void Render(string path, ThemeMode mode)
    {
        Theme.Apply(mode);
        using (Form f = new Form())
        {
            f.FormBorderStyle = FormBorderStyle.None;
            f.ShowInTaskbar = false;
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-4000, -4000);   // offscreen while its handle exists
            f.Font = new Font("Segoe UI", 9f);
            f.BackColor = Theme.WindowBack;
            f.ClientSize = new Size(W, 1400);

            List<Control> stack = new List<Control>();
            stack.Add(Clock());
            stack.Add(Temps());
            stack.Add(Fans());
            stack.Add(Graph("CPU", "34%", Color.FromArgb(0x4F, 0x8C, 0xFF), Cpu()));
            // Folded to its one line with a pie (3.4.0): any graph or list can be.
            stack.Add(Folded((GraphPanel)Graph("GPU", "18%", Color.FromArgb(0x36, 0xC7, 0x9B), Gpu())));
            stack.Add(Graph("MEM", "21.4/31.7 GB (67%)", Color.FromArgb(0xB0, 0x7C, 0xFF), Mem()));
            stack.Add(Graph("DISK", "6%  R 1.2 / W 0.4 MB/s", Color.FromArgb(0x6F, 0xD0, 0x57), Disk()));
            stack.Add(Net());
            stack.Add(Totals());
            // Three rows each, a choice under Drives & processes (5 by default).
            stack.Add(MakeList("TOP CPU", ListValue.Percent, new string[] { "chrome", "Code", "explorer" },
                new double[] { 9, 6, 3 }, null));
            stack.Add(MakeList("TOP RAM", ListValue.Bytes, new string[] { "chrome", "Code", "firefox" },
                new double[] { 3.7e9, 2.8e9, 1.6e9 }, null));
            stack.Add(MakeList("TOP GPU", ListValue.Percent, new string[] { "Cyberpunk2077", "dwm", "chrome" },
                new double[] { 14, 3, 1 }, null));
            stack.Add(MakeList("TOP DISK", ListValue.Rate, new string[] { "MsMpEng", "OneDrive", "chrome" },
                new double[] { 1.1e6, 240e3, 35e3 }, null));
            stack.Add(MakeList("TOP NET", ListValue.Net, new string[] { "steam", "OneDrive", "chrome" },
                new double[] { 1.62e6, 205e3, 41e3 }, new double[] { 12e3, 190e3, 6e3 }));
            stack.Add(Drives());
            stack.Add(Ip());
            stack.Add(Footer());

            int y = 0;
            foreach (Control c in stack)
            {
                c.BackColor = Theme.PanelBack;
                c.SetBounds(0, y, W, c.Height);
                f.Controls.Add(c);
                y += c.Height;
            }
            f.ClientSize = new Size(W, y);
            f.Show();

            using (Bitmap bmp = new Bitmap(W, y))
            {
                f.DrawToBitmap(bmp, new Rectangle(0, 0, W, y));
                bmp.Save(path, ImageFormat.Png);
            }
            Console.WriteLine(System.IO.Path.GetFileName(path) + ": " + W + "x" + y);
            f.Hide();
        }
    }

    // ---- panels, styled with the app's own defaults ----

    private static Control Clock()
    {
        ClockPanel p = new ClockPanel();
        p.TimeText = "10:24";
        p.SizePt = 50f;
        p.Ink = Theme.DefaultClock(Theme.IsDark);
        p.Height = 92;
        return p;
    }

    private static Control Temps()
    {
        TilePanel p = new TilePanel();
        p.Header = "TEMPERATURES";
        p.TilePx = 46;
        p.HotCpuC = 90; p.HotGpuC = 85; p.HotDiskC = 55; p.HotOtherC = 80;
        p.Items = new SensorReading[]
        {
            S("cpu", "CPU", SensorKind.Temperature, 61),
            S("gpu", "GPU", SensorKind.Temperature, 47),
            S("disk:a", "C:", SensorKind.Temperature, 44),
            S("disk:b", "D:", SensorKind.Temperature, 39),
            S("disk:c", "E:", SensorKind.Temperature, 34),
            S("disk:d", "G:", SensorKind.Temperature, 37)
        };
        p.Width = W;
        p.Height = p.ContentHeight(W);
        return p;
    }

    private static Control Fans()
    {
        TilePanel p = new TilePanel();
        p.Header = "FANS (RPM)";
        p.TilePx = 46;
        p.Items = new SensorReading[]
        {
            S("/lpc/f/1", "CPU", SensorKind.Fan, 1180),
            S("/lpc/f/2", "Sys 1", SensorKind.Fan, 902),
            S("/lpc/f/3", "Sys 2", SensorKind.Fan, 874),
            S("/lpc/f/4", "GPU", SensorKind.Fan, 1420)
        };
        p.Width = W;
        p.Height = p.ContentHeight(W);
        return p;
    }

    private static Control Graph(string title, string value, Color accent, double[] data)
    {
        GraphPanel g = new GraphPanel(false);
        g.Title = title;
        g.ValueText = value;
        g.Accent = accent;
        g.Percent = true;
        g.Height = 120;
        g.Width = W;
        for (int i = 0; i < data.Length; i++) g.Add(data[i]);
        return g;
    }

    private static Control Net()
    {
        GraphPanel g = new GraphPanel(true);
        g.Title = "NET";
        g.ValueText = "\u2193 1.8 MB/s  \u2191 0.2 MB/s";
        g.Accent = Color.FromArgb(0x57, 0xD0, 0x6F);
        g.Accent2 = Color.FromArgb(0xE0, 0x5A, 0x5A);
        g.Percent = false;
        g.Height = 120;
        g.Width = W;
        double[] d = NetData();
        for (int i = 0; i < d.Length; i++) g.Add(d[i], d[i] * 0.16);
        return g;
    }

    private static Control Totals()
    {
        NetTotalsPanel p = new NetTotalsPanel();
        p.DownText = "3.4 GB";
        p.UpText = "412 MB";
        p.TextSize = 12f;
        p.Width = W;
        p.Height = p.PreferredHeight();
        return p;
    }

    private static Control Folded(GraphPanel g)
    {
        g.Collapsible = true;
        g.Collapsed = true;
        g.Height = g.CollapsedHeight(W);
        return g;
    }

    private static Control MakeList(string header, ListValue kind, string[] names, double[] values, double[] up)
    {
        ListPanel p = new ListPanel();
        p.Header = header;
        p.Kind = kind;
        p.TextSize = 11f;
        p.MaxRows = names.Length;
        ProcEntry[] rows = new ProcEntry[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            rows[i].Name = names[i];
            rows[i].Value = values[i];
            rows[i].Up = up == null ? 0 : up[i];
        }
        p.Rows = rows;
        p.Width = W;
        p.Height = p.PreferredHeight();
        return p;
    }

    private static Control Drives()
    {
        DrivesPanel p = new DrivesPanel();
        p.DriveRowPx = 50;
        p.LabelSize = 9f;
        p.Drives = new DriveLine[] { D("C:", 412, 931), D("D:", 690, 1863) };
        p.Width = W;
        p.Height = p.ContentHeight(p.Drives.Length) + 8;
        return p;
    }

    private static Control Ip()
    {
        IpPanel p = new IpPanel();
        p.Lan = "192.168.1.23";
        p.Wan = "203.0.113.42";
        p.ShowWan = true;
        p.TextSize = 11f;
        p.Width = W;
        p.Height = p.PreferredHeight();
        return p;
    }

    private static Control Footer()
    {
        FooterPanel p = new FooterPanel();
        p.DateText = "21.12.2026";
        p.DayText = "Monday";
        p.DateSizePt = 20f;
        p.DaySizePt = 25f;
        p.DateBold = true;
        p.DayBold = true;
        p.DateInk = Theme.DefaultDate(Theme.IsDark);
        p.DayInk = Theme.DefaultDay(Theme.IsDark);
        p.Width = W;
        p.Height = p.PreferredHeight();
        return p;
    }

    // ---- data that looks like a working machine, not a sine wave ----

    private static double[] Cpu()
    {
        double[] d = new double[60];
        Random r = new Random(7);
        double v = 22;
        for (int i = 0; i < d.Length; i++)
        {
            v += r.Next(-9, 11);
            if (i == 34) v = 71;
            if (i == 35) v = 64;
            if (v < 6) v = 6;
            if (v > 88) v = 88;
            d[i] = v;
        }
        return d;
    }

    private static double[] Gpu()
    {
        double[] d = new double[60];
        Random r = new Random(11);
        for (int i = 0; i < d.Length; i++) d[i] = 6 + r.Next(0, 14) + (i > 40 ? 12 : 0);
        return d;
    }

    private static double[] Mem()
    {
        double[] d = new double[60];
        for (int i = 0; i < d.Length; i++) d[i] = 63 + (i / 12.0) + (i % 7 == 0 ? 1 : 0);
        return d;
    }

    private static double[] Disk()
    {
        double[] d = new double[60];
        Random r = new Random(3);
        for (int i = 0; i < d.Length; i++) d[i] = r.Next(0, 9);
        d[18] = 46; d[19] = 61; d[20] = 28; d[44] = 37;
        return d;
    }

    private static double[] NetData()
    {
        double[] d = new double[60];
        Random r = new Random(5);
        for (int i = 0; i < d.Length; i++) d[i] = 0.1 + r.NextDouble() * 0.5;
        for (int i = 26; i < 34; i++) d[i] = 1.4 + r.NextDouble() * 0.7;
        return d;
    }

    private static SensorReading S(string id, string label, SensorKind k, double v)
    {
        SensorReading s = new SensorReading();
        s.Id = id; s.Label = label; s.Kind = k; s.Value = v;
        return s;
    }

    private static DriveLine D(string label, double used, double total)
    {
        DriveLine d = new DriveLine();
        d.Label = label; d.UsedGB = used; d.TotalGB = total;
        d.FreeGB = total - used; d.Pct = used / total * 100.0;
        return d;
    }

    // ---- the taskbar meter, drawn by TaskbarMeter itself, on a Windows 11-like taskbar ----

    private const int Dpi = 192;   // drawn at 200 %: sharp on high-density screens, shown at half size

    private static void Meter(string path, MeterStyle style)
    {
        int barH = 48 * Dpi / 96;
        Bitmap meter = MeterBitmap(style, Dpi, barH);
        int trayW = 330 * Dpi / 96, lead = 40 * Dpi / 96;
        int width = lead + meter.Width + 20 * Dpi / 96 + trayW;
        using (Bitmap bmp = new Bitmap(width, barH))
        using (Graphics g = Graphics.FromImage(bmp))
        {
            Taskbar(g, width, barH);
            g.DrawImage(meter, lead, 0);
            Tray(g, width - trayW, barH, trayW, Dpi);
            bmp.Save(path, ImageFormat.Png);
            Console.WriteLine(System.IO.Path.GetFileName(path) + ": " + width + "x" + barH);
        }
        meter.Dispose();
    }

    private static Bitmap MeterBitmap(MeterStyle style, int dpi, int barH)
    {
        List<MeterCell> cells = new List<MeterCell>();
        Settings d = new Settings();
        cells.Add(Pie("CPU", 13, d.CpuColor));
        cells.Add(Pie("RAM", 62, d.MemColor));
        cells.Add(Pie("GPU", 18, d.GpuColor));
        cells.Add(Tile("CPU", 61, false));
        cells.Add(Rate("\u2193", "1.6 MB/s", d.NetDownColor));
        cells.Add(Rate("\u2191", "190 kB/s", d.NetUpColor));
        cells.Add(Rate("R", "1.1 MB/s", Color.Empty));
        cells.Add(Rate("W", "240 kB/s", Color.Empty));
        cells.Add(Pie("C:", 44, Color.FromArgb(0x4F, 0x8C, 0xFF)));

        TaskbarMeter m = new TaskbarMeter();
        Set(m, "_pt", 9f);
        Call(m, "Fonts", dpi);
        Set(m, "_cells", cells);
        Set(m, "_style", style);
        bool graphic = style == MeterStyle.Graphic;
        Set(m, "_graphicNow", graphic);

        int padV = 2 * dpi / 96;
        Bitmap meter;
        if (graphic)
        {
            TaskbarMeter.Row row = m.MeasureRow(cells, barH - 2 * padV, dpi);
            meter = m.Draw(new Size(row.Width + 16, barH), new Rectangle(8, padV, row.Width, barH - 2 * padV), 1, dpi, true);
        }
        else
        {
            TaskbarMeter.Block b = m.Measure(cells, 2, dpi);
            meter = m.Draw(new Size(b.Width + 16, barH), new Rectangle(8, (barH - b.Height) / 2, b.Width, b.Height), 2, dpi, true);
        }
        m.Dispose();
        return meter;
    }

    private static MeterCell Pie(string label, double pct, Color fill)
    {
        MeterCell c = new MeterCell();
        c.Label = label; c.Value = Math.Round(pct) + "%"; c.Widest = "100%";
        c.Shape = MeterShape.Pie; c.Fraction = pct / 100.0; c.Fill = fill;
        return c;
    }

    private static MeterCell Tile(string label, double deg, bool hot)
    {
        MeterCell c = new MeterCell();
        c.Label = label; c.Value = deg + "\u00B0C"; c.Widest = "100\u00B0C"; c.Alert = hot;
        c.Shape = MeterShape.Tile; c.Short = deg + "\u00B0";
        return c;
    }

    private static MeterCell Rate(string label, string value, Color ink)
    {
        MeterCell c = new MeterCell();
        c.Label = label; c.Value = value; c.Widest = "999.9 MB/s"; c.LabelInk = ink;
        c.Shape = MeterShape.Rate;
        return c;
    }

    // Windows 11's dark taskbar, and its tray drawn with the system's own icon font.
    private static void Taskbar(Graphics g, int w, int h)
    {
        using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, 0, w, h),
            Color.FromArgb(34, 34, 38), Color.FromArgb(28, 28, 31), 90f))
            g.FillRectangle(b, 0, 0, w, h);
        using (Pen top = new Pen(Color.FromArgb(52, 52, 58))) g.DrawLine(top, 0, 0, w, 0);
    }

    private static void Tray(Graphics g, int x, int h, int w, int dpi)
    {
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        string iconFont = "Segoe Fluent Icons";
        using (Font test = new Font(iconFont, 10f)) if (test.Name != iconFont) iconFont = "Segoe MDL2 Assets";
        float s = dpi / 96f;
        using (Font icons = new Font(iconFont, 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Font clock = new Font("Segoe UI", 12f * s, FontStyle.Regular, GraphicsUnit.Pixel))
        using (SolidBrush ink = new SolidBrush(Color.FromArgb(240, 240, 244)))
        {
            // chevron, network, volume, battery
            string[] glyphs = { "\uE70E", "\uE701", "\uE767", "\uE83F" };
            float gx = x + 6 * s;
            float gy = (h - icons.GetHeight(96f)) / 2f + 2 * s;
            foreach (string gl in glyphs) { g.DrawString(gl, icons, ink, gx, gy); gx += 26 * s; }
            StringFormat right = new StringFormat(); right.Alignment = StringAlignment.Far;
            RectangleF cr = new RectangleF(x, h / 2f - clock.GetHeight(96f) - 1 * s, w - 14 * s, clock.GetHeight(96f) + 2);
            g.DrawString("14:32", clock, ink, cr, right);
            cr.Y = h / 2f + 1 * s;
            g.DrawString("21.12.2026", clock, ink, cr, right);
        }
    }

    // ---- docked at the bottom: the sections side by side above the taskbar (OverlayForm.LayoutBand) ----

    private static void Band(string path)
    {
        const int bandW = 1600, bandH = 120, gap = 1;
        using (Form f = new Form())
        {
            f.FormBorderStyle = FormBorderStyle.None;
            f.ShowInTaskbar = false;
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-4000, -4000);
            f.Font = new Font("Segoe UI", 9f);
            f.BackColor = Theme.WindowBack;
            f.ClientSize = new Size(bandW, bandH);

            TilePanel temps = (TilePanel)Temps();
            List<Control> cs = new List<Control>();
            List<int> widths = new List<int>();
            List<bool> flex = new List<bool>();
            Action<Control, int, bool> add = delegate(Control c, int cw, bool fl) { cs.Add(c); widths.Add(cw); flex.Add(fl); };
            add(temps, temps.BandWidth(bandH), false);
            add(Graph("CPU", "34%", Color.FromArgb(0x4F, 0x8C, 0xFF), Cpu()), W, true);
            add(Graph("GPU", "18%", Color.FromArgb(0x36, 0xC7, 0x9B), Gpu()), W, true);
            add(Graph("MEM", "21.4/31.7 GB (67%)", Color.FromArgb(0xB0, 0x7C, 0xFF), Mem()), W, true);
            add(Graph("DISK", "6%  R 1.2 / W 0.4 MB/s", Color.FromArgb(0x6F, 0xD0, 0x57), Disk()), W, true);
            add(Net(), W, true);
            add(MakeList("TOP CPU", ListValue.Percent, new string[] { "chrome", "Code", "explorer", "svchost" },
                new double[] { 9, 6, 3, 2 }, null), 250, false);

            MethodInfo fit = typeof(OverlayForm).GetMethod("FitBand", BindingFlags.NonPublic | BindingFlags.Static);
            int[] fw = (int[])fit.Invoke(null, new object[] { bandW, gap, widths.ToArray(), flex.ToArray(), 125 });
            int x = 0;
            for (int i = 0; i < cs.Count; i++)
            {
                if (fw[i] <= 0) continue;
                cs[i].BackColor = Theme.PanelBack;
                cs[i].SetBounds(x, 0, fw[i], bandH);
                f.Controls.Add(cs[i]);
                x += fw[i] + gap;
            }
            f.Show();

            int barH = 48;
            using (Bitmap bmp = new Bitmap(bandW, bandH + barH))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                using (Bitmap band = new Bitmap(bandW, bandH))
                {
                    f.DrawToBitmap(band, new Rectangle(0, 0, bandW, bandH));
                    g.DrawImage(band, 0, 0);
                }
                g.TranslateTransform(0, bandH);
                Taskbar(g, bandW, barH);
                // ... and the graphical taskbar meter in it, beside the tray.
                int trayW = 330;
                using (Bitmap meter = MeterBitmap(MeterStyle.Graphic, 96, barH))
                    g.DrawImage(meter, bandW - trayW - 20 - meter.Width, 0);
                Tray(g, bandW - trayW, barH, trayW, 96);
                g.ResetTransform();
                bmp.Save(path, ImageFormat.Png);
                Console.WriteLine(System.IO.Path.GetFileName(path) + ": " + bandW + "x" + (bandH + barH));
            }
            f.Hide();
        }
    }

    private static void Set(object o, string name, object v)
    {
        o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(o, v);
    }

    private static object Call(object o, string name, params object[] args)
    {
        return o.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(o, args);
    }
}
