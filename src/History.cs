using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace LoadView
{
    // What the history keeps (see HistoryRecorder): the readings the overlay already has every tick,
    // summed up per period as their average and their peak, plus the app that used the most CPU, memory
    // and disk in it. The numbers are the file's: never renumber, only add at the end.
    internal static class HistoryCh
    {
        public const int Cpu = 0, Gpu = 1, Mem = 2, DiskPct = 3, DiskRead = 4, DiskWrite = 5,
            NetDown = 6, NetUp = 7, Power = 8, CpuTemp = 9, GpuTemp = 10, DiskTemp = 11;
        public const int Count = 12;

        // The busiest app of a period, by CPU, by memory and by disk.
        public const int TopCpu = 0, TopRam = 1, TopDisk = 2, Tops = 3;

        // What a POWER figure is of (see PowerFigures.Kind): the chips measured, the chips plus the user's
        // estimate for the rest, or a laptop's battery drain - the whole PC. Two of them are never added
        // up into one figure, and the graph breaks where one becomes the other.
        public const int PowerUnknown = 0, PowerChips = 1, PowerEstimated = 2, PowerBattery = 3;

        public static int PowerKindOf(PowerTotal t)
        {
            switch (t)
            {
                case PowerTotal.Parts: return PowerChips;
                case PowerTotal.Estimated: return PowerEstimated;
                case PowerTotal.Measured: return PowerBattery;
            }
            return PowerUnknown;
        }

        // The switches under Settings > History, and which of them each reading belongs to.
        // ("procs" is the names of the busiest apps.)
        public const string ItemCpu = "cpu", ItemGpu = "gpu", ItemMem = "mem", ItemDisk = "disk", ItemNet = "net",
            ItemPower = "power", ItemTemps = "temps", ItemProcs = "procs";
        public static readonly string[] AllItems =
            { ItemCpu, ItemGpu, ItemMem, ItemDisk, ItemNet, ItemPower, ItemTemps, ItemProcs };
        private static readonly string[] ItemOf =
            { ItemCpu, ItemGpu, ItemMem, ItemDisk, ItemDisk, ItemDisk, ItemNet, ItemNet, ItemPower, ItemTemps, ItemTemps, ItemTemps };

        public static string Item(int channel) { return ItemOf[channel]; }

        // The name each switch has in Settings: the overlay's own titles where there is one.
        public static string DisplayName(string item)
        {
            switch (item)
            {
                case ItemCpu: return "CPU";
                case ItemGpu: return "GPU";
                case ItemMem: return Lang.T("MEM");
                case ItemDisk: return Lang.T("DISK");
                case ItemNet: return Lang.T("NET");
                case ItemPower: return Lang.T("POWER");
                case ItemTemps: return Lang.T("Temperatures");
                case ItemProcs: return Lang.T("Busiest apps (names)");
            }
            return item;
        }
    }

    // One period's summary: what LoadView saw of it, as the file keeps it. A reading not seen in the
    // period is NaN; an app is null.
    internal sealed class HistoryRecord
    {
        public long Stamp;      // the period's start, Unix seconds UTC
        public int Seconds;     // how much of the period LoadView watched
        public readonly double[] Avg = new double[HistoryCh.Count];
        public readonly double[] Max = new double[HistoryCh.Count];
        public readonly string[] Top = new string[HistoryCh.Tops];
        public readonly uint[] TopId = new uint[HistoryCh.Tops];        // the name's hash; 0 = none
        public readonly double[] TopValue = new double[HistoryCh.Tops]; // its average over the period
        public int PowerKind;   // what the POWER figure is of (HistoryCh.Power...), when there is one
        // Set once the record is in the file: a batch tried again after a failure part way through does
        // not add it a second time.
        internal bool Written;

        public HistoryRecord()
        {
            for (int c = 0; c < HistoryCh.Count; c++) Avg[c] = Max[c] = double.NaN;
        }

        public bool Has(int channel) { return !double.IsNaN(Avg[channel]); }

        public void SetTop(int kind, string name, double value)
        {
            Top[kind] = name;
            TopId[kind] = name == null ? 0 : HistoryCodec.Hash(name);
            TopValue[kind] = name == null ? 0 : value;
        }

        // Two summaries of the same period: LoadView closed and started again within it, the PC slept
        // through part of it, or the clock was set back over it. Weighted by how much each one watched;
        // the peak is the higher one.
        public static HistoryRecord Merge(HistoryRecord a, HistoryRecord b, int period)
        {
            HistoryRecord r = new HistoryRecord();
            r.Stamp = a.Stamp;
            double wa = Math.Max(1, a.Seconds), wb = Math.Max(1, b.Seconds);
            r.Seconds = Math.Min(period, a.Seconds + b.Seconds);
            for (int c = 0; c < HistoryCh.Count; c++)
            {
                bool ha = a.Has(c), hb = b.Has(c);
                // Two different kinds of POWER figure are not added up: the one watched longer stays.
                if (c == HistoryCh.Power && ha && hb && a.PowerKind != b.PowerKind
                    && a.PowerKind != HistoryCh.PowerUnknown && b.PowerKind != HistoryCh.PowerUnknown)
                {
                    if (wa >= wb) hb = false; else ha = false;
                }
                if (ha && hb)
                {
                    r.Avg[c] = (a.Avg[c] * wa + b.Avg[c] * wb) / (wa + wb);
                    r.Max[c] = Math.Max(a.Max[c], b.Max[c]);
                }
                else if (ha) { r.Avg[c] = a.Avg[c]; r.Max[c] = a.Max[c]; }
                else if (hb) { r.Avg[c] = b.Avg[c]; r.Max[c] = b.Max[c]; }
                if (c == HistoryCh.Power && (ha || hb))
                    r.PowerKind = ha && a.PowerKind != HistoryCh.PowerUnknown ? a.PowerKind : (hb ? b.PowerKind : a.PowerKind);
            }
            for (int k = 0; k < HistoryCh.Tops; k++)
            {
                double va = a.TopId[k] != 0 ? a.TopValue[k] * wa : -1, vb = b.TopId[k] != 0 ? b.TopValue[k] * wb : -1;
                if (a.TopId[k] != 0 && a.TopId[k] == b.TopId[k])
                    r.CopyTop(k, a, (va + vb) / (wa + wb));
                else if (va >= vb && a.TopId[k] != 0) r.CopyTop(k, a, a.TopValue[k]);
                else if (b.TopId[k] != 0) r.CopyTop(k, b, b.TopValue[k]);
            }
            return r;
        }

        // Many periods as one: a 15-minute summary from its minutes, a point of the history graph from
        // the periods under one pixel. The app of the whole is the one that did the most in the periods
        // it led, at its average there.
        public static HistoryRecord Aggregate(List<HistoryRecord> list, int start, int count, long stamp, int maxSeconds)
        {
            HistoryRecord r = new HistoryRecord();
            r.Stamp = stamp;
            double[] sum = new double[HistoryCh.Count], w = new double[HistoryCh.Count];
            long seconds = 0;
            Dictionary<uint, double>[] work = null, secs = null;
            // POWER of the kind that was there longest; periods of another kind leave it out.
            double[] kindSecs = new double[4];
            for (int i = start; i < start + count; i++)
                if (list[i].Has(HistoryCh.Power)) kindSecs[list[i].PowerKind & 3] += Math.Max(1, list[i].Seconds);
            int kind = HistoryCh.PowerUnknown;
            for (int k = 1; k < 4; k++) if (kindSecs[k] > kindSecs[kind]) kind = k;
            r.PowerKind = kind;
            for (int i = start; i < start + count; i++)
            {
                HistoryRecord x = list[i];
                double wx = Math.Max(1, x.Seconds);
                seconds += x.Seconds;
                for (int c = 0; c < HistoryCh.Count; c++)
                {
                    if (!x.Has(c)) continue;
                    if (c == HistoryCh.Power && x.PowerKind != kind && x.PowerKind != HistoryCh.PowerUnknown) continue;
                    sum[c] += x.Avg[c] * wx;
                    w[c] += wx;
                    if (double.IsNaN(r.Max[c]) || x.Max[c] > r.Max[c]) r.Max[c] = x.Max[c];
                }
                for (int k = 0; k < HistoryCh.Tops; k++)
                {
                    if (x.TopId[k] == 0) continue;
                    if (work == null)
                    {
                        work = new Dictionary<uint, double>[HistoryCh.Tops];
                        secs = new Dictionary<uint, double>[HistoryCh.Tops];
                        for (int j = 0; j < HistoryCh.Tops; j++)
                        {
                            work[j] = new Dictionary<uint, double>();
                            secs[j] = new Dictionary<uint, double>();
                        }
                    }
                    double have;
                    work[k].TryGetValue(x.TopId[k], out have);
                    work[k][x.TopId[k]] = have + x.TopValue[k] * wx;
                    secs[k].TryGetValue(x.TopId[k], out have);
                    secs[k][x.TopId[k]] = have + wx;
                }
            }
            r.Seconds = (int)Math.Min(maxSeconds, seconds);
            for (int c = 0; c < HistoryCh.Count; c++)
                if (w[c] > 0) r.Avg[c] = sum[c] / w[c];
                else r.Max[c] = double.NaN;
            if (work != null)
                for (int k = 0; k < HistoryCh.Tops; k++)
                {
                    uint best = 0;
                    double bestWork = -1;
                    foreach (KeyValuePair<uint, double> e in work[k])
                        if (e.Value > bestWork) { best = e.Key; bestWork = e.Value; }
                    if (best == 0) continue;
                    // The name from whichever period had it.
                    for (int i = start; i < start + count; i++)
                        if (list[i].TopId[k] == best)
                        {
                            r.Top[k] = list[i].Top[k];
                            break;
                        }
                    r.TopId[k] = best;
                    r.TopValue[k] = bestWork / secs[k][best];
                }
            return r;
        }

        private void CopyTop(int k, HistoryRecord from, double value)
        {
            Top[k] = from.Top[k];
            TopId[k] = from.TopId[k];
            TopValue[k] = value;
        }
    }

    // The file's number formats, kept apart so they can be tested on their own.
    internal static class HistoryCodec
    {
        public const ushort Missing = 0xFFFF;
        private const ushort Largest = 0xFFFE;   // about 9e18: more than anything measured here

        // Every reading in 16 bits, whatever its unit: percentages, degrees, watts and bytes per second
        // from 0 up to far more than any disk moves. Below 1 in steps of 1/1024; from 1 up as a small
        // floating-point number, a 10-bit fraction and a 6-bit power of two, which is within 1/2048 of
        // the value - 23.45 % comes back as 23.44 %, 1.2 GB/s within 0.6 MB/s. NaN is "not recorded".
        public static ushort Pack(double v)
        {
            if (double.IsNaN(v)) return Missing;
            if (!(v > 0)) return 0;
            if (v < 1)
            {
                int c = (int)Math.Round(v * 1024.0);
                if (c < 1024) return (ushort)c;
                v = 1;
            }
            if (double.IsInfinity(v)) return Largest;
            int e = (int)Math.Floor(Math.Log(v, 2));
            double f = v / Math.Pow(2, e);
            while (f >= 2) { f /= 2; e++; }   // Log can land a hair either side of a power of two
            while (f < 1) { f *= 2; e--; }
            int m = (int)Math.Round((f - 1) * 1024.0);
            if (m >= 1024) { m = 0; e++; }
            if (e > 62 || (e == 62 && m > 1022)) return Largest;
            return (ushort)(((e + 1) << 10) | m);
        }

        public static double Unpack(ushort code)
        {
            if (code == Missing) return double.NaN;
            if (code < 1024) return code / 1024.0;
            int e = (code >> 10) - 1, m = code & 1023;
            return (1 + m / 1024.0) * Math.Pow(2, e);
        }

        // FNV-1a over the name's UTF-16 code units: how a record refers to an app's name. Never 0,
        // which means "none".
        public static uint Hash(string s)
        {
            uint h = 2166136261;
            for (int i = 0; i < s.Length; i++)
            {
                h ^= s[i];
                h *= 16777619;
            }
            return h == 0 ? 1 : h;
        }

        private static readonly uint[] CrcTable = MakeCrcTable();

        private static uint[] MakeCrcTable()
        {
            uint[] t = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                t[n] = c;
            }
            return t;
        }

        // The usual CRC-32 (as in zip): catches a record that was only half written when the power went.
        public static uint Crc(byte[] b, int offset, int count)
        {
            uint c = 0xFFFFFFFF;
            for (int i = offset; i < offset + count; i++) c = CrcTable[(c ^ b[i]) & 0xFF] ^ (c >> 8);
            return c ^ 0xFFFFFFFF;
        }

        public static void U16(byte[] b, int o, int v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
        public static void U32(byte[] b, int o, uint v)
        {
            b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24);
        }
        public static ushort U16(byte[] b, int o) { return (ushort)(b[o] | (b[o + 1] << 8)); }
        public static uint U32(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        public static long Unix(DateTime utc)
        {
            return (long)Math.Floor((utc - Epoch).TotalSeconds);
        }

        public static DateTime FromUnix(long seconds) { return Epoch.AddSeconds(seconds); }

        public static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // Rounds down to a multiple of period, also below zero.
        public static long Floor(long t, long period)
        {
            long r = t % period;
            return r < 0 ? t - r - period : t - r;
        }
    }

    // One period being added up, tick by tick: the time-weighted sum and the peak of each reading, and
    // how much each app did. Turned into a HistoryRecord when the period ends.
    internal sealed class HistoryAccumulator
    {
        // The lists' first rows are where the busiest app of a period is: a few rows, not just the first,
        // so an app that was second the whole minute beats one that led for ten seconds.
        public const int RowsLooked = 5;

        public readonly int Period;
        public long Stamp = -1;   // the open period's start; -1 = none
        private double _seconds;
        private readonly double[] _sum = new double[HistoryCh.Count];
        private readonly double[] _secs = new double[HistoryCh.Count];
        private readonly double[] _max = new double[HistoryCh.Count];
        private readonly Dictionary<string, double>[] _tops = new Dictionary<string, double>[HistoryCh.Tops];
        // POWER, by what its figure is of (plugged in or not can change within a period): the record
        // gets the kind that was there longest, and only its figures.
        private readonly double[] _pSum = new double[4], _pSecs = new double[4], _pMax = new double[4];

        public HistoryAccumulator(int period)
        {
            Period = period;
            for (int k = 0; k < HistoryCh.Tops; k++) _tops[k] = new Dictionary<string, double>(StringComparer.Ordinal);
            Reset(-1);
        }

        public bool Open { get { return Stamp >= 0; } }

        // One tick of dt seconds. values: NaN for a reading not there; tops: the sampler's lists, or null;
        // powerKind: what values[Power] is of.
        public void Add(double dt, double[] values, ProcEntry[][] tops, int powerKind)
        {
            _seconds += dt;
            for (int c = 0; c < HistoryCh.Count; c++)
            {
                double v = values[c];
                if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                if (c == HistoryCh.Power)
                {
                    int k = powerKind & 3;
                    _pSum[k] += v * dt;
                    _pSecs[k] += dt;
                    if (double.IsNaN(_pMax[k]) || v > _pMax[k]) _pMax[k] = v;
                    continue;
                }
                _sum[c] += v * dt;
                _secs[c] += dt;
                if (double.IsNaN(_max[c]) || v > _max[c]) _max[c] = v;
            }
            if (tops == null) return;
            for (int k = 0; k < HistoryCh.Tops; k++)
            {
                ProcEntry[] rows = tops[k];
                if (rows == null) continue;
                Dictionary<string, double> d = _tops[k];
                for (int i = 0; i < rows.Length && i < RowsLooked; i++)
                {
                    // Not "Windows" or "Compressed memory": the question is which app it was.
                    if (rows[i].Aggregate || string.IsNullOrEmpty(rows[i].Name) || !(rows[i].Value > 0)) continue;
                    double have;
                    d.TryGetValue(rows[i].Name, out have);
                    d[rows[i].Name] = have + rows[i].Value * dt;
                }
            }
        }

        // The period so far; null if nothing of it was watched - or nothing in it was: with every reading
        // unticked (or none there), a period of nothing would only make the file and claim the time as
        // recorded.
        public HistoryRecord ToRecord()
        {
            if (Stamp < 0 || !(_seconds > 0) || !Any()) return null;
            HistoryRecord r = new HistoryRecord();
            r.Stamp = Stamp;
            r.Seconds = Math.Max(1, (int)Math.Round(Math.Min(_seconds, Period)));
            for (int c = 0; c < HistoryCh.Count; c++)
                if (_secs[c] > 0)
                {
                    r.Avg[c] = _sum[c] / _secs[c];
                    r.Max[c] = Math.Max(_max[c], r.Avg[c]);
                }
            int pk = 0;
            for (int k = 1; k < 4; k++) if (_pSecs[k] > _pSecs[pk]) pk = k;
            if (_pSecs[pk] > 0)
            {
                r.PowerKind = pk;
                r.Avg[HistoryCh.Power] = _pSum[pk] / _pSecs[pk];
                r.Max[HistoryCh.Power] = Math.Max(_pMax[pk], r.Avg[HistoryCh.Power]);
            }
            for (int k = 0; k < HistoryCh.Tops; k++)
            {
                string best = null;
                double most = 0;
                foreach (KeyValuePair<string, double> e in _tops[k])
                    if (e.Value > most) { best = e.Key; most = e.Value; }
                if (best != null) r.SetTop(k, best, most / _seconds);
            }
            return r;
        }

        // A reading or an app seen in the period.
        private bool Any()
        {
            for (int c = 0; c < HistoryCh.Count; c++) if (_secs[c] > 0) return true;
            for (int k = 0; k < 4; k++) if (_pSecs[k] > 0) return true;
            for (int k = 0; k < HistoryCh.Tops; k++) if (_tops[k].Count > 0) return true;
            return false;
        }

        public void Reset(long stamp)
        {
            Stamp = stamp;
            _seconds = 0;
            for (int c = 0; c < HistoryCh.Count; c++) { _sum[c] = 0; _secs[c] = 0; _max[c] = double.NaN; }
            for (int k = 0; k < 4; k++) { _pSum[k] = 0; _pSecs[k] = 0; _pMax[k] = double.NaN; }
            for (int k = 0; k < HistoryCh.Tops; k++) _tops[k].Clear();
        }
    }

    // Every file operation of the history goes through here: the disk, or - for the checks - memory, so they
    // can make, fill, replace and delete history files as often as they need without a burst of file
    // operations on the disk (which security software can take for something worse).
    internal class HistoryDisk
    {
        // Test hook: the checks put one of their own in, before anything reads or writes a history.
        internal static HistoryDisk Current = new HistoryDisk();

        public virtual bool Exists(string path) { return File.Exists(path); }

        // 0 when it is not there.
        public virtual long Length(string path)
        {
            FileInfo f = new FileInfo(path);
            return f.Exists ? f.Length : 0;
        }

        // For reading, while LoadView may be writing it and anyone may delete it.
        public virtual Stream OpenRead(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        // For writing, kept open between batches: others may read it and delete it, nobody else write to it.
        public virtual Stream OpenWrite(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
        }

        // A new, empty file in place of any there, nobody else's while it is being made.
        public virtual Stream Create(string path)
        {
            string dir = Path.GetDirectoryName(path);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        }

        // from in the place of to, which may not be there yet.
        public virtual void Replace(string from, string to)
        {
            if (File.Exists(to)) File.Replace(from, to, null);
            else File.Move(from, to);
        }

        public virtual void Move(string from, string to) { File.Move(from, to); }

        public virtual void Delete(string path) { if (File.Exists(path)) File.Delete(path); }

        // The files in dir whose names start with prefix.
        public virtual string[] Starting(string dir, string prefix)
        {
            return Directory.Exists(dir) ? Directory.GetFiles(dir, prefix + "*") : new string[0];
        }
    }

    // The history file, %LOCALAPPDATA%\LoadView\history.bin: a fixed size, set when it is made, that never
    // grows. After a header and a table of app names come three rings of 84-byte records:
    //   10 seconds for the last hour (400 of them),
    //   1 minute for the last 7 days (10140: a week and an hour),
    //   15 minutes for as long as Settings says (7, 30 or 90 days, and a day more).
    // About 1.2 MB with 30 days.
    //
    // A period always goes in the same place: its number (start / length) modulo the ring's size. So
    // there is nothing like a "last written" pointer to get wrong: a record is the right one if it says
    // it is - the file's generation, the period it is for, and a CRC over all of it. Anything else in the
    // place - a period from a lap ago, zeros never written, a record cut short by a power cut, the
    // remains of a deleted history - is no record, and the graph has a gap there.
    //
    // The header is written once, when the file is made (as a new file put in place of the old, so a
    // crash leaves the one or the other), and carries the layout and the generation: a random number
    // every record and name repeats.
    internal sealed class HistoryStore
    {
        // Raised with any change of the layout - a new choice of days kept too (Settings.HistoryDayChoices):
        // the quarter hours' ring is sized by the days, and an older LoadView must see a file it cannot read
        // as newer, not as no history.
        public const int FormatVersion = 1;
        public const int HeaderSize = 512;
        public const int NameSlots = 1024, NameSize = 64, NameBytes = 51;
        public const int RecordSize = 84;
        public const int Tiers = 3;
        public static readonly int[] Period = { 10, 60, 900 };
        public const int T0Capacity = 400;     // 66 min 40 s: the last hour, with room at both ends
        public const int T1Capacity = 10140;   // 7 days and an hour

        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("LVHIST\r\n");

        public static int T2Capacity(int days) { return (Settings.HistoryDaysFor(days) + 1) * 96; }

        public static int Capacity(int tier, int days)
        {
            return tier == 0 ? T0Capacity : (tier == 1 ? T1Capacity : T2Capacity(days));
        }

        // How far back each ring reaches, now: the 10-second one about an hour, the minutes a week, the
        // quarter hours the days kept (each with a period to spare, which may already be the next lap).
        public static long Retention(int tier, int days)
        {
            return (long)(Capacity(tier, days) - (tier == 2 ? 96 : 1)) * Period[tier] - Period[tier];
        }

        public static long FileLength(int days)
        {
            long n = HeaderSize + (long)NameSlots * NameSize;
            for (int t = 0; t < Tiers; t++) n += (long)Capacity(t, days) * RecordSize;
            return n;
        }

        // Test hook: the checks keep their history in a folder of their own, never the user's.
        internal static string DirOverride;

        public static string DefaultPath()
        {
            string dir = DirOverride ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LoadView");
            return Path.Combine(dir, "history.bin");
        }

        public readonly string FilePath;
        public readonly uint Generation;
        public readonly int Days;
        private readonly int[] _cap = new int[Tiers];
        private readonly long[] _offset = new long[Tiers + 1];
        private readonly Dictionary<uint, string> _names = new Dictionary<uint, string>();
        private readonly uint[] _slot = new uint[NameSlots];   // the name hash in each slot; 0 = free

        private HistoryStore(string path, uint generation, int days)
        {
            FilePath = path;
            Generation = generation;
            Days = Settings.HistoryDaysFor(days);
            long at = HeaderSize + (long)NameSlots * NameSize;
            for (int t = 0; t < Tiers; t++)
            {
                _cap[t] = Capacity(t, Days);
                _offset[t] = at;
                at += (long)_cap[t] * RecordSize;
            }
            _offset[Tiers] = at;
        }

        public long Length { get { return _offset[Tiers]; } }
        public int CapacityOf(int tier) { return _cap[tier]; }

        public string Name(uint id)
        {
            string s;
            return id != 0 && _names.TryGetValue(id, out s) ? s : null;
        }

        // ---------- opening ----------

        // Why Open made a new file, for the log and the checks; and whether it tried to and could not.
        internal static string LastOpenNote = "";
        internal static bool LastMakeFailed;

        // What Load found.
        internal enum LoadResult { Ok, Missing, NotHistory, Newer, Unreadable }

        // The file as this version wants it: the one there if it is, its records moved into a new one if
        // only the days kept have changed, a new one if it is missing or not a history file at all. One
        // from a newer LoadView (which this one cannot read) is kept aside as history.bin.v<N>, not
        // thrown away. One that could not be read just now - another program has it open, say - is left
        // alone, and null says "try again later": a new file is never made over one that may be fine.
        // Null too if no file could be written.
        public static HistoryStore Open(string path, int days)
        {
            LastMakeFailed = false;
            days = Settings.HistoryDaysFor(days);
            int version;
            LoadResult found;
            HistoryStore old = Load(path, out found, out version);
            if (found == LoadResult.Unreadable)
            {
                LastOpenNote = "could not be read: left alone, tried again later";
                return null;
            }
            if (old != null && old.Days == days) { LastOpenNote = "opened"; return old; }
            if (old != null)
            {
                LastOpenNote = "kept " + old.Days + " days, now " + days + ": moved";
                return Create(path, days, old);
            }
            if (found == LoadResult.Newer)
            {
                LastOpenNote = "a newer format (" + version + "): set aside";
                try
                {
                    string aside = path + ".v" + version;
                    HistoryDisk.Current.Delete(aside);
                    HistoryDisk.Current.Move(path, aside);
                }
                catch (Exception ex) { Log.Write("history: setting aside a newer file", ex); }
            }
            else LastOpenNote = found == LoadResult.Missing ? "none yet: new" : "not a history file: new";
            return Create(path, days, null);
        }

        internal static HistoryStore Load(string path, out int version)
        {
            LoadResult found;
            return Load(path, out found, out version);
        }

        // Reads the header and the names; null if the file is missing, not a history file (or one cut
        // short), of another version (found says which, and version what it says), or could not be read.
        internal static HistoryStore Load(string path, out LoadResult found, out int version)
        {
            version = 0;
            found = LoadResult.NotHistory;
            try
            {
                if (!HistoryDisk.Current.Exists(path)) { found = LoadResult.Missing; return null; }
                using (Stream fs = HistoryDisk.Current.OpenRead(path))
                {
                    byte[] h = new byte[HeaderSize];
                    if (!ReadFull(fs, h, 0, HeaderSize)) return null;
                    for (int i = 0; i < Magic.Length; i++) if (h[i] != Magic[i]) return null;
                    if (HistoryCodec.Crc(h, 0, HeaderSize - 4) != HistoryCodec.U32(h, HeaderSize - 4)) return null;
                    version = (int)HistoryCodec.U32(h, 8);
                    if (version > FormatVersion) { found = LoadResult.Newer; return null; }
                    if (version != FormatVersion) return null;
                    uint gen = HistoryCodec.U32(h, 12);
                    int days = (int)HistoryCodec.U32(h, 16);
                    HistoryStore s = new HistoryStore(path, gen, days);
                    // Days kept that this version does not offer: a later LoadView's file after all, should one
                    // ever add a choice without raising FormatVersion. Set aside like a newer one, not replaced.
                    if (gen != 0 && days > 0 && s.Days != days) { found = LoadResult.Newer; return null; }
                    // Everything about the layout has to be as this version makes it.
                    if (gen == 0 || HistoryCodec.U32(h, 20) != RecordSize
                        || HistoryCodec.U32(h, 24) != NameSlots || HistoryCodec.U32(h, 28) != NameSize) return null;
                    for (int t = 0; t < Tiers; t++)
                        if (HistoryCodec.U32(h, 32 + t * 8) != Period[t] || HistoryCodec.U32(h, 36 + t * 8) != s._cap[t]) return null;
                    if (fs.Length < s.Length) return null;

                    byte[] names = new byte[NameSlots * NameSize];
                    if (!ReadFull(fs, names, 0, names.Length)) return null;
                    for (int i = 0; i < NameSlots; i++) s.LoadName(names, i);
                    found = LoadResult.Ok;
                    return s;
                }
            }
            catch (Exception ex)
            {
                // In use by something that shares nothing, no access, a disk error: not a verdict on the
                // file itself.
                Log.Write("history: reading the file", ex);
                found = LoadResult.Unreadable;
                return null;
            }
        }

        private void LoadName(byte[] b, int slot)
        {
            int o = slot * NameSize;
            if (HistoryCodec.U32(b, o) != Generation) return;
            if (HistoryCodec.Crc(b, o, NameSize - 4) != HistoryCodec.U32(b, o + NameSize - 4)) return;
            uint id = HistoryCodec.U32(b, o + 4);
            int len = b[o + 8];
            if (id == 0 || len > NameBytes) return;
            string name = Encoding.UTF8.GetString(b, o + 9, len);
            _slot[slot] = id;
            if (!_names.ContainsKey(id)) _names[id] = name;
        }

        // An empty history in place of whatever is there: for Delete history, when the file itself cannot
        // be deleted (something else has it open). A new generation makes anything left in it no record.
        public static HistoryStore Fresh(string path, int days)
        {
            return Create(path, Settings.HistoryDaysFor(days), null);
        }

        // A new file, written beside the old one and then put in its place. With from, its records and
        // names come along - the newest of them where the new rings are smaller.
        private static HistoryStore Create(string path, int days, HistoryStore from)
        {
            uint gen = NewGeneration(from != null ? from.Generation : 0);
            HistoryStore s = new HistoryStore(path, gen, days);
            string tmp = path + ".new";
            try
            {
                using (Stream fs = HistoryDisk.Current.Create(tmp))
                {
                    fs.SetLength(s.Length);   // zeros: no record anywhere yet
                    byte[] h = new byte[HeaderSize];
                    Array.Copy(Magic, h, Magic.Length);
                    HistoryCodec.U32(h, 8, FormatVersion);
                    HistoryCodec.U32(h, 12, gen);
                    HistoryCodec.U32(h, 16, (uint)s.Days);
                    HistoryCodec.U32(h, 20, RecordSize);
                    HistoryCodec.U32(h, 24, NameSlots);
                    HistoryCodec.U32(h, 28, NameSize);
                    for (int t = 0; t < Tiers; t++)
                    {
                        HistoryCodec.U32(h, 32 + t * 8, (uint)Period[t]);
                        HistoryCodec.U32(h, 36 + t * 8, (uint)s._cap[t]);
                    }
                    HistoryCodec.U32(h, 56, (uint)Math.Max(0, HistoryCodec.Unix(DateTime.UtcNow)));   // made
                    HistoryCodec.U32(h, HeaderSize - 4, HistoryCodec.Crc(h, 0, HeaderSize - 4));
                    fs.Position = 0;
                    fs.Write(h, 0, h.Length);
                    if (from != null) s.CopyFrom(fs, from);
                }
                HistoryDisk.Current.Replace(tmp, path);
                return s;
            }
            catch (Exception ex)
            {
                Log.Write("history: making the file", ex);
                LastMakeFailed = true;
                try { HistoryDisk.Current.Delete(tmp); } catch { }
                return null;
            }
        }

        // What is older than the days now kept stays behind - with the names only it used - and goes with
        // the old file: shortening the time really removes it.
        private void CopyFrom(Stream fs, HistoryStore from)
        {
            List<HistoryRecord>[] all = new List<HistoryRecord>[Tiers];
            long newest = 0;
            for (int t = 0; t < Tiers; t++)
            {
                all[t] = from.ReadAll(t);
                foreach (HistoryRecord r in all[t]) newest = Math.Max(newest, r.Stamp + Period[t]);
            }
            List<string> names = new List<string>();
            for (int t = 0; t < Tiers; t++)
            {
                long oldest = newest - (long)(Capacity(t, Days) - (t == 2 ? 96 : 0)) * Period[t];
                all[t].RemoveAll(delegate(HistoryRecord r) { return r.Stamp < oldest; });
                foreach (HistoryRecord r in all[t])
                    for (int k = 0; k < HistoryCh.Tops; k++)
                        if (r.Top[k] != null) names.Add(r.Top[k]);
            }
            WriteNames(fs, names);
            for (int t = 0; t < Tiers; t++)
            {
                // Oldest first: where two land in one place, the newer one stays.
                all[t].Sort(delegate(HistoryRecord a, HistoryRecord b) { return a.Stamp.CompareTo(b.Stamp); });
                WriteRecords(fs, t, all[t], false);
            }
        }

        private static uint NewGeneration(uint not)
        {
            uint g;
            do g = HistoryCodec.U32(Guid.NewGuid().ToByteArray(), 0); while (g == 0 || g == not);
            return g;
        }

        // ---------- reading ----------

        // The valid records of one ring for the periods from..to (Unix seconds), oldest first.
        public List<HistoryRecord> Read(int tier, long from, long to)
        {
            List<HistoryRecord> list = new List<HistoryRecord>();
            int p = Period[tier], cap = _cap[tier];
            long first = HistoryCodec.Floor(from, p) / p, last = HistoryCodec.Floor(to, p) / p;
            if (last - first + 1 > cap) first = last - cap + 1;
            if (first < 0) first = 0;   // before 1970: a clock gone very wrong
            if (last < first) return list;
            using (Stream fs = OpenRead())
            {
                if (fs == null) return list;
                ReadRange(fs, tier, first, last, list);
            }
            return list;
        }

        // The last moment anything was recorded, from every ring: the 10-second one alone would not do, as an
        // hour of recording rewrites it all. A quarter hour counts from its start (its minutes may end
        // anywhere in it). 0 with none; -1 if the file could not be read.
        public long Newest()
        {
            long n = 0, dummy;
            for (int t = 0; t < Tiers; t++)
            {
                long e = Survey(t, long.MaxValue, out dummy);
                if (e < 0) return -1;
                n = Math.Max(n, e);
            }
            return n;
        }

        // A ring at a glance, without building records: the end of its newest record (a quarter hour's
        // start; 0 with none), and the seconds recorded in periods that start after `after`. -1 if the file
        // could not be read.
        public long Survey(int tier, long after, out long secondsAfter)
        {
            secondsAfter = 0;
            long newest = 0;
            using (Stream fs = OpenRead())
            {
                if (fs == null) return -1;
                byte[] buf = new byte[Chunk * RecordSize];
                for (int s = 0; s < _cap[tier]; s += Chunk)
                {
                    int n = Math.Min(Chunk, _cap[tier] - s);
                    fs.Position = _offset[tier] + (long)s * RecordSize;
                    if (!ReadFull(fs, buf, 0, n * RecordSize)) break;
                    for (int i = 0; i < n; i++)
                    {
                        long stamp;
                        if (!Valid(buf, i * RecordSize, tier, s + i, out stamp)) continue;
                        newest = Math.Max(newest, End(tier, stamp));
                        if (stamp > after) secondsAfter += HistoryCodec.U16(buf, i * RecordSize + 8);
                    }
                }
            }
            return newest;
        }

        // Whether the bytes at o are a record of this file in its own place (slot), and the period it is for.
        private bool Valid(byte[] b, int o, int tier, int slot, out long stamp)
        {
            stamp = -1;
            if (HistoryCodec.U32(b, o) != Generation) return false;
            if (HistoryCodec.Crc(b, o, RecordSize - 4) != HistoryCodec.U32(b, o + RecordSize - 4)) return false;
            long at = HistoryCodec.U32(b, o + 4);
            if (at % Period[tier] != 0 || (at / Period[tier]) % _cap[tier] != slot) return false;
            stamp = at;
            return true;
        }

        private static long End(int tier, long stamp) { return tier < 2 ? stamp + Period[tier] : stamp; }

        // Every record of a period that starts after secs, in every ring, made no record: what a clock that was
        // ahead left behind (see HistoryRecorder.ClearAhead). The quarter hour secs is in is worked out again
        // from the minutes left. How many went; newest: as Newest(), of what is left.
        public int EraseAfter(long secs, out long newest)
        {
            try { return Erase(Writer(), secs, out newest); }
            catch { Close(); throw; }
        }

        private int Erase(Stream fs, long secs, out long newest)
        {
            int gone = 0;
            newest = 0;
            long q = HistoryCodec.Floor(secs, Period[2]);
            bool quarter = false;
            byte[] buf = new byte[Chunk * RecordSize];
            byte[] zero = new byte[RecordSize];
            for (int t = 0; t < Tiers; t++)
                for (int s = 0; s < _cap[t]; s += Chunk)
                {
                    int n = Math.Min(Chunk, _cap[t] - s);
                    fs.Position = _offset[t] + (long)s * RecordSize;
                    if (!ReadFull(fs, buf, 0, n * RecordSize)) break;
                    for (int i = 0; i < n; i++)
                    {
                        long stamp;
                        if (!Valid(buf, i * RecordSize, t, s + i, out stamp)) continue;
                        if (stamp <= secs) { newest = Math.Max(newest, End(t, stamp)); continue; }
                        fs.Position = _offset[t] + (long)(s + i) * RecordSize;
                        fs.Write(zero, 0, RecordSize);
                        gone++;
                        if (t == 1 && stamp < q + Period[2]) quarter = true;
                    }
                }
            if (quarter)
            {
                // The quarter hour under way lost minutes: from those left, or none.
                List<HistoryRecord> minutes = new List<HistoryRecord>();
                ReadRange(fs, 1, q / Period[1], (q + Period[2] - 1) / Period[1], minutes);
                if (minutes.Count > 0)
                    WriteRecords(fs, 2, new List<HistoryRecord> { HistoryRecord.Aggregate(minutes, 0, minutes.Count, q, Period[2]) }, false);
                else
                {
                    long pos = _offset[2] + (q / Period[2]) % _cap[2] * RecordSize;
                    byte[] one = new byte[RecordSize];
                    fs.Position = pos;
                    long stamp;
                    if (ReadFull(fs, one, 0, RecordSize) && Valid(one, 0, 2, (int)((q / Period[2]) % _cap[2]), out stamp) && stamp == q)
                    {
                        fs.Position = pos;
                        fs.Write(zero, 0, RecordSize);
                    }
                }
            }
            fs.Flush();
            return gone;
        }

        // Every valid record of a ring, in the order they lie in the file.
        public List<HistoryRecord> ReadAll(int tier)
        {
            List<HistoryRecord> list = new List<HistoryRecord>();
            using (Stream fs = OpenRead())
            {
                if (fs == null) return list;
                byte[] buf = new byte[Chunk * RecordSize];
                for (int s = 0; s < _cap[tier]; s += Chunk)
                {
                    int n = Math.Min(Chunk, _cap[tier] - s);
                    fs.Position = _offset[tier] + (long)s * RecordSize;
                    if (!ReadFull(fs, buf, 0, n * RecordSize)) break;
                    for (int i = 0; i < n; i++)
                    {
                        HistoryRecord r = Decode(buf, i * RecordSize, -1, tier);
                        if (r != null && (r.Stamp / Period[tier]) % _cap[tier] == s + i) list.Add(r);
                    }
                }
            }
            return list;
        }

        // At most this many records are read at a time: 84 000 bytes, short of the large-object heap.
        private const int Chunk = 1000;

        private void ReadRange(Stream fs, int tier, long first, long last, List<HistoryRecord> into)
        {
            int p = Period[tier], cap = _cap[tier];
            byte[] buf = new byte[(int)Math.Min(Chunk, last - first + 1) * RecordSize];
            long idx = first;
            while (idx <= last)
            {
                int slot = (int)(idx % cap);
                int n = (int)Math.Min(Math.Min(last - idx + 1, cap - slot), Chunk);
                fs.Position = _offset[tier] + (long)slot * RecordSize;
                if (!ReadFull(fs, buf, 0, n * RecordSize)) return;
                for (int i = 0; i < n; i++)
                {
                    HistoryRecord r = Decode(buf, i * RecordSize, (idx + i) * p, tier);
                    if (r != null) into.Add(r);
                }
                idx += n;
            }
        }

        private Stream OpenRead()
        {
            try
            {
                if (!HistoryDisk.Current.Exists(FilePath)) return null;
                return HistoryDisk.Current.OpenRead(FilePath);
            }
            catch (Exception ex)
            {
                Log.Write("history: reading the file", ex);
                return null;
            }
        }

        // A record, if the bytes are one of this file's and (with stamp >= 0) for that period.
        private HistoryRecord Decode(byte[] b, int o, long stamp, int tier)
        {
            if (HistoryCodec.U32(b, o) != Generation) return null;
            if (HistoryCodec.Crc(b, o, RecordSize - 4) != HistoryCodec.U32(b, o + RecordSize - 4)) return null;
            long at = HistoryCodec.U32(b, o + 4);
            if (stamp >= 0 ? at != stamp : at % Period[tier] != 0) return null;
            HistoryRecord r = new HistoryRecord();
            r.Stamp = at;
            r.Seconds = Math.Min(HistoryCodec.U16(b, o + 8), Period[tier]);
            r.PowerKind = HistoryCodec.U16(b, o + 10) & 3;
            for (int c = 0; c < HistoryCh.Count; c++)
            {
                r.Avg[c] = HistoryCodec.Unpack(HistoryCodec.U16(b, o + 12 + c * 4));
                r.Max[c] = HistoryCodec.Unpack(HistoryCodec.U16(b, o + 14 + c * 4));
                if (double.IsNaN(r.Avg[c])) r.Max[c] = double.NaN;
                else if (double.IsNaN(r.Max[c]) || r.Max[c] < r.Avg[c]) r.Max[c] = r.Avg[c];
            }
            for (int k = 0; k < HistoryCh.Tops; k++)
            {
                uint id = HistoryCodec.U32(b, o + 60 + k * 6);
                if (id == 0) continue;
                r.TopId[k] = id;
                r.Top[k] = Name(id);
                double v = HistoryCodec.Unpack(HistoryCodec.U16(b, o + 64 + k * 6));
                r.TopValue[k] = double.IsNaN(v) ? 0 : v;
            }
            return r;
        }

        private void Encode(HistoryRecord r, byte[] b, int o)
        {
            HistoryCodec.U32(b, o, Generation);
            HistoryCodec.U32(b, o + 4, (uint)r.Stamp);
            HistoryCodec.U16(b, o + 8, Math.Max(0, Math.Min(65535, r.Seconds)));
            HistoryCodec.U16(b, o + 10, r.Has(HistoryCh.Power) ? r.PowerKind & 3 : 0);   // flags: the POWER kind
            for (int c = 0; c < HistoryCh.Count; c++)
            {
                HistoryCodec.U16(b, o + 12 + c * 4, HistoryCodec.Pack(r.Avg[c]));
                HistoryCodec.U16(b, o + 14 + c * 4, HistoryCodec.Pack(r.Has(c) ? r.Max[c] : double.NaN));
            }
            for (int k = 0; k < HistoryCh.Tops; k++)
            {
                HistoryCodec.U32(b, o + 60 + k * 6, r.TopId[k]);
                HistoryCodec.U16(b, o + 64 + k * 6, HistoryCodec.Pack(r.TopId[k] != 0 ? r.TopValue[k] : double.NaN));
            }
            HistoryCodec.U16(b, o + 78, 0);
            HistoryCodec.U32(b, o + RecordSize - 4, HistoryCodec.Crc(b, o, RecordSize - 4));
        }

        private static bool ReadFull(Stream s, byte[] b, int o, int n)
        {
            while (n > 0)
            {
                int got = s.Read(b, o, n);
                if (got <= 0) return false;
                o += got; n -= got;
            }
            return true;
        }

        // ---------- writing ----------

        // The file is kept open for writing between batches, until Close: a write and a close make
        // security software scan all of it, which took 30-40 ms a batch on a work PC; written into a file
        // kept open, a batch takes well under a millisecond. Others may read it meanwhile (the history
        // window does, through handles of its own) and delete it; nobody else may write to it.
        private Stream _writer;

        private Stream Writer()
        {
            if (_writer == null)
            {
                _writer = HistoryDisk.Current.OpenWrite(FilePath);
                if (_writer.Length < Length)
                {
                    Close();
                    throw new IOException("the history file is shorter than its layout");
                }
            }
            return _writer;
        }

        // Lets go of the file: at exit, before it is deleted or replaced, when history is switched off.
        public void Close()
        {
            if (_writer == null) return;
            try { _writer.Dispose(); }
            catch (Exception ex) { Log.Write("history: closing the file", ex); }
            _writer = null;
        }

        // One batch: the 10-second and minute records (each merged with what the file already has for its
        // period, from an earlier session or before the clock was set back), then the quarter hours they
        // fall in, worked out again from the file's minutes - those of quarters, too, left over from a
        // batch that failed after its minutes were in. The names first, so no record refers to one the
        // file does not have. Flushed at the end, so what reads it through another handle sees it all.
        // A record already in the file (Written, from a batch that failed part way) is not added again.
        public void Write(List<HistoryRecord> t0, List<HistoryRecord> t1)
        {
            Write(t0, t1, null);
        }

        public void Write(List<HistoryRecord> t0, List<HistoryRecord> t1, List<long> quartersToo)
        {
            try { WriteBatch(Writer(), t0, t1, quartersToo); }
            catch { Close(); throw; }
        }

        private void WriteBatch(Stream fs, List<HistoryRecord> t0, List<HistoryRecord> t1, List<long> quartersToo)
        {
            List<string> names = new List<string>();
            foreach (List<HistoryRecord> l in new List<HistoryRecord>[] { t0, t1 })
                foreach (HistoryRecord r in l)
                    for (int k = 0; k < HistoryCh.Tops; k++) if (r.Top[k] != null) names.Add(r.Top[k]);
            WriteNames(fs, names);
            WriteRecords(fs, 0, Sorted(t0), true);
            WriteRecords(fs, 1, Sorted(t1), true);

            List<long> quarters = quartersToo != null ? new List<long>(quartersToo) : new List<long>();
            foreach (HistoryRecord r in t1)
            {
                long q = HistoryCodec.Floor(r.Stamp, Period[2]);
                if (!quarters.Contains(q)) quarters.Add(q);
            }
            quarters.Sort();
            List<HistoryRecord> t2 = new List<HistoryRecord>();
            foreach (long q in quarters)
            {
                List<HistoryRecord> minutes = new List<HistoryRecord>();
                ReadRange(fs, 1, q / Period[1], (q + Period[2] - 1) / Period[1], minutes);
                if (minutes.Count > 0) t2.Add(HistoryRecord.Aggregate(minutes, 0, minutes.Count, q, Period[2]));
            }
            WriteRecords(fs, 2, t2, false);
            fs.Flush();
        }

        private static List<HistoryRecord> Sorted(List<HistoryRecord> l)
        {
            List<HistoryRecord> s = new List<HistoryRecord>(l);
            s.Sort(delegate(HistoryRecord a, HistoryRecord b) { return a.Stamp.CompareTo(b.Stamp); });
            return s;
        }

        // Records into their places, a run of neighbouring places at a time. With merge, a record the file
        // already has for the same period is added to rather than replaced. A place that holds a newer
        // period's record keeps it.
        private void WriteRecords(Stream fs, int tier, List<HistoryRecord> recs, bool merge)
        {
            int p = Period[tier], cap = _cap[tier];
            int i = 0;
            while (i < recs.Count)
            {
                if (recs[i].Stamp < 0 || recs[i].Stamp > uint.MaxValue || (merge && recs[i].Written)) { i++; continue; }
                long first = recs[i].Stamp / p;
                int slot0 = (int)(first % cap);
                // The run: records for consecutive periods that lie side by side in the file.
                int n = 1;
                while (i + n < recs.Count && n < Chunk && slot0 + n < cap && !(merge && recs[i + n].Written)
                       && recs[i + n].Stamp >= 0 && recs[i + n].Stamp / p == first + n) n++;
                byte[] buf = new byte[n * RecordSize];
                long pos = _offset[tier] + (long)slot0 * RecordSize;
                fs.Position = pos;
                if (!ReadFull(fs, buf, 0, buf.Length)) Array.Clear(buf, 0, buf.Length);
                for (int j = 0; j < n; j++)
                {
                    HistoryRecord r = recs[i + j];
                    HistoryRecord there = Decode(buf, j * RecordSize, -1, tier);
                    // Never over the record of a newer period (one a whole ring later): that is newer history,
                    // and this record is left out instead.
                    if (there != null && there.Stamp > r.Stamp) continue;
                    HistoryRecord had = merge && there != null && there.Stamp == r.Stamp ? there : null;
                    Encode(had != null ? HistoryRecord.Merge(had, r, p) : r, buf, j * RecordSize);
                }
                fs.Position = pos;
                fs.Write(buf, 0, buf.Length);
                if (merge) for (int j = 0; j < n; j++) recs[i + j].Written = true;
                i += n;
            }
        }

        // The names the records about to be written use and the file does not have yet. A name goes in
        // the first free slot from where its hash points; a full table first gives back the slots of
        // names no record uses any more.
        private void WriteNames(Stream fs, List<string> names)
        {
            List<string> fresh = new List<string>();
            foreach (string n in names)
                if (!_names.ContainsKey(HistoryCodec.Hash(n)) && !fresh.Contains(n)) fresh.Add(n);
            if (fresh.Count == 0) return;
            int free = 0;
            for (int i = 0; i < NameSlots; i++) if (_slot[i] == 0) free++;
            if (free < fresh.Count) Compact(fs, names);   // every name of this batch stays, new or not
            byte[] b = new byte[NameSize];
            foreach (string n in fresh)
            {
                int slot = FreeSlot(HistoryCodec.Hash(n));
                if (slot < 0) break;   // every name still in use: this one goes unnamed
                PutName(fs, slot, n, b);
            }
        }

        private int FreeSlot(uint id)
        {
            for (int i = 0; i < NameSlots; i++)
            {
                int s = (int)((id + (uint)i) % NameSlots);
                if (_slot[s] == 0) return s;
            }
            return -1;
        }

        private void PutName(Stream fs, int slot, string name, byte[] b)
        {
            uint id = HistoryCodec.Hash(name);
            Array.Clear(b, 0, b.Length);
            byte[] utf = Encoding.UTF8.GetBytes(name);
            int len = Math.Min(utf.Length, NameBytes);
            // Cut at a character, not in the middle of one.
            while (len > 0 && len < utf.Length && (utf[len] & 0xC0) == 0x80) len--;
            HistoryCodec.U32(b, 0, Generation);
            HistoryCodec.U32(b, 4, id);
            b[8] = (byte)len;
            Array.Copy(utf, 0, b, 9, len);
            HistoryCodec.U32(b, NameSize - 4, HistoryCodec.Crc(b, 0, NameSize - 4));
            fs.Position = HeaderSize + (long)slot * NameSize;
            fs.Write(b, 0, b.Length);
            _slot[slot] = id;
            _names[id] = Encoding.UTF8.GetString(utf, 0, len);
        }

        // Rarely needed - a thousand different apps would have to have led a period within the days kept.
        // Every name a record still refers to stays, in its slot; the others go.
        private void Compact(Stream fs, List<string> keepAlso)
        {
            fs.Flush();   // ReadAll reads through a handle of its own
            HashSet<uint> used = new HashSet<uint>();
            for (int t = 0; t < Tiers; t++)
                foreach (HistoryRecord r in ReadAll(t))
                    for (int k = 0; k < HistoryCh.Tops; k++) if (r.TopId[k] != 0) used.Add(r.TopId[k]);
            foreach (string n in keepAlso) used.Add(HistoryCodec.Hash(n));
            byte[] zero = new byte[NameSize];
            for (int i = 0; i < NameSlots; i++)
            {
                if (_slot[i] == 0 || used.Contains(_slot[i])) continue;
                _names.Remove(_slot[i]);
                _slot[i] = 0;
                fs.Position = HeaderSize + (long)i * NameSize;
                fs.Write(zero, 0, zero.Length);
            }
            Log.Write("history: name table compacted");
        }

        internal int NamesInUse
        {
            get { int n = 0; for (int i = 0; i < NameSlots; i++) if (_slot[i] != 0) n++; return n; }
        }
    }

    // Keeps the history. Fed every tick with what the overlay has just read - nothing is read for it
    // that the overlay does not read anyway - it adds each period up in memory and writes what is
    // finished in one batch every minute (into the file kept open, so that costs about a millisecond);
    // and everything, the period under way included, when LoadView closes, the PC goes to sleep or
    // history is switched off. A crash loses a minute or two at most.
    //
    // Time is UTC throughout, so summer time and travel change nothing; only the graph's labels are
    // local. A tick that comes much later than the refresh interval means the PC slept or LoadView was
    // frozen: what came before ends there and nothing is counted in between, so the graph shows a gap,
    // not a line drawn across it. A clock set back by a nudge (the time service) ends the periods under way,
    // and what follows goes into the periods of the new time, added to what they already had. Set back
    // further, nothing newer than the clock is ever added to or written over (see ClearAhead): an hour or
    // less recorded after it came from a clock that was ahead, now set right (booted hours or months
    // ahead) - that is erased, and recording goes on; more is history to keep (a date set back by hand, a
    // dead clock battery), so nothing is recorded until the clock has caught up or the history is
    // deleted, and Settings and the history window say so. A session that starts behind what was
    // recorded before it waits a quarter of an hour first - nobody may have touched the clock, and the
    // time service may still set it forward. And while the file cannot be read, where the newest record
    // is is not known: nothing is recorded until it is.
    //
    // UI thread only.
    internal sealed class HistoryRecorder
    {
        public const double FlushEverySec = 60;
        // After a sleep the sampler holds its last rates for three ticks while its counters settle (see
        // MetricsSampler.Sample): those are the minute before the sleep, not the one after it.
        public const int SettleTicks = 3;
        // The time service nudges the clock back by a fraction of a second now and then: not a jump.
        private const double BackTolerance = 5;
        // How far before the newest record the clock may be and simply go on (into periods that have some
        // already): a correction by the time service. Set back further, ClearAhead decides.
        public const long BehindTolerance = 120;
        // How much recorded time after the clock is taken for a clock that was ahead, and erased: an hour.
        // Counted in what was recorded, not in how far ahead it was.
        public const long FewAheadSec = 3600;
        // A session that starts behind history from before it waits this long (in its own ticks) before
        // anything is erased: the time service may yet set the clock forward (a dual boot east of Greenwich
        // whose other system keeps the hardware clock in UTC starts Windows hours behind).
        public const double StartWaitSec = 15 * 60;
        // A file that could not be made (something holds history.bin without letting it be replaced): tried
        // again after 5, 15 and 60 minutes, at most MaxMakeTries times a session - each try writes a
        // megabyte beside it and deletes it again, which is not to happen at every batch.
        private static readonly int[] MakeAfterMin = { 5, 15, 60 };
        public const int MaxMakeTries = 4;
        // Kept while the file cannot be written: an hour of 10-second detail, two of minutes.
        private const int MaxPending0 = 400, MaxPending1 = 120;

        private readonly string _path;
        private HistoryStore _store;
        private readonly HistoryAccumulator _t0 = new HistoryAccumulator(HistoryStore.Period[0]);
        private readonly HistoryAccumulator _t1 = new HistoryAccumulator(HistoryStore.Period[1]);
        private readonly List<HistoryRecord> _pend0 = new List<HistoryRecord>(), _pend1 = new List<HistoryRecord>();
        private readonly double[] _values = new double[HistoryCh.Count];
        private readonly ProcEntry[][] _tops = new ProcEntry[HistoryCh.Tops][];
        private readonly bool[] _want = new bool[HistoryCh.Count];
        private bool _wantTops = true;
        private DateTime _lastUtc = DateTime.MinValue, _flushedUtc = DateTime.MinValue;
        private int _settle;
        private bool _on;
        private int _days = Settings.DefaultHistoryDays;
        private long _newest = -1;      // the end of the newest period recorded (Unix s); -1 = not looked up yet
        private bool _behind;           // the clock is before more than ClearAhead erases: nothing is recorded
        private long _aheadFor = -1;    // the _newest ClearAhead found too much after the clock for; -1 = not looked
        private long _newestBefore = -1;   // the newest record when this session first looked; -1 = not yet
        private double _waited;         // seconds of ticks spent behind history from before the session
        private DateTime _eraseAgainUtc = DateTime.MinValue;   // an erase that failed: not tried again before
        private int _makeFails;         // files that could not be made this session, and when to try again
        private DateTime _makeAgainUtc = DateTime.MinValue;
        private DateTime _failingSince = DateTime.MinValue;   // UTC of the first failed batch since the last good one
        private string _failure;
        // Quarter hours whose minutes went into the file in a batch that then failed: worked out again next time.
        private readonly List<long> _quarters = new List<long>();
        private uint _generation;

        public HistoryRecorder(string path)
        {
            _path = path;
            for (int c = 0; c < HistoryCh.Count; c++) _want[c] = true;
        }

        public string FilePath { get { return _path; } }
        public bool On { get { return _on; } }
        public int Days { get { return _days; } }
        // Goes up with every write and delete: whoever shows the history reads it again.
        public int Version { get; private set; }
        // Goes up when what was read before may be gone: deleted, or a new file (fewer days kept).
        public int Epoch { get; private set; }
        // Goes up when what is recorded or kept changes (on or off, the days, the readings): an open window
        // reads the history again for that, not for every other setting tried in the Settings dialog.
        public int ConfigVersion { get; private set; }
        // Nothing is recorded because the clock is too far before the newest record (see Status).
        public bool ClockBehind { get { return _on && _behind && _newest > 0; } }

        public bool Wants(string item)
        {
            if (!_on) return false;
            if (item == HistoryCh.ItemProcs) return _wantTops;
            for (int c = 0; c < HistoryCh.Count; c++) if (HistoryCh.Item(c) == item && _want[c]) return true;
            return false;
        }

        // From the settings, live: switched off, what has been gathered so far is written first.
        public void Configure(bool on, int days, IList<string> items, DateTime utc)
        {
            if (_on && !on) { Flush(utc, true); Close(); }
            if (!on) { _lastUtc = DateTime.MinValue; _settle = 0; }
            bool changed = on != _on || Settings.HistoryDaysFor(days) != _days;
            _on = on;
            _days = Settings.HistoryDaysFor(days);
            for (int c = 0; c < HistoryCh.Count; c++)
            {
                bool want = items == null || items.Contains(HistoryCh.Item(c));
                if (want != _want[c]) changed = true;
                _want[c] = want;
            }
            bool tops = items == null || items.Contains(HistoryCh.ItemProcs);
            if (tops != _wantTops) changed = true;
            _wantTops = tops;
            if (changed) ConfigVersion++;
        }

        // One tick. values: by HistoryCh, NaN for a reading there is none of; the lists: the sampler's
        // TOP CPU, TOP RAM and TOP DISK (or null); powerKind: what values[Power] is of (HistoryCh.Power...).
        public void Add(DateTime utc, double intervalSec, double[] values, ProcEntry[] cpu, ProcEntry[] ram, ProcEntry[] disk)
        {
            Add(utc, intervalSec, values, cpu, ram, disk, HistoryCh.PowerUnknown);
        }

        public void Add(DateTime utc, double intervalSec, double[] values, ProcEntry[] cpu, ProcEntry[] ram, ProcEntry[] disk,
            int powerKind)
        {
            if (!_on) return;
            long secs = HistoryCodec.Unix(utc);
            // Set back by more than a nudge since the last tick: what is after the clock is looked at again.
            if (_lastUtc != DateTime.MinValue && (utc - _lastUtc).TotalSeconds < -BehindTolerance) { _aheadFor = -1; _waited = 0; }
            if (_newest < 0)
            {
                _newest = NewestInFile();
                if (_newest < 0)
                {
                    // The file is there but cannot be read just now: whether the clock is behind it is not
                    // known, so nothing is recorded until it is - the next tick looks again.
                    Failed(utc, Lang.T("the file could not be opened or made (another program may have it open)"));
                    _lastUtc = utc;
                    return;
                }
                if (_newestBefore < 0) _newestBefore = _newest;
            }
            if (secs < _newest - BehindTolerance && !ClearAhead(secs, utc))
            {
                if (_lastUtc != DateTime.MinValue && utc > _lastUtc) _waited += Math.Min((utc - _lastUtc).TotalSeconds, 15.0);
                if (!_behind) { CloseOpen(); _behind = true; }
                _lastUtc = utc;
                return;
            }
            _behind = false;
            _waited = 0;
            if (_flushedUtc == DateTime.MinValue) _flushedUtc = utc;   // the first batch a minute from now
            double dt;
            if (_lastUtc == DateTime.MinValue) dt = intervalSec;      // the first tick stands for one interval
            else
            {
                dt = (utc - _lastUtc).TotalSeconds;
                double gap = Math.Max(15.0, intervalSec * 5.0);       // as MetricsSampler tells a sleep
                if (dt > gap || dt < -BackTolerance)
                {
                    CloseOpen();
                    if (dt > gap) _settle = SettleTicks;
                    else if (dt < -BehindTolerance) DropAfter(secs);
                    _lastUtc = utc;
                    return;
                }
                if (dt < 0) dt = 0;
            }
            _lastUtc = utc;
            if (_settle > 0) { _settle--; return; }

            for (int c = 0; c < HistoryCh.Count; c++) _values[c] = _want[c] ? values[c] : double.NaN;
            _tops[HistoryCh.TopCpu] = _wantTops ? cpu : null;
            _tops[HistoryCh.TopRam] = _wantTops ? ram : null;
            _tops[HistoryCh.TopDisk] = _wantTops ? disk : null;
            Feed(_t0, _pend0, MaxPending0, secs, dt, powerKind);
            Feed(_t1, _pend1, MaxPending1, secs, dt, powerKind);
        }

        private void Feed(HistoryAccumulator acc, List<HistoryRecord> pending, int max, long secs, double dt, int powerKind)
        {
            long stamp = HistoryCodec.Floor(secs, acc.Period);
            if (acc.Stamp != stamp)
            {
                Close(acc, pending, max);
                acc.Reset(stamp);
            }
            acc.Add(dt, _values, _tops, powerKind);
        }

        // The clock is behind the newest record by more than a nudge. What was recorded after it: an hour or
        // less came from a clock that was ahead and is set right now (booted hours or months ahead, a minute
        // of it recorded) - it is erased, from memory and from every ring of the file, and recording goes on.
        // More is history to keep (a date set back by hand, a dead clock battery): nothing is recorded (false)
        // - and nothing newer is ever added to or written over. Looked at once for each newest record while
        // the clock does not go back, and again whenever it does.
        private bool ClearAhead(long secs, DateTime utc)
        {
            if (_aheadFor == _newest) return false;
            if (utc < _eraseAgainUtc && _eraseAgainUtc - utc <= TimeSpan.FromSeconds(FlushEverySec)) return false;
            // Behind what was recorded before this session - the session started behind it, nobody may have
            // touched the clock: nothing is recorded for a while, in case the time service sets the clock
            // forward (then it simply goes on, nothing erased). What this session recorded itself after the
            // clock (it went back during the session: a clock that was ahead, set right) is looked at at once.
            if (secs < _newestBefore - BehindTolerance && _waited < StartWaitSec) return false;
            long newer = NewerSeconds(secs);
            if (newer < 0 || newer > FewAheadSec)
            {
                if (newer < 0) _eraseAgainUtc = utc.AddSeconds(FlushEverySec);   // not readable now: later
                else
                {
                    CloseOpen();   // what was under way before the clock went back is kept, as it was
                    _aheadFor = _newest;
                    Log.Write("history: the clock is " + (_newest - secs) / 60 + " min before the newest record, with "
                        + newer / 60 + " min recorded after it: nothing is recorded");
                }
                return false;
            }
            CloseOpen();
            DropAfter(secs);
            long fileNewest;
            int gone;
            if (!EraseAhead(secs, out gone, out fileNewest)) { _eraseAgainUtc = utc.AddSeconds(FlushEverySec); return false; }
            _eraseAgainUtc = DateTime.MinValue;
            _newest = fileNewest;
            foreach (HistoryRecord r in _pend0) _newest = Math.Max(_newest, r.Stamp + HistoryStore.Period[0]);
            foreach (HistoryRecord r in _pend1) _newest = Math.Max(_newest, r.Stamp + HistoryStore.Period[1]);
            _newestBefore = Math.Min(_newestBefore, _newest);   // what was before the session and after the clock is gone
            _aheadFor = -1;
            _waited = 0;
            _seen = null;
            Version++;
            Epoch++;   // what an open window read may be gone
            Log.Write("history: the clock was ahead; " + newer + " s recorded after it erased (" + gone + " records), recording goes on");
            return true;
        }

        // The seconds recorded in periods that start after secs: in the file (the minutes, or the quarter hours
        // where they say more) and in memory. -1 if the file is there but cannot be read just now.
        private long NewerSeconds(long secs)
        {
            long mem = 0;
            foreach (HistoryRecord r in _pend1) if (r.Stamp > secs) mem += r.Seconds;
            if (_t1.Stamp > secs)
            {
                HistoryRecord open = _t1.ToRecord();
                if (open != null) mem += open.Seconds;
            }
            try
            {
                bool unreadable;
                HistoryStore s = StoreToLook(out unreadable);
                if (s == null) return unreadable ? -1 : mem;
                long t1, t2;
                if (s.Survey(1, secs, out t1) < 0 || s.Survey(2, secs, out t2) < 0) return -1;
                return mem + Math.Max(t1, t2);
            }
            catch (Exception ex) { Log.Write("history: reading", ex); return -1; }
        }

        // The file's records after secs erased (see HistoryStore.EraseAfter). False if they could not be.
        private bool EraseAhead(long secs, out int gone, out long fileNewest)
        {
            gone = 0;
            fileNewest = 0;
            bool unreadable;
            HistoryStore s = null;
            try
            {
                s = StoreToLook(out unreadable);
                if (s == null) return !unreadable;   // no history there to erase
                gone = s.EraseAfter(secs, out fileNewest);
                return true;
            }
            catch (Exception ex) { Log.Write("history: erasing what a clock that was ahead recorded", ex); return false; }
            finally { if (s != null && s != _store) s.Close(); }
        }

        // The file to look at: the one open, else loaded as it is; null with none to look at - unreadable if
        // there may be one that cannot be read just now.
        private HistoryStore StoreToLook(out bool unreadable)
        {
            unreadable = false;
            if (_store != null && _store.Days == _days && HistoryDisk.Current.Exists(_path)) return _store;
            HistoryStore.LoadResult found;
            int version;
            HistoryStore s = HistoryStore.Load(_path, out found, out version);
            unreadable = found == HistoryStore.LoadResult.Unreadable;
            if (s != null) NoteGeneration(s.Generation);
            return s;
        }

        // The clock set back by more than a nudge: what was gathered of the time it left and is not written
        // yet is of a time that has not come - a clock that was ahead - and is dropped.
        private void DropAfter(long secs)
        {
            _pend0.RemoveAll(delegate(HistoryRecord r) { return r.Stamp > secs; });
            _pend1.RemoveAll(delegate(HistoryRecord r) { return r.Stamp > secs; });
        }

        // The newest moment the file has a record of, in any ring; looked up once a session (a look at every
        // ring, about a megabyte and a half, without building records), then kept up to date.
        // -1 if the file is there but could not be read just now: not known, not none.
        private long NewestInFile()
        {
            try
            {
                bool unreadable;
                HistoryStore s = StoreToLook(out unreadable);
                if (s == null) return unreadable ? -1 : 0;
                return s.Newest();
            }
            catch (Exception ex) { Log.Write("history: reading", ex); return -1; }
        }

        private void Close(HistoryAccumulator acc, List<HistoryRecord> pending, int max)
        {
            HistoryRecord r = acc.ToRecord();
            acc.Reset(-1);
            if (r == null) return;
            if (_seen != null) for (int c = 0; c < HistoryCh.Count; c++) if (r.Has(c)) _seen[c] = true;
            _newest = Math.Max(_newest, r.Stamp + acc.Period);
            for (int i = pending.Count - 1; i >= 0; i--)
                if (pending[i].Stamp == r.Stamp) { pending[i] = HistoryRecord.Merge(pending[i], r, acc.Period); return; }
            pending.Add(r);
            if (pending.Count > max) pending.RemoveAt(0);
        }

        private void CloseOpen()
        {
            Close(_t0, _pend0, MaxPending0);
            Close(_t1, _pend1, MaxPending1);
        }

        // Every tick; writes when the last batch is a minute old.
        public void FlushIfDue(DateTime utc)
        {
            if (!_on || _flushedUtc == DateTime.MinValue) return;
            double since = (utc - _flushedUtc).TotalSeconds;
            if (since >= FlushEverySec || since < -FlushEverySec) Flush(utc, false);
        }

        // Writes what is finished; with closeOpen (closing, going to sleep, switched off) the periods under
        // way as well, as they stand. False if the file could not be written: the records wait for the
        // next try, which is the next batch's time, not the next tick.
        public bool Flush(DateTime utc, bool closeOpen)
        {
            if (closeOpen) CloseOpen();
            _flushedUtc = utc;
            if (_pend0.Count == 0 && _pend1.Count == 0 && _quarters.Count == 0) return true;
            bool ok = false;
            try
            {
                HistoryStore s = StoreToWrite(utc);
                if (s == null) Failed(utc, Lang.T("the file could not be opened or made (another program may have it open)"));
                else
                {
                    s.Write(_pend0, _pend1, _quarters);
                    ok = true;
                }
            }
            catch (Exception ex)
            {
                Log.Write("history: writing", ex);
                Failed(utc, ex.Message);
                Close();   // opened again next time, in case it was replaced or deleted meanwhile
            }
            // What went in stays out of the next batch, whether this one got to the end or not; the quarter
            // hours of its minutes are worked out again next time if it did not.
            foreach (HistoryRecord r in _pend1)
                if (r.Written && !ok)
                {
                    long q = HistoryCodec.Floor(r.Stamp, HistoryStore.Period[2]);
                    if (!_quarters.Contains(q)) _quarters.Add(q);
                }
            _pend0.RemoveAll(delegate(HistoryRecord r) { return r.Written; });
            _pend1.RemoveAll(delegate(HistoryRecord r) { return r.Written; });
            Version++;
            if (!ok) return false;
            _quarters.Clear();
            _failingSince = DateTime.MinValue;
            _failure = null;
            return true;
        }

        // The file for a batch, unless making it failed a short while ago (see MakeAfterMin).
        private HistoryStore StoreToWrite(DateTime utc)
        {
            if (_makeFails >= MaxMakeTries) return null;
            // A clock gone back since does not stretch the wait.
            if (_makeFails > 0 && utc < _makeAgainUtc && _makeAgainUtc - utc <= TimeSpan.FromMinutes(MakeAfterMin[MakeAfterMin.Length - 1]))
                return null;
            HistoryStore s = Store(true);
            if (s != null) { _makeFails = 0; return s; }
            if (HistoryStore.LastMakeFailed)
            {
                _makeFails++;
                _makeAgainUtc = utc.AddMinutes(MakeAfterMin[Math.Min(_makeFails, MakeAfterMin.Length) - 1]);
                if (_makeFails == 1)
                    Log.Write("history: the file could not be made; tried again in 5, 15 and 60 minutes, " + MaxMakeTries
                        + " times at most until LoadView starts again");
            }
            return null;
        }

        private void Failed(DateTime utc, string why)
        {
            if (_failingSince == DateTime.MinValue) _failingSince = utc;
            _failure = why;
        }

        // Something to say under the file on the Settings page, or null: batches that keep failing, or a
        // clock earlier than the newest record.
        public string Status()
        {
            if (_on && _behind && _newest > 0)
                return Lang.F("Nothing is recorded at the moment: the clock is earlier than the newest record ({0}). "
                    + "Recording goes on once it has caught up; Delete history starts afresh.",
                    HistoryMath.Local(_newest, TimeZoneInfo.Local).ToString("d.M.yyyy HH:mm", CultureInfo.InvariantCulture));
            if (_failingSince != DateTime.MinValue)
                return Lang.F("Not written since {0}: {1}", _failingSince.ToLocalTime().ToString("d.M.yyyy HH:mm",
                    CultureInfo.InvariantCulture), _failure ?? "");
            return null;
        }

        // Lets go of the file (see HistoryStore.Close); the next batch opens it again.
        public void Close()
        {
            if (_store != null) _store.Close();
            _store = null;
        }

        // The file, opened (or made, with create) once and kept while its layout is the one wanted. For
        // reading, a file kept for a different number of days is read as it is.
        private HistoryStore Store(bool create)
        {
            if (_store != null && _store.Days == _days && HistoryDisk.Current.Exists(_path)) return _store;
            Close();   // a file that went, or is about to be made again for another number of days
            _seen = null;
            if (create)
            {
                _store = HistoryStore.Open(_path, _days);
                if (_store != null && HistoryStore.LastOpenNote != "opened") Log.Write("history: " + HistoryStore.LastOpenNote);
                if (_store != null) NoteGeneration(_store.Generation);
                return _store;
            }
            int version;
            HistoryStore s = HistoryStore.Load(_path, out version);
            if (s != null) NoteGeneration(s.Generation);
            if (s != null && s.Days == _days) _store = s;
            return s;
        }

        // A file of another generation than the one read before - made again for other days kept, or after
        // a delete: what was read from the one before may be gone, and whoever shows it reads it all again.
        private void NoteGeneration(uint generation)
        {
            if (generation == _generation) return;
            if (_generation != 0) Epoch++;
            _generation = generation;
        }

        // The records of one ring for from..to (Unix seconds), oldest first: the file's, with what is still
        // in memory added in - the batch not written yet and the period under way. The quarter hours of
        // the last minutes, which the file only gets at the next batch, are worked out from those minutes.
        public List<HistoryRecord> Read(int tier, long from, long to)
        {
            Dictionary<long, HistoryRecord> at = new Dictionary<long, HistoryRecord>();
            List<HistoryRecord> list = new List<HistoryRecord>();
            try
            {
                HistoryStore s = Store(false);
                if (s != null) list = s.Read(tier, from, to);
            }
            catch (Exception ex) { Log.Write("history: reading", ex); }
            foreach (HistoryRecord r in list) at[r.Stamp] = r;

            int period = HistoryStore.Period[tier];
            if (tier < 2)
            {
                foreach (HistoryRecord r in Memory(tier))
                {
                    if (r.Stamp < HistoryCodec.Floor(from, period) || r.Stamp > to) continue;
                    HistoryRecord had;
                    at[r.Stamp] = at.TryGetValue(r.Stamp, out had) ? HistoryRecord.Merge(had, r, period) : r;
                }
            }
            else
            {
                List<long> quarters = new List<long>();
                foreach (HistoryRecord r in Memory(1))
                {
                    long q = HistoryCodec.Floor(r.Stamp, period);
                    if (q >= HistoryCodec.Floor(from, period) && q <= to && !quarters.Contains(q)) quarters.Add(q);
                }
                foreach (long q in quarters)
                {
                    List<HistoryRecord> minutes = Read(1, q, q + period - 1);
                    if (minutes.Count > 0) at[q] = HistoryRecord.Aggregate(minutes, 0, minutes.Count, q, period);
                }
            }
            List<HistoryRecord> all = new List<HistoryRecord>(at.Values);
            all.Sort(delegate(HistoryRecord a, HistoryRecord b) { return a.Stamp.CompareTo(b.Stamp); });
            return all;
        }

        private List<HistoryRecord> Memory(int tier)
        {
            List<HistoryRecord> m = new List<HistoryRecord>(tier == 0 ? _pend0 : _pend1);
            HistoryRecord open = (tier == 0 ? _t0 : _t1).ToRecord();
            if (open != null)
            {
                int i = m.FindIndex(delegate(HistoryRecord r) { return r.Stamp == open.Stamp; });
                if (i >= 0) m[i] = HistoryRecord.Merge(m[i], open, HistoryStore.Period[tier]);
                else m.Add(open);
            }
            return m;
        }

        // The ring to draw from..to from: the finest that still reaches back to its start.
        public int TierFor(long from, long now)
        {
            for (int t = 0; t < 2; t++)
                if (from >= now - HistoryStore.Retention(t, _days)) return t;
            return 2;
        }

        // Which readings have anything recorded within the days kept: what the history window offers.
        // Looked up in the file once a session (a few thousand quarter hours), then kept up to date as
        // periods end.
        private bool[] _seen;

        public bool[] Recorded(long now)
        {
            if (_seen == null)
            {
                bool[] has = new bool[HistoryCh.Count];
                foreach (HistoryRecord r in Read(2, now - HistoryStore.Retention(2, _days), now))
                    for (int c = 0; c < HistoryCh.Count; c++) if (r.Has(c)) has[c] = true;
                _seen = has;
            }
            bool[] seen = (bool[])_seen.Clone();
            foreach (HistoryAccumulator a in new HistoryAccumulator[] { _t0, _t1 })
            {
                HistoryRecord open = a.ToRecord();
                if (open != null) for (int c = 0; c < HistoryCh.Count; c++) if (open.Has(c)) seen[c] = true;
            }
            return seen;
        }

        // Settings > History > Delete history: the file goes, and so does everything not written yet. If
        // something else has the file open, an empty history takes its place instead. False if neither.
        public bool Delete()
        {
            _pend0.Clear();
            _pend1.Clear();
            _quarters.Clear();
            _t0.Reset(-1);
            _t1.Reset(-1);
            _lastUtc = DateTime.MinValue;
            _newest = 0;
            _behind = false;
            _aheadFor = -1;
            _eraseAgainUtc = DateTime.MinValue;
            _newestBefore = 0;   // all that follows is this session's
            _waited = 0;
            _makeFails = 0;
            _makeAgainUtc = DateTime.MinValue;
            _generation = 0;   // what follows is a new history; Epoch below already says so
            _failingSince = DateTime.MinValue;
            Close();
            _seen = new bool[HistoryCh.Count];
            Version++;
            Epoch++;
            bool ok = true;
            try
            {
                // The history and its own leftovers - an unfinished new file, a newer version's set aside -
                // and nothing else that happens to share the name.
                HistoryDisk.Current.Delete(_path);
                HistoryDisk.Current.Delete(_path + ".new");
                foreach (string aside in HistoryDisk.Current.Starting(Path.GetDirectoryName(_path), Path.GetFileName(_path) + ".v"))
                {
                    string tail = Path.GetFileName(aside).Substring(Path.GetFileName(_path).Length + 2);
                    bool digits = tail.Length > 0;
                    foreach (char ch in tail) if (ch < '0' || ch > '9') digits = false;
                    if (digits) HistoryDisk.Current.Delete(aside);
                }
            }
            catch (Exception ex)
            {
                Log.Write("history: deleting", ex);
                ok = false;
            }
            if (!ok && HistoryDisk.Current.Exists(_path))
            {
                _store = HistoryStore.Fresh(_path, _days);
                ok = _store != null;
                if (ok) _generation = _store.Generation;
            }
            return ok;
        }

        // What the file takes on disk now; 0 with none.
        public long FileSize()
        {
            try { return HistoryDisk.Current.Length(_path); }
            catch { return 0; }
        }

        internal int Pending { get { return _pend0.Count + _pend1.Count; } }
    }
}
