using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LoadView
{
    // Laptops with two graphics chips (NVIDIA Optimus, AMD's and Intel Arc's equivalents) switch the
    // faster one off completely while nothing uses it: Windows puts the PCI device into D3, and on most
    // machines the slot loses power altogether (D3cold). That is where several hours of battery life
    // come from, and a temperature reader that asks the chip for its temperature every few seconds
    // can take them away: the vendor libraries have to power the GPU up to answer, and by the time it
    // would have gone back to sleep the next question arrives. NVIDIA documents that looking a GPU up
    // (nvmlDeviceGetHandleBy*) "initializes the target GPU". In G-Helper issue #5290 the reporter
    // measured one NVAPI temperature read per second holding an idle RTX laptop at ~35 W instead of
    // ~12 W (the maintainer's view differs in detail: that P12, not D3, is the GPU's real sleep), and
    // HWiNFO, G-Helper and THRM all ended up checking the state first and leaving a sleeping GPU alone.
    //
    // This keeps a list of the graphics devices on the PCI bus and, once per temperature pass, reads
    // each one's power state from Windows' own device records (DEVPKEY_Device_PowerData, the
    // "Power data" line in Device Manager's Details tab). That is bookkeeping kept by the power
    // manager, not a question to the device: the #5290 reporter found that polling it did not wake
    // the dGPU, and on the development machine a dozen PCI devices sat in D3 through 28,000 reads while
    // the same records followed every one of their own wake-ups within a quarter of a second.
    // The readers then ask what this decided before they touch a GPU.
    //
    // A GPU that is awake but idle is the second half of the problem. Windows lets it sleep only
    // after it has been idle for a while, and in G-Helper issue #6304 reading an awake dGPU every 1-2 s
    // kept it from ever going back to sleep while every 3 s let it go (HWiNFO users report the same
    // with some drivers). LoadView's pass is about 3 s - too close to that edge to rely on - so a GPU
    // that can sleep is read at the normal pace only while something is actually running on it, as
    // the GPU engine counters show (the ones Task Manager and the GPU graph use; the #5290 reporter
    // found that polling them did not wake anything either), and at most every IdleReadSec otherwise.
    //
    // A machine with a single GPU is left exactly as it was: that GPU drives the screen and has
    // nothing to sleep for.
    internal enum GpuRead
    {
        Read,      // awake (or nothing says otherwise): read it
        Asleep,    // powered down: do not touch it
        Rest,      // awake but idle and able to sleep: keep the last reading, read again later
        Absent     // not working right now - disabled, no driver, a driver error, or its record gone
                   // since the last listing: neither read nor shown as asleep, which would otherwise
                   // leave a disabled card with a moon on its tile for good
    }

    // One graphics device on the PCI bus, as Windows describes it. Times are GpuDevices.Now() seconds.
    internal sealed class GpuDevice
    {
        public string InstanceId;
        public int Vendor;                 // PCI vendor ID: 0x10DE NVIDIA, 0x1002 AMD, 0x8086 Intel
        public int Bus = -1, Dev = -1, Fn = -1;   // PCI location, -1 = unknown
        public long Luid;                  // the adapter LUID the GPU engine counters are named by; 0 = unknown
        public bool DrivesDisplay;         // a monitor hangs off it (the GPU the desktop is on)
        public bool Library;               // its maker's library is installed (see LibraryPresent)
        public bool Started = true;        // its driver is running without a problem
        public bool Gone;                  // its record vanished: left alone until the next listing
        public int Power;                  // DEVICE_POWER_STATE: 0 unknown, 1 = D0 ... 4 = D3
        public bool SeenAsleep;            // has been in D1-D3 at some point this session
        public GpuRead Decision = GpuRead.Read;
        public bool HasLast;               // a reading from this GPU, for the Rest passes
        public double LastC;
        public double LastRead = GpuDevices.Never;    // when LastC was read
        public double LastAsked = GpuDevices.Never;   // when a reader last talked to it, answer or not
        internal int LastPass;             // the pass LastC was taken in (one GPU can answer twice)
        // Its draw in watts for the POWER section, kept for the Rest passes the same way.
        public bool HasLastW;
        public double LastW;
        public double LastWRead = GpuDevices.Never;
        internal int LastWPass;
        internal DevEnum.SP_DEVINFO_DATA Info;

        public bool IsAsleep { get { return Power >= GpuDevices.D1; } }
        public bool CanSleep { get { return SeenAsleep || !DrivesDisplay; } }
        public bool Working { get { return Started && !Gone; } }

        public override string ToString()
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{0:X4} bus {1} dev {2} fn {3}  D{4}  luid 0x{5:X}  {6}{7}{8}",
                Vendor, Bus, Dev, Fn, Power > 0 ? (Power - 1).ToString() : "?", Luid,
                DrivesDisplay ? "display" : "no display", SeenAsleep ? ", has slept" : "", Working ? "" : ", not working");
        }
    }

    internal sealed class GpuDevices : IDisposable
    {
        public const int Nvidia = 0x10DE, Amd = 0x1002, Intel = 0x8086;
        public const int D0 = 1, D1 = 2, D3 = 4;

        // How long after the last work seen on a GPU it still counts as in use, and how often a GPU
        // that is awake but idle (and able to sleep) is read. Windows waits a few seconds of idleness
        // before it switches a dGPU off; one read every 30 s leaves it those seconds. The hold, and how
        // long the engine counters are trusted without news, grow with the refresh interval: at a
        // 10 s refresh a sample is 10 s old before the next one comes.
        public const double BusyHoldSec = 5.0;
        public const double IdleReadSec = 30.0;
        private const double EngineTrustSec = 10.0;
        // The device list changes only when a GPU is added or removed (an eGPU, a driver reinstall),
        // or when work shows up on an adapter the list does not know (a driver restart gives it a
        // new LUID) - looked at again for that at most once a minute.
        private const double RescanSec = 300.0;
        private const double UnknownLuidRescanSec = 60.0;

        public const double Never = double.NegativeInfinity;

        // Seconds on a clock that only moves forward: the wall clock can be set back, and an interval
        // measured on it would then never end.
        internal static double Now() { return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency; }

        private static readonly Guid DisplayClass = new Guid("4d36e968-e325-11ce-bfc1-08002be10318");
        private static readonly DevEnum.DEVPROPKEY PowerData = new DevEnum.DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 32);
        private static readonly DevEnum.DEVPROPKEY BusNumber = new DevEnum.DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 23);
        private static readonly DevEnum.DEVPROPKEY Address = new DevEnum.DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 30);
        private static readonly DevEnum.DEVPROPKEY NodeStatus = new DevEnum.DEVPROPKEY("4340a6c5-93fa-4706-972c-7b648008a5a7", 2);
        private static readonly DevEnum.DEVPROPKEY ProblemCode = new DevEnum.DEVPROPKEY("4340a6c5-93fa-4706-972c-7b648008a5a7", 3);
        private static readonly DevEnum.DEVPROPKEY Children = new DevEnum.DEVPROPKEY("4340a6c5-93fa-4706-972c-7b648008a5a7", 9);
        // DEVPKEY_Gpu_Luid (ntddvdeo.h, Windows 10 2004 and later).
        private static readonly DevEnum.DEVPROPKEY GpuLuid = new DevEnum.DEVPROPKEY("60b193cb-5276-4d0f-96fc-f173abad3ec6", 2);
        private const int DN_STARTED = 0x8, DN_HAS_PROBLEM = 0x400;

        private List<GpuDevice> _list = new List<GpuDevice>();
        private IntPtr _set = SetupApi.Invalid;    // held open between listings: the devices' records
        private double _scanned = Never;
        private bool _rescanSoon;                  // a listing failed or a record vanished: try again next pass
        private bool _known;                       // a list was read at least once
        private int _generation;
        private int _pass;
        private readonly byte[] _buf = new byte[64];

        // Engine activity per adapter LUID, pushed in from MetricsSampler on the UI thread.
        private readonly object _busyLock = new object();
        private readonly Dictionary<long, double> _busy = new Dictionary<long, double>();
        private double _engineData = Never;
        private double _sampleSec = 1.0;
        // Busy adapters a listing could not place - software ones like the Basic Render Driver - so
        // their work does not set off a listing every minute.
        private readonly HashSet<long> _unplaced = new HashSet<long>();
        private double _luidScan = Never;

        // Tests replace the device list and how a device's power state is read (and then take
        // Started as it is set on the device), and can make the next listing fail.
        internal Func<GpuDevice, int> PowerOverride;
        internal bool FailListingForTest;
        private bool _fixed;

        // True once the device list has been read. Until then - and for good if SetupAPI refuses -
        // the readers fall back to their old, unchecked way, which is no worse than before; a later
        // listing that fails keeps the last good list.
        public bool Known { get { return _known; } }

        // Bumped whenever the set of devices (or one's LUID) changes, so a reader that caches its own
        // adapter list knows to list them again.
        public int Generation { get { return _generation; } }

        public List<GpuDevice> All { get { return _list; } }

        // Once per temperature pass: power states, and what each reader may do this time.
        public void Refresh(bool readSleeping)
        {
            double now = Now();
            _pass++;
            if (!_fixed && (_rescanSoon || now - _scanned >= RescanSec)) Rescan();
            if (!_fixed && UnplacedWork(now)) PlaceLuids(now);

            // Power, and whether each device is working at all. The status is read only for a device
            // that is not at full power (or was not working): disabled and broken ones sit in D3 too,
            // and they are not asleep - but a working GPU in D0 costs no second read.
            for (int i = 0; i < _list.Count; i++)
            {
                GpuDevice d = _list[i];
                if (d.Gone) continue;
                int p;
                if (PowerOverride != null) p = PowerOverride(d);
                else
                {
                    p = ReadPower(d);
                    if (p >= 0 && (p != D0 || !d.Started)) d.Started = ReadStarted(d, ref p);
                }
                if (p < 0) { d.Gone = true; _rescanSoon = true; continue; }
                d.Power = p;
                if (d.Started && d.IsAsleep) d.SeenAsleep = true;
            }

            int working = 0;
            for (int i = 0; i < _list.Count; i++) if (_list[i].Working) working++;

            double trust, hold;
            bool engines;
            lock (_busyLock)
            {
                trust = Math.Max(EngineTrustSec, 3 * _sampleSec);
                hold = Math.Max(BusyHoldSec, 2 * _sampleSec + 1);
                engines = now - _engineData < trust;
            }
            for (int i = 0; i < _list.Count; i++)
            {
                GpuDevice d = _list[i];
                if (!d.Working) { d.Decision = GpuRead.Absent; continue; }
                if (working <= 1)
                {
                    // The only GPU: exactly as before (see the top).
                    d.Decision = GpuRead.Read;
                }
                else
                {
                    bool busyKnown = engines && d.Luid != 0;
                    bool busy = false;
                    if (busyKnown)
                    {
                        double b;
                        lock (_busyLock) busy = _busy.TryGetValue(d.Luid, out b) && now - b < hold;
                    }
                    // The pace counts every time it was asked, not only the answers: a GPU that never
                    // gives a temperature must not be asked every pass for that reason.
                    d.Decision = Decide(d.Power, readSleeping, d.CanSleep, busyKnown, busy, now - d.LastAsked);
                }
                if (d.Decision == GpuRead.Read) d.LastAsked = now;
            }
        }

        // The whole decision for one working GPU among several, kept pure so it can be tested
        // without the hardware.
        //   power        DEVICE_POWER_STATE as Windows records it (0 = unknown)
        //   readSleeping the user's "wake it to read it" (Settings -> Temperatures)
        //   canSleep     the GPU has slept this session, or drives no display (so it is a GPU that may)
        //   busyKnown    engine counters are flowing and the GPU's LUID is known
        //   busy         ... and something ran on it within the hold
        internal static GpuRead Decide(int power, bool readSleeping, bool canSleep, bool busyKnown, bool busy,
            double secSinceAsked)
        {
            if (readSleeping) return GpuRead.Read;
            if (power >= D1) return GpuRead.Asleep;
            // Awake, or no record to go by (which is how it was before any of this): a GPU that
            // cannot sleep, or whose activity cannot be seen, is read as it always was.
            if (!canSleep || !busyKnown || busy) return GpuRead.Read;
            return secSinceAsked >= IdleReadSec ? GpuRead.Read : GpuRead.Rest;
        }

        // Any GPU of that maker in the list, working or not. This, not Count, decides whether a reader
        // goes by the list: a disabled card, or one whose record has just vanished, must not send it
        // back to its old way of asking every GPU it finds.
        public bool Listed(int vendor)
        {
            for (int i = 0; i < _list.Count; i++) if (_list[i].Vendor == vendor) return true;
            return false;
        }

        // How many of that maker's GPUs are working.
        public int Count(int vendor)
        {
            int n = 0;
            for (int i = 0; i < _list.Count; i++) if (_list[i].Vendor == vendor && _list[i].Working) n++;
            return n;
        }

        // A reader that found a GPU it cannot match to a device may read it only when no working GPU
        // of that maker is being left alone this pass: it might be the one asleep.
        public bool AllRead(int vendor)
        {
            for (int i = 0; i < _list.Count; i++)
            {
                GpuDevice d = _list[i];
                if (d.Vendor == vendor && d.Decision != GpuRead.Read && d.Decision != GpuRead.Absent) return false;
            }
            return true;
        }

        // Whether any GPU of that maker is to be read this pass (so its library is needed at all).
        public bool AnyRead(int vendor)
        {
            for (int i = 0; i < _list.Count; i++)
                if (_list[i].Vendor == vendor && _list[i].Decision == GpuRead.Read) return true;
            return false;
        }

        // For a reader holding its own handle to a GPU: may it ask it this pass? A handle that could
        // not be matched to a device is asked only while every GPU of that maker may be.
        public bool MayRead(int vendor, GpuDevice d)
        {
            return d != null ? d.Decision == GpuRead.Read : AllRead(vendor);
        }

        // The hottest last reading of that maker's GPUs that are resting this pass (awake but idle,
        // read again later); double.MinValue when there is none. Never older than two of those reads:
        // a GPU that has stopped answering has no reading, not an old one.
        public double RestingBest(int vendor)
        {
            double best = double.MinValue;
            double now = Now();
            for (int i = 0; i < _list.Count; i++)
            {
                GpuDevice d = _list[i];
                if (d.Vendor != vendor || d.Decision != GpuRead.Rest || !d.HasLast) continue;
                if (now - d.LastRead > 2 * IdleReadSec + 5) continue;
                if (d.LastC > best) best = d.LastC;
            }
            return best;
        }

        public GpuDevice ByLocation(int vendor, int bus, int dev, int fn)
        {
            for (int i = 0; i < _list.Count; i++)
            {
                GpuDevice d = _list[i];
                if (d.Vendor == vendor && d.Bus == bus && d.Dev == dev && d.Fn == fn) return d;
            }
            return null;
        }

        public GpuDevice ByLuid(long luid)
        {
            if (luid == 0) return null;
            for (int i = 0; i < _list.Count; i++) if (_list[i].Luid == luid) return _list[i];
            return null;
        }

        // The one working GPU of that maker, or null when there is not exactly one.
        public GpuDevice Only(int vendor)
        {
            GpuDevice only = null;
            for (int i = 0; i < _list.Count; i++)
            {
                GpuDevice d = _list[i];
                if (d.Vendor != vendor || !d.Working) continue;
                if (only != null) return null;
                only = d;
            }
            return only;
        }

        // A reading taken from this GPU, kept for its Rest passes. AMD's library lists one GPU once
        // per display output, so within a pass the hottest answer stands.
        public void Got(GpuDevice d, double celsius)
        {
            if (d == null) return;
            if (!d.HasLast || d.LastPass != _pass || celsius > d.LastC) d.LastC = celsius;
            d.HasLast = true;
            d.LastPass = _pass;
            d.LastRead = Now();
        }

        // A card's draw read this pass, likewise: several answers for one GPU in a pass (ADL's display
        // outputs) are the one card, and the largest stands.
        public void GotWatts(GpuDevice d, double watts)
        {
            if (d == null || !(watts > 0)) return;
            if (!d.HasLastW || d.LastWPass != _pass || watts > d.LastW) d.LastW = watts;
            d.HasLastW = true;
            d.LastWPass = _pass;
            d.LastWRead = Now();
        }

        // What that maker's cards draw this pass, added up - each is a card of its own: those read in
        // this pass, and those resting with a reading no older than RestingBest allows a temperature.
        // A GPU asleep, or one that did not answer, adds nothing, not 0: with no card in it, any is
        // false and there is no figure at all.
        public double PassWatts(int vendor, out bool any)
        {
            any = false;
            double sum = 0, now = Now();
            for (int i = 0; i < _list.Count; i++)
            {
                GpuDevice d = _list[i];
                if (d.Vendor != vendor || !d.HasLastW) continue;
                bool fresh = d.Decision == GpuRead.Read && d.LastWPass == _pass;
                bool resting = d.Decision == GpuRead.Rest && now - d.LastWRead <= 2 * IdleReadSec + 5;
                if (!fresh && !resting) continue;
                sum += d.LastW;
                any = true;
            }
            return sum;
        }

        // Pushed in from MetricsSampler with every sample whose engine counters it could read: the
        // adapters something ran on, and how far apart its samples are. An empty list still counts -
        // it says the counters are there and nothing is busy.
        public void NoteBusy(List<long> luids, double sampleSec)
        {
            double now = Now();
            lock (_busyLock)
            {
                _engineData = now;
                if (sampleSec > 0) _sampleSec = sampleSec;
                for (int i = 0; i < luids.Count; i++) _busy[luids[i]] = now;
            }
        }

        // Work on an adapter the list does not know, and no listing for it in the last minute.
        private bool UnplacedWork(double now)
        {
            if (now - _luidScan < UnknownLuidRescanSec) return false;
            lock (_busyLock)
            {
                double hold = Math.Max(BusyHoldSec, 2 * _sampleSec + 1);
                foreach (KeyValuePair<long, double> b in _busy)
                    if (now - b.Value < hold && !_unplaced.Contains(b.Key) && ByLuid(b.Key) == null) return true;
            }
            return false;
        }

        private void PlaceLuids(double now)
        {
            _luidScan = now;
            Rescan();
            lock (_busyLock)
            {
                if (_unplaced.Count > 64) _unplaced.Clear();
                foreach (KeyValuePair<long, double> b in _busy)
                    if (ByLuid(b.Key) == null) _unplaced.Add(b.Key);
            }
        }

        // ---------- the device list ----------

        // A listing that fails keeps the list there was (and is tried again next pass): one bad
        // moment of SetupAPI must not turn the protection off for five minutes.
        public void Rescan()
        {
            _scanned = Now();
            _rescanSoon = false;
            if (!DevEnum.Usable) return;   // a planted setupapi.dll: never a list, and the old way
            IntPtr set = SetupApi.Invalid;
            try
            {
                Guid cls = DisplayClass;
                if (!FailListingForTest) set = SetupApi.SetupDiGetClassDevsW(ref cls, "PCI", IntPtr.Zero, SetupApi.DIGCF_PRESENT);
                if (set == SetupApi.Invalid) { _rescanSoon = true; return; }
                List<GpuDevice> next = new List<GpuDevice>();
                StringBuilder sb = new StringBuilder(512);
                for (int i = 0; ; i++)
                {
                    DevEnum.SP_DEVINFO_DATA d = new DevEnum.SP_DEVINFO_DATA();
                    d.cbSize = Marshal.SizeOf(d);
                    if (!SetupApi.SetupDiEnumDeviceInfo(set, i, ref d)) break;
                    int req;
                    if (!SetupApi.SetupDiGetDeviceInstanceIdW(set, ref d, sb, sb.Capacity, out req)) continue;
                    GpuDevice g = Describe(set, ref d, sb.ToString());
                    if (g != null) next.Add(g);
                }
                CloseSet();
                _set = set;
                set = SetupApi.Invalid;
                SetList(next);
                _known = true;
            }
            catch (Exception ex) { Log.Write("GPU device list", ex); _rescanSoon = true; }
            finally
            {
                if (set != SetupApi.Invalid) { try { SetupApi.SetupDiDestroyDeviceInfoList(set); } catch { } }
            }
        }

        // Keeps what was learned about a GPU (has it slept, its last reading) across a listing.
        private void SetList(List<GpuDevice> next)
        {
            bool same = next.Count == _list.Count;
            for (int i = 0; i < next.Count; i++)
            {
                GpuDevice old = null;
                for (int j = 0; j < _list.Count; j++)
                    if (_list[j].InstanceId == next[i].InstanceId) { old = _list[j]; break; }
                if (old == null || old.Luid != next[i].Luid || old.Bus != next[i].Bus) same = false;
                if (old == null) continue;
                next[i].SeenAsleep = old.SeenAsleep;
                next[i].HasLast = old.HasLast;
                next[i].LastC = old.LastC;
                next[i].LastRead = old.LastRead;
                next[i].LastAsked = old.LastAsked;
                next[i].LastPass = old.LastPass;
                next[i].HasLastW = old.HasLastW;
                next[i].LastW = old.LastW;
                next[i].LastWRead = old.LastWRead;
                next[i].LastWPass = old.LastWPass;
                next[i].Decision = old.Decision;
                next[i].Power = old.Power;
            }
            if (!same) _generation++;
            _list = next;
        }

        // For tests: a fixed list, never listed again.
        internal void UseForTest(params GpuDevice[] devices)
        {
            _fixed = true;
            _known = true;
            CloseSet();
            _list = new List<GpuDevice>(devices);
            _generation++;
        }

        private static GpuDevice Describe(IntPtr set, ref DevEnum.SP_DEVINFO_DATA d, string id)
        {
            GpuDevice g = new GpuDevice();
            g.InstanceId = id;
            g.Info = d;
            g.Vendor = VendorOf(id);
            if (g.Vendor <= 0) return null;

            byte[] b = DevEnum.Prop(set, ref d, BusNumber);
            byte[] a = DevEnum.Prop(set, ref d, Address);
            if (b != null && b.Length >= 4 && a != null && a.Length >= 4)
            {
                // For PCI the address is (device << 16) | function.
                int addr = BitConverter.ToInt32(a, 0);
                g.Bus = BitConverter.ToInt32(b, 0);
                g.Dev = (addr >> 16) & 0xFFFF;
                g.Fn = addr & 0xFFFF;
            }
            byte[] l = DevEnum.Prop(set, ref d, GpuLuid);
            if (l != null && l.Length >= 8) g.Luid = BitConverter.ToInt64(l, 0);
            g.DrivesDisplay = HasDisplayChild(DevEnum.Prop(set, ref d, Children));
            byte[] st = DevEnum.Prop(set, ref d, NodeStatus);
            byte[] pc = DevEnum.Prop(set, ref d, ProblemCode);
            g.Started = IsStarted(st != null && st.Length >= 4 ? BitConverter.ToInt32(st, 0) : -1,
                pc != null && pc.Length >= 4 ? BitConverter.ToInt32(pc, 0) : 0);
            g.Library = LibraryPresent(g.Vendor);
            return g;
        }

        // DN_STARTED and no problem: the driver is running. -1 = no status to go by, which counts as
        // working (as everything did before this check existed).
        internal static bool IsStarted(int status, int problem)
        {
            if (problem != 0) return false;
            if (status == -1) return true;
            return (status & DN_STARTED) != 0 && (status & DN_HAS_PROBLEM) == 0;
        }

        // PCI\VEN_10DE&DEV_25A2&... -> 0x10DE
        internal static int VendorOf(string instanceId)
        {
            string up = (instanceId ?? "").ToUpperInvariant();
            int v = up.IndexOf("VEN_", StringComparison.Ordinal);
            if (v < 0 || v + 8 > up.Length) return -1;
            int r;
            return int.TryParse(up.Substring(v + 4, 4), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out r) ? r : -1;
        }

        // A REG_MULTI_SZ of child instance IDs; a monitor is DISPLAY\<model>\...
        internal static bool HasDisplayChild(byte[] multiSz)
        {
            if (multiSz == null) return false;
            foreach (string s in Encoding.Unicode.GetString(multiSz).Split('\0'))
                if (s.StartsWith(@"DISPLAY\", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // DEVICE_POWER_STATE out of the device's CM_POWER_DATA (PD_MostRecentPowerState, the second
        // DWORD); 0 when Windows keeps none, -1 when the record is gone. Into a reused buffer: this
        // runs every pass.
        private int ReadPower(GpuDevice g)
        {
            int req;
            if (!ReadProp(g, PowerData, out req)) return req;
            if (req < 8) return 0;
            int state = BitConverter.ToInt32(_buf, 4);
            return state >= 0 && state <= 4 ? state : 0;
        }

        // Whether the device's driver is running; sets power to -1 when its record is gone.
        private bool ReadStarted(GpuDevice g, ref int power)
        {
            int req;
            if (!ReadProp(g, NodeStatus, out req))
            {
                if (req < 0) power = -1;
                return g.Started;   // no answer: keep what the listing said
            }
            return req >= 4 && IsStarted(BitConverter.ToInt32(_buf, 0), 0);
        }

        // One property into _buf; false with req -1 when the record is gone, 0 for anything else.
        private bool ReadProp(GpuDevice g, DevEnum.DEVPROPKEY key, out int req)
        {
            req = 0;
            if (_set == SetupApi.Invalid) return false;
            int type;
            if (SetupApi.SetupDiGetDevicePropertyW(_set, ref g.Info, ref key, out type, _buf, _buf.Length, out req, 0))
                return true;
            req = Marshal.GetLastWin32Error() == SetupApi.ErrorNoSuchDevinst ? -1 : 0;
            return false;
        }

        // How many graphics devices are working on this PC now. Settings offers the option about a
        // sleeping one only where there are two.
        internal static int CountWorking()
        {
            GpuDevices g = new GpuDevices();
            try
            {
                g.Rescan();
                int n = 0;
                foreach (GpuDevice d in g._list) if (d.Working) n++;
                return n;
            }
            finally { g.Dispose(); }
        }

        // Read-only power states of any present PCI devices, for the tests and the diagnostic mode.
        internal static List<KeyValuePair<string, int>> PciPowerStates()
        {
            List<KeyValuePair<string, int>> list = new List<KeyValuePair<string, int>>();
            DevEnum.Nodes("PCI", delegate(IntPtr set, ref DevEnum.SP_DEVINFO_DATA d, string id)
            {
                byte[] p = DevEnum.Prop(set, ref d, PowerData);
                int state = p != null && p.Length >= 8 ? BitConverter.ToInt32(p, 4) : 0;
                list.Add(new KeyValuePair<string, int>(id, state));
            });
            return list;
        }

        // Is a maker's library there to be used? Without it a sleeping GPU of that maker could not
        // have been read anyway, so there is nothing to show as asleep.
        internal static bool LibraryPresent(int vendor)
        {
            string dll = vendor == Nvidia ? "nvml.dll" : vendor == Amd ? "atiadlxx.dll" : vendor == Intel ? "ControlLib.dll" : null;
            if (dll == null || NativeGuard.Blocked(dll)) return false;
            try { return File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), dll)); }
            catch { return false; }
        }

        private void CloseSet()
        {
            if (_set != SetupApi.Invalid)
            {
                try { SetupApi.SetupDiDestroyDeviceInfoList(_set); } catch { }
                _set = SetupApi.Invalid;
            }
        }

        public void Dispose() { CloseSet(); }
    }

    // The few SetupAPI calls the GPU list needs that DevEnum does not offer: a class enumeration
    // held open between passes, so reading a device's power state is one call and no allocation.
    internal static class SetupApi
    {
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr SetupDiGetClassDevsW(ref Guid cls, string enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        internal static extern bool SetupDiEnumDeviceInfo(IntPtr set, int idx, ref DevEnum.SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref DevEnum.SP_DEVINFO_DATA data, StringBuilder id, int size, out int req);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref DevEnum.SP_DEVINFO_DATA data, ref DevEnum.DEVPROPKEY key,
            out int type, byte[] buf, int size, out int req, int flags);
        [DllImport("setupapi.dll")]
        internal static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        internal const int DIGCF_PRESENT = 2;
        internal const int ErrorNoSuchDevinst = unchecked((int)0xE000020B);
        internal static readonly IntPtr Invalid = new IntPtr(-1);
    }
}
