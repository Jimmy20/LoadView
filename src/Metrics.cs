using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace LoadView
{
    internal struct MetricsSnapshot
    {
        public bool CpuValid;  public double CpuPercent;
        public bool GpuValid;  public double GpuPercent;
        public bool RamValid;  public double RamPercent; public double RamUsedBytes; public double RamTotalBytes;
        public bool DiskValid; public double DiskPercent; public double DiskReadBps; public double DiskWriteBps;
        public bool NetValid;  public double NetDownBps;  public double NetUpBps;
        // For "is the RAM enough?" (see RamVerdict): pages read back from disk to resolve hard faults,
        // and the commit charge against its limit (the memory plus the page file).
        public bool PagesInValid; public double PagesInPerSec;
        public double CommitUsedBytes; public double CommitLimitBytes;
        // Temperatures deliberately absent: they are sensors, not metrics, and they reach the overlay
        // through TempProvider.Sensors() for the tile section.

        // Read only while something shows them (see MetricsSampler.Want):
        //   the CPU's real clock, in MHz;
        //   the share of its nominal performance Windows guarantees it right now (100 = no cap), and the
        //   Performance Limit Flags that say why not all of it; the lowest ACPI thermal zone's passive
        //   cooling limit (100 = none, or no zone); and how fast the fastest cores run against nominal
        //   (see CpuThrottleTracker);
        //   the processor package's draw from its energy meter, and the integrated graphics' share of it;
        //   the graphics cards' own figure from their driver (NVIDIA, AMD), which the package does not include.
        public bool ClockValid;   public double ClockMhz;
        public bool LimitValid;   public double LimitPct; public int LimitFlags;
        public double PassivePct;
        public bool PerfValid;    public double PerfPct;
        public bool PackageValid; public double PackageWatts;
        public bool IgpuValid;    public double IgpuWatts;
        public bool CardValid;    public double CardWatts;
    }

    // Samples system utilization once per call. Everything is read through PDH
    // (locale-independent) except physical memory, which uses GlobalMemoryStatusEx.
    internal sealed class MetricsSampler : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        private readonly PdhQuery _q;
        private readonly IntPtr _cpu;
        private readonly IntPtr _diskTime;
        private readonly IntPtr _diskRead;
        private readonly IntPtr _diskWrite;
        private readonly IntPtr _netRecv;
        private readonly IntPtr _netSent;
        private readonly IntPtr _thermal;
        private readonly IntPtr _pagesIn;
        private int _pdhTempTick;
        private readonly TempProvider _temps;

        // Optional counters: in the query only while something shows what they give (see Want).
        private readonly OptionalCounter _actual =
            new OptionalCounter(@"\Processor Information(_Total)\Actual Frequency");
        private readonly OptionalCounter _perf =
            new OptionalCounter(@"\Processor Information(_Total)\% Processor Performance");
        private readonly OptionalCounter _limit =
            new OptionalCounter(@"\Processor Information(_Total)\% Performance Limit");
        private readonly OptionalCounter _limitFlags =
            new OptionalCounter(@"\Processor Information(_Total)\Performance Limit Flags");
        private readonly OptionalCounter _energy = new OptionalCounter(@"\Energy Meter(*)\Power");
        private readonly OptionalCounter _passive =
            new OptionalCounter(@"\Thermal Zone Information(*)\% Passive Limit");
        // Vendor-neutral GPU utilization (NVIDIA / AMD / Intel) — the same counter Task Manager uses. In
        // the query from the start, and out of it only while nothing uses it (see WantGpuUse).
        private readonly OptionalCounter _gpu =
            new OptionalCounter(@"\GPU Engine(*)\Utilization Percentage");
        // Something shows the GPU's use (the graph, TOP GPU, the meter, the history); see WantGpuUse.
        private bool _gpuShown = true;
        // TempProvider.SeveralGpus as the counter was last decided by; and a want changed that it has not
        // been decided by yet (see WantGpuEngines).
        private bool _severalSeen = true;
        private bool _gpuUndecided;
        // Samples to leave out after the counter has joined the query again: a rate needs two.
        private int _gpuSkip;
        // The GPU engine instances as PDH gave them, read in place (see ComputeGpuInPlace).
        private readonly PdhRaw _gpuRaw = new PdhRaw();
        private double _nominalMhz = -1;   // looked up when it is first needed; 0 = not known
        // The fastest cores' own % Processor Performance on a hybrid processor (see CpuTopology), looked
        // up when the limit is first wanted; empty on a processor whose cores are all alike.
        private List<OptionalCounter> _fast;

        // Refresh interval (set by the form) — used to size the sleep/resume gap threshold.
        public int IntervalMs = 1000;
        private DateTime _lastSampleUtc = DateTime.MinValue;
        private int _settleTicks;
        private MetricsSnapshot _last;

        public MetricsSampler() : this(null) { }

        // Tests hand in a TempProvider of their own (one without its thread, say); null makes the real one.
        internal MetricsSampler(TempProvider temps)
        {
            _q = new PdhQuery();

            // "% Processor Time" is the actual busy-time utilization Task Manager's graph shows.
            // (Avoid "% Processor Utility": it scales by clock speed, so on turbo-capable CPUs it
            // reads far higher than Task Manager.) Fall back to the plain Processor category.
            _cpu = _q.AddCounter(@"\Processor Information(_Total)\% Processor Time");
            if (_cpu == IntPtr.Zero)
                _cpu = _q.AddCounter(@"\Processor(_Total)\% Processor Time");

            _diskTime  = _q.AddCounter(@"\PhysicalDisk(_Total)\% Disk Time");
            _diskRead  = _q.AddCounter(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
            _diskWrite = _q.AddCounter(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");

            _netRecv = _q.AddCounter(@"\Network Interface(*)\Bytes Received/sec");
            _netSent = _q.AddCounter(@"\Network Interface(*)\Bytes Sent/sec");

            // Vendor-neutral GPU utilization (NVIDIA / AMD / Intel) — the same counter
            // Task Manager uses.
            _gpu.Want(_q, true);

            // Hard faults resolved from disk, for the RAM verdict. One more counter on the same query,
            // so it costs next to nothing to read every tick.
            _pagesIn = _q.AddCounter(@"\Memory\Pages Input/sec");

            // ACPI thermal zone (Kelvin); absent on many machines -> handled by TempProvider.
            _thermal = _q.AddCounter(@"\Thermal Zone Information(*)\Temperature");
            _temps = temps ?? new TempProvider();

            _q.Collect();
        }

        // Two collects with a short gap so the first displayed values are real
        // (rate counters need two samples to compute a delta).
        public void Warmup()
        {
            _q.Collect();
            System.Threading.Thread.Sleep(250);
            _q.Collect();
        }

        // Push an accurate CPU temperature from the elevated driver helper (Phase 2).
        public void SetCpuTempOverride(double celsius) { if (_temps != null) _temps.SetExternalCpu(celsius); }

        // Everything the temperature tiles can show right now.
        public SensorReading[] Sensors()
        {
            return _temps != null ? _temps.Sensors() : new SensorReading[0];
        }

        // The same, plus a place-holder for a GPU that is asleep: for the tiles and their list only.
        public SensorReading[] TileSensors()
        {
            return _temps != null ? _temps.Sensors(true) : new SensorReading[0];
        }

        // Settings -> Temperatures -> Sleeping graphics card -> "Wake it to read it".
        public bool ReadSleepingGpu
        {
            get { return _temps != null && _temps.ReadSleepingGpu; }
            set { if (_temps != null) _temps.ReadSleepingGpu = value; }
        }

        // What the overlay shows decides what is read: the clock for the CPU graph's header and the meter,
        // the performance limit for the "limited" badge, the energy meter and the graphics cards' figure
        // for the POWER section. A counter joins the query when it is first wanted and leaves it when
        // nothing wants it any more, so a reading that is switched off costs nothing per tick.
        //
        // Called when the settings change, not every tick. A counter this machine does not have is asked
        // for once and then left alone (see OptionalCounter).
        public void Want(bool clock, bool limit, bool energy, bool cards)
        {
            // The clock from Windows' own Actual Frequency where there is one (Windows 11), else worked
            // out from % Processor Performance (see CpuClock). That counter is also what the badge judges
            // "under base clock" on, for a processor whose cores are all alike.
            _actual.Want(_q, clock);
            if (limit && _fast == null)
            {
                _fast = new List<OptionalCounter>();
                List<string> lps = CpuTopology.FastestCores();
                if (lps != null)
                    foreach (string lp in lps)
                        _fast.Add(new OptionalCounter(@"\Processor Information(" + lp + @")\% Processor Performance"));
            }
            bool hybrid = _fast != null && _fast.Count > 0;
            bool perf = (clock && _actual.Handle == IntPtr.Zero) || (limit && !hybrid);
            if (perf && _nominalMhz < 0) _nominalMhz = CpuClock.NominalMhz();
            _perf.Want(_q, perf);
            if (_fast != null) foreach (OptionalCounter c in _fast) c.Want(_q, limit);
            _limit.Want(_q, limit);
            _limitFlags.Want(_q, limit);
            _passive.Want(_q, limit);
            _energy.Want(_q, energy);
            if (_temps != null) _temps.WantCardPower = cards;
            // The cards' power is read in the GPU pass, which the engine counter guides: decided with the
            // rest of what is wanted (WantSampling, called right after this by the overlay), or at the next
            // sample - not now, with the other wants not yet set, which could take it out and put it back.
            _gpuUndecided = true;
        }

        // What the overlay uses (see OverlayForm.SamplingFor), all at once: the temperatures (see
        // TempProvider.Want) and whether anything shows the GPU's use. The engine counter is decided once,
        // with all of it set.
        public void WantSampling(bool cpu, bool gpu, bool disks, bool gpuUse)
        {
            if (_temps != null) _temps.Want(cpu, gpu, disks);
            _gpuShown = gpuUse;
            WantGpuEngines();
        }

        // The same, one part at a time (for the checks).
        public void WantSensors(bool cpu, bool gpu, bool disks)
        {
            if (_temps == null) return;
            _temps.Want(cpu, gpu, disks);
            WantGpuEngines();
        }

        public void WantGpuUse(bool shown)
        {
            _gpuShown = shown;
            WantGpuEngines();
        }

        // Raised on the temperature thread when the temperatures just switched on have been read (see
        // TempProvider.Fresh).
        public event EventHandler SensorsFresh
        {
            add { if (_temps != null) _temps.Fresh += value; }
            remove { if (_temps != null) _temps.Fresh -= value; }
        }

        // ... and until then, the temperatures are not all read (see TempProvider.FreshPending).
        public bool SensorsPending { get { return _temps != null && _temps.FreshPending; } }

        // How many times the GPU engine counter has joined the query again after it was out of it. The GPU
        // graph had no readings meanwhile, so the overlay starts it afresh rather than draw on from where
        // it stopped.
        public int GpuRejoins { get; private set; }

        // The GPU engine counter is the most costly part of the query - hundreds of instances, each a name
        // to read every tick - so it leaves the query while nothing shows the GPU's use and the temperature
        // thread does not read the GPUs. It must stay for that: it is what tells the GPU pass which GPU has
        // nothing to do and may be left asleep (see GpuDevices), and without it an idle laptop GPU would be
        // read, and kept awake, as if it were busy.
        //
        // And on a PC with more than one graphics device (or one whose devices are not known yet) it stays
        // whatever is wanted: a counter that joins again has nothing to say for a tick or two (a rate needs
        // two samples), and a GPU pass in that gap would read an idle laptop GPU as if it were busy - which
        // the GPU pass, with the counter always there, never had to do. With a single GPU the pass reads it
        // whatever the counter says, so there it can go.
        private void WantGpuEngines()
        {
            bool several = _temps == null || _temps.SeveralGpus;
            _severalSeen = several;
            _gpuUndecided = false;
            bool want = _gpuShown || several || (_temps != null && _temps.GpuPassWanted);
            bool had = _gpu.Handle != IntPtr.Zero;
            _gpu.Want(_q, want);
            bool has = _gpu.Handle != IntPtr.Zero;
            if (has && !had)
            {
                _gpuSkip = 1;   // its first sample has nothing to make a rate of
                GpuRejoins++;
            }
            else if (had && !has)
            {
                _gpuPid.Clear();
                _busyLuids.Clear();
            }
        }

        // Drive health (see DiskHealth), read by the temperature thread while this is on.
        public bool DiskHealthWanted
        {
            get { return _temps != null && _temps.DiskHealthWanted; }
            set { if (_temps != null) _temps.DiskHealthWanted = value; }
        }

        public DiskHealthReading[] DiskHealth()
        {
            return _temps != null ? _temps.DiskHealth() : new DiskHealthReading[0];
        }

        // Moves on with every new health reading.
        public int DiskHealthGeneration { get { return _temps != null ? _temps.DiskHealthGeneration : 0; } }

        // Chipset / fan readings handed over by the elevated helper.
        public void ClearExtraSensors()
        {
            if (_temps != null) _temps.ClearExtraSensors();
        }

        public void SetExtraSensors(SensorReading[] readings)
        {
            if (_temps != null) _temps.SetExtraSensors(readings);
        }

        public MetricsSnapshot Sample()
        {
            DateTime now = DateTime.UtcNow;
            double gap = (_lastSampleUtc == DateTime.MinValue) ? 0 : (now - _lastSampleUtc).TotalSeconds;
            _lastSampleUtc = now;
            // A gap this large only happens on sleep/hibernation/long suspension (never at the
            // <=10 s refresh) — the first post-resume rate samples are bogus, so settle a few ticks.
            if (gap > Math.Max(15.0, IntervalMs / 1000.0 * 5.0)) _settleTicks = 3;

            // A want not decided by yet, or the temperature thread has found out how many graphics devices
            // there are (see WantGpuEngines).
            if (_gpuUndecided || (_temps != null && _temps.SeveralGpus != _severalSeen)) WantGpuEngines();

            bool collected = _q.Collect();
            MetricsSnapshot s = new MetricsSnapshot();

            if (_cpu != IntPtr.Zero) { s.CpuValid = true; s.CpuPercent = Clamp(_q.ReadDouble(_cpu), 0, 100); }

            if (_diskTime != IntPtr.Zero) { s.DiskValid = true; s.DiskPercent = Clamp(_q.ReadDouble(_diskTime), 0, 100); }
            if (_diskRead != IntPtr.Zero) s.DiskReadBps = _q.ReadDouble(_diskRead);
            if (_diskWrite != IntPtr.Zero) s.DiskWriteBps = _q.ReadDouble(_diskWrite);

            if (_netRecv != IntPtr.Zero) { s.NetValid = true; s.NetDownBps = SumNet(_q.ReadArray(_netRecv)); }
            if (_netSent != IntPtr.Zero) s.NetUpBps = SumNet(_q.ReadArray(_netSent));

            if (_gpu.Handle != IntPtr.Zero && _gpuSkip > 0)
            {
                // Just joined the query again: this collect is its first, and a rate needs two. No figure
                // this once, rather than a 0 % that is not one.
                _gpuSkip--;
                _gpuPid.Clear();
            }
            else if (_gpu.Handle != IntPtr.Zero)
            {
                s.GpuValid = true;
                s.GpuPercent = Clamp(ReadGpu(), 0, 100);
                // Which adapters had work on them: a laptop's discrete GPU that has none is left to
                // fall asleep (see GpuDevices). These counters are the scheduler's own bookkeeping,
                // reported not to wake a sleeping GPU. A sample PDH could not deliver says nothing - it
                // must not pass for "idle".
                if (collected && _q.LastArrayOk) _temps.NoteGpuBusy(_busyLuids, IntervalMs / 1000.0);
            }
            if (_pagesIn != IntPtr.Zero) { s.PagesInValid = true; s.PagesInPerSec = Math.Max(0, _q.ReadDouble(_pagesIn)); }

            ReadExtras(ref s);

            MEMORYSTATUSEX m = new MEMORYSTATUSEX();
            m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            if (GlobalMemoryStatusEx(ref m) && m.ullTotalPhys > 0)
            {
                s.RamValid = true;
                s.RamTotalBytes = m.ullTotalPhys;
                s.RamUsedBytes = m.ullTotalPhys - m.ullAvailPhys;
                s.RamPercent = 100.0 * s.RamUsedBytes / m.ullTotalPhys;
                if (m.ullTotalPageFile > 0 && m.ullAvailPageFile <= m.ullTotalPageFile)
                {
                    s.CommitLimitBytes = m.ullTotalPageFile;
                    s.CommitUsedBytes = m.ullTotalPageFile - m.ullAvailPageFile;
                }
            }

            // The ACPI thermal-zone perf counter is a CPU-temperature source that only exists here,
            // because the PDH query lives in this class — hand it to TempProvider, which decides
            // between it, the WMI thermal zone and the driver helper's reading. Every 5th sample is
            // plenty for a fallback that many machines do not even expose.
            if (_thermal != IntPtr.Zero && (_pdhTempTick++ % 5) == 0)
            {
                double zone;
                if (TryMaxKelvinToC(_q.ReadArray(_thermal), out zone)) _temps.SetPdhCpu(zone);
            }

            // Post-resume settle: the rate counters (esp. CPU % Processor Time) read a false
            // ~100% on the first samples after a long gap. Hold the last good rate values for a
            // few ticks while the PDH baseline re-establishes; RAM + temperatures stay live.
            if (_settleTicks > 0)
            {
                _settleTicks--;
                s.CpuValid = _last.CpuValid; s.CpuPercent = _last.CpuPercent;
                s.GpuValid = _last.GpuValid; s.GpuPercent = _last.GpuPercent;
                s.DiskValid = _last.DiskValid; s.DiskPercent = _last.DiskPercent;
                s.DiskReadBps = _last.DiskReadBps; s.DiskWriteBps = _last.DiskWriteBps;
                s.NetValid = _last.NetValid; s.NetDownBps = _last.NetDownBps; s.NetUpBps = _last.NetUpBps;
                // The paging that follows a resume is the resume itself, not a shortage: not counted.
                s.PagesInValid = false; s.PagesInPerSec = 0;
                // The clock is a rate counter like the rest; the energy meter averages over its own
                // interval, which has just swallowed the sleep. The graphics card's figure comes from the
                // driver at the time and stays live.
                s.ClockValid = _last.ClockValid; s.ClockMhz = _last.ClockMhz;
                s.LimitValid = _last.LimitValid; s.LimitPct = _last.LimitPct; s.LimitFlags = _last.LimitFlags;
                s.PassivePct = _last.PassivePct; s.PerfValid = _last.PerfValid; s.PerfPct = _last.PerfPct;
                s.PackageValid = _last.PackageValid; s.PackageWatts = _last.PackageWatts;
                s.IgpuValid = _last.IgpuValid; s.IgpuWatts = _last.IgpuWatts;
            }
            else
            {
                _last = s;
            }

            return s;
        }

        private void ReadExtras(ref MetricsSnapshot s)
        {
            double v;
            // % Processor Performance is the CPU's average speed while it ran, against nominal; see
            // CpuClock for why nominal times this is the real clock. Over 1000 % is not a reading.
            bool perfOk = _q.TryReadDouble(_perf.Handle, out v) && v > 0 && v < 1000;
            double perf = v;
            if (_q.TryReadDouble(_actual.Handle, out v) && v > 0 && v < 20000)
            {
                s.ClockValid = true;
                s.ClockMhz = v;
            }
            else if (perfOk && _nominalMhz > 0 && _actual.Handle == IntPtr.Zero)
            {
                s.ClockValid = true;
                s.ClockMhz = _nominalMhz * perf / 100.0;
            }
            // How fast the fastest cores run: their own average on a hybrid chip, else the _Total.
            if (_fast != null && _fast.Count > 0)
            {
                double sum = 0; int n = 0;
                foreach (OptionalCounter c in _fast)
                    if (_q.TryReadDouble(c.Handle, out v) && v > 0 && v < 1000) { sum += v; n++; }
                if (n > 0) { s.PerfValid = true; s.PerfPct = sum / n; }
            }
            else if (perfOk && _limit.Handle != IntPtr.Zero) { s.PerfValid = true; s.PerfPct = perf; }

            s.PassivePct = 100;
            if (_passive.Handle != IntPtr.Zero)
            {
                List<NamedValue> zones = _q.ReadArray(_passive.Handle);
                for (int i = 0; i < zones.Count; i++)
                    if (zones[i].Value > 0 && zones[i].Value < s.PassivePct) s.PassivePct = zones[i].Value;
            }
            if (_q.TryReadDouble(_limit.Handle, out v) && v > 0 && v <= 1000)
            {
                s.LimitValid = true;
                s.LimitPct = Math.Min(v, 100);
                double f;
                if (_q.TryReadDouble(_limitFlags.Handle, out f) && f >= 0 && f < int.MaxValue) s.LimitFlags = (int)f;
            }
            if (_energy.Handle != IntPtr.Zero)
            {
                double package, igpu;
                bool havePackage, haveIgpu;
                EnergyMeter.Sum(_q.ReadArray(_energy.Handle), out package, out havePackage, out igpu, out haveIgpu);
                if (havePackage) { s.PackageValid = true; s.PackageWatts = package; }
                if (haveIgpu) { s.IgpuValid = true; s.IgpuWatts = igpu; }
            }
            if (_temps != null && _temps.TryGetCardPower(out v)) { s.CardValid = true; s.CardWatts = v; }
        }

        private static bool TryMaxKelvinToC(List<NamedValue> items, out double celsius)
        {
            celsius = 0;
            double maxK = double.MinValue;
            foreach (NamedValue nv in items) if (nv.Value > maxK) maxK = nv.Value;
            if (maxK <= 0) return false;
            double c = maxK - 273.15;
            if (c < -50 || c > 150) return false;
            celsius = c;
            return true;
        }

        private static readonly string[] VirtualNic = { "loopback", "isatap", "teredo", "pseudo" };

        // Sum real network adapters, skipping loopback / tunnel pseudo-interfaces.
        //
        // The lowercased copy looks like waste, and replacing it with
        // IndexOf(..., OrdinalIgnoreCase) was tried — then measured, and it came out about twice as
        // slow (.NET Framework routes ignore-case IndexOf through globalization code, while
        // ToLowerInvariant plus an ordinal search stays on the fast path). Both are far below a
        // millisecond per tick, so the faster one wins and the allocation stays.
        private static double SumNet(List<NamedValue> items)
        {
            double sum = 0;
            foreach (NamedValue nv in items)
            {
                string lower = (nv.Name == null ? "" : nv.Name).ToLowerInvariant();
                bool skip = false;
                for (int i = 0; i < VirtualNic.Length; i++)
                    if (lower.IndexOf(VirtualNic[i], StringComparison.Ordinal) >= 0) { skip = true; break; }
                if (!skip) sum += nv.Value;
            }
            return sum;
        }

        // Task-Manager-style overall GPU %: instance names look like
        // "pid_1348_luid_0x00000000_0x0000D1F2_phys_0_eng_0_engtype_3D": one process's share of one
        // engine of one GPU. Each engine's processes are added up - that is how busy the engine is -
        // and the headline figure is the busiest engine of any GPU, which is how Task Manager gives a
        // GPU's figure and keeps this in line with the TOP GPU list's "busiest engine" per process.
        //
        // An engine is everything in the name from "luid_" on: the adapter, its physical index, the
        // engine and its type. It used to be the physical index and the engine type only, and both
        // were wrong in their own way: on a laptop with two GPUs (each "phys_0") the integrated GPU's
        // 3D engine was added to the discrete one's, so 30 % and 80 % showed as 100 %; and two
        // engines of one type on one GPU (two Copy engines, two video decoders) were added together
        // although each is busy on its own.
        //
        // Runs every tick over every GPU-engine instance - ~600 on a busy machine - so it makes no
        // garbage: the names are read where PDH left them (see PdhQuery.ReadRaw) rather than as a string
        // each, which alone was ~120 KB a tick and the overlay's largest source of garbage, and an engine
        // is kept by its numbers (see EngKey) rather than by its text.
        private readonly Dictionary<EngKey, double> _engSums =
            new Dictionary<EngKey, double>(EngKeyComparer.Instance);

        // Per process: its busiest engine, the way Task Manager's GPU column counts it. Filled from the
        // same instances as the headline figure, so the TOP GPU list costs no extra counter query.
        private readonly Dictionary<int, double> _gpuPid = new Dictionary<int, double>();

        public Dictionary<int, double> GpuByProcess() { return new Dictionary<int, double>(_gpuPid); }

        // The adapters (by LUID) any engine of which did some work in this sample; reused.
        private readonly List<long> _busyLuids = new List<long>();

        // The engine types seen ("3D", "Copy", "VideoDecode" ...), each once: an engine's key holds its
        // type's place in here. Made when first needed.
        private List<string> _engTypes;
        private const int MaxEngineTypes = 64;
        // A name that came as a string, copied for the reader below; grown as needed.
        private char[] _nameBuf;

        // The GPU figure from this tick's engine instances: read in place where the layout allows (x64,
        // which LoadView always is), else through ReadArray's strings.
        private double ReadGpu()
        {
            if (!_q.RawSupported) return ComputeGpu(_q.ReadArray(_gpu.Handle));
            _q.ReadRaw(_gpu.Handle, _gpuRaw);
            return ComputeGpuInPlace(_gpuRaw);
        }

        private double ComputeGpuInPlace(PdhRaw raw)
        {
            BeginGpu();
            for (int i = 0; i < raw.Count; i++)
            {
                double v = raw.Value(i);
                int len;
                int at = raw.NameStart(i, out len);
                if (at >= 0) AddEngine(raw.Chars, at, len, v);
                else if (at == -1) AddEngine("", v);   // no name, as ReadArray has it
                // Not in the copy, which PDH does not do: read the way ReadArray reads it.
                else AddEngine(Marshal.PtrToStringUni(new IntPtr(raw.NamePointer(i))) ?? "", v);
            }
            return BusiestEngine();
        }

        // The same from names that are strings already (and for the checks).
        private double ComputeGpu(List<NamedValue> items)
        {
            BeginGpu();
            foreach (NamedValue nv in items) AddEngine(nv.Name == null ? "" : nv.Name, nv.Value);
            return BusiestEngine();
        }

        private void BeginGpu()
        {
            _engSums.Clear();
            _gpuPid.Clear();
            _busyLuids.Clear();
        }

        private double BusiestEngine()
        {
            double best = 0;
            foreach (double v in _engSums.Values) if (v > best) best = v;
            return best;
        }

        private void AddEngine(string name, double v)
        {
            if (_nameBuf == null || _nameBuf.Length < name.Length) _nameBuf = new char[Math.Max(256, name.Length * 2)];
            name.CopyTo(0, _nameBuf, 0, name.Length);
            AddEngine(_nameBuf, 0, name.Length, v);
        }

        // One instance: the name is b[s .. s+n).
        private void AddEngine(char[] b, int s, int n, double v)
        {
            int pid = ParseIndex(b, s, n, "pid_");
            if (pid > 0 && v > 0)
            {
                double top;
                if (!_gpuPid.TryGetValue(pid, out top) || v > top) _gpuPid[pid] = v;
            }
            if (v > 0)
            {
                long luid = ParseLuid(b, s, n);
                if (luid != 0 && !_busyLuids.Contains(luid)) _busyLuids.Add(luid);
            }
            EngKey k = Engine(b, s, n);
            double cur;
            if (_engSums.TryGetValue(k, out cur)) _engSums[k] = cur + v;
            else _engSums[k] = v;
        }

        // Where marker first is in b[s .. s+n), from s; -1 when it is not.
        private static int IndexOf(char[] b, int s, int n, string marker)
        {
            int m = marker.Length;
            for (int i = 0; i + m <= n; i++)
            {
                int j = 0;
                while (j < m && b[s + i + j] == marker[j]) j++;
                if (j == m) return i;
            }
            return -1;
        }

        // "pid_1348_luid_..." with "pid_" -> 1348; -1 when the marker or the digits are missing.
        private static int ParseIndex(char[] b, int s, int n, string marker)
        {
            int i = IndexOf(b, s, n, marker);
            if (i < 0) return -1;
            int p = s + i + marker.Length, end = s + n, v = 0, digits = 0;
            while (p < end && b[p] >= '0' && b[p] <= '9')
            { v = v * 10 + (b[p] - '0'); p++; digits++; if (digits > 9) break; }
            return digits == 0 ? -1 : v;
        }

        // "..._luid_0x00000000_0x00013CF8_phys_..." -> 0x13CF8, the LUID as Windows stores it (high
        // part in the top 32 bits), parsed in place; 0 when it is not there.
        internal static long ParseLuid(string s)
        {
            int i = s.IndexOf("luid_0x", StringComparison.Ordinal);
            if (i < 0) return 0;
            int p = i + 7;
            long high;
            if (!Hex32(s, ref p, out high) || p + 3 > s.Length || s[p] != '_' || s[p + 1] != '0' || s[p + 2] != 'x') return 0;
            p += 3;
            long low;
            if (!Hex32(s, ref p, out low)) return 0;
            return (high << 32) | low;
        }

        private static bool Hex32(string s, ref int p, out long v)
        {
            v = 0;
            int digits = 0;
            while (p < s.Length && digits < 8)
            {
                int d = HexDigit(s[p]);
                if (d < 0) break;
                v = v * 16 + d;
                p++; digits++;
            }
            return digits > 0;
        }

        // The same, on b[s .. s+n).
        private static long ParseLuid(char[] b, int s, int n)
        {
            int i = IndexOf(b, s, n, "luid_0x");
            if (i < 0) return 0;
            int p = s + i + 7, end = s + n;
            long high;
            if (!Hex32(b, ref p, end, out high) || p + 3 > end || b[p] != '_' || b[p + 1] != '0' || b[p + 2] != 'x') return 0;
            p += 3;
            long low;
            if (!Hex32(b, ref p, end, out low)) return 0;
            return (high << 32) | low;
        }

        private static bool Hex32(char[] b, ref int p, int end, out long v)
        {
            v = 0;
            int digits = 0;
            while (p < end && digits < 8)
            {
                int d = HexDigit(b[p]);
                if (d < 0) break;
                v = v * 16 + d;
                p++; digits++;
            }
            return digits > 0;
        }

        private static int HexDigit(char c)
        {
            return c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
        }

        // The engine of an instance named b[s .. s+n): its name from the first "luid_" on (all of it when
        // there is none). In the form Windows gives it - "luid_0x%08X_0x%08X_phys_%u_eng_%u_engtype_%s" -
        // it is kept as its numbers and its type's place in _engTypes, which makes no string; anything else
        // is kept as that text, as every engine used to be. The form is exact (eight capital hex digits,
        // no leading zeros), so the text and the numbers say the same: two names have the same engine
        // exactly when they did when it was the text.
        private EngKey Engine(char[] b, int s, int n)
        {
            int l = IndexOf(b, s, n, "luid_");
            EngKey k;
            if (l < 0) { k = default(EngKey); k.Text = new string(b, s, n); return k; }
            if (Numbered(b, s + l, s + n, out k)) return k;
            k = default(EngKey);
            k.Text = new string(b, s + l, n - l);
            return k;
        }

        private bool Numbered(char[] b, int p, int end, out EngKey k)
        {
            k = default(EngKey);
            long high, low;
            int phys, eng;
            if (!Literal(b, ref p, end, "luid_0x") || !Hex8(b, ref p, end, out high)
                || !Literal(b, ref p, end, "_0x") || !Hex8(b, ref p, end, out low)
                || !Literal(b, ref p, end, "_phys_") || !Decimal(b, ref p, end, out phys)
                || !Literal(b, ref p, end, "_eng_") || !Decimal(b, ref p, end, out eng)
                || !Literal(b, ref p, end, "_engtype_"))
                return false;
            int type = EngineType(b, p, end - p);
            if (type < 0) return false;
            k.Luid = (high << 32) | low;
            k.Phys = phys;
            k.Eng = eng;
            k.Type = type;
            return true;
        }

        private static bool Literal(char[] b, ref int p, int end, string text)
        {
            if (end - p < text.Length) return false;
            for (int i = 0; i < text.Length; i++) if (b[p + i] != text[i]) return false;
            p += text.Length;
            return true;
        }

        // Exactly eight hex digits, capitals only.
        private static bool Hex8(char[] b, ref int p, int end, out long v)
        {
            v = 0;
            if (end - p < 8) return false;
            for (int i = 0; i < 8; i++)
            {
                char c = b[p + i];
                int d = c >= '0' && c <= '9' ? c - '0' : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
                if (d < 0) return false;
                v = v * 16 + d;
            }
            p += 8;
            return true;
        }

        // One to nine digits, without leading zeros ("0" itself is one digit).
        private static bool Decimal(char[] b, ref int p, int end, out int v)
        {
            v = 0;
            int digits = 0;
            while (p + digits < end && b[p + digits] >= '0' && b[p + digits] <= '9')
            {
                if (digits == 9) return false;
                v = v * 10 + (b[p + digits] - '0');
                digits++;
            }
            if (digits == 0 || (digits > 1 && b[p] == '0')) return false;
            p += digits;
            return true;
        }

        // The type's place in _engTypes, added the first time it is seen; -1 once there are too many
        // (the engine is then kept by its text).
        private int EngineType(char[] b, int s, int n)
        {
            if (_engTypes == null) _engTypes = new List<string>();
            for (int i = 0; i < _engTypes.Count; i++)
            {
                string t = _engTypes[i];
                if (t.Length != n) continue;
                int j = 0;
                while (j < n && t[j] == b[s + j]) j++;
                if (j == n) return i;
            }
            if (_engTypes.Count >= MaxEngineTypes) return -1;
            _engTypes.Add(new string(b, s, n));
            return _engTypes.Count - 1;
        }

        // One engine: by its numbers, or - a name not in Windows' usual form - by its text from "luid_" on.
        private struct EngKey
        {
            public long Luid;
            public int Phys, Eng, Type;
            public string Text;
        }

        private sealed class EngKeyComparer : IEqualityComparer<EngKey>
        {
            public static readonly EngKeyComparer Instance = new EngKeyComparer();

            public bool Equals(EngKey a, EngKey b)
            {
                if (a.Text != null || b.Text != null) return a.Text != null && b.Text != null && string.Equals(a.Text, b.Text);
                return a.Luid == b.Luid && a.Phys == b.Phys && a.Eng == b.Eng && a.Type == b.Type;
            }

            public int GetHashCode(EngKey k)
            {
                if (k.Text != null) return k.Text.GetHashCode();
                int h = (int)k.Luid ^ (int)(k.Luid >> 32);
                h = h * 31 + k.Phys;
                h = h * 31 + k.Eng;
                return h * 31 + k.Type;
            }
        }

        // A counter that joins the query only while it is wanted. One the machine does not have is
        // asked for once and then not again: PdhAddEnglishCounter has to look the name up each time, and
        // Want is called on every change in the Settings dialog.
        private sealed class OptionalCounter
        {
            private readonly string _path;
            private bool _missing;
            public IntPtr Handle;

            public OptionalCounter(string path) { _path = path; }

            public void Want(PdhQuery q, bool want)
            {
                if (want && Handle == IntPtr.Zero && !_missing)
                {
                    Handle = q.AddCounter(_path);
                    if (Handle == IntPtr.Zero) _missing = true;
                }
                else if (!want && Handle != IntPtr.Zero)
                {
                    q.RemoveCounter(Handle);
                    Handle = IntPtr.Zero;
                }
            }
        }

        private static double Clamp(double v, double lo, double hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        public void Dispose()
        {
            if (_temps != null) _temps.Dispose();
            _q.Dispose();
        }
    }
}
