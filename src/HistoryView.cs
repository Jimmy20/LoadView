using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;

namespace LoadView
{
    internal enum HistoryUnit { Percent, NetRate, DiskRate, Watts, Temp }

    // What the history window can show: one reading, or two that belong together (the network's down
    // and up, the disk's reads and writes), under the overlay's own title and in its colours. Key is the
    // overlay section's key where there is one, so a click on a graph opens its own history.
    internal sealed class HistoryView
    {
        public readonly string Key;
        public readonly string Title;     // English, through Lang.T where shown
        public readonly int[] Channels;
        public readonly HistoryUnit Unit;
        public readonly int TopKind;      // which of the busiest apps belongs with it; -1 none

        private HistoryView(string key, string title, HistoryUnit unit, int top, params int[] channels)
        {
            Key = key; Title = title; Unit = unit; TopKind = top; Channels = channels;
        }

        public static readonly HistoryView[] All =
        {
            new HistoryView(Settings.SecCpu, "CPU", HistoryUnit.Percent, HistoryCh.TopCpu, HistoryCh.Cpu),
            // The busiest app by CPU says nothing about the graphics, the network or a temperature, so those
            // have none (per-app GPU use is not recorded).
            new HistoryView(Settings.SecGpu, "GPU", HistoryUnit.Percent, -1, HistoryCh.Gpu),
            new HistoryView(Settings.SecMem, "MEM", HistoryUnit.Percent, HistoryCh.TopRam, HistoryCh.Mem),
            new HistoryView(Settings.SecDisk, "DISK", HistoryUnit.Percent, HistoryCh.TopDisk, HistoryCh.DiskPct),
            new HistoryView("diskrw", "Disk read / write", HistoryUnit.DiskRate, HistoryCh.TopDisk, HistoryCh.DiskRead, HistoryCh.DiskWrite),
            new HistoryView(Settings.SecNet, "NET", HistoryUnit.NetRate, -1, HistoryCh.NetDown, HistoryCh.NetUp),
            new HistoryView(Settings.SecPower, "POWER", HistoryUnit.Watts, -1, HistoryCh.Power),
            new HistoryView("cputemp", "CPU temperature", HistoryUnit.Temp, -1, HistoryCh.CpuTemp),
            new HistoryView("gputemp", "GPU temperature", HistoryUnit.Temp, -1, HistoryCh.GpuTemp),
            new HistoryView("disktemp", "Disk temperature", HistoryUnit.Temp, -1, HistoryCh.DiskTemp),
        };

        public static HistoryView For(string key)
        {
            foreach (HistoryView v in All) if (v.Key == key) return v;
            return All[0];
        }

        public string Name { get { return Lang.T(Title); } }

        // The graph's colours, as in the overlay: a second series in the colour of the network's upload
        // (the disk's writes go out, like an upload).
        public Color[] Colors(Settings st)
        {
            switch (Key)
            {
                case Settings.SecCpu: case "cputemp": return new Color[] { st.CpuColor };
                case Settings.SecGpu: case "gputemp": return new Color[] { st.GpuColor };
                case Settings.SecMem: return new Color[] { st.MemColor };
                case Settings.SecDisk: case "disktemp": return new Color[] { st.DiskColor };
                case "diskrw": return new Color[] { st.DiskColor, st.NetUpColor };
                case Settings.SecNet: return new Color[] { st.NetDownColor, st.NetUpColor };
                case Settings.SecPower: return new Color[] { st.PowerColor };
            }
            return new Color[] { st.CpuColor };
        }

        // "↓" and "↑" before a two-series figure, as the NET graph writes it; "R" and "W" as DISK does.
        public string SeriesMark(int i)
        {
            if (Channels.Length < 2) return "";
            if (Unit == HistoryUnit.NetRate) return i == 0 ? "↓" : "↑";
            return i == 0 ? "R" : "W";
        }

        // The number on the axis for a reading: MB/s or Mbps as the Network page says, °F if chosen.
        public double ToAxis(double v, Settings st)
        {
            switch (Unit)
            {
                case HistoryUnit.NetRate: return st.NetUnitBytes ? v / 1e6 : v * 8.0 / 1e6;
                case HistoryUnit.DiskRate: return v / 1e6;
                case HistoryUnit.Temp: return st.TempFahrenheit ? v * 9.0 / 5.0 + 32.0 : v;
            }
            return v;
        }

        // The top of the scale: 100 % for a percentage; for the rest the next round number over the
        // highest peak in view (at least 1 MB/s, 10 W, 100 °C, so a quiet stretch is not blown up).
        public double AxisMax(double peak, Settings st)
        {
            if (Unit == HistoryUnit.Percent) return 100;
            double floor = 1;
            if (Unit == HistoryUnit.Watts) floor = 10;
            else if (Unit == HistoryUnit.Temp) floor = st.TempFahrenheit ? 200 : 100;
            return Nice(Math.Max(floor, double.IsNaN(peak) ? 0 : peak));
        }

        // An axis value as a label: "100%", "50 MB/s", "400 Mbps", "20 W", "100°C".
        public string AxisText(double a, Settings st)
        {
            string n = a.ToString(a < 10 && a != Math.Floor(a) ? "0.#" : "0", CultureInfo.InvariantCulture);
            switch (Unit)
            {
                case HistoryUnit.Percent: return n + "%";
                case HistoryUnit.NetRate: return n + (st.NetUnitBytes ? " MB/s" : " Mbps");
                case HistoryUnit.DiskRate: return n + " MB/s";
                case HistoryUnit.Watts: return n + " W";
                case HistoryUnit.Temp: return n + (st.TempFahrenheit ? "°F" : "°C");
            }
            return n;
        }

        // A reading as the overlay writes it.
        public string Text(double v, Settings st)
        {
            if (double.IsNaN(v)) return "–";
            switch (Unit)
            {
                case HistoryUnit.Percent: return v.ToString("0", CultureInfo.InvariantCulture) + "%";
                case HistoryUnit.NetRate: return Units.Rate(v, !st.NetUnitBytes);
                case HistoryUnit.DiskRate: return Units.Rate(v, false);
                case HistoryUnit.Watts: return PowerText.Watts(v);
                case HistoryUnit.Temp:
                    return (st.TempFahrenheit ? v * 9.0 / 5.0 + 32.0 : v).ToString("0", CultureInfo.InvariantCulture)
                        + (st.TempFahrenheit ? "°F" : "°C");
            }
            return v.ToString("0", CultureInfo.InvariantCulture);
        }

        // Round up to 1, 2 or 5 times a power of ten, as the overlay's graphs scale.
        public static double Nice(double max)
        {
            if (max <= 0) return 1;
            double exp = Math.Floor(Math.Log10(max));
            double f = max / Math.Pow(10, exp);
            double nice = f <= 1 ? 1 : (f <= 2 ? 2 : (f <= 5 ? 5 : 10));
            return nice * Math.Pow(10, exp);
        }
    }

    // A point of the history graph: the periods under one stretch of the time axis, summed up.
    internal sealed class HistoryPoint
    {
        public long Start, End;      // Unix seconds
        public HistoryRecord Rec;
    }

    internal struct HistoryStat
    {
        public bool Any;
        public double Min, Avg, Max;
    }

    internal struct HistoryTick
    {
        public long At;              // Unix seconds
        public string Label;
        public bool Day;             // a local midnight
    }

    // The arithmetic behind the history window, apart from the window so it can be tested: what goes
    // under each pixel, the figures for the range, the time axis, the copy as CSV.
    internal static class HistoryMath
    {
        // How much time one point stands for: the ring's period, or a whole number of them once the
        // range has more periods than the graph has pixels.
        public static long BucketFor(int period, long span, int widthPx)
        {
            if (widthPx <= 0 || span <= 0) return period;
            double per = (double)span / widthPx;
            if (per <= period) return period;
            return (long)Math.Ceiling(per / period) * period;
        }

        // The records (oldest first) as points, one per bucket that has any. A bucket with nothing in
        // it is simply missing: that is a gap, and the graph does not draw across it.
        public static List<HistoryPoint> Points(List<HistoryRecord> recs, int period, long from, long to, int widthPx)
        {
            long bucket = BucketFor(period, to - from, widthPx);
            List<HistoryPoint> pts = new List<HistoryPoint>();
            int i = 0;
            while (i < recs.Count)
            {
                long key = HistoryCodec.Floor(recs[i].Stamp, bucket);
                int n = 1;
                while (i + n < recs.Count && HistoryCodec.Floor(recs[i + n].Stamp, bucket) == key) n++;
                if (key + bucket > from && key <= to)
                {
                    HistoryPoint p = new HistoryPoint();
                    p.Start = key;
                    p.End = key + bucket;
                    p.Rec = n == 1 && bucket == period ? recs[i]
                        : HistoryRecord.Aggregate(recs, i, n, key, (int)Math.Min(int.MaxValue, bucket));
                    pts.Add(p);
                }
                i += n;
            }
            return pts;
        }

        // Lowest, average and highest of one reading over the records: the average weighted by how long
        // each period was watched, the highest the highest peak, the lowest the lowest period's average.
        public static HistoryStat Stat(List<HistoryRecord> recs, int ch)
        {
            HistoryStat s = new HistoryStat();
            double sum = 0, w = 0;
            foreach (HistoryRecord r in recs)
            {
                if (!r.Has(ch)) continue;
                double wr = Math.Max(1, r.Seconds);
                if (!s.Any) { s.Min = r.Avg[ch]; s.Max = r.Max[ch]; s.Any = true; }
                s.Min = Math.Min(s.Min, r.Avg[ch]);
                s.Max = Math.Max(s.Max, r.Max[ch]);
                sum += r.Avg[ch] * wr;
                w += wr;
            }
            if (s.Any) s.Avg = sum / w;
            return s;
        }

        // How long LoadView watched within from..to.
        public static long Watched(List<HistoryRecord> recs, int period, long from, long to)
        {
            long n = 0;
            foreach (HistoryRecord r in recs)
            {
                long a = Math.Max(r.Stamp, from), b = Math.Min(r.Stamp + period, to);
                if (b <= a) continue;
                n += Math.Min(r.Seconds, b - a);
            }
            return n;
        }

        // The app that did the most of one kind over all of them, or null (kind -1: none asked for).
        public static string Busiest(List<HistoryRecord> recs, int kind)
        {
            if (recs.Count == 0 || kind < 0) return null;
            return HistoryRecord.Aggregate(recs, 0, recs.Count, 0, int.MaxValue).Top[kind];
        }

        // "3 h 20 min", "45 min", "2 d 4 h": a stretch of time.
        public static string Span(long seconds)
        {
            if (seconds < 60) return Lang.F("{0} s", seconds);
            long m = (seconds + 30) / 60;
            if (m < 60) return Lang.F("{0} min", m);
            long h = m / 60;
            if (h < 48) return m % 60 == 0 ? Lang.F("{0} h", h) : Lang.F("{0} h {1} min", h, m % 60);
            long d = h / 24;
            return h % 24 == 0 ? Lang.F("{0} d", d) : Lang.F("{0} d {1} h", d, h % 24);
        }

        public static DateTime Local(long unix, TimeZoneInfo tz)
        {
            return TimeZoneInfo.ConvertTimeFromUtc(HistoryCodec.FromUnix(unix), tz);
        }

        // When a point was, in local time and the interface's language: "Sun 28.12. 03:14", with the
        // seconds for 10-second detail and to when for a point that stands for more than a minute.
        public static string When(long start, long end, int period, TimeZoneInfo tz, CultureInfo names)
        {
            DateTime a = Local(start, tz);
            if (period < 60 && end - start <= period) return a.ToString("ddd d.M. HH:mm:ss", names);
            string s = a.ToString("ddd d.M. HH:mm", names);
            if (end - start <= 60) return s;
            DateTime b = Local(end, tz);
            return s + " – " + (b.Date == a.Date || (b.TimeOfDay.Ticks == 0 && b.Date == a.Date.AddDays(1))
                ? b.ToString("HH:mm", names) : b.ToString("ddd d.M. HH:mm", names));
        }

        // The steps the time axis can take, in seconds: from a minute to a week.
        private static readonly long[] Steps =
        {
            60, 120, 300, 600, 900, 1800, 3600, 7200, 10800, 21600, 43200, 86400, 172800, 604800
        };

        // Where the time axis gets a label, and what it says: whole local hours or minutes ("14:00"), and
        // a local midnight as the day ("Mon 28.12."). The step is the shortest that leaves each label
        // labelPx of room. Worked out in local time, so a label never says 14:37 because of the time
        // zone; on the night summer time ends the hour that happens twice is labelled once, and the one
        // that is skipped in spring is not labelled at all.
        public static List<HistoryTick> Ticks(long from, long to, int widthPx, int labelPx, TimeZoneInfo tz, CultureInfo names)
        {
            List<HistoryTick> ticks = new List<HistoryTick>();
            if (to <= from || widthPx <= 0) return ticks;
            long step = Steps[Steps.Length - 1];
            foreach (long s in Steps)
                if ((double)s / (to - from) * widthPx >= labelPx) { step = s; break; }

            DateTime day = Local(from, tz).Date;
            DateTime last = Local(to, tz).Date.AddDays(1);
            int dayStep = (int)Math.Max(1, step / 86400);
            if (step == 604800)
                while (day.DayOfWeek != names.DateTimeFormat.FirstDayOfWeek) day = day.AddDays(-1);
            for (; day <= last; day = day.AddDays(dayStep))
            {
                for (long sec = 0; sec < 86400; sec += step >= 86400 ? 86400 : step)
                {
                    DateTime local = DateTime.SpecifyKind(day.AddSeconds(sec), DateTimeKind.Unspecified);
                    if (tz.IsInvalidTime(local)) continue;
                    long at = HistoryCodec.Unix(TimeZoneInfo.ConvertTimeToUtc(local, tz));
                    if (at < from || at > to) continue;
                    if (ticks.Count > 0 && at <= ticks[ticks.Count - 1].At) continue;
                    HistoryTick t = new HistoryTick();
                    t.At = at;
                    t.Day = sec == 0;
                    t.Label = sec == 0 ? local.ToString("ddd d.M.", names) : local.ToString("HH:mm", names);
                    ticks.Add(t);
                }
            }
            return ticks;
        }

        // The records as CSV, every reading, for a spreadsheet: one row per period, the time in UTC and
        // local time (ISO 8601, with the offset), figures with a dot whatever the region, raw units -
        // percent, bytes per second, watts, degrees Celsius - what the POWER figure was of, and the busiest
        // apps by name. With tsv, the same separated by tabs: what a spreadsheet takes from the clipboard
        // into its cells.
        public static string Csv(List<HistoryRecord> recs, int period, TimeZoneInfo tz)
        {
            return Table(recs, tz, false);
        }

        public static string Table(List<HistoryRecord> recs, TimeZoneInfo tz, bool tsv)
        {
            string sep = tsv ? "\t" : ",";
            StringBuilder b = new StringBuilder();
            List<string> head = new List<string>();
            head.Add("time_utc"); head.Add("time_local"); head.Add("seconds_recorded");
            for (int c = 0; c < HistoryCh.Count; c++)
            {
                head.Add(CsvChannels[c] + "_avg");
                head.Add(CsvChannels[c] + "_max");
                if (c == HistoryCh.Power) head.Add("power_of");
            }
            head.AddRange(new string[] { "top_cpu_app", "top_cpu_pct", "top_ram_app", "top_ram_bytes", "top_disk_app", "top_disk_bytes_per_s" });
            b.Append(string.Join(sep, head.ToArray())).Append("\r\n");
            foreach (HistoryRecord r in recs)
            {
                DateTime utc = HistoryCodec.FromUnix(r.Stamp);
                DateTime local = TimeZoneInfo.ConvertTimeFromUtc(utc, tz);
                TimeSpan off = tz.GetUtcOffset(utc);
                b.Append(utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append(sep);
                b.Append(local.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture))
                 .Append(off < TimeSpan.Zero ? '-' : '+')
                 .Append(Math.Abs(off.Hours).ToString("00", CultureInfo.InvariantCulture)).Append(':')
                 .Append(Math.Abs(off.Minutes).ToString("00", CultureInfo.InvariantCulture)).Append(sep);
                b.Append(r.Seconds.ToString(CultureInfo.InvariantCulture));
                for (int c = 0; c < HistoryCh.Count; c++)
                {
                    b.Append(sep).Append(Num(r.Avg[c])).Append(sep).Append(Num(r.Has(c) ? r.Max[c] : double.NaN));
                    if (c == HistoryCh.Power) b.Append(sep).Append(r.Has(c) ? PowerOf(r.PowerKind) : "");
                }
                for (int k = 0; k < HistoryCh.Tops; k++)
                {
                    bool has = r.TopId[k] != 0 && r.Top[k] != null;
                    b.Append(sep).Append(has ? Field(r.Top[k], tsv) : "").Append(sep).Append(has ? Num(r.TopValue[k]) : "");
                }
                b.Append("\r\n");
            }
            return b.ToString();
        }

        // "chips", "chips+estimate", "battery": what a POWER figure was of, for the CSV.
        private static string PowerOf(int kind)
        {
            switch (kind)
            {
                case HistoryCh.PowerChips: return "chips";
                case HistoryCh.PowerEstimated: return "chips+estimate";
                case HistoryCh.PowerBattery: return "battery";
            }
            return "";
        }

        private static readonly string[] CsvChannels =
        {
            "cpu_pct", "gpu_pct", "mem_pct", "disk_active_pct", "disk_read_bytes_per_s", "disk_write_bytes_per_s",
            "net_down_bytes_per_s", "net_up_bytes_per_s", "power_w", "cpu_temp_c", "gpu_temp_c", "disk_temp_c"
        };

        private static string Num(double v)
        {
            if (double.IsNaN(v)) return "";
            return v.ToString(v >= 1000 ? "0" : "0.##", CultureInfo.InvariantCulture);
        }

        // An app's name as a field. A name that starts like a formula (=, +, -, @, a tab or a line break) gets
        // an apostrophe in front, so that a spreadsheet shows it rather than working it out - a program
        // can be named anything - and, in CSV, quotes. Otherwise CSV quotes a name only when it holds a
        // comma, a quote or a line break, quotes doubled (RFC 4180); with tabs, tabs and line breaks
        // become spaces.
        internal static string Field(string s, bool tsv)
        {
            bool formula = s.Length > 0 && "=+-@\t\r\n".IndexOf(s[0]) >= 0;
            if (formula) s = "'" + s;
            if (tsv) return s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
            if (!formula && s.IndexOfAny(new char[] { ',', '"', '\r', '\n' }) < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        internal static string Quote(string s) { return Field(s, false); }

        // The busiest app as the lists write its figure: "23%", "1.2 GB", "12.0 MB/s".
        public static string TopText(int kind, double v)
        {
            if (kind == HistoryCh.TopRam)
            {
                if (v >= 1024.0 * 1024 * 1024) return string.Format(CultureInfo.InvariantCulture, "{0:0.0} GB", v / (1024.0 * 1024 * 1024));
                if (v >= 1024.0 * 1024) return string.Format(CultureInfo.InvariantCulture, "{0:0} MB", v / (1024.0 * 1024));
                return string.Format(CultureInfo.InvariantCulture, "{0:0} KB", v / 1024.0);
            }
            if (kind == HistoryCh.TopDisk) return Units.Rate(v, false);
            return string.Format(CultureInfo.InvariantCulture, "{0:0}%", v);
        }
    }
}
