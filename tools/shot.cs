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
//       /r:System.IO.Compression.FileSystem.dll /r:System.Core.dll /r:System.Web.Extensions.dll ^
//       tools\shot.cs src\*.cs
//   .\shot.exe docs
//
// writes, all from the real drawing code:
//   Screenshot.png, Screenshot-light.png   the overlay (dark / light)
//   meter-graphic.png, meter-text.png      the taskbar meter in both styles, on a Windows 11-like taskbar
//   band.png                               the overlay docked at the bottom: graphs above the taskbar
//   batteries.png                          a laptop's corner: the BATTERIES section and the battery pies
//                                          in the taskbar meter
//
//   .\shot.exe DIR frames   writes frame-00.png .. frame-47.png: a looping demo (overlay + taskbar meter)
//                           that tools\make-gif.py turns into demo.gif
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
        Lang.Apply(UiLanguage.English);   // the battery names and lines LoadView words itself
        string dir = a.Length > 0 ? a[0] : ".";
        if (a.Length > 1 && a[1] == "frames") { Theme.Apply(ThemeMode.Dark); Frames(dir); return; }

        Render(dir + "\\Screenshot.png", ThemeMode.Dark);
        Render(dir + "\\Screenshot-light.png", ThemeMode.Light);
        Theme.Apply(ThemeMode.Dark);
        Meter(dir + "\\meter-graphic.png", MeterStyle.Graphic);
        Meter(dir + "\\meter-text.png", MeterStyle.Text);
        Band(dir + "\\band.png");
        BatteryScene(dir + "\\batteries.png");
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

            // In the default order (Settings.AllSections), on a desktop in a video call.
            List<Control> stack = new List<Control>();
            stack.Add(Clock());
            stack.Add(Mic());
            stack.Add(Temps());
            stack.Add(Fans());
            stack.Add(BatteryTiles(Devices(), null, W));
            // The real clock beside the usage (4.2.0), as OverlayForm.CpuValue gives it.
            GraphPanel cpu = (GraphPanel)Graph("CPU", "34%", Color.FromArgb(0x4F, 0x8C, 0xFF), Cpu());
            cpu.ValueForms = new string[] { "34% \u00B7 " + CpuClock.Text(4210), "34%" };
            stack.Add(cpu);
            // Folded to its one line with a pie (3.4.0): any graph or list can be.
            stack.Add(Folded((GraphPanel)Graph("GPU", "18%", Color.FromArgb(0x36, 0xC7, 0x9B), Gpu())));
            stack.Add(Graph("MEM", "21.4/31.7 GB (67%)", Color.FromArgb(0xB0, 0x7C, 0xFF), Mem()));
            stack.Add(Graph("DISK", "6%  R 1.2 / W 0.4 MB/s", Color.FromArgb(0x6F, 0xD0, 0x57), Disk()));
            stack.Add(Net());
            stack.Add(Power());
            stack.Add(Totals());
            // By app (4.2.0): the apps' own names, and in TOP RAM how many processes each line adds up -
            // Microsoft Teams' nine being mostly msedgewebview2. Three rows each, a choice under Drives &
            // processes (5 by default); TOP GPU and TOP DISK folded to their busiest app.
            stack.Add(MakeList("TOP CPU", ListValue.Percent,
                new string[] { "Google Chrome", "Visual Studio Code", "Microsoft Teams" },
                new double[] { 9, 6, 3 }, null));
            ListPanel ram = MakeList("TOP RAM", ListValue.Bytes,
                new string[] { "Google Chrome", "Windows", "Microsoft Teams" },
                new double[] { 3.7e9, 2.9e9, 1.9e9 }, null);
            ram.ShowCounts = true;
            ram.Rows[0].Count = 23;
            ram.Rows[1].Count = 112; ram.Rows[1].Aggregate = true;
            ram.Rows[2].Count = 9;
            stack.Add(ram);
            stack.Add(FoldedList(MakeList("TOP GPU", ListValue.Percent,
                new string[] { "Cyberpunk 2077", "Desktop Window Manager", "Google Chrome" },
                new double[] { 14, 3, 1 }, null)));
            stack.Add(FoldedList(MakeList("TOP DISK", ListValue.Rate,
                new string[] { "Microsoft OneDrive", "Steam", "Google Chrome" },
                new double[] { 1.1e6, 240e3, 35e3 }, null)));
            stack.Add(MakeList("TOP NET", ListValue.Net, new string[] { "Steam", "Microsoft OneDrive", "Google Chrome" },
                new double[] { 1.62e6, 205e3, 41e3 }, new double[] { 12e3, 190e3, 6e3 }));
            stack.Add(Drives());
            stack.Add(Ip());
            stack.Add(Conn());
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

    private static Control FoldedList(ListPanel p)
    {
        p.Collapsible = true;
        p.Collapsed = true;
        p.Height = p.CollapsedHeight();
        return p;
    }

    // The microphone and camera (4.2.0): one line with both badges for a video call, red while live.
    private static Control Mic()
    {
        MicPanel p = new MicPanel();
        p.Font = new Font("Segoe UI", 9f);
        MicLine l = new MicLine();
        l.Mic = true; l.Cam = true; l.Live = true;
        l.Names = "Microsoft Teams";
        p.Lines = new MicLine[] { l };
        p.TextSize = 11f;
        p.Width = W;
        p.Height = p.ContentHeight();
        return p;
    }

    // POWER (4.2.0): an Intel processor's and a graphics card's draw, and the running cost of the two
    // (Settings -> Power), worded by the app's own PowerText.
    private static Control Power()
    {
        Settings st = new Settings();
        PowerFigures f = new PowerFigures();
        f.CpuValid = true; f.CpuW = 28;
        f.GpuValid = true; f.GpuW = 41;
        f.Kind = PowerTotal.Parts;
        f.TotalW = f.CpuW + f.GpuW;

        GraphPanel g = new GraphPanel(false);
        g.Title = "POWER";
        g.Accent = st.PowerColor;
        g.Percent = false;
        g.MinScale = 10;
        g.ValueForms = new string[] { PowerText.Header(f), PowerText.Short(f) };
        g.ValueText = g.ValueForms[0];

        st.PowerCostOn = true;
        st.PowerPrice = 0.30;
        st.PowerCurrency = "\u20AC";
        System.Globalization.CultureInfo money = new System.Globalization.CultureInfo("en-IE");
        g.SubText = PowerText.CostForms(f, 550, 13000, new DateTime(2026, 12, 21), st, money,
            Lang.DayCulture(DayLanguage.App));

        g.Height = 120;
        g.Width = W;
        double[] d = PowerData();
        for (int i = 0; i < d.Length; i++) g.Add(d[i]);
        return g;
    }

    // CONNECTION (4.2.0): the router and the internet pinged side by side, the link, today's outages.
    private static Control Conn()
    {
        ConnPanel p = new ConnPanel();
        p.Font = new Font("Segoe UI", 9f);
        p.Header = "CONNECTION";
        p.TextSize = 10f;
        Pings(p.Router, "Router", 2.4, 1.2, 1);
        Pings(p.Internet, "Internet", 13, 3, 2);
        double top = 10;
        for (int i = 0; i < p.Router.Count; i++) top = Math.Max(top, p.Router.Rtt[i]);
        for (int i = 0; i < p.Internet.Count; i++) top = Math.Max(top, p.Internet.Rtt[i]);
        // OverlayForm.NiceMs's steps (10, 20, 50, 100 ... ms), without touching the form's statics.
        double nice = 10;
        while (nice < top) nice *= nice.ToString(System.Globalization.CultureInfo.InvariantCulture).StartsWith("2") ? 2.5 : 2;
        p.GraphTopMs = nice;
        p.Link = string.Join(" \u00B7 ", new string[] { ConnEnv.WifiName(10, 5500), ConnEnv.Band(5500, 100, 10),
            "\u221254 dBm", ConnEnv.Speed(1201000000L) });
        p.Status = "No outages today";
        p.StatusInk = Color.Empty;
        p.Width = W;
        p.Height = p.PreferredHeight();
        return p;
    }

    private static void Pings(ConnRow row, string label, double baseMs, double spread, int seed)
    {
        row.Shown = true;
        row.Label = label;
        Random r = new Random(seed);
        row.Count = row.Rtt.Length;
        for (int i = 0; i < row.Count; i++) row.Rtt[i] = baseMs + r.NextDouble() * spread + (i == 41 ? 9 : 0);
        row.Value = ConnText.Ms(row.Rtt[row.Count - 1]);
        row.Jitter = "\u00B1" + Math.Round(spread / 2 + 0.5).ToString("0");
        row.Loss = "0%";
    }

    private static ListPanel MakeList(string header, ListValue kind, string[] names, double[] values, double[] up)
    {
        ListPanel p = new ListPanel();
        p.Header = header;
        p.HeaderInk = HeaderInk(header);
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

    // Each TOP list's heading in its graph's colour (4.1.1), as OverlayForm sets them.
    private static Color HeaderInk(string header)
    {
        Settings d = new Settings();
        switch (header)
        {
            case "TOP CPU": return d.CpuColor;
            case "TOP RAM": return d.MemColor;
            case "TOP GPU": return d.GpuColor;
            case "TOP DISK": return d.DiskColor;
            case "TOP NET": return d.NetDownColor;
        }
        return Color.Empty;
    }

    private static Control Drives()
    {
        DrivesPanel p = new DrivesPanel();
        p.DriveRowPx = 50;
        p.LabelSize = 9f;
        p.Drives = new DriveLine[] { D("C:", 412, 931), D("D:", 690, 1863) };
        // SSD health (4.2.0) with Drive health set to Always, worded by DiskHealth itself; dim, as all is well.
        p.Health = new DiskHealthLine[] { DiskHealth.Line(H("C:", 3, 18.4e12, 2310), 0),
                                          DiskHealth.Line(H("D:", 11, 61.2e12, 9870), 0) };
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

    // Illustrative wireless devices, one of each kind LoadView reads: a mouse and a keyboard on their
    // receivers, a headset running low (so red), a controller on charge and a phone through Phone Link.
    private static BatteryReading[] Devices()
    {
        return new BatteryReading[]
        {
            B("dev:1532:00c1:Viper V3 Pro", "Viper V3 Pro", BatteryKind.Mouse, 71, ChargeState.Discharging),
            B("dev:1038:227e:Arctis Nova 7", "Arctis Nova 7", BatteryKind.Headset, 17, ChargeState.Discharging),
            B("logi:c548:2:MX Keys S", "MX Keys S", BatteryKind.Keyboard, 92, ChargeState.Discharging),
            B("dev:054c:0ce6:DualSense", "DualSense", BatteryKind.Gamepad, 48, ChargeState.Charging),
            B("phone:demo", "Pixel 9", BatteryKind.Phone, 64, ChargeState.Discharging)
        };
    }

    private static BatteryReading B(string id, string name, BatteryKind k, int pct, ChargeState st)
    {
        BatteryReading r = new BatteryReading();
        r.Id = id; r.Name = name; r.Kind = k; r.Percent = pct; r.State = st; r.Source = "demo";
        return r;
    }

    private static BatteryPanel BatteryTiles(BatteryReading[] items, string detail, int w)
    {
        BatteryPanel p = new BatteryPanel();
        p.Font = new Font("Segoe UI", 9f);   // the overlay's font, before the panel has a parent
        p.Header = "BATTERIES";
        p.Items = items;
        p.Detail = detail ?? "";
        p.LowPct = 20;
        p.Width = w;
        p.Height = p.ContentHeight(w);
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

    private static DiskHealthReading H(string label, int wear, double written, long hours)
    {
        DiskHealthReading r = new DiskHealthReading();
        r.Id = "disk:demo-" + label; r.Label = label; r.Model = "NVMe SSD"; r.Nvme = true;
        r.Critical = 0; r.Spare = 100; r.SpareMin = 10; r.Wear = wear; r.Written = written;
        r.Hours = hours; r.Errors = 0; r.UnsafeShutdowns = 14;
        return r;
    }

    private static double[] PowerData()
    {
        double[] d = new double[60];
        Random r = new Random(9);
        double v = 48;
        for (int i = 0; i < d.Length; i++)
        {
            v += r.Next(-6, 7);
            if (i >= 30 && i < 38) v = 95 + r.Next(0, 18);
            if (i == 38) v = 60;
            if (v < 38) v = 38;
            d[i] = v;
        }
        d[d.Length - 1] = 69;
        return d;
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
        return MeterBitmap(style, dpi, barH, null);
    }

    private static Bitmap MeterBitmap(MeterStyle style, int dpi, int barH, List<MeterCell> given)
    {
        List<MeterCell> cells = given ?? new List<MeterCell>();
        if (given == null)
        {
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
        BatteryReading[] dev = Devices();
        cells.Add(BattPie("MOUSE", dev[0]));
        cells.Add(BattPie("HEAD", dev[1]));
        }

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

    // As OverlayForm builds the meter's battery item: a green pie, red when low, the label in the
    // bolt's yellow while it charges.
    private static MeterCell BattPie(string label, BatteryReading b)
    {
        MeterCell c = new MeterCell();
        c.Label = label; c.Value = BatteryPanel.ValueText(b); c.Widest = "~100%";
        c.Alert = b.IsLow(20);
        c.LabelInk = b.State == ChargeState.Charging ? BatteryPanel.Bolt : Color.Empty;
        c.Shape = MeterShape.Pie; c.Fraction = b.Percent / 100.0; c.Fill = BatteryPanel.Charge;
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

    // ---- batteries: a laptop's corner, the BATTERIES section above and the meter's pies below ----

    private static void BatteryScene(string path)
    {
        const int ow = 330, barH = 48, trayW = 330, top = 22;
        Theme.Apply(ThemeMode.Dark);
        BatteryReading laptop = B("sys", "Battery", BatteryKind.System, 86, ChargeState.Charging);
        BatteryReading[] dev = Devices();
        List<BatteryReading> all = new List<BatteryReading>();
        all.Add(laptop);
        all.AddRange(dev);
        SystemPower pw = new SystemPower();
        pw.Present = true; pw.Online = true; pw.RateMw = 18400; pw.SecondsToFull = 42 * 60; pw.SecondsLeft = -1; pw.HealthPct = 81;

        Settings d = new Settings();
        List<MeterCell> cells = new List<MeterCell>();
        cells.Add(Pie("CPU", 13, d.CpuColor));
        cells.Add(Pie("RAM", 62, d.MemColor));
        cells.Add(BattPie("BAT", laptop));
        cells.Add(BattPie("MOUSE", dev[0]));
        cells.Add(BattPie("HEAD", dev[1]));
        cells.Add(BattPie("KEYB", dev[2]));
        cells.Add(BattPie("PAD", dev[3]));
        cells.Add(BattPie("PHONE", dev[4]));

        using (Form f = new Form())
        using (Bitmap meter = MeterBitmap(MeterStyle.Graphic, 96, barH, cells))
        {
            f.FormBorderStyle = FormBorderStyle.None;
            f.ShowInTaskbar = false;
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-4000, -4000);
            f.Font = new Font("Segoe UI", 9f);
            f.BackColor = Theme.WindowBack;

            ClockPanel clock = new ClockPanel();
            clock.TimeText = "14:32"; clock.SizePt = 40f; clock.Ink = Theme.DefaultClock(true); clock.Height = 74;
            TilePanel temps = new TilePanel();
            temps.Header = "TEMPERATURES"; temps.TilePx = 46;
            temps.HotCpuC = 90; temps.HotGpuC = 85; temps.HotDiskC = 55;
            temps.Items = new SensorReading[]
            {
                S("cpu", "CPU", SensorKind.Temperature, 58),
                S("gpu", "GPU", SensorKind.Temperature, 47),
                S("disk:a", "C:", SensorKind.Temperature, 41)
            };
            temps.Height = temps.ContentHeight(ow);
            Control cpu = Graph("CPU", "13%", d.CpuColor, Cpu());
            cpu.Height = 96;

            List<Control> stack = new List<Control>(new Control[] {
                clock, BatteryTiles(all.ToArray(), BatteryProvider.Describe(pw, 86), ow), temps, cpu });
            int y = 0;
            foreach (Control c in stack)
            {
                c.BackColor = Theme.PanelBack;
                c.SetBounds(0, y, ow, c.Height);
                f.Controls.Add(c);
                y += c.Height + 1;
            }
            int oh = y - 1;
            f.ClientSize = new Size(ow, oh);
            f.Show();

            // Just the right part of the screen: tight, so the picture stays readable when a site shrinks it.
            int sceneW = Math.Max(ow + 48, meter.Width + trayW + 12 + 24);
            int sceneH = top + oh + 26 + barH;
            using (Bitmap scene = new Bitmap(sceneW, sceneH))
            using (Graphics sg = Graphics.FromImage(scene))
            {
                Desktop(sg, sceneW, sceneH - barH);
                using (Bitmap ov = new Bitmap(ow, oh))
                {
                    f.DrawToBitmap(ov, new Rectangle(0, 0, ow, oh));
                    ColorMatrix cm = new ColorMatrix(); cm.Matrix33 = 0.93f;
                    using (ImageAttributes ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(cm);
                        sg.DrawImage(ov, new Rectangle(sceneW - ow - 24, top, ow, oh), 0, 0, ow, oh, GraphicsUnit.Pixel, ia);
                    }
                }
                sg.TranslateTransform(0, sceneH - barH);
                Taskbar(sg, sceneW, barH);
                int mx = sceneW - trayW - 12 - meter.Width;
                sg.DrawImage(meter, mx, 0);
                Tray(sg, sceneW - trayW, barH, trayW, 96);
                sg.ResetTransform();
                scene.Save(path, ImageFormat.Png);
            }
            Console.WriteLine(System.IO.Path.GetFileName(path) + ": " + sceneW + "x" + sceneH);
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

    // ---- the looping demo: a desktop corner with the overlay, and the taskbar meter below ----

    private const int Period = 48;     // frames in the loop; the data repeats with it, so the loop is seamless

    private static double Noise(int t, int seed)
    {
        int k = ((t % Period) + Period) % Period;
        uint x = (uint)(k * 73856093 ^ seed * 19349663);
        x ^= x << 13; x ^= x >> 17; x ^= x << 5;
        return (x % 1000) / 1000.0;
    }

    private static bool Burst(int t) { int k = ((t % Period) + Period) % Period; return k >= 12 && k <= 30; }
    private static double Phase(int t) { return 2 * Math.PI * (((t % Period) + Period) % Period) / Period; }

    private static double CpuAt(int t)
    {
        double v = 17 + 7 * Math.Sin(Phase(t)) + 9 * Noise(t, 1);
        if (Burst(t)) v += 26 + 8 * Noise(t, 2);   // the download keeps it busy
        return Math.Min(96, v);
    }
    private static double GpuAt(int t) { return 9 + 5 * Math.Sin(Phase(t + 14)) + 6 * Noise(t, 3); }
    private static double MemAt(int t) { return 61 + 1.2 * Math.Sin(Phase(t)) + (Burst(t) ? 2 : 0); }
    private static double DownAt(int t)
    {
        int k = ((t % Period) + Period) % Period;
        if (!Burst(t)) return 90e3 + 120e3 * Noise(t, 4);
        double ramp = Math.Min(1.0, (k - 11) / 3.0) * Math.Min(1.0, (31 - k) / 3.0);
        return 600e3 + ramp * (7.2e6 + 1.6e6 * Noise(t, 5));
    }
    private static double UpAt(int t) { return 20e3 + 60e3 * Noise(t, 6) + (Burst(t) ? 140e3 : 0); }
    private static double CpuTempAt(int t) { return Math.Round(56 + CpuAt(t) * 0.22); }

    private static void Frames(string dir)
    {
        const int sceneW = 1200, barH = 48, ow = W;
        int sceneH = 0;   // from the overlay's height, at the first frame
        using (Form f = new Form())
        {
            f.FormBorderStyle = FormBorderStyle.None;
            f.ShowInTaskbar = false;
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-4000, -4000);
            f.Font = new Font("Segoe UI", 9f);
            f.BackColor = Theme.WindowBack;

            ClockPanel clock = new ClockPanel();
            clock.TimeText = "14:32"; clock.SizePt = 40f; clock.Ink = Theme.DefaultClock(true); clock.Height = 74;
            TilePanel temps = new TilePanel();
            temps.Header = "TEMPERATURES"; temps.TilePx = 46;
            temps.HotCpuC = 90; temps.HotGpuC = 85; temps.HotDiskC = 55;
            GraphPanel cpu = DemoGraph("CPU", Color.FromArgb(0x4F, 0x8C, 0xFF));
            GraphPanel gpu = DemoGraph("GPU", Color.FromArgb(0x36, 0xC7, 0x9B));
            GraphPanel mem = DemoGraph("MEM", Color.FromArgb(0xB0, 0x7C, 0xFF));
            GraphPanel net = new GraphPanel(true);
            net.Title = "NET"; net.Accent = Color.FromArgb(0x57, 0xD0, 0x6F); net.Accent2 = Color.FromArgb(0xE0, 0x5A, 0x5A);
            net.Percent = false; net.Height = 96;
            ListPanel topNet = new ListPanel();
            topNet.Header = "TOP NET"; topNet.HeaderInk = HeaderInk("TOP NET"); topNet.Kind = ListValue.Net; topNet.TextSize = 11f; topNet.MaxRows = 3;
            BatteryReading[] dev = Devices();
            BatteryPanel batt = BatteryTiles(dev, null, ow);

            // A minute of history first, from the same periodic data, so frame 48 looks exactly like frame 0.
            for (int t = -60; t < 0; t++)
            {
                cpu.Add(CpuAt(t)); gpu.Add(GpuAt(t)); mem.Add(MemAt(t)); net.Add(DownAt(t) / 1e6, UpAt(t) / 1e6);
            }

            List<Control> stack = new List<Control>(new Control[] { clock, batt, temps, cpu, gpu, mem, net, topNet });
            for (int frame = 0; frame < Period; frame++)
            {
                int t = frame;
                double c = CpuAt(t), g = GpuAt(t), m = MemAt(t), dn = DownAt(t), up = UpAt(t), ct = CpuTempAt(t);
                cpu.Add(c); gpu.Add(g); mem.Add(m); net.Add(dn / 1e6, up / 1e6);
                cpu.ValueText = Math.Round(c) + "%";
                gpu.ValueText = Math.Round(g) + "%";
                mem.ValueText = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.0}/31.7 GB ({1:0}%)", 31.7 * m / 100, m);
                net.ValueText = "\u2193 " + Units.Rate(dn, false) + "  \u2191 " + Units.Rate(up, false);
                temps.Items = new SensorReading[]
                {
                    S("cpu", "CPU", SensorKind.Temperature, ct),
                    S("gpu", "GPU", SensorKind.Temperature, Math.Round(46 + g * 0.1)),
                    S("disk:a", "C:", SensorKind.Temperature, 41),
                    S("disk:b", "D:", SensorKind.Temperature, 36)
                };
                temps.Width = ow;
                temps.Height = temps.ContentHeight(ow);
                topNet.Rows = Burst(t)
                    ? new ProcEntry[] { PE("steam", dn - 80e3, 30e3), PE("chrome", 80e3, 6e3), PE("OneDrive", up * 0.4, up * 0.4) }
                    : new ProcEntry[] { PE("chrome", dn * 0.7, 4e3), PE("OneDrive", up * 0.8, up * 0.8), PE("svchost", dn * 0.2, 2e3) };
                topNet.Height = topNet.PreferredHeight();
                mem.Collapsed = true;   // folded to one line, with its pie
                mem.Height = mem.CollapsedHeight(ow);

                int y = 0;
                foreach (Control ctl in stack)
                {
                    ctl.BackColor = Theme.PanelBack;
                    ctl.SetBounds(0, y, ow, ctl.Height);
                    if (ctl.Parent == null) f.Controls.Add(ctl);
                    y += ctl.Height + 1;
                }
                f.ClientSize = new Size(ow, y - 1);
                if (!f.Visible) f.Show();
                if (sceneH == 0) sceneH = Math.Max(640, 22 + (y - 1) + 26 + barH);

                using (Bitmap scene = new Bitmap(sceneW, sceneH))
                using (Graphics sg = Graphics.FromImage(scene))
                {
                    Desktop(sg, sceneW, sceneH - barH);
                    using (Bitmap ov = new Bitmap(ow, y - 1))
                    {
                        f.DrawToBitmap(ov, new Rectangle(0, 0, ow, y - 1));
                        // The overlay's default opacity (90 %), over the wallpaper.
                        ColorMatrix cm = new ColorMatrix(); cm.Matrix33 = 0.93f;
                        using (ImageAttributes ia = new ImageAttributes())
                        {
                            ia.SetColorMatrix(cm);
                            sg.DrawImage(ov, new Rectangle(sceneW - ow - 24, 22, ow, y - 1), 0, 0, ow, y - 1, GraphicsUnit.Pixel, ia);
                        }
                    }
                    sg.TranslateTransform(0, sceneH - barH);
                    Taskbar(sg, sceneW, barH);
                    List<MeterCell> cells = new List<MeterCell>();
                    cells.Add(Pie("CPU", c, Color.FromArgb(0x4F, 0x8C, 0xFF)));
                    cells.Add(Pie("RAM", m, Color.FromArgb(0xB0, 0x7C, 0xFF)));
                    cells.Add(Pie("GPU", g, Color.FromArgb(0x36, 0xC7, 0x9B)));
                    cells.Add(Tile("CPU", ct, false));
                    cells.Add(Rate("\u2193", Units.Rate(dn, false), Color.FromArgb(0x57, 0xD0, 0x6F)));
                    cells.Add(Rate("\u2191", Units.Rate(up, false), Color.FromArgb(0xE0, 0x5A, 0x5A)));
                    cells.Add(BattPie("MOUSE", dev[0]));
                    cells.Add(BattPie("HEAD", dev[1]));
                    int trayW = 330;
                    using (Bitmap meter = MeterBitmap(MeterStyle.Graphic, 96, barH, cells))
                    {
                        int mx = sceneW - trayW - 12 - meter.Width;
                        sg.DrawImage(meter, mx, 0);
                        StartButtons(sg, mx - 20, barH);   // the app icons in the room left of the meter
                    }
                    Tray(sg, sceneW - trayW, barH, trayW, 96);
                    sg.ResetTransform();
                    scene.Save(System.IO.Path.Combine(dir, "frame-" + frame.ToString("00") + ".png"), ImageFormat.Png);
                }
            }
            Console.WriteLine(Period + " frames, " + sceneW + "x" + sceneH);
            f.Hide();
        }
    }

    private static GraphPanel DemoGraph(string title, Color accent)
    {
        GraphPanel g = new GraphPanel(false);
        g.Title = title; g.Accent = accent; g.Percent = true; g.Height = 96;
        return g;
    }

    private static ProcEntry PE(string name, double total, double up)
    {
        ProcEntry e = new ProcEntry(); e.Name = name; e.Value = total; e.Up = up;
        return e;
    }

    // A calm wallpaper: two soft glows on a dark blue.
    private static void Desktop(Graphics g, int w, int h)
    {
        using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, 0, w, h),
            Color.FromArgb(18, 26, 48), Color.FromArgb(34, 22, 52), 30f))
            g.FillRectangle(b, 0, 0, w, h);
        foreach (Rectangle r in new Rectangle[] { new Rectangle(-200, -160, 760, 620), new Rectangle(380, 160, 640, 560) })
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(r);
                using (PathGradientBrush pb = new PathGradientBrush(p))
                {
                    pb.CenterColor = Color.FromArgb(70, 70, 120, 220);
                    pb.SurroundColors = new Color[] { Color.FromArgb(0, 70, 120, 220) };
                    g.FillPath(pb, p);
                }
            }
    }

    // The middle of a Windows 11 taskbar: the start button and a few app icons, as plain shapes.
    private static void StartButtons(Graphics g, int w, int h)
    {
        SmoothingMode was = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int size = 24, gap = 16, n = 5;
        int x = (w - (n * size + (n - 1) * gap)) / 2, y = (h - size) / 2;
        using (SolidBrush blue = new SolidBrush(Color.FromArgb(0x3C, 0x9C, 0xF0)))
        {
            int q = size / 2 - 1;
            g.FillRectangle(blue, x, y, q, q); g.FillRectangle(blue, x + q + 2, y, q, q);
            g.FillRectangle(blue, x, y + q + 2, q, q); g.FillRectangle(blue, x + q + 2, y + q + 2, q, q);
        }
        Color[] apps = { Color.FromArgb(0xF2, 0xC8, 0x4B), Color.FromArgb(0x4A, 0x90, 0xE2), Color.FromArgb(0x2E, 0xB8, 0x72), Color.FromArgb(0xC0, 0x5C, 0xE0) };
        for (int i = 0; i < apps.Length; i++)
        {
            int ax = x + (i + 1) * (size + gap);
            using (GraphicsPath p = new GraphicsPath())
            {
                int r = 6;
                p.AddArc(ax, y, r, r, 180, 90); p.AddArc(ax + size - r, y, r, r, 270, 90);
                p.AddArc(ax + size - r, y + size - r, r, r, 0, 90); p.AddArc(ax, y + size - r, r, r, 90, 90);
                p.CloseFigure();
                using (SolidBrush b = new SolidBrush(apps[i])) g.FillPath(b, p);
            }
        }
        g.SmoothingMode = was;
    }
}
