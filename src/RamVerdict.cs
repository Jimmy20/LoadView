using System;

namespace LoadView
{
    internal enum RamLevel { Unknown, Enough, Tight }

    // Why the verdict is what it is, for the sentence that explains it.
    internal enum RamReason { None, Commit, Paging, LowFree }

    internal struct RamState
    {
        public RamLevel Level;
        public RamReason Reason;
        public double Seconds;       // how much of the last hour there are readings for
        public int Minutes;          // the same, in whole minutes, for the sentence
        public int PagingMinutes;    // minutes in which Windows read memory back from disk under pressure
        public int LowFreeMinutes;   // minutes with almost nothing free
        public int CommitPct;        // how much of the commit limit programs have claimed, smoothed
    }

    // "Is my RAM enough?" A deliberately calm verdict over the last hour: Enough, or Tight with the
    // reason. Full memory on its own is not a problem - Windows fills spare memory with cache on
    // purpose - so the question is whether it had to take memory away from programs and then read
    // it back from disk when they needed it again, which is what makes a computer with too little
    // RAM slow.
    //
    // The thresholds, and why:
    //  - A "paging minute" is a minute in which Windows read at least 6000 pages (about 23 MB, on
    //    average 100 pages a second) back from disk to resolve hard faults while memory was low:
    //    under 10 % of it available, and under 2 GB. Hard faults alone say little - starting a
    //    program or opening a file reads pages from disk too - so they count only while memory is
    //    low; 10 % is the level Microsoft's performance analysis tool (PAL) warns at, the 2 GB keeps
    //    a big machine with gigabytes still free out of it, and 100 pages a second sits within the
    //    40 to 300 a second that Microsoft's guidance gives as worth investigating.
    //  - Tight takes three such minutes in the hour: one alone can be a single app coming back after
    //    a long while in the background; three mean it keeps happening.
    //  - Or: less than 5 % available, and under 1 GB, for at least ten minutes of the hour (PAL's
    //    critical level, with the same kind of cap). Windows is coping, but there is no room left.
    //  - Or: programs have claimed 90 % of the commit limit (the memory plus the page file), averaged
    //    over about a minute. Near 100 % Windows warns that it is out of memory and programs fail.
    //  - No verdict before two minutes of readings: the first ones would be a guess.
    // Time without readings (asleep, LoadView not running) simply does not count.
    internal sealed class RamVerdict
    {
        public const int WindowMinutes = 60;
        public const double MinSeconds = 120;
        public const double LowShare = 0.10;
        public const double LowCapBytes = 2.0 * 1024 * 1024 * 1024;
        public const double VeryLowShare = 0.05;
        public const double VeryLowCapBytes = 1.0 * 1024 * 1024 * 1024;
        public const double PagingMinutePages = 6000;
        public const int PagingMinutesTight = 3;
        public const int LowFreeMinutesTight = 10;
        public const double CommitTight = 0.90;

        private struct Minute
        {
            public long Index;        // minutes since 0001-01-01 UTC; 0 = unused
            public double Seconds;    // covered by readings
            public double PagesLow;   // pages read back from disk while memory was low
            public double VeryLowSeconds;
        }

        private readonly Minute[] _m = new Minute[WindowMinutes];
        private double _commit = -1;   // smoothed share of the commit limit; -1 until the first reading

        // One reading. seconds is the time it stands for (the refresh interval, capped by the caller
        // after a sleep); pagesInPerSec from \Memory\Pages Input/sec; availBytes and totalBytes the
        // available and installed memory; commitShare the commit charge as a share of the limit, or
        // below 0 when not known.
        public void Add(DateTime utc, double seconds, double pagesInPerSec, double availBytes, double totalBytes,
            double commitShare)
        {
            if (seconds <= 0 || double.IsNaN(seconds) || totalBytes <= 0) return;
            long idx = utc.Ticks / TimeSpan.TicksPerMinute;
            int slot = (int)(idx % WindowMinutes);
            if (_m[slot].Index != idx) { _m[slot] = new Minute(); _m[slot].Index = idx; }
            _m[slot].Seconds += seconds;
            bool low = availBytes < Math.Min(totalBytes * LowShare, LowCapBytes);
            bool veryLow = availBytes < Math.Min(totalBytes * VeryLowShare, VeryLowCapBytes);
            if (low && pagesInPerSec > 0) _m[slot].PagesLow += pagesInPerSec * seconds;
            if (veryLow) _m[slot].VeryLowSeconds += seconds;

            if (commitShare >= 0 && commitShare <= 2)
            {
                // About a minute's average without keeping the readings: each one moves the value by
                // its share of a minute.
                if (_commit < 0) _commit = commitShare;
                else _commit += (commitShare - _commit) * Math.Min(1.0, seconds / 60.0);
            }
        }

        public void Clear()
        {
            for (int i = 0; i < _m.Length; i++) _m[i] = new Minute();
            _commit = -1;
        }

        public RamState State(DateTime utc)
        {
            RamState s = new RamState();
            long now = utc.Ticks / TimeSpan.TicksPerMinute;
            for (int i = 0; i < _m.Length; i++)
            {
                Minute m = _m[i];
                if (m.Index == 0 || m.Index > now || m.Index <= now - WindowMinutes || m.Seconds <= 0) continue;
                s.Seconds += m.Seconds;
                if (m.PagesLow >= PagingMinutePages) s.PagingMinutes++;
                // Most of a minute that had readings for at least half of it.
                if (m.Seconds >= 30 && m.VeryLowSeconds * 2 >= m.Seconds) s.LowFreeMinutes++;
            }
            // The time the sentence speaks of: what the readings cover, never fewer minutes than it
            // counts in them.
            s.Minutes = Math.Max((int)Math.Round(s.Seconds / 60.0, MidpointRounding.AwayFromZero),
                Math.Max(s.PagingMinutes, s.LowFreeMinutes));
            s.CommitPct = _commit < 0 ? 0 : (int)Math.Round(_commit * 100);
            if (s.Seconds < MinSeconds) { s.Level = RamLevel.Unknown; return s; }

            s.Level = RamLevel.Tight;
            if (_commit >= CommitTight) s.Reason = RamReason.Commit;
            else if (s.PagingMinutes >= PagingMinutesTight) s.Reason = RamReason.Paging;
            else if (s.LowFreeMinutes >= LowFreeMinutesTight) s.Reason = RamReason.LowFree;
            else { s.Level = RamLevel.Enough; s.Reason = RamReason.None; }
            return s;
        }

        // The word beside TOP RAM's heading; null while there is no verdict.
        public static string Word(RamState s)
        {
            if (s.Level == RamLevel.Enough) return Lang.T("enough");
            if (s.Level == RamLevel.Tight) return Lang.T("tight");
            return null;
        }

        // The sentence behind it, for the tooltip.
        public static string Sentence(RamState s)
        {
            switch (s.Level)
            {
                case RamLevel.Unknown:
                    return Lang.T("Is the RAM enough? LoadView needs a couple of minutes of readings to say.");
                case RamLevel.Enough:
                    return s.PagingMinutes == 0
                        ? Lang.F("RAM is enough: in the last {0} minutes Windows did not have to read memory back from disk.", s.Minutes)
                        : Lang.F("RAM is enough: Windows had to read memory back from disk in only {0} of the last {1} minutes.",
                            s.PagingMinutes, s.Minutes);
            }
            switch (s.Reason)
            {
                case RamReason.Commit:
                    return Lang.F("RAM is tight: programs have claimed {0}% of what the RAM and the page file can hold.", s.CommitPct);
                case RamReason.Paging:
                    return Lang.F("RAM is tight: Windows had to read memory back from disk in {0} of the last {1} minutes, which slows programs down.",
                        s.PagingMinutes, s.Minutes);
            }
            return Lang.F("RAM is tight: less than 5% of it was free in {0} of the last {1} minutes.", s.LowFreeMinutes, s.Minutes);
        }
    }
}
