using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LoadView
{
    // The CPU's real clock speed.
    //
    // Windows has no counter that is simply "the clock". \Processor Information\% Processor Performance
    // is the processor's average performance while it executes instructions, as a percentage of its
    // nominal performance - in hardware terms APERF/MPERF, where MPERF ticks at the nominal ("base")
    // clock and APERF at the actual one, and both only while the core is awake. Over 100 % means turbo.
    // So the real clock is the nominal clock times that percentage, and this is how Windows works out
    // its own "Actual Frequency" counter: on the i7-1265U it was written on, Actual Frequency equalled
    // 1800 MHz x % Processor Performance / 100 to the megahertz in every sample (1983 at 110.2 %, 1184 at
    // 65.8 %). The same holds on AMD, whose MPERF counts at the P0 (base) clock. Where Windows has the
    // Actual Frequency counter (Windows 11) it is read directly; elsewhere the product is worked out here.
    //
    // The _Total instance is the sum over every core of their actual cycles against their nominal ones,
    // so it is weighted by how busy each core was: the speed the work actually ran at. That is the
    // figure Task Manager's Speed showed until update KB5132057 pinned it to the base clock. Other tools
    // measure differently: HWiNFO's per-core clocks are each core's multiplier at that instant and its
    // "Average Effective Clock" also counts the time the cores sleep (so it is lower on a quiet
    // machine); CPU-Z shows one core's multiplier. None of them is wrong; they answer other questions.
    //
    // What does NOT work, and why the nominal clock is not read from the obvious places:
    //   * \Processor Information\Processor Frequency is the frequency Windows *requested*. On the
    //     hybrid i7-1265U it jumped between 1523 and 1800 per core from one second to the next, and its
    //     own description says to use % Processor Performance or Actual Frequency instead.
    //   * PROCESSOR_POWER_INFORMATION.CurrentMhz is the same requested figure (Task Manager's bug).
    // The nominal clock is PROCESSOR_POWER_INFORMATION.MaxMhz: 1800 on every core of the i7-1265U, E-
    // cores included (their MPERF ticks at the same rate), equal to WMI's Win32_Processor.MaxClockSpeed
    // but without a WMI query. On a CPU where the cores report different values the largest is the
    // package's nominal clock, which is what MPERF counts against.
    internal static class CpuClock
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESSOR_POWER_INFORMATION
        {
            public uint Number, MaxMhz, CurrentMhz, MhzLimit, MaxIdleState, CurrentIdleState;
        }

        private const int ProcessorInformation = 11;
        private const uint STATUS_SUCCESS = 0, STATUS_BUFFER_TOO_SMALL = 0xC0000023;

        [DllImport("powrprof.dll")]
        private static extern uint CallNtPowerInformation(int level, IntPtr inBuf, uint inLen, IntPtr outBuf, uint outLen);

        [DllImport("kernel32.dll")]
        private static extern uint GetActiveProcessorCount(ushort group);
        private const ushort ALL_PROCESSOR_GROUPS = 0xFFFF;

        // The nominal clock in MHz, 0 if it cannot be found. Looked up once, when the clock is first wanted.
        public static double NominalMhz()
        {
            double mhz = FromPowerInformation();
            if (mhz <= 0) mhz = FromRegistry();
            return mhz;
        }

        private static double FromPowerInformation()
        {
            if (NativeGuard.Blocked("powrprof.dll")) return 0;
            try
            {
                int count = (int)GetActiveProcessorCount(ALL_PROCESSOR_GROUPS);
                if (count <= 0) count = Environment.ProcessorCount;
                int size = Marshal.SizeOf(typeof(PROCESSOR_POWER_INFORMATION));
                for (int attempt = 0; attempt < 3; attempt++, count *= 2)
                {
                    int bytes = size * count;
                    IntPtr buf = Marshal.AllocHGlobal(bytes);
                    try
                    {
                        // Zeroed, so an entry the call leaves unwritten reads as 0 MHz, not as leftovers.
                        Marshal.Copy(new byte[bytes], 0, buf, bytes);
                        uint st = CallNtPowerInformation(ProcessorInformation, IntPtr.Zero, 0, buf, (uint)bytes);
                        if (st == STATUS_BUFFER_TOO_SMALL) continue;
                        if (st != STATUS_SUCCESS) return 0;
                        uint max = 0;
                        for (int i = 0; i < count; i++)
                        {
                            PROCESSOR_POWER_INFORMATION p = (PROCESSOR_POWER_INFORMATION)Marshal.PtrToStructure(
                                new IntPtr(buf.ToInt64() + (long)i * size), typeof(PROCESSOR_POWER_INFORMATION));
                            if (p.MaxMhz > max && p.MaxMhz < 20000) max = p.MaxMhz;
                        }
                        return max;
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            catch (Exception ex) { Log.Write("CPU nominal clock", ex); }
            return 0;
        }

        // What the firmware told Windows at boot, for the first processor: close to the nominal clock.
        private static double FromRegistry()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    object v = k == null ? null : k.GetValue("~MHz");
                    if (v is int && (int)v > 0 && (int)v < 20000) return (int)v;
                }
            }
            catch { }
            return 0;
        }

        // "2.47 GHz", invariant like the rest of the graph headers.
        public static string Text(double mhz)
        {
            return (mhz / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " GHz";
        }
    }

    // Which logical processors belong to the fastest kind of core on a hybrid processor (Intel's P-
    // cores), as the "group,number" instance names of \Processor Information.
    //
    // Their % Processor Performance is what "running under base clock" is judged on. The _Total mixes
    // in the efficient cores, which top out far lower against the same nominal clock: on the i7-1265U at
    // half load the P-cores ran at 107-154 % of nominal while the E-cores sat at 55-65 % and pulled the
    // _Total down to 67 %. Judged on that, a busy hybrid chip would look throttled when it is not.
    internal static class CpuTopology
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref uint length);
        private const int RelationProcessorCore = 0;

        // Null when every core is of one kind (or Windows does not say): then the _Total is the figure.
        public static List<string> FastestCores()
        {
            try
            {
                uint len = 0;
                GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref len);
                if (len == 0 || len > 4 * 1024 * 1024) return null;
                IntPtr buf = Marshal.AllocHGlobal((int)len);
                try
                {
                    Marshal.Copy(new byte[len], 0, buf, (int)len);
                    if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buf, ref len)) return null;
                    return Parse(buf, (int)len);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch (Exception ex) { Log.Write("CPU topology", ex); }
            return null;
        }

        // SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX entries, each Size bytes long: Relationship and Size,
        // then PROCESSOR_RELATIONSHIP - Flags, EfficiencyClass (offset 9), 20 reserved bytes, GroupCount
        // (offset 30) and GROUP_AFFINITY records from offset 32, 16 bytes each: an 8-byte mask, the group.
        internal static List<string> Parse(IntPtr buf, int len)
        {
            List<KeyValuePair<int, string>> lps = new List<KeyValuePair<int, string>>();
            int off = 0, top = -1, bottom = int.MaxValue;
            while (off + 32 <= len)
            {
                int rel = Marshal.ReadInt32(buf, off);
                int size = Marshal.ReadInt32(buf, off + 4);
                if (size < 32 || off + size > len) break;
                if (rel == RelationProcessorCore)
                {
                    int cls = Marshal.ReadByte(buf, off + 9);
                    int groups = Marshal.ReadInt16(buf, off + 30);
                    for (int g = 0; g < groups && off + 32 + g * 16 + 16 <= off + size; g++)
                    {
                        long mask = Marshal.ReadInt64(buf, off + 32 + g * 16);
                        int group = Marshal.ReadInt16(buf, off + 32 + g * 16 + 8);
                        for (int bit = 0; bit < 64; bit++)
                            if ((mask & (1L << bit)) != 0)
                                lps.Add(new KeyValuePair<int, string>(cls,
                                    group.ToString(CultureInfo.InvariantCulture) + "," + bit.ToString(CultureInfo.InvariantCulture)));
                    }
                    if (cls > top) top = cls;
                    if (cls < bottom) bottom = cls;
                }
                off += size;
            }
            if (lps.Count == 0 || top == bottom) return null;
            List<string> fastest = new List<string>();
            foreach (KeyValuePair<int, string> lp in lps) if (lp.Key == top) fastest.Add(lp.Value);
            return fastest;
        }
    }

    // Why the processor is held back. The low three bits are \Processor Information\Performance Limit
    // Flags, which Windows documents only as "reasons why the processor performance was limited"; the
    // values are those of the platform's own report of its limits to Windows, LimitReasons in
    // PEP_PPM_PERF_CONSTRAINTS (WDK, pep_x.h): 1 an out-of-band thermal condition, 2 the processor's
    // power limits, 4 a voltage or frequency dependency on another device. Heat is also set when an ACPI
    // thermal zone applies passive cooling. The higher bits are LoadView's own.
    [Flags]
    internal enum CpuLimitReason
    {
        None = 0,
        Heat = 0x1,
        Power = 0x2,
        OtherDevice = 0x4,
        OnBattery = 0x100,
        Saver = 0x200,
        BelowBase = 0x400     // the fastest cores under their base clock at full load, on mains
    }

    // The CPU's throttling state, for the badge in the CPU graph's header and for whatever else wants to
    // know (the "CPU throttled" notification). Limited is the one to act on: it has the badge's patience
    // built in; a notification should also leave Expected ones alone.
    internal struct CpuThrottle
    {
        public bool Limited;            // held back, while busy, for long enough to matter
        // How far: the % Performance Limit (or a thermal zone's passive limit, if lower) - or, when only
        // the fastest cores running under base clock is the trouble, their speed against nominal.
        public double LimitPct;
        public CpuLimitReason Reason;   // what Windows, the platform and LoadView say about why (may be None)
        public DateTime SinceUtc;       // when this spell began; MinValue while not limited
        // Probably the user's own doing rather than a problem: energy saver is on, or the laptop runs on
        // battery, and neither heat nor the clock is to blame. Still shown - it is still true - but in grey,
        // and a notification should keep quiet about it.
        public bool Expected
        {
            get
            {
                return (Reason & (CpuLimitReason.Heat | CpuLimitReason.BelowBase)) == 0
                    && (Reason & (CpuLimitReason.Saver | CpuLimitReason.OnBattery)) != 0;
            }
        }
    }

    // One tick's readings for CpuThrottleTracker.
    internal struct CpuLimitInput
    {
        public bool Enabled;                       // false: nothing is read, and there is no state
        public bool LimitValid; public double LimitPct; public int LimitFlags;
        public double PassivePct;                  // the lowest thermal zone's % Passive Limit; 100 = none
        public bool CpuValid; public double CpuPct;
        public bool PerfValid; public double PerfPct;   // the fastest cores' % Processor Performance
        public bool OnBattery, Saver, BestEfficiency;
    }

    // Turns the raw counters into CpuThrottle, with hysteresis so the badge neither flickers nor shouts
    // about every momentary cap. Two things count as limited:
    //
    // A cap. \Processor Information(_Total)\% Performance Limit is "the performance the processor
    // guarantees it can provide, as a percentage of the nominal performance ... limited by Windows power
    // policy, or by the platform as a result of a power budget, overheating, or other hardware issues"
    // (the counter's own description); an ACPI thermal zone's % Passive Limit is the same kind of cap,
    // for heat. A cap only matters while the processor has work to do, and only when it is real:
    //   on  - below 90 % for 5 s in a row while the CPU is at least 20 % busy;
    //   off - back at 95 % or more for 3 s, or the CPU idle for 10 s (nothing is being held back then).
    //
    // Running under base clock. A processor that slows itself down at its own power or current limit
    // (Intel's PL1 and PL2 under HWP) does not show in that counter: on the i7-1265U at 98 % load the
    // package sat at its 12 W limit and the clock under base while % Performance Limit said 100. So a
    // second, stricter rule, with everything that could explain it ruled out:
    //   on  - the CPU at least 90 % busy for 30 s, its fastest cores (see CpuTopology) under 90 % of
    //         nominal for the last 15 s of that, on mains, energy saver off, power mode not "best power
    //         efficiency";
    //   off - the CPU under 60 % busy, or those cores back at 95 % of nominal, or any of the rest no
    //         longer true, for 3 s.
    // A chip merely sitting at its power limit above base clock - most laptops under sustained load -
    // is working as designed and shows nothing here; the POWER graph lying flat at its limit says that.
    //
    // A gap of more than 15 s between readings (sleep) starts every spell over.
    //
    // Energy saver (battery saver on Windows 10) and the power-saving plans lower % Performance Limit
    // too, being "Windows power policy". The badge still shows then, because the processor really is
    // held back and that explains a slow machine, but grey, saying "energy saver" or "on battery" when
    // nothing else is named, and CpuThrottle.Expected is set.
    internal sealed class CpuThrottleTracker
    {
        public const double EnterBelowPct = 90, LeaveAtPct = 95, BusyPct = 20;
        public const double EnterAfterSec = 5, LeaveAfterSec = 3, IdleAfterSec = 10, GapSec = 15;
        public const double FullBusyPct = 90, FullBusySec = 30, SlowPct = 90, SlowSec = 15;
        public const double StayBusyPct = 60, StaySlowPct = 95;

        private CpuThrottle _state;
        private DateTime _lastUtc = DateTime.MinValue;

        // The cap.
        private bool _cap;
        private DateTime _capSince = DateTime.MinValue;   // capped and busy, not yet long enough
        private DateTime _liftedSince = DateTime.MinValue;
        private DateTime _idleSince = DateTime.MinValue;

        // Under base clock.
        private bool _below;
        private DateTime _fullSince = DateTime.MinValue;
        private DateTime _slowSince = DateTime.MinValue;
        private DateTime _belowOffSince = DateTime.MinValue;

        public CpuThrottle State { get { return _state; } }

        // The cap rule alone, as the counters give it: for callers (and checks) without the rest.
        public CpuThrottle Update(DateTime utc, bool valid, double limitPct, int flags, double cpuPct,
            bool onBattery, bool saver)
        {
            CpuLimitInput x = new CpuLimitInput();
            x.Enabled = valid;
            x.LimitValid = valid; x.LimitPct = limitPct; x.LimitFlags = flags; x.PassivePct = 100;
            x.CpuValid = valid; x.CpuPct = cpuPct;
            x.OnBattery = onBattery; x.Saver = saver;
            return Update(utc, x);
        }

        public CpuThrottle Update(DateTime utc, CpuLimitInput x)
        {
            if (!x.Enabled || (_lastUtc != DateTime.MinValue
                               && ((utc - _lastUtc).TotalSeconds > GapSec || utc < _lastUtc)))
                ResetAll();
            if (!x.Enabled)
            {
                _lastUtc = DateTime.MinValue;
                _state = new CpuThrottle();
                return _state;
            }
            _lastUtc = utc;

            double passive = x.PassivePct > 0 && x.PassivePct < 100 ? x.PassivePct : 100;
            double cap = x.LimitValid ? Math.Min(x.LimitPct, passive) : passive;
            bool capKnown = x.LimitValid || passive < 100;
            UpdateCap(utc, capKnown, cap, x.CpuValid && x.CpuPct >= BusyPct);
            UpdateBelow(utc, x);

            bool limited = _cap || _below;
            if (limited && !_state.Limited)
                _state.SinceUtc = Earliest(_cap ? _capSince : DateTime.MinValue, _below ? _belowStart : DateTime.MinValue);
            else if (!limited) _state.SinceUtc = DateTime.MinValue;
            _state.Limited = limited;
            _state.LimitPct = _cap || !_below ? (capKnown ? cap : 100) : x.PerfPct;

            CpuLimitReason r = (CpuLimitReason)(x.LimitFlags & 0x7);
            if (passive < 100) r |= CpuLimitReason.Heat;
            if (_below) r |= CpuLimitReason.BelowBase;
            if (x.OnBattery) r |= CpuLimitReason.OnBattery;
            if (x.Saver) r |= CpuLimitReason.Saver;
            _state.Reason = r;
            return _state;
        }

        private DateTime _belowStart = DateTime.MinValue;

        private void UpdateCap(DateTime utc, bool known, double cap, bool busy)
        {
            if (!_cap)
            {
                if (known && cap < EnterBelowPct && busy)
                {
                    if (_capSince == DateTime.MinValue) _capSince = utc;
                    if ((utc - _capSince).TotalSeconds >= EnterAfterSec)
                    {
                        _cap = true;
                        _liftedSince = _idleSince = DateTime.MinValue;
                    }
                }
                else _capSince = DateTime.MinValue;
                return;
            }
            if (!known || cap >= LeaveAtPct) { if (_liftedSince == DateTime.MinValue) _liftedSince = utc; }
            else _liftedSince = DateTime.MinValue;
            if (!busy) { if (_idleSince == DateTime.MinValue) _idleSince = utc; }
            else _idleSince = DateTime.MinValue;
            if ((_liftedSince != DateTime.MinValue && (utc - _liftedSince).TotalSeconds >= LeaveAfterSec)
                || (_idleSince != DateTime.MinValue && (utc - _idleSince).TotalSeconds >= IdleAfterSec))
            {
                _cap = false;
                _capSince = _liftedSince = _idleSince = DateTime.MinValue;
            }
        }

        private void UpdateBelow(DateTime utc, CpuLimitInput x)
        {
            bool ruledOut = x.OnBattery || x.Saver || x.BestEfficiency;
            if (!_below)
            {
                bool full = x.CpuValid && x.CpuPct >= FullBusyPct;
                bool slow = x.PerfValid && x.PerfPct > 0 && x.PerfPct < SlowPct;
                _fullSince = full ? (_fullSince == DateTime.MinValue ? utc : _fullSince) : DateTime.MinValue;
                _slowSince = slow ? (_slowSince == DateTime.MinValue ? utc : _slowSince) : DateTime.MinValue;
                if (!ruledOut && full && slow
                    && (utc - _fullSince).TotalSeconds >= FullBusySec && (utc - _slowSince).TotalSeconds >= SlowSec)
                {
                    _below = true;
                    _belowStart = _fullSince > _slowSince ? _fullSince : _slowSince;
                    _belowOffSince = DateTime.MinValue;
                }
                return;
            }
            bool stay = !ruledOut && x.CpuValid && x.CpuPct >= StayBusyPct
                        && x.PerfValid && x.PerfPct > 0 && x.PerfPct < StaySlowPct;
            if (stay) _belowOffSince = DateTime.MinValue;
            else if (_belowOffSince == DateTime.MinValue) _belowOffSince = utc;
            if (_belowOffSince != DateTime.MinValue && (utc - _belowOffSince).TotalSeconds >= LeaveAfterSec)
            {
                _below = false;
                _fullSince = _slowSince = _belowOffSince = _belowStart = DateTime.MinValue;
            }
        }

        private static DateTime Earliest(DateTime a, DateTime b)
        {
            if (a == DateTime.MinValue) return b;
            if (b == DateTime.MinValue) return a;
            return a < b ? a : b;
        }

        private void ResetAll()
        {
            _state.Limited = false;
            _state.SinceUtc = DateTime.MinValue;
            _cap = _below = false;
            _capSince = _liftedSince = _idleSince = DateTime.MinValue;
            _fullSince = _slowSince = _belowOffSince = _belowStart = DateTime.MinValue;
        }

        // The badge, longest form first: "limited 62% · heat", "limited 62%", "limited". The graph
        // draws the longest that fits beside the title and the value. The reason named is the most telling
        // one there is: heat, then the power limit, then running under base clock, then energy saver or
        // the battery.
        public static string[] Badge(CpuThrottle t)
        {
            if (!t.Limited) return null;
            string pct = t.LimitPct.ToString("0", CultureInfo.InvariantCulture) + "%";
            string full = Lang.F("limited {0}", pct);
            string why = ReasonText(t.Reason);
            if (why == null) return new string[] { full, Lang.T("limited") };
            return new string[] { full + " · " + why, full, Lang.T("limited") };
        }

        // What the CPU throttled notification says after "CPU throttled for 60 s:", in the badge's words:
        // "at 62% of its full performance (heat)". Null while not limited.
        public static string NoticeDetail(CpuThrottle t)
        {
            if (!t.Limited) return null;
            string pct = t.LimitPct.ToString("0", CultureInfo.InvariantCulture) + "%";
            string why = ReasonText(t.Reason);
            return why == null ? Lang.F("at {0} of its full performance", pct)
                               : Lang.F("at {0} of its full performance ({1})", pct, why);
        }

        internal static string ReasonText(CpuLimitReason r)
        {
            if ((r & CpuLimitReason.Heat) != 0) return Lang.T("heat");
            if ((r & CpuLimitReason.Power) != 0) return Lang.T("power limit");
            if ((r & CpuLimitReason.BelowBase) != 0) return Lang.T("below base clock");
            if ((r & CpuLimitReason.Saver) != 0) return Lang.T("energy saver");
            if ((r & CpuLimitReason.OnBattery) != 0) return Lang.T("on battery");
            return null;
        }
    }

    // What Windows says about the power source and the power mode, for the badge's rules.
    internal static class PowerSource
    {
        // Mains or battery, and energy saver; see SystemBattery.PowerStatus.
        public static void Read(out bool onBattery, out bool saver)
        {
            SystemBattery.PowerStatus(out onBattery, out saver);
        }

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetUserConfiguredACPowerMode(out Guid mode);
        private static readonly Guid BestEfficiencyMode = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");

        // UI thread only; asked at most every 5 s.
        private static DateTime _modeUtc = DateTime.MinValue;
        private static bool _modeBest, _modeMissing;

        // The power mode chosen for mains is "best power efficiency" (Settings -> System -> Power).
        // PowerGetUserConfiguredACPowerMode is documented from Windows 11; on Windows 10 the mode cannot be
        // asked this way, and it is taken as not chosen.
        public static bool BestEfficiencyOnMains()
        {
            if (_modeMissing || NativeGuard.Blocked("powrprof.dll")) return false;
            DateTime now = DateTime.UtcNow;
            double age = (now - _modeUtc).TotalSeconds;
            if (age >= 0 && age < 5) return _modeBest;
            _modeUtc = now;
            try
            {
                Guid g;
                _modeBest = PowerGetUserConfiguredACPowerMode(out g) == 0 && g == BestEfficiencyMode;
            }
            catch (EntryPointNotFoundException) { _modeMissing = true; _modeBest = false; }
            catch (Exception ex) { _modeMissing = true; _modeBest = false; Log.Write("power mode", ex); }
            return _modeBest;
        }
    }
}
