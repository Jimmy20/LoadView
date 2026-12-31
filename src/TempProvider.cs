using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Management;   // requires /r:System.Management.dll
using System.Runtime.InteropServices;
using System.Threading;

namespace LoadView
{
    // Best-effort temperatures, read on a background thread and cached so the UI never stalls.
    //   CPU -> accurate value from the elevated driver helper if fresh (Phase 2), otherwise the
    //          ACPI thermal zone via WMI (MSAcpi_ThermalZoneTemperature).
    //   GPU -> user-mode vendor libraries: NVIDIA NVML, AMD ADL, Intel IGCL (max across them),
    //          each GPU only while it is awake (see GpuDevices: asking a sleeping laptop dGPU
    //          for its temperature wakes it and keeps it awake).
    //          The graphics cards' power draw for the POWER section comes from the same libraries in
    //          the same pass, while it is wanted, and only from the GPUs that pass may ask: a card
    //          asleep has no figure (not 0 W).
    // Every reader is lazy-inited, wrapped in try/catch and tolerant of a missing DLL, so a
    // machine that doesn't expose a sensor simply reports "no value".
    //
    // Each of the three - the CPU's thermal zone, the GPUs, the disks - is read only while something uses
    // it (see Want, which the overlay sets from what it shows: OverlayForm.SamplingFor). With nothing
    // wanted at all the thread waits, and asks nothing, until something is.
    internal sealed class TempProvider : IDisposable
    {
        // ================= NVIDIA NVML (nvml.dll ships with the NVIDIA driver) =================
        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
        private static extern int NvmlInit();
        [DllImport("nvml.dll", EntryPoint = "nvmlShutdown")]
        private static extern int NvmlShutdown();
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCount_v2")]
        private static extern int NvmlGetCount(out uint count);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
        private static extern int NvmlGetHandle(uint index, out IntPtr device);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByPciBusId_v2", CharSet = CharSet.Ansi)]
        private static extern int NvmlGetHandleByBusId(string pciBusId, out IntPtr device);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")]
        private static extern int NvmlGetTemp(IntPtr device, uint sensorType, out uint tempC);
        private const uint NVML_TEMPERATURE_GPU = 0;
        // Answers that mean the handle is no good any more (the driver restarted, the GPU fell off
        // the bus): look the GPU up again next time rather than keep asking a dead handle.
        private const int NVML_ERROR_UNINITIALIZED = 1, NVML_ERROR_INVALID_ARGUMENT = 2, NVML_ERROR_GPU_IS_LOST = 15;
        // The one lookup answer that is final: NVML has no GPU at that PCI location.
        private const int NVML_ERROR_NOT_FOUND = 6;
        // The whole board's draw in milliwatts (GPU, memory and the rest of the card).
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerUsage")]
        private static extern int NvmlGetPower(IntPtr device, out uint milliwatts);

        // ================= state =================
        private readonly object _lock = new object();
        private bool _cpuValid; private double _cpuC;   // ACPI/WMI reading
        private bool _gpuValid; private double _gpuC;   // max across vendor GPU libraries

        // Accurate CPU temp pushed in by the elevated driver helper (Phase 2); used if fresh.
        private double _extCpuC;
        private DateTime _extCpuUtc = DateTime.MinValue;

        // ACPI thermal zone read via PDH, pushed in from MetricsSampler.
        private double _pdhC;
        private bool _pdhValid;
        private DateTime _pdhUtc = DateTime.MinValue;

        private Thread _thread;
        private volatile bool _stop;
        // Set when something is switched on (a pass now, not in up to 3 s) and by Dispose.
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        // How far apart the passes are; tests make it shorter.
        internal int PassMs = 3000;

        // What is wanted (see Want). All of it until the overlay says otherwise, as it always was.
        private volatile bool _wantCpu = true, _wantGpu = true, _wantDisks = true;
        // Passes begun and finished, and the first one that will see what was last switched on (see
        // WaitFresh). Under _lock.
        private int _passStarted, _passDone, _ticket;

        // The CPU's ACPI thermal zone through WMI; used on this thread only.
        private readonly AcpiZoneWmi _zone = new AcpiZoneWmi();

        private bool _nvmlTried, _nvmlReady;
        // NVML handles by device instance ID, looked up once by PCI location while the GPU is awake.
        // IntPtr.Zero = NVML does not know it by that location (see NvmlHandle).
        private readonly Dictionary<string, IntPtr> _nvmlHandles = new Dictionary<string, IntPtr>();
        private int _nvmlHandlesGen = -1;
        // The graphics devices and whether each is awake; used only on this thread (NoteGpuBusy
        // locks inside).
        private readonly GpuDevices _gpus;
        // Settings -> Temperatures -> Sleeping graphics card: read it anyway, which keeps it awake.
        private volatile bool _readSleeping;
        // Nothing could be read from any GPU this pass because the one(s) that could be are asleep.
        // Under _lock, set together with _gpuValid.
        private bool _gpuAsleep;

        // The graphics cards' draw (NVIDIA and AMD summed), for the POWER section, read only while wanted.
        private volatile bool _wantCardPower;
        private bool _nvmlPowerMissing;
        private double _nvmlWatts; private bool _nvmlWattsOk;   // the last pass, on the loop thread only
        private bool _cardValid; private double _cardW;
        private DateTime _cardUtc = DateTime.MinValue;
        private readonly AmdGpuTemp _amd = new AmdGpuTemp();
        private readonly IntelGpuTemp _intel = new IntelGpuTemp();
        private readonly DiskTemp _disk = new DiskTemp();
        // Disk readings, and the chipset/fan readings pushed in from the elevated helper. Both are
        // held per sensor rather than as one array that every poll replaces wholesale — see SensorHold.
        private readonly SensorHold _diskHold = new SensorHold();
        private readonly SensorHold _extraHold = new SensorHold();
        // Hard disks spun down at the last disk pass (see DiskTemp), as place-holders: their tiles show a
        // moon once the last real reading has gone stale. Under _lock.
        private SensorReading[] _disksAsleep = new SensorReading[0];

        // Drive health (see DiskHealth): read on this thread, through DiskTemp's drives and handles, at
        // start and then every 15 minutes - and only while something wants it. Handed over as a whole array
        // with a generation number, so the overlay sees a new reading without comparing them.
        private volatile bool _healthWanted;
        private DateTime _healthUtc = DateTime.MinValue;   // this thread only: the last read (MinValue: none)
        private int _healthDiskGen = -1;                   // this thread only: DiskTemp.Generation at that read
        private DiskHealthReading[] _health = new DiskHealthReading[0];   // under _lock
        private int _healthGen;                                          // under _lock

        // A poll that misses a sensor is not the same as that sensor being gone, and treating the two
        // alike is what made a tile vanish for a few seconds now and then: the driver helper reports a
        // sensor's Value as null on the odd pass (another program polling the same SuperIO chip is
        // enough), and a disk's IOCTL can decline once while the drive is busy. Each reading is kept
        // with the time it was last seen and stands on its own until it goes stale, so one bad poll is
        // invisible while something really removed still disappears.
        //
        // Not thread-safe by itself: every caller here already holds _lock.
        private sealed class SensorHold
        {
            private struct Held
            {
                public SensorReading Reading;
                public DateTime SeenUtc;
            }
            private readonly List<Held> _items = new List<Held>();

            public void Merge(SensorReading[] readings)
            {
                if (readings == null) return;
                DateTime now = DateTime.UtcNow;
                for (int i = 0; i < readings.Length; i++)
                {
                    if (string.IsNullOrEmpty(readings[i].Id)) continue;
                    Held h;
                    h.Reading = readings[i];
                    h.SeenUtc = now;

                    int at = -1;
                    for (int j = 0; j < _items.Count; j++)
                        if (_items[j].Reading.Id == readings[i].Id) { at = j; break; }

                    if (at >= 0) _items[at] = h;   // in place, so the tile order stays put
                    else _items.Add(h);
                }
            }

            public void Clear() { _items.Clear(); }

            // asleep: sensors on a device left alone on purpose (a spun-down hard disk). Their last reading
            // is not dropped once stale but kept as the tile's place: with withAsleep it stands there as a
            // place-holder (a moon), until a real reading takes the place back. One asleep from the start,
            // never read, goes at the end.
            public void AppendFresh(List<SensorReading> into, double maxAgeSec, SensorReading[] asleep = null,
                bool withAsleep = false)
            {
                DateTime now = DateTime.UtcNow;
                for (int i = _items.Count - 1; i >= 0; i--)
                    if ((now - _items[i].SeenUtc).TotalSeconds >= maxAgeSec && !Has(asleep, _items[i].Reading.Id))
                        _items.RemoveAt(i);
                for (int i = 0; i < _items.Count; i++)
                {
                    SensorReading r = _items[i].Reading;
                    if ((now - _items[i].SeenUtc).TotalSeconds < maxAgeSec) into.Add(r);
                    else if (withAsleep) into.Add(SensorReading.Asleep(r.Id, r.Label, r.Detail));
                }
                if (!withAsleep || asleep == null) return;
                foreach (SensorReading a in asleep)
                {
                    bool placed = false;
                    foreach (SensorReading r in into) if (r.Id == a.Id) { placed = true; break; }
                    if (!placed) into.Add(a);
                }
            }

            private static bool Has(SensorReading[] list, string id)
            {
                if (list == null) return false;
                foreach (SensorReading r in list) if (r.Id == id) return true;
                return false;
            }

            // Tests make every reading this much older, rather than wait for it.
            internal void AgeForTest(double sec)
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    Held h = _items[i];
                    h.SeenUtc = h.SeenUtc.AddSeconds(-sec);
                    _items[i] = h;
                }
            }
        }

        public TempProvider() : this(new GpuDevices(), true) { }

        // Tests build one without the thread and drive the GPU part with GpuPassForTest - or put their
        // stand-ins in place (see GpuForTest) and then Start it.
        internal TempProvider(GpuDevices gpus, bool start)
        {
            _gpus = gpus;
            if (start) Start();
        }

        internal void Start()
        {
            if (_thread != null) return;
            lock (_lock) _ticket = 1;   // the first pass is what WaitFresh waits for until then
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "LoadView.Temps";
            _thread.Start();
        }

        // Which readings something uses: the CPU's own (the WMI thermal zone; the driver helper's and the
        // performance counter's come in from outside and are not this thread's), the GPUs' and the disks'.
        // A part that is not wanted is not read, and what it read last is dropped at the next pass, so it
        // is never shown stale when it is wanted again. Switching one on wakes the thread at once.
        //
        // The GPU pass runs for the graphics cards' power as well (WantCardPower), and the disks' list is
        // kept up for their health too (DiskHealthWanted); both of those keep their own switches.
        public void Want(bool cpu, bool gpu, bool disks)
        {
            bool added = (cpu && !_wantCpu) || (gpu && !_wantGpu) || (disks && !_wantDisks);
            _wantCpu = cpu;
            _wantGpu = gpu;
            _wantDisks = disks;
            if (added) Wake();
        }

        // Whether the GPU pass runs: for the temperature, or for the cards' power. MetricsSampler keeps the
        // GPU engine counters in its query for as long as it does - they tell the pass which GPU may be
        // left to sleep (see GpuDevices).
        public bool GpuPassWanted { get { return _wantGpu || _wantCardPower; } }

        // More than one graphics device on the PCI bus - or not known yet (no GPU pass has listed them, or
        // they cannot be listed): MetricsSampler then keeps the engine counters whatever is wanted (see
        // MetricsSampler.WantGpuEngines). Set by the GPU passes.
        private volatile bool _severalGpus = true;
        public bool SeveralGpus { get { return _severalGpus; } }

        // A pass now, which sees everything wanted so far (see Fresh).
        private void Wake()
        {
            lock (_lock) _ticket = _passStarted + 1;
            Signal();
        }

        // After Dispose the event is gone, and a late switch has nothing to wake.
        private void Signal()
        {
            try { _wake.Set(); }
            catch (ObjectDisposedException) { }
        }

        // Raised on the temperature thread when the pass that reads what was last switched on has finished:
        // what was switched on has been read, or found not there. The open Settings dialog lists the
        // sensors from what is readable, and fills in what was not being read when it opened (see
        // OverlayForm.OnSensorsFresh) - rather than the dialog waiting for it on the UI thread.
        public event EventHandler Fresh;

        // Something has been switched on and the pass that reads it has not finished: a sensor list made now may
        // not have every sensor in it yet (Fresh comes when it has).
        public bool FreshPending { get { lock (_lock) return _thread != null && _passDone < _ticket; } }

        // For the checks: waits (at most timeoutMs) for that pass. False on a timeout, or with no thread.
        internal bool WaitFresh(int timeoutMs)
        {
            if (_thread == null) return false;
            Stopwatch sw = Stopwatch.StartNew();
            lock (_lock)
            {
                while (_passDone < _ticket)
                {
                    long left = timeoutMs - sw.ElapsedMilliseconds;
                    if (left <= 0 || _stop || !_thread.IsAlive) return false;
                    Monitor.Wait(_lock, (int)left);
                }
                return true;
            }
        }

        // Settings -> Temperatures -> "Wake it to read it". Off (the default) leaves a sleeping GPU
        // alone; on reads it every pass as LoadView always used to, which keeps it awake.
        public bool ReadSleepingGpu
        {
            get { return _readSleeping; }
            set { _readSleeping = value; }
        }

        // True while the GPU temperature is missing only because the GPU is asleep, so the tile can
        // say so instead of vanishing (see Sensors(true)).
        public bool GpuAsleep { get { lock (_lock) return _gpuAsleep; } }

        // From MetricsSampler: the adapters (by LUID) that had work on them in this sample, and how
        // far apart its samples are.
        public void NoteGpuBusy(List<long> luids, double sampleSec) { _gpus.NoteBusy(luids, sampleSec); }

        // CPU, best source first: the driver helper's reading, then the WMI thermal zone, then the
        // PDH thermal-zone counter (which only MetricsSampler can read, so it is pushed in here).
        public bool TryGetCpu(out double celsius)
        {
            lock (_lock)
            {
                if (IsExtCpuFresh()) { celsius = _extCpuC; return true; }
                if (_cpuValid) { celsius = _cpuC; return true; }
                if (_pdhValid && (DateTime.UtcNow - _pdhUtc).TotalSeconds < 30)
                { celsius = _pdhC; return true; }
                celsius = 0; return false;
            }
        }

        // The ACPI thermal zone as read through the performance counters, handed over by
        // MetricsSampler because that is where the PDH query lives.
        public void SetPdhCpu(double celsius)
        {
            if (celsius <= -50 || celsius >= 150) return;
            lock (_lock) { _pdhC = celsius; _pdhValid = true; _pdhUtc = DateTime.UtcNow; }
        }

        // Only the fresh helper (driver) value, if any — lets it win over the ACPI counter.
        public bool TryGetCpuHelper(out double celsius)
        {
            lock (_lock)
            {
                if (IsExtCpuFresh()) { celsius = _extCpuC; return true; }
                celsius = 0; return false;
            }
        }

        public bool TryGetGpu(out double celsius) { lock (_lock) { celsius = _gpuC; return _gpuValid; } }

        // Whether the next passes read the cards' power as well; and the last pass's figure in watts,
        // if any card gave one (a card asleep gives none - see GpuDevices.PassWatts).
        public bool WantCardPower
        {
            get { return _wantCardPower; }
            set
            {
                bool added = value && !_wantCardPower;
                _wantCardPower = value;
                _amd.WantPower = value;
                if (added) Wake();   // the thread may be waiting with nothing to do
            }
        }

        public bool TryGetCardPower(out double watts)
        {
            lock (_lock)
            {
                watts = _cardW;
                return _cardValid && _wantCardPower && (DateTime.UtcNow - _cardUtc).TotalSeconds < 10;
            }
        }

        // Called by the overlay with the latest CPU package temperature from the driver helper.
        public void SetExternalCpu(double celsius)
        {
            lock (_lock) { _extCpuC = celsius; _extCpuUtc = DateTime.UtcNow; }
        }

        // 30 s, not 10: a reading moves slowly, so holding the last one through a hiccup is far
        // better than a tile that blinks out and back. The old 10 s sat close enough to the helper's
        // occasional publish gaps that it lost the race in normal use. Shared by the CPU override and
        // the helper's chipset/fan readings, which have the same publish cadence and the same problem.
        private const double ExtMaxAgeSec = 30.0;

        private bool IsExtCpuFresh()
        {
            return _extCpuUtc != DateTime.MinValue
                && (DateTime.UtcNow - _extCpuUtc).TotalSeconds < ExtMaxAgeSec
                && _extCpuC > -50 && _extCpuC < 150;
        }

        // Tests stand in for the hardware here: the GPU pass, and the disks' rescan and read. Null: the real
        // thing.
        internal delegate bool GpuReader(out double celsius, out bool asleep);
        internal GpuReader GpuForTest { get; set; }
        internal Action RescanForTest { get; set; }
        internal Func<SensorReading[]> DisksForTest { get; set; }
        // ... and WMI's answer, through the thermal zone's own seam.
        internal AcpiZoneWmi Zone { get { return _zone; } }

        private void Loop()
        {
            // The disks' passes: a count of the passes that touched them, started again from 0 (a rescan and a
            // read at once) whenever they are wanted again after a pause.
            int diskPass = 0;
            bool hadDisks = false, hadDiskList = false;
            while (!_stop)
            {
                int gen;
                bool landed;
                lock (_lock) gen = ++_passStarted;
                // What this pass does, decided once: a switch flipped meanwhile is for the next pass.
                bool cpuW = _wantCpu, gpuW = _wantGpu || _wantCardPower, diskW = _wantDisks, healthW = _healthWanted;
                bool listW = diskW || healthW;   // the drive list is kept up for the temperatures and the health
                DateTime now = DateTime.UtcNow;

                double cpu = 0; bool cpuOk = false;
                if (cpuW) cpuOk = _zone.TryRead(now, out cpu);

                double gpu = 0; bool asleep = false, gpuOk = false;
                if (gpuW && GpuForTest != null) gpuOk = GpuForTest(out gpu, out asleep);
                else if (gpuW)
                {
                    gpuOk = GpuPass(out gpu, out asleep);
                    _severalGpus = !_gpus.Known || _gpus.All.Count > 1;
                }
                else { _nvmlWatts = 0; _nvmlWattsOk = false; _amd.Watts = 0; _amd.WattsOk = false; }
                double cardW;
                bool cardOk = CardWatts(out cardW);

                // Disks move slowly and each reading is a handle open plus an IOCTL, so once every
                // ~12 s is plenty; the drive list itself is re-enumerated every ~5 minutes so a
                // newly attached drive still shows up without paying for it on every pass.
                SensorReading[] disks = null, disksAsleep = null;
                if ((diskW && !hadDisks) || (listW && !hadDiskList)) diskPass = 0;
                hadDisks = diskW;
                hadDiskList = listW;
                if (listW)
                {
                    try
                    {
                        if (diskPass % 100 == 0) { if (RescanForTest != null) RescanForTest(); else _disk.Rescan(); }
                        if (diskW && diskPass % 4 == 0)
                        {
                            if (DisksForTest != null) { disks = DisksForTest(); disksAsleep = new SensorReading[0]; }
                            else { disks = _disk.Read(); disksAsleep = _disk.AsleepNow(); }
                        }
                    }
                    catch (Exception ex) { Log.Write("disk temperature", ex); }
                    diskPass++;
                }

                try { HealthPass(now); }
                catch (Exception ex) { Log.Write("drive health", ex); }

                lock (_lock)
                {
                    // A part not read this pass has no reading: what it had goes, rather than standing there
                    // to be shown stale when it is wanted again.
                    _cpuValid = cpuOk; _cpuC = cpu;
                    _gpuValid = gpuOk; _gpuC = gpu;
                    _gpuAsleep = asleep;
                    StoreCard(cardOk, cardW);
                    if (!diskW) { _diskHold.Clear(); _disksAsleep = new SensorReading[0]; }
                    if (disks != null) _diskHold.Merge(disks);
                    if (disksAsleep != null) _disksAsleep = disksAsleep;
                    landed = _passDone < _ticket && gen >= _ticket;
                    _passDone = gen;
                    Monitor.PulseAll(_lock);
                }
                if (landed)
                {
                    EventHandler fresh = Fresh;
                    if (fresh != null)
                    {
                        try { fresh(this, EventArgs.Empty); }
                        catch (Exception ex) { Log.Write("temperatures read", ex); }
                    }
                }

                // ~3 s, or at once when something is switched on; with nothing wanted, until something is.
                if (cpuW || gpuW || listW) _wake.WaitOne(PassMs);
                else _wake.WaitOne();
            }
            // The WMI connection was made on this thread, and goes with it.
            _zone.Dispose();
        }

        // Settings -> Drives -> Drive health, or one of its notification rules (see OverlayForm.WantDiskHealth).
        // Off hands over an empty list on the next pass, and nothing is read until it is on again.
        public bool DiskHealthWanted
        {
            get { return _healthWanted; }
            set
            {
                bool added = value && !_healthWanted;
                _healthWanted = value;
                if (added) Wake();   // the thread may be waiting with nothing to do
            }
        }

        public DiskHealthReading[] DiskHealth() { lock (_lock) return _health; }
        public int DiskHealthGeneration { get { lock (_lock) return _healthGen; } }

        // One pass's share of the health: due at the first pass that wants it, every 15 minutes after, at
        // once when a rescan found a different set of drives, and after a jump of the clock (a resume from
        // hibernation reads again, which is what it should do anyway).
        internal void HealthPass(DateTime now)
        {
            if (!_healthWanted)
            {
                if (_healthUtc == DateTime.MinValue) return;
                _healthUtc = DateTime.MinValue;
                PublishHealth(new DiskHealthReading[0]);
                return;
            }
            bool due = _healthUtc == DateTime.MinValue || now < _healthUtc
                || (now - _healthUtc).TotalSeconds >= LoadView.DiskHealth.EverySec
                || _disk.Generation != _healthDiskGen;
            if (!due) return;
            _healthUtc = now;
            _healthDiskGen = _disk.Generation;
            PublishHealth(ReadHealthForTest != null ? ReadHealthForTest() : _disk.ReadHealth());
        }

        // Tests stand in for the drives here, so the timing can be checked without asking a real one.
        internal Func<DiskHealthReading[]> ReadHealthForTest;

        private void PublishHealth(DiskHealthReading[] readings)
        {
            lock (_lock) { _health = readings; _healthGen++; }
        }

        // Everything readable right now, as tiles want it: the CPU (the driver helper's value when
        // it is fresh, else ACPI), each GPU-capable vendor's reading, and every disk that answers.
        private readonly List<SensorReading> _sensorBuf = new List<SensorReading>();

        public SensorReading[] Sensors() { return Sensors(false); }

        // withAsleep: the temperature tiles and their list in Settings also get a place-holder for a
        // GPU that is asleep (SensorReading.Asleep), so its tile keeps its place, with a moon, rather
        // than leaving and coming back every time the laptop switches the GPU off and on - and the same
        // for a hard disk that has spun down, once its last reading has gone stale. Nothing else ever
        // sees one: the taskbar meter, for one, leaves a missing reading out.
        public SensorReading[] Sensors(bool withAsleep)
        {
            List<SensorReading> list = _sensorBuf;
            list.Clear();
            double v;
            if (TryGetCpu(out v)) list.Add(Make("cpu", "CPU", "CPU package", v));
            bool gpuOk, gpuAsleep;
            lock (_lock) { gpuOk = _gpuValid; v = _gpuC; gpuAsleep = _gpuAsleep; }
            if (gpuOk) list.Add(Make("gpu", "GPU", "Graphics processor", v));
            else if (withAsleep && gpuAsleep) list.Add(SensorReading.Asleep("gpu", "GPU", "Graphics processor"));
            lock (_lock)
            {
                _diskHold.AppendFresh(list, ExtMaxAgeSec, _disksAsleep, withAsleep);
                _extraHold.AppendFresh(list, ExtMaxAgeSec);
            }
            return list.ToArray();
        }

        // Tests stand in for a disk pass: what it read, and which disks it left alone because they slept;
        // and let the disk readings age.
        internal void DiskPassForTest(SensorReading[] readings, SensorReading[] asleep)
        {
            lock (_lock)
            {
                if (readings != null) _diskHold.Merge(readings);
                if (asleep != null) _disksAsleep = asleep;
            }
        }

        internal void AgeDisksForTest(double sec) { lock (_lock) _diskHold.AgeForTest(sec); }

        // Readings pushed in from the elevated helper (chipset, fans).
        //
        // Merged per sensor, not assigned as a whole. A publish that happens to be missing one sensor
        // used to take its tile off the screen for a cycle, which is what made fan speeds vanish for
        // a couple of seconds now and then: the library reports a sensor's Value as null on the odd
        // poll — another program touching the same SuperIO chip is enough — and the helper can only
        // publish what it managed to read. Each reading now stands on its own for ExtMaxAgeSec, so a
        // single bad poll is invisible while a fan that is really gone still disappears.
        public void SetExtraSensors(SensorReading[] readings)
        {
            lock (_lock) { _extraHold.Merge(readings); }
        }

        // Switching the wider probing off should take the tiles away now, not in 30 s.
        public void ClearExtraSensors()
        {
            lock (_lock) { _extraHold.Clear(); }
        }

        private static SensorReading Make(string id, string label, string detail, double value)
        {
            SensorReading r;
            r.Id = id; r.Label = label; r.Detail = detail;
            r.Kind = SensorKind.Temperature; r.Value = value;
            return r;
        }

        // ---------- GPU (max across vendor libraries) ----------

        // One pass: which GPUs are awake, then the readings of those that may be read. asleep is
        // true when there is no reading only because every GPU that could give one is asleep.
        private bool GpuPass(out double celsius, out bool asleep)
        {
            try { _gpus.Refresh(_readSleeping); }
            catch (Exception ex) { Log.Write("GPU power state", ex); }
            // The cards' draw is filled in by the readers, card by card, next to each one's temperature.
            // Cleared first, so a pass that may not ask a card leaves no figure behind.
            _nvmlWatts = 0; _nvmlWattsOk = false;
            _amd.Watts = 0; _amd.WattsOk = false;
            bool ok = TryReadGpu(out celsius);
            asleep = !ok && AnyReadableAsleep();
            return ok;
        }

        internal bool GpuPassForTest(out double celsius)
        {
            bool asleep;
            bool ok = GpuPass(out celsius, out asleep);
            double cardW;
            bool cardOk = CardWatts(out cardW);
            lock (_lock) { _gpuValid = ok; _gpuC = celsius; _gpuAsleep = asleep; StoreCard(cardOk, cardW); }
            return ok;
        }

        // This pass's draw of the graphics cards, NVIDIA's and AMD's added up; false when no card gave
        // one - all of them asleep, say - and then there is no figure, rather than 0 W.
        private bool CardWatts(out double watts)
        {
            watts = 0;
            if (!_wantCardPower) return false;
            bool ok = false;
            if (_nvmlWattsOk) { ok = true; watts += _nvmlWatts; }
            if (_amd.WattsOk) { ok = true; watts += _amd.Watts; }
            return ok;
        }

        // Under _lock. Every pass decides afresh: a card that has gone to sleep takes its figure with it
        // at once, not after it has gone stale.
        private void StoreCard(bool ok, double watts)
        {
            _cardValid = ok;
            if (ok) { _cardW = watts; _cardUtc = DateTime.UtcNow; }
        }

        // A GPU asleep whose temperature LoadView could read if it were awake: one it has read before,
        // or one whose maker's library is installed and has not refused to start.
        private bool AnyReadableAsleep()
        {
            foreach (GpuDevice d in _gpus.All)
            {
                if (d.Decision != GpuRead.Asleep) continue;
                if (d.HasLast) return true;
                if (!d.Library) continue;
                if (d.Vendor == GpuDevices.Nvidia && _nvmlTried && !_nvmlReady) continue;
                if (d.Vendor == GpuDevices.Amd && _amd.Failed) continue;
                if (d.Vendor == GpuDevices.Intel && _intel.Failed) continue;
                return true;
            }
            return false;
        }

        private bool TryReadGpu(out double celsius)
        {
            celsius = 0;
            double best = double.MinValue;
            double t;
            if (TryReadNvmlGpu(out t) && t > best) best = t;
            if (TryReadAdlGpu(out t) && t > best) best = t;
            if (TryReadIgclGpu(out t) && t > best) best = t;
            if (best > -50 && best < 150) { celsius = best; return true; }
            return false;
        }

        // ---------- NVIDIA (NVML) ----------
        // One GPU at a time, and only one GpuDevices says may be read: NVML documents that looking a
        // GPU up "initializes the target GPU", and G-Helper and THRM report reads like these powering a
        // sleeping one up (see GpuDevices). The handle is looked up once, by the device's PCI location,
        // and kept - this used to count the GPUs and look each one up by index on every pass, the
        // very call that documentation is about.
        //
        // NVML itself starts only once an NVIDIA GPU may be read (nvmlInit_v2 is documented not to
        // touch any GPU, but a laptop that starts LoadView with its dGPU asleep has no reason to load
        // the library at all until then).
        private bool TryReadNvmlGpu(out double celsius)
        {
            celsius = 0;
            if (!_gpus.Known || !_gpus.Listed(GpuDevices.Nvidia)) return TryReadNvmlEvery(out celsius, true, null);
            if (_nvmlHandlesGen != _gpus.Generation) { _nvmlHandles.Clear(); _nvmlHandlesGen = _gpus.Generation; }

            double best = _gpus.RestingBest(GpuDevices.Nvidia);
            bool unmatched = false;
            foreach (GpuDevice d in _gpus.All)
            {
                if (d.Vendor != GpuDevices.Nvidia || d.Decision != GpuRead.Read) continue;
                if (!EnsureNvml()) break;
                try
                {
                    // ---- this GPU is awake: whatever NVML is asked about it belongs in here ----
                    IntPtr dev = NvmlHandle(d);
                    if (dev == IntPtr.Zero) { unmatched = true; continue; }
                    uint tc;
                    int rc = NvmlGetTemp(dev, NVML_TEMPERATURE_GPU, out tc);
                    if (rc == 0 && tc > 0 && tc < 150)
                    {
                        _gpus.Got(d, tc);
                        if (tc > best) best = tc;
                    }
                    else if (rc == NVML_ERROR_UNINITIALIZED || rc == NVML_ERROR_INVALID_ARGUMENT || rc == NVML_ERROR_GPU_IS_LOST)
                        _nvmlHandles.Remove(d.InstanceId);
                    double w;
                    if (_wantCardPower && NvmlPower(dev, out w)) _gpus.GotWatts(d, w);
                }
                catch (Exception ex) { Log.Write("NVML temp", ex); }
            }

            // A GPU NVML does not know by its PCI location (one in a PCI domain other than 0, say):
            // the old way round, but only while no NVIDIA GPU is being left alone - it might be the
            // one asleep. With a single NVIDIA GPU the answer can only be that one's, and it is kept
            // for its Rest passes like any other.
            //
            // Its draw counts only when it is that single GPU's: the index loop asks every NVIDIA GPU,
            // and the ones matched above have already been counted.
            double t;
            GpuDevice only = _gpus.Only(GpuDevices.Nvidia);
            if (unmatched && _gpus.AllRead(GpuDevices.Nvidia) && TryReadNvmlEvery(out t, only != null, only))
            {
                _gpus.Got(only, t);
                if (t > best) best = t;
            }

            // The cards read just now and the resting ones' last draw; a card asleep adds nothing.
            if (_wantCardPower)
            {
                bool any;
                double w = _gpus.PassWatts(GpuDevices.Nvidia, out any);
                if (any) { _nvmlWatts += w; _nvmlWattsOk = true; }
            }
            if (best > 0) { celsius = best; return true; }
            return false;
        }

        // "00000000:01:00.0", as NVML names a GPU by where it sits on the PCI bus.
        internal static string NvmlBusId(int bus, int dev, int fn)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:X8}:{1:X2}:{2:X2}.{3:X}", 0, bus, dev, fn);
        }

        // The handle, looked up once. Only a final answer is remembered - found, NVML has no GPU there,
        // or an NVML too old to look one up this way (the fallback then reads it). Anything else (the
        // driver busy restarting, say) is asked again on the next pass that reads this GPU.
        private IntPtr NvmlHandle(GpuDevice d)
        {
            IntPtr h;
            if (_nvmlHandles.TryGetValue(d.InstanceId, out h)) return h;
            if (d.Bus < 0) { _nvmlHandles[d.InstanceId] = IntPtr.Zero; return IntPtr.Zero; }
            IntPtr found;
            int rc;
            try { rc = NvmlGetHandleByBusId(NvmlBusId(d.Bus, d.Dev, d.Fn), out found); }
            catch (EntryPointNotFoundException) { _nvmlHandles[d.InstanceId] = IntPtr.Zero; return IntPtr.Zero; }
            if (rc == 0) { _nvmlHandles[d.InstanceId] = found; return found; }
            if (rc == NVML_ERROR_NOT_FOUND) _nvmlHandles[d.InstanceId] = IntPtr.Zero;
            return IntPtr.Zero;
        }

        // Every NVIDIA GPU by index, as it always was: only when there is no device list to check
        // them against, or for one the list could not be matched to while every NVIDIA GPU is awake.
        // watts: also add up their draw while POWER wants it - for owner when there is one (kept for
        // its Rest passes), else straight into this pass's figure.
        private bool TryReadNvmlEvery(out double celsius, bool watts, GpuDevice owner)
        {
            celsius = 0;
            if (!EnsureNvml()) return false;
            try
            {
                uint count;
                if (NvmlGetCount(out count) != 0 || count == 0) return false;
                double best = double.MinValue, sum = 0;
                bool got = false;
                for (uint i = 0; i < count; i++)
                {
                    IntPtr dev;
                    if (NvmlGetHandle(i, out dev) != 0) continue;
                    double w;
                    if (watts && _wantCardPower && NvmlPower(dev, out w)) { sum += w; got = true; }
                    uint tc;
                    if (NvmlGetTemp(dev, NVML_TEMPERATURE_GPU, out tc) != 0) continue;
                    if (tc > 0 && tc < 150 && tc > best) best = tc;
                }
                if (got)
                {
                    if (owner != null) _gpus.GotWatts(owner, sum);
                    else { _nvmlWatts += sum; _nvmlWattsOk = true; }
                }
                if (best > 0) { celsius = best; return true; }
            }
            catch (Exception ex) { Log.Write("NVML temp", ex); }
            return false;
        }

        // One card's draw in watts. Cards that cannot report it (some older GeForce models say
        // NOT_SUPPORTED) simply have none; a driver without the call is not asked again.
        private bool NvmlPower(IntPtr dev, out double watts)
        {
            watts = 0;
            if (_nvmlPowerMissing) return false;
            try
            {
                uint mw;
                if (NvmlGetPower(dev, out mw) == 0 && mw > 0 && mw < 2000000)
                {
                    watts = mw / 1000.0;
                    return true;
                }
            }
            catch (EntryPointNotFoundException) { _nvmlPowerMissing = true; }
            catch (Exception ex) { _nvmlPowerMissing = true; Log.Write("NVML power", ex); }
            return false;
        }

        private bool EnsureNvml()
        {
            if (_nvmlTried) return _nvmlReady;
            _nvmlTried = true;
            if (NativeGuard.Blocked("nvml.dll")) { _nvmlReady = false; return false; }
            try { _nvmlReady = (NvmlInit() == 0); }
            catch (Exception ex) { _nvmlReady = false; Log.Write("NVML init (no NVIDIA driver?)", ex); }
            return _nvmlReady;
        }

        // ---------- AMD ADL (atiadlxx.dll) ----------
        private bool TryReadAdlGpu(out double celsius) { return _amd.TryRead(_gpus, out celsius); }

        // ---------- Intel IGCL (ControlLib) ----------
        private bool TryReadIgclGpu(out double celsius) { return _intel.TryRead(_gpus, out celsius); }

        public void Dispose()
        {
            _stop = true;
            Signal();
            bool stopped = true;
            try { if (_thread != null) stopped = _thread.Join(700); } catch { }
            // The thread's event too, once nothing waits on it: a thread still stuck in a pass keeps it.
            if (stopped) { try { _wake.Dispose(); } catch { } }
            // The vendor libraries and the device list only once the thread that uses them has finished.
            // A pass still running (a slow WMI query or a driver call at exit, or LoadView closed within a
            // second of starting) may be inside NVML, ADL or IGCL right now: shutting one down under it
            // could take the process down as it exits. The process exit frees them instead.
            if (!stopped) return;
            if (_nvmlReady) { try { NvmlShutdown(); } catch { } }
            try { _amd.Dispose(); } catch { }
            try { _intel.Dispose(); } catch { }
            try { _gpus.Dispose(); } catch { }
        }
    }

    // The ACPI thermal zone through WMI (MSAcpi_ThermalZoneTemperature): the CPU temperature's second
    // source, after the driver helper's (see TempProvider.TryGetCpu). On many machines a standard user gets
    // no answer from it - "Not supported", or access denied - and asking anyway cost 10-18 ms of this
    // process's CPU each time, plus WMI's own work, every 3 s for as long as LoadView ran. So one that has
    // not answered once this session is, after FailLimit failures in a row, asked only every RetrySec, and
    // at the first look after a gap - the computer slept, the clock moved, or nothing wanted the reading for
    // a while - when a firmware that refused may answer. One that has answered is asked every pass, as it
    // always was, misses or not: a few missed passes there are WMI busy or restarting, and its reading
    // must come back with it, not half an hour later. It is asked through a connection kept from pass to
    // pass rather than made anew each time.
    //
    // It is not skipped while the performance counter's thermal zone has a reading: where both answer, the
    // WMI one is what TryGetCpu shows (in tenths of a kelvin, against the counter's whole kelvins), and
    // that has to stay so.
    //
    // Used on the temperature thread only, which also disposes it: the WMI objects belong to that thread.
    internal sealed class AcpiZoneWmi : IDisposable
    {
        public const int FailLimit = 3;
        public const double RetrySec = 30 * 60;
        // Passes are ~3 s apart: a longer gap between two looks is a sleep, a clock change or a pause.
        public const double GapSec = 60;

        private int _fails;                                 // in a row, up to FailLimit
        private bool _answered;                             // it has given a reading this session
        private DateTime _retryUtc = DateTime.MinValue;     // backed off: not asked again before this
        private DateTime _lastUtc = DateTime.MinValue;      // the last look, asked or not
        private ManagementObjectSearcher _searcher;         // kept while WMI answers

        // Tests answer in WMI's place (true with a reading in °C) and count the questions.
        internal delegate bool Reader(out double celsius);
        internal Reader ReadForTest { get; set; }
        internal int Asked { get; private set; }

        public bool BackedOff { get { return !_answered && _fails >= FailLimit; } }

        // The hottest zone in °C, or false: no answer, or nothing in range - or not asked, backed off.
        public bool TryRead(DateTime now, out double celsius)
        {
            celsius = 0;
            bool gap = _lastUtc != DateTime.MinValue && (now < _lastUtc || (now - _lastUtc).TotalSeconds > GapSec);
            _lastUtc = now;
            if (BackedOff && !gap && now < _retryUtc) return false;
            Asked++;
            bool ok = ReadForTest != null ? ReadForTest(out celsius) : Query(out celsius);
            if (ok) { _fails = 0; _answered = true; return true; }
            celsius = 0;
            if (_fails < FailLimit) _fails++;
            if (_fails >= FailLimit) _retryUtc = now.AddSeconds(RetrySec);
            return false;
        }

        private bool Query(out double celsius)
        {
            celsius = 0;
            try
            {
                if (_searcher == null)
                {
                    ManagementScope scope = new ManagementScope(@"root\WMI");
                    scope.Connect();
                    _searcher = new ManagementObjectSearcher(scope,
                        new ObjectQuery("SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"));
                }
                double max = double.MinValue;
                using (ManagementObjectCollection all = _searcher.Get())
                    foreach (ManagementBaseObject mo in all)
                        using (mo)
                        {
                            object v = mo["CurrentTemperature"];
                            if (v == null) continue;
                            double tenthsK = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                            double c = tenthsK / 10.0 - 273.15;
                            if (c > max) max = c;
                        }
                if (max > -50 && max < 150) { celsius = max; return true; }
            }
            catch
            {
                // "Not supported" on many firmwares; and a connection that broke (WMI restarted) is made
                // again at the next question.
                Drop();
            }
            return false;
        }

        private void Drop()
        {
            if (_searcher == null) return;
            try { _searcher.Dispose(); } catch { }
            _searcher = null;
        }

        public void Dispose() { Drop(); }
    }
}
