using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace LoadView
{
    // The energy meters Windows publishes from the processor's own RAPL registers as the "Energy Meter"
    // performance counters. Any program can read them - no driver, no administrator rights. Measured
    // on an Intel i7-1265U; AMD and Snapdragon machines may not have the counter set at all, and then
    // the processor simply has no figure.
    internal static class EnergyMeter
    {
        // Instances are named after the RAPL domains: "RAPL_Package0_PKG" is the whole package (cores,
        // integrated graphics and the rest of the die), "_PP1" the integrated graphics within it,
        // "_PP0" the cores, "_DRAM" the memory where the platform reports it (client chips mostly report
        // 0, so it is left out). "_Total" is not a sum of these and is skipped. A second package (a two-
        // socket workstation) is added to the first. The counter is "average power over each sampling
        // interval in milliwatts", per its own description.
        public static void Sum(List<NamedValue> items, out double packageW, out bool havePackage,
            out double igpuW, out bool haveIgpu)
        {
            packageW = 0; igpuW = 0; havePackage = false; haveIgpu = false;
            for (int i = 0; i < items.Count; i++)
            {
                string n = items[i].Name ?? "";
                double w = items[i].Value / 1000.0;
                if (w < 0 || w > 2000) continue;   // not a reading a processor can give
                if (n.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase)) { packageW += w; havePackage = true; }
                else if (n.EndsWith("_PP1", StringComparison.OrdinalIgnoreCase)) { igpuW += w; haveIgpu = true; }
            }
            // A package at exactly nothing is a counter set the platform does not fill, not a chip
            // drawing 0 W, and the graphics share of nothing means nothing either.
            if (!havePackage || packageW <= 0) { havePackage = false; haveIgpu = false; packageW = 0; igpuW = 0; }
        }
    }

    // What the POWER section's total is. Parts: only the chips it lists, and it says so ("CPU 13 + GPU 8
    // = 21 W"). Estimated: those plus the user's figure for the rest of the PC. Measured: a laptop on
    // battery, whose drain is the whole computer's draw.
    internal enum PowerTotal { None, Parts, Estimated, Measured }

    internal struct PowerFigures
    {
        public bool CpuValid; public double CpuW;   // the package, minus its integrated graphics
        public bool GpuValid; public double GpuW;   // integrated graphics plus the cards'
        public PowerTotal Kind;
        public double TotalW;                       // what the graph and the header show
        public bool Valid { get { return Kind != PowerTotal.None; } }

        // The two things the running cost can be of (see PowerLedger): the chips alone, measured even
        // on battery, and the whole PC - the battery's drain on battery, or the chips plus the user's
        // estimate for the rest on mains (none without an estimate).
        public bool ChipsValid { get { return CpuValid || GpuValid; } }
        public double ChipsW { get { return (CpuValid ? CpuW : 0) + (GpuValid ? GpuW : 0); } }
        public bool PcValid; public double PcW;
    }

    internal static class PowerMath
    {
        // Pure, so it is tested. The integrated graphics are inside the processor package, so they are
        // moved from the CPU figure to the GPU figure rather than counted twice, and they follow the
        // processor's switch. A card's draw comes on top. The rest-of-the-PC estimate is only added to
        // something measured: on its own it would be a constant pretending to be a reading.
        public static PowerFigures Combine(MetricsSnapshot s, SystemPower battery, Settings st)
        {
            PowerFigures f = new PowerFigures();
            if (st.PowerCpu && s.PackageValid)
            {
                double igpu = s.IgpuValid ? Math.Min(Math.Max(s.IgpuWatts, 0), s.PackageWatts) : 0;
                f.CpuValid = true;
                f.CpuW = s.PackageWatts - igpu;
                if (s.IgpuValid) { f.GpuValid = true; f.GpuW = igpu; }
            }
            if (st.PowerGpu && s.CardValid)
            {
                f.GpuValid = true;
                f.GpuW += s.CardWatts;
            }

            if (st.PowerBattery && OnBatteryDrain(battery))
            {
                f.Kind = PowerTotal.Measured;
                f.TotalW = -battery.RateMw / 1000.0;
                f.PcValid = true; f.PcW = f.TotalW;
            }
            else if (f.ChipsValid)
            {
                f.TotalW = f.ChipsW;
                if (st.PowerRestW > 0)
                {
                    f.Kind = PowerTotal.Estimated;
                    f.TotalW += st.PowerRestW;
                    f.PcValid = true; f.PcW = f.TotalW;
                }
                else f.Kind = PowerTotal.Parts;
            }
            return f;
        }

        // Running on battery and draining it: then the drain is everything the computer uses.
        public static bool OnBatteryDrain(SystemPower p)
        {
            return p.Present && !p.Online && p.RateMw < 0 && p.RateMw > -2000000;
        }
    }

    internal static class PowerText
    {
        // The POWER graph's header value. Below 10 W everything gets one decimal, above it none, and in
        // the sum the total is the sum of the parts as shown, so the line always adds up.
        //   Parts:     "CPU 13 + GPU 8 = 21 W"   (one part alone: "CPU 13 W")
        //   Estimated: "≈ 41 W · CPU 13 · GPU 8"
        //   Measured:  "23 W · CPU 13 · GPU 8"
        // Invariant digits, like every other graph header.
        public static string Header(PowerFigures f)
        {
            if (!f.Valid) return "";
            int dec = f.TotalW < 9.95 ? 1 : 0;
            List<string> parts = new List<string>();
            double sum = 0;
            if (f.CpuValid) { parts.Add("CPU " + Num(f.CpuW, dec)); sum += Round(f.CpuW, dec); }
            if (f.GpuValid) { parts.Add("GPU " + Num(f.GpuW, dec)); sum += Round(f.GpuW, dec); }

            if (f.Kind == PowerTotal.Parts)
            {
                if (parts.Count == 1) return parts[0] + " W";
                return string.Join(" + ", parts.ToArray()) + " = " + Num(sum, dec) + " W";
            }
            string total = (f.Kind == PowerTotal.Estimated ? "≈ " : "") + Num(f.TotalW, dec) + " W";
            if (parts.Count == 0) return total;
            return total + " · " + string.Join(" · ", parts.ToArray());
        }

        // The header's short form, for a narrow panel: the total alone, "≈" when estimated.
        public static string Short(PowerFigures f)
        {
            if (!f.Valid) return "";
            return (f.Kind == PowerTotal.Estimated ? "≈ " : "") + Watts(f.TotalW);
        }

        // The taskbar meter's value: just the total.
        public static string Watts(double w)
        {
            return Num(w, w < 9.95 ? 1 : 0) + " W";
        }

        // What the running cost is of. With an estimate for the rest of the PC it is the whole PC: the
        // chips plus the estimate on mains, the battery's measured drain on battery. Without one it is
        // only what is measured on mains too - the chips - and says so ("CPU+GPU: ..."), on battery as
        // well, so a day never adds up two different things. Energy that goes into charging the battery
        // is not counted either way. (PowerLedger keeps both, so changing the estimate does not mix them.)
        public static bool CostIsWholePc(Settings st) { return st.PowerRestW > 0; }

        public static bool CostShown(Settings st) { return st.PowerCostOn && st.PowerPrice > 0; }

        // The running cost under the graph: "≈ 0,62 Kč/h · today 4,80 Kč · December 96 Kč", and for the
        // chips alone "CPU+GPU: ≈ 0,12 Kč/h · ...". Amounts in the Windows regional format, as money is
        // everywhere else on the PC; the month in the interface language. Empty when there is no cost to
        // show. todayWh and monthWh are of the kind CostIsWholePc says.
        public static string Cost(PowerFigures f, double todayWh, double monthWh, DateTime day, Settings st,
            CultureInfo money, CultureInfo names)
        {
            string[] forms = CostForms(f, todayWh, monthWh, day, st, money, names);
            return forms.Length > 0 ? forms[0] : "";
        }

        // The same line, longest first, for a panel too narrow for all of it: the figures drop from the
        // left, so the month - what a bill is made of - is the one that stays ("aujourd'hui" and
        // "septembre" make the French line 266 px, and the overlay is 250 wide by default).
        public static string[] CostForms(PowerFigures f, double todayWh, double monthWh, DateTime day, Settings st,
            CultureInfo money, CultureInfo names)
        {
            List<string> parts = CostParts(f, todayWh, monthWh, day, st, money, names);
            string label = CostIsWholePc(st) ? "" : ChipsLabel(f) + ": ";
            string[] forms = new string[parts.Count];
            for (int i = 0; i < parts.Count; i++)
                forms[i] = label + string.Join(" · ", parts.GetRange(i, parts.Count - i).ToArray());
            return forms;
        }

        // "CPU+GPU", or whichever of the two the figure has.
        internal static string ChipsLabel(PowerFigures f)
        {
            if (f.CpuValid && !f.GpuValid) return "CPU";
            if (f.GpuValid && !f.CpuValid) return "GPU";
            return "CPU+GPU";
        }

        private static List<string> CostParts(PowerFigures f, double todayWh, double monthWh, DateTime day, Settings st,
            CultureInfo money, CultureInfo names)
        {
            List<string> parts = new List<string>();
            if (!CostShown(st)) return parts;
            string cur = Currency(st);
            bool pc = CostIsWholePc(st);
            bool nowValid = pc ? f.PcValid : f.ChipsValid;
            double nowW = pc ? f.PcW : f.ChipsW;
            if (st.PowerCostHour && nowValid)
                parts.Add("≈ " + Amount(nowW / 1000.0 * st.PowerPrice, cur, "/h", money));
            if (st.PowerCostDay)
                parts.Add(Lang.F("today {0}", Amount(todayWh / 1000.0 * st.PowerPrice, cur, "", money)));
            if (st.PowerCostMonth)
                parts.Add(MonthName(day, names) + " " + Amount(monthWh / 1000.0 * st.PowerPrice, cur, "", money));
            return parts;
        }

        // The user's own text, or the symbol of the Windows region ("Kč", "€", "$").
        public static string Currency(Settings st)
        {
            if (!string.IsNullOrEmpty(st.PowerCurrency)) return st.PowerCurrency;
            return RegionCurrency();
        }

        public static string RegionCurrency()
        {
            try { return RegionInfo.CurrentRegion.CurrencySymbol; }
            catch { return CultureInfo.CurrentCulture.NumberFormat.CurrencySymbol; }
        }

        // The regional format's own currency goes where that format puts it: "4,80 Kč", "$4.80", "£4.80",
        // "4,80 €". Any other text the user typed (crowns on a British-format PC) follows the number, which
        // is how most currencies are written. The precision follows the size: a laptop's hour can cost a
        // fraction of a cent, a month tens of crowns.
        internal static string Amount(double value, string currency, string suffix, CultureInfo c)
        {
            if (value < 0 || double.IsNaN(value) || double.IsInfinity(value)) value = 0;
            string fmt = value >= 9.995 ? "0" : (value >= 0.0995 || value < 0.0005 ? "0.00" : "0.000");
            string n = value.ToString(fmt, c);
            if (string.IsNullOrEmpty(currency)) return n + suffix;
            if (currency != c.NumberFormat.CurrencySymbol) return n + " " + currency + suffix;
            switch (c.NumberFormat.CurrencyPositivePattern)
            {
                case 0: return currency + n + suffix;           // $n
                case 1: return n + currency + suffix;           // n$
                case 2: return currency + " " + n + suffix;     // $ n
                default: return n + " " + currency + suffix;    // n $
            }
        }

        // The month by name in the interface language, as the calendar writes it on its own ("prosinec",
        // "December", "décembre"): a three-letter abbreviation reads as another word in Czech.
        internal static string MonthName(DateTime day, CultureInfo names)
        {
            try { return names.DateTimeFormat.GetMonthName(day.Month); }
            catch { return day.ToString("MMMM", CultureInfo.InvariantCulture); }
        }

        private static double Round(double v, int dec)
        {
            return Math.Round(v, dec, MidpointRounding.AwayFromZero);
        }

        private static string Num(double v, int dec)
        {
            if (v < 0) v = 0;
            return Round(v, dec).ToString(dec == 0 ? "0" : "0.0", CultureInfo.InvariantCulture);
        }
    }

    // The energy counted towards "today" and "this month", kept across restarts in energy.ini beside
    // settings.ini. Counted only while the running cost is switched on with a price and the POWER
    // figures are being read, so most people never get the file.
    //
    // Two kinds are kept side by side, because a day must never add up two different things: the chips
    // (CPU+GPU, measured on mains and on battery alike) and the whole PC (the battery's drain on battery,
    // the chips plus the user's estimate on mains; nothing on mains without an estimate). The cost line
    // shows the one PowerText.CostIsWholePc says, so setting or clearing the estimate switches what is
    // shown without mixing the two. Plugging in or unplugging changes neither kind: on a laptop without
    // an estimate the chips are counted throughout, and with one the whole PC is, measured on battery and
    // estimated on mains. Energy going into charging the battery is not counted.
    //
    // It keeps watt-hours, not money: a price changed during the month applies to the whole month,
    // which is what "what has this cost me" means to someone who just corrected the price.
    //
    // Time between readings is measured in UTC, so a clock change or the end of summer time neither
    // adds nor loses an hour; the day and the month are the local ones, because "today" means the
    // user's day. A gap much longer than the refresh interval is sleep, hibernation or a stalled
    // process, and counts nothing.
    internal sealed class PowerLedger
    {
        public const double SaveEverySec = 300;

        // One kind of energy: today, this month, and the reading the next one counts from.
        internal sealed class Count
        {
            public double TodayWh, MonthWh;
            internal DateTime LastUtc = DateTime.MinValue;   // MinValue = none to count from
        }

        public readonly Count Chips = new Count();
        public readonly Count Pc = new Count();

        private readonly string _path;
        private DateTime _savedUtc = DateTime.MinValue;
        private bool _dirty;
        private bool _loaded;

        public DateTime Day { get; private set; }         // the local date "today" belongs to
        public bool Dirty { get { return _dirty; } }

        public PowerLedger(string path) { _path = path; }

        public static string DefaultPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LoadView", "energy.ini");
        }

        // One tick: each kind counts the time since its previous reading at this tick's draw. A kind
        // without a figure this tick (0, negative or not a number) pauses, and its next reading only sets
        // the starting point; so does any interval longer than maxGapSec or running backwards.
        public void Add(double chipsW, double pcW, DateTime utc, DateTime local, double maxGapSec)
        {
            EnsureLoaded(local, utc);
            Roll(local);
            Step(Chips, chipsW, utc, maxGapSec);
            Step(Pc, pcW, utc, maxGapSec);
        }

        private void Step(Count c, double watts, DateTime utc, double maxGapSec)
        {
            if (!(watts > 0) || double.IsInfinity(watts)) { c.LastUtc = DateTime.MinValue; return; }
            if (c.LastUtc != DateTime.MinValue)
            {
                double sec = (utc - c.LastUtc).TotalSeconds;
                if (sec > 0 && sec <= maxGapSec)
                {
                    double wh = watts * sec / 3600.0;
                    c.TodayWh += wh;
                    c.MonthWh += wh;
                    _dirty = true;
                }
            }
            c.LastUtc = utc;
        }

        // No reading this tick (nothing measurable, or counting switched off): the next one starts afresh.
        public void Pause() { Chips.LastUtc = Pc.LastUtc = DateTime.MinValue; }

        // A new local day starts today from zero; a new month the month as well.
        public void Roll(DateTime local)
        {
            DateTime d = local.Date;
            if (d == Day) return;
            bool month = d.Year != Day.Year || d.Month != Day.Month;
            foreach (Count c in new Count[] { Chips, Pc })
            {
                if (month) c.MonthWh = 0;
                c.TodayWh = 0;
            }
            Day = d;
            _dirty = true;
        }

        // Called every tick; writes at most every SaveEverySec, and only after a change.
        public bool SaveIfDue(DateTime utc)
        {
            if (!_dirty || !_loaded) return false;
            if (_savedUtc != DateTime.MinValue && (utc - _savedUtc).TotalSeconds < SaveEverySec
                && (utc - _savedUtc).TotalSeconds >= 0) return false;
            Save(utc);
            return true;
        }

        // On exit and before sleep.
        public void Save(DateTime utc)
        {
            if (!_loaded || !_dirty) return;
            try
            {
                string dir = Path.GetDirectoryName(_path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllLines(_path, new string[]
                {
                    "day=" + Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    "chipstodaywh=" + Wh(Chips.TodayWh), "chipsmonthwh=" + Wh(Chips.MonthWh),
                    "pctodaywh=" + Wh(Pc.TodayWh), "pcmonthwh=" + Wh(Pc.MonthWh)
                });
                _dirty = false;
            }
            catch (Exception ex) { Log.Write("energy.ini", ex); }
            _savedUtc = utc;   // a failed write is not retried every tick
        }

        // Reads energy.ini once, on the first reading. A file from an earlier day keeps its month (if it
        // is still this month) and starts today from zero; anything unreadable starts from zero.
        public void EnsureLoaded(DateTime local, DateTime utc)
        {
            if (_loaded) return;
            _loaded = true;
            _savedUtc = utc;
            try
            {
                if (File.Exists(_path))
                {
                    DateTime day = DateTime.MinValue;
                    Dictionary<string, double> v = new Dictionary<string, double>();
                    foreach (string line in File.ReadAllLines(_path))
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                        string val = line.Substring(eq + 1).Trim();
                        if (k == "day")
                            DateTime.TryParseExact(val, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
                        else v[k] = ParseWh(val);
                    }
                    if (day != DateTime.MinValue)
                    {
                        Day = day.Date;
                        Fill(Chips, v, "chips");
                        Fill(Pc, v, "pc");
                    }
                }
            }
            catch (Exception ex) { Log.Write("energy.ini", ex); }
            _dirty = false;
            Roll(local);
        }

        private static void Fill(Count c, Dictionary<string, double> v, string kind)
        {
            double today, month;
            v.TryGetValue(kind + "todaywh", out today);
            v.TryGetValue(kind + "monthwh", out month);
            c.TodayWh = today;
            c.MonthWh = Math.Max(month, today);
        }

        private static string Wh(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        private static double ParseWh(string v)
        {
            double d;
            if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return 0;
            if (double.IsNaN(d) || double.IsInfinity(d) || d < 0 || d > 1e9) return 0;
            return d;
        }
    }
}
