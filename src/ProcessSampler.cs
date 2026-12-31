using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LoadView
{
    internal struct ProcEntry
    {
        public string Name;
        public double Value; // CPU or GPU percent, RAM bytes, or disk or network bytes per second
        public double Up;    // TOP NET only: the part of Value that was sent
        public int Count;    // how many processes the line adds up
        public bool Aggregate; // not one app: the Windows line, Compressed memory
    }

    // What TOP VRAM can show on this computer (see ProcessSampler.SampleVram). Unknown until the first
    // read; None when Windows has no GPU memory counters or no process holds any.
    internal enum VramKind { Unknown, None, Dedicated, Shared, Mixed }

    // Background sampler for the top processes by CPU, RAM and disk, aggregated by process
    // name - or by app, and with Windows as one line in the memory lists (see AppGroups). Runs off
    // the UI thread. CPU% is the delta of the process's CPU time over wall-time, normalized across all
    // cores, so the figures sum toward the overall CPU usage.
    //
    // Everything comes from one call per pass, NtQuerySystemInformation(SystemProcessInformation):
    // the list .NET's own Process class and Task Manager are built from. It covers every process,
    // including the ones a user cannot open (the services, the antivirus), with no handle to any of
    // them. Up to 4.1 each process was opened twice a pass instead, which for the ~270 a user may not
    // open meant an exception each time - most of the old cost - and left those processes out of TOP
    // CPU and TOP DISK altogether.
    //
    // RAM is the private working set: the memory only that process uses, what Task Manager's Memory
    // column shows. The full working set (4.1) also counts the shared pages - the same DLLs in every
    // process - once per process, which added up over a group made, say, Windows' 200 processes look
    // five times their size.
    //
    // Disk is each process's own read + write traffic, the same figure GetProcessIoCounters and
    // Process Explorer give. It is what the process asked to read and write, so a file served from
    // the cache counts too, and so does I/O to devices other than disks; network traffic mostly does
    // not (sockets go through "other" I/O). Close to Task Manager's per-process Disk column, not
    // identical to it.
    internal sealed class ProcessSampler : IDisposable
    {
        // The lists keep this many; the overlay shows as many of them as the user asked for.
        public const int MaxRows = 15;

        // Set by the overlay from the settings and read at the start of each pass. With both
        // groupings off - as a new sampler starts - the lists are what they always were: one line
        // per exe name.
        public volatile bool ByApp;
        public volatile bool WindowsAsOne;
        // TOP VRAM reads the GPU memory counters, and only while the list is shown.
        public volatile bool WantVram;

        [DllImport("ntdll.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returnLength);
        private const int SystemProcessInformation = 5;
        private const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);

        // SYSTEM_PROCESS_INFORMATION on x64, the fields used. The layout is the one in winternl.h
        // (where the first ones are "Reserved1[48]" and the I/O counters "Reserved7[6]"), in .NET's
        // own reader of it, and named in full in System Informer's phnt headers (ntexapi.h); it has
        // not changed since Windows 7. LoadView is built for x64 only (build.ps1), so 32-bit offsets
        // are never needed.
        private const int OffNext = 0x00;               // ULONG NextEntryOffset
        private const int OffPrivateWs = 0x08;          // LARGE_INTEGER WorkingSetPrivateSize
        private const int OffCreateTime = 0x20;         // LARGE_INTEGER CreateTime
        private const int OffUserTime = 0x28;           // LARGE_INTEGER UserTime
        private const int OffKernelTime = 0x30;         // LARGE_INTEGER KernelTime
        private const int OffNameLength = 0x38;         // UNICODE_STRING ImageName: USHORT Length (bytes)
        private const int OffNameBuffer = 0x40;         //                           PWSTR Buffer
        private const int OffPid = 0x50;                // HANDLE UniqueProcessId
        private const int OffParent = 0x58;             // HANDLE InheritedFromUniqueProcessId
        private const int OffWorkingSet = 0x90;         // SIZE_T WorkingSetSize
        private const int OffReadBytes = 0xE8;          // LARGE_INTEGER ReadTransferCount
        private const int OffWriteBytes = 0xF0;         // LARGE_INTEGER WriteTransferCount
        private const int EntrySize = 0x100;            // the fixed part, before the threads

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")]
        private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual,
                ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        private readonly object _lock = new object();
        private ProcEntry[] _topCpu = new ProcEntry[0];
        private ProcEntry[] _topRam = new ProcEntry[0];
        private ProcEntry[] _topDisk = new ProcEntry[0];
        private ProcEntry[] _topVram = new ProcEntry[0];
        private VramKind _vramKind = VramKind.Unknown;
        // What each running process is counted as, by process ID, and how lines are named - for the
        // lists made from readings gathered elsewhere (GPU use, network), which are put together on
        // the UI thread. Names those lists need and the sampler has not read yet are asked for here.
        private Dictionary<int, Who> _who = new Dictionary<int, Who>();
        private Namer _namer = new Namer(false, false, null);
        private HashSet<string> _wanted = new HashSet<string>(StringComparer.Ordinal);

        private readonly Thread _thread;
        private volatile bool _stop;
        // Set by SetWanted on a change and by Dispose: the thread acts on it at once.
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);

        // Whether anything uses the lists (see SetWanted), and how far apart the passes are. A new
        // sampler works as it always did: every 2 s.
        private volatile bool _active = true;
        private volatile int _periodMs = 2000;
        // The shortest period; and the gap after a pass that had nothing to measure CPU and disk against
        // (the first, or the first after a pause), so that those two lists come a second later rather than
        // a whole period. Tests make both shorter.
        internal int MinPeriodMs = 2000;
        internal int FirstGapMs = 1000;
        // Passes made, for the checks.
        internal int Passes;
        // Passes after a start or a pause still to announce (see Fresh).
        private int _freshLeft = 2;

        // The sampler thread's own state.
        private IntPtr _buf;
        private int _bufSize;
        private Dictionary<int, ProcNode> _nodes = new Dictionary<int, ProcNode>();
        private Dictionary<int, long> _prevCpu = new Dictionary<int, long>();
        private Dictionary<int, ulong> _prevIo = new Dictionary<int, ulong>();
        private DateTime _prevTime = DateTime.MinValue;
        private readonly FriendlyNames _friendly = new FriendlyNames();
        private Dictionary<string, string> _labels = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly StringBuilder _pathBuf = new StringBuilder(1024);
        private double _alone = -1;
        private PdhQuery _vramQ;
        private IntPtr _vramDedicated, _vramShared;
        // Adapters seen with dedicated memory in use (by their "luid_..._phys_N" part): those are
        // listed by dedicated memory from then on, the others by shared.
        private readonly HashSet<string> _dedicatedAdapters = new HashSet<string>(StringComparer.Ordinal);

        public ProcessSampler() : this(true) { }

        // Tests make one that waits for Start, to set its timing first.
        internal ProcessSampler(bool start)
        {
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "LoadView.Procs";
            if (start) _thread.Start();
        }

        internal void Start() { _thread.Start(); }

        public ProcEntry[] TopCpu() { lock (_lock) { return _topCpu; } }
        public ProcEntry[] TopRam() { lock (_lock) { return _topRam; } }
        public ProcEntry[] TopDisk() { lock (_lock) { return _topDisk; } }
        public ProcEntry[] TopVram() { lock (_lock) { return _topVram; } }
        public VramKind Vram { get { lock (_lock) { return _vramKind; } } }

        // Per-process values gathered elsewhere (GPU use, from the GPU counters the graph already
        // reads), turned into a top list the same way as the others. Processes started since the
        // last pass are not known yet and wait for the next one - a refresh interval, two seconds at
        // the least.
        public ProcEntry[] TopByPid(Dictionary<int, double> byPid, double cap)
        {
            Dictionary<int, Who> who;
            Namer namer;
            lock (_lock) { who = _who; namer = _namer; }
            List<Line> lines = TopLines(byPid, who, false, cap, 0);
            AskForNames(lines, namer);
            return Entries(lines, namer);
        }

        // TOP NET: received and sent bytes per second by process ID, from the helper (see NetTrace),
        // added up like the other lists. Value is the total, Up the sent part of it.
        public ProcEntry[] TopNet(Dictionary<int, double[]> byPid)
        {
            if (byPid == null) return new ProcEntry[0];
            Dictionary<int, Who> who;
            Namer namer;
            lock (_lock) { who = _who; namer = _namer; }
            Dictionary<string, Line> lines = new Dictionary<string, Line>(StringComparer.Ordinal);
            foreach (KeyValuePair<int, double[]> kv in byPid)
            {
                Who w;
                if (kv.Value == null || kv.Value.Length < 2 || !who.TryGetValue(kv.Key, out w)) continue;
                Line l = Add(lines, w.Key, kv.Value[0] + kv.Value[1]);
                l.Up += kv.Value[1];
            }
            // Lines without any traffic are left out, as they always were.
            List<Line> top = new List<Line>();
            foreach (Line l in lines.Values) if (l.Value > 0) top.Add(l);
            top = Largest(top);
            AskForNames(top, namer);
            return Entries(top, namer);
        }

        // Names a list on the UI thread needed and did not have: read on the sampler's next pass.
        private void AskForNames(List<Line> lines, Namer namer)
        {
            if (!namer.ByApp) return;
            foreach (Line l in lines)
                if (!namer.Known(l.Key)) lock (_lock) _wanted.Add(l.Key);
        }

        // From the overlay, whenever what it shows changes (see OverlayForm.SamplingFor): whether anything
        // uses the lists - a TOP list on the overlay while it is up, or the history's busiest apps - and the
        // refresh interval. A pass costs ~10 ms of CPU and ~150 KB of garbage, so it runs as often as the
        // lists are refreshed (every 2 s at the most) and not at all while nothing uses them; the next one
        // comes at once when something does again.
        public void SetWanted(bool wanted, int refreshMs)
        {
            int period = Math.Max(MinPeriodMs, Math.Min(refreshMs, 60000));
            bool changed = wanted != _active || period != _periodMs;
            _periodMs = period;
            _active = wanted;
            // TOP VRAM switched off: its list goes now, as a pass would take it away, so that a pause does not
            // keep it to be shown stale when it is switched on again.
            if (!WantVram) lock (_lock) { _topVram = new ProcEntry[0]; _vramKind = VramKind.Unknown; }
            if (changed) Signal();
        }

        // After Dispose the event is gone, and a late change has nothing to wake.
        private void Signal()
        {
            try { _wake.Set(); }
            catch (ObjectDisposedException) { }
        }

        // Raised on the sampler's thread after the first two passes once it starts or comes back from a pause
        // - the lists afresh, then the first CPU and disk figures - so that a list just shown again is filled
        // when they come rather than at the next refresh (see OverlayForm.OnListsFresh).
        public event EventHandler Fresh;

        public bool Wanted { get { return _active; } }
        public int PeriodMs { get { return _periodMs; } }

        private void Loop()
        {
            bool paused = false;
            while (!_stop)
            {
                if (!_active)
                {
                    if (!paused) { paused = true; Pause(); _freshLeft = 2; }
                    _wake.WaitOne();
                    continue;
                }
                paused = false;
                bool first = _prevTime == DateTime.MinValue;
                try { Sample(); } catch { }
                Passes++;
                if (_freshLeft > 0)
                {
                    _freshLeft--;
                    EventHandler fresh = Fresh;
                    if (fresh != null)
                    {
                        try { fresh(this, EventArgs.Empty); }
                        catch (Exception ex) { Log.Write("process lists read", ex); }
                    }
                }
                _wake.WaitOne(first ? Math.Min(FirstGapMs, _periodMs) : _periodMs);
            }
            // The query and the buffer belong to this thread.
            CloseVram();
            if (_buf != IntPtr.Zero) { Marshal.FreeHGlobal(_buf); _buf = IntPtr.Zero; }
        }

        // Nothing uses the lists. TOP CPU and TOP DISK go, and so does what CPU and disk were measured
        // against: they are rates over the time between two passes, which a pause has no figure for, and the
        // pass after a pause starts afresh, like the first one. The levels stay until the next pass, which
        // comes the moment anything shows them again (see Fresh): TOP RAM, TOP VRAM's list and kind (a kind
        // not known yet would take its section off the overlay and put it back), and the process map TOP GPU
        // and TOP NET name their processes from. The GPU memory query is closed meanwhile.
        private void Pause()
        {
            _prevCpu = new Dictionary<int, long>();
            _prevIo = new Dictionary<int, ulong>();
            _prevTime = DateTime.MinValue;
            CloseVram();
            ProcEntry[] none = new ProcEntry[0];
            lock (_lock)
            {
                _topCpu = none;
                _topDisk = none;
            }
        }

        private void Sample()
        {
            bool byApp = ByApp, winOne = WindowsAsOne;
            if (_alone < 0) _alone = AppGroups.AloneBytes(TotalRam());
            int length;
            if (!Snapshot(ref _buf, ref _bufSize, out length)) return;

            Dictionary<int, ProcNode> nodes = new Dictionary<int, ProcNode>(_nodes.Count + 32);
            Dictionary<int, double> ram = new Dictionary<int, double>(_nodes.Count + 32);
            Dictionary<int, long> curCpu = new Dictionary<int, long>(_nodes.Count + 32);
            Dictionary<int, ulong> curIo = new Dictionary<int, ulong>(_nodes.Count + 32);
            long at = 0;
            while (at + EntrySize <= length)
            {
                IntPtr e = new IntPtr(_buf.ToInt64() + at);
                ProcRecord r = Read(e);
                // The idle process is not a program: its "CPU time" is the time nothing ran.
                if (r.Pid != 0)
                {
                    ProcNode n;
                    // The node from the last pass only while it is the same process: an ID that now
                    // belongs to a newer one has a different start time.
                    if (!_nodes.TryGetValue(r.Pid, out n) || n.Created != r.Created)
                    {
                        n = new ProcNode();
                        n.Pid = r.Pid;
                        n.Created = r.Created;
                        n.Parent = r.Parent;
                        n.Name = ShortName(ImageName(e));
                    }
                    nodes[r.Pid] = n;
                    ram[r.Pid] = r.PrivateWs;
                    curCpu[r.Pid] = r.Cpu;
                    curIo[r.Pid] = r.Io;
                }
                if (r.Next <= 0) break;
                at += r.Next;
            }

            // Where the processes named like Windows' own run from: read once per process, and only
            // while Windows as one line needs it.
            if (winOne)
                foreach (ProcNode n in nodes.Values)
                    if (!n.PathAsked && AppGroups.IsWindowsName(n.Name)) EnsurePath(n);
            Dictionary<int, Who> who = AppGroups.Classify(nodes, byApp, winOne);

            DateTime now = DateTime.UtcNow;
            double wallMs = (_prevTime == DateTime.MinValue) ? 0 : (now - _prevTime).TotalMilliseconds;
            int cores = Environment.ProcessorCount; if (cores < 1) cores = 1;

            // Deltas only between two looks at the same process: an ID that now belongs to a newer one
            // has nothing to subtract from.
            Dictionary<int, double> cpu = new Dictionary<int, double>(curCpu.Count);
            Dictionary<int, double> disk = new Dictionary<int, double>(curIo.Count);
            if (wallMs > 0)
            {
                foreach (KeyValuePair<int, long> kv in curCpu)
                {
                    long prev;
                    if (!_prevCpu.TryGetValue(kv.Key, out prev) || !SameAsBefore(kv.Key, nodes)) continue;
                    long deltaTicks = kv.Value - prev;
                    if (deltaTicks <= 0) continue;
                    double cpuMs = deltaTicks / 10000.0;             // 100 ns ticks -> ms
                    cpu[kv.Key] = cpuMs / (wallMs * cores) * 100.0;
                }
                foreach (KeyValuePair<int, ulong> kv in curIo)
                {
                    ulong prev;
                    if (!_prevIo.TryGetValue(kv.Key, out prev) || kv.Value <= prev || !SameAsBefore(kv.Key, nodes)) continue;
                    disk[kv.Key] = (kv.Value - prev) / (wallMs / 1000.0);
                }
            }

            List<Line> ramTop = TopLines(ram, who, true, double.MaxValue, _alone);
            List<Line> cpuTop = TopLines(cpu, who, false, double.MaxValue, 0);
            List<Line> diskTop = TopLines(disk, who, false, double.MaxValue, 0);
            List<Line> vramTop = null;   // null after a missed read: the list shown stays
            VramKind vram = VramKind.Unknown;
            bool wantVram = WantVram;
            if (wantVram) vramTop = SampleVram(who, out vram);
            else CloseVram();

            _nodes = nodes;
            _prevCpu = curCpu;
            _prevIo = curIo;
            _prevTime = now;

            // The apps' own names, for the lines that are about to be shown and the ones the UI thread
            // asked for - and only those.
            HashSet<string> wanted;
            lock (_lock) { wanted = _wanted; _wanted = new HashSet<string>(StringComparer.Ordinal); }
            Namer namer = byApp ? NameLines(who, wanted, winOne, ramTop, cpuTop, diskTop, vramTop) : new Namer(false, winOne, null);

            ProcEntry[] topRam = Entries(ramTop, namer);
            ProcEntry[] topCpu = Entries(cpuTop, namer);
            ProcEntry[] topDisk = Entries(diskTop, namer);
            ProcEntry[] topVram = !wantVram ? new ProcEntry[0] : vramTop != null ? Entries(vramTop, namer) : TopVram();

            lock (_lock)
            {
                _topRam = topRam;
                _topCpu = topCpu;
                _topDisk = topDisk;
                _topVram = topVram;
                _vramKind = vram;
                _who = who;
                _namer = namer;
            }
        }

        // The whole process list in one call, into a buffer kept from pass to pass. It grows when the
        // list does, with room to spare for the processes that start in between.
        private static bool Snapshot(ref IntPtr buf, ref int size, out int length)
        {
            length = 0;
            if (IntPtr.Size != 8) return false;   // the offsets above are x64's
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (buf == IntPtr.Zero)
                {
                    if (size < (1 << 20)) size = 1 << 20;
                    buf = Marshal.AllocHGlobal(size);
                }
                int need;
                int status = NtQuerySystemInformation(SystemProcessInformation, buf, size, out need);
                if (status == 0) { length = Math.Min(need > 0 ? need : size, size); return true; }
                if (status != STATUS_INFO_LENGTH_MISMATCH) return false;
                Marshal.FreeHGlobal(buf);
                buf = IntPtr.Zero;
                size = Math.Max(need, size) + (256 << 10);
            }
            return false;
        }

        // One process's entry, the fields the lists use.
        internal struct ProcRecord
        {
            public int Next, Pid, Parent;
            public long Created, Cpu, PrivateWs, WorkingSet;
            public ulong Io;
            public string Name;   // only filled by Records
        }

        private static ProcRecord Read(IntPtr e)
        {
            ProcRecord r = new ProcRecord();
            r.Next = Marshal.ReadInt32(e, OffNext);
            r.Pid = (int)Marshal.ReadInt64(e, OffPid);
            r.Parent = (int)Marshal.ReadInt64(e, OffParent);
            r.Created = Marshal.ReadInt64(e, OffCreateTime);
            r.Cpu = Marshal.ReadInt64(e, OffUserTime) + Marshal.ReadInt64(e, OffKernelTime);
            r.PrivateWs = Marshal.ReadInt64(e, OffPrivateWs);
            r.WorkingSet = Marshal.ReadInt64(e, OffWorkingSet);
            r.Io = (ulong)Marshal.ReadInt64(e, OffReadBytes) + (ulong)Marshal.ReadInt64(e, OffWriteBytes);
            return r;
        }

        // For the checks: every process as the sampler reads it, names included, from a call of its own.
        internal static List<ProcRecord> Records()
        {
            List<ProcRecord> all = new List<ProcRecord>();
            IntPtr buf = IntPtr.Zero;
            int size = 0, length;
            try
            {
                if (!Snapshot(ref buf, ref size, out length)) return all;
                long at = 0;
                while (at + EntrySize <= length)
                {
                    IntPtr e = new IntPtr(buf.ToInt64() + at);
                    ProcRecord r = Read(e);
                    r.Name = r.Pid == 0 ? "Idle" : ShortName(ImageName(e));
                    all.Add(r);
                    if (r.Next <= 0) break;
                    at += r.Next;
                }
            }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
            return all;
        }

        private static string ImageName(IntPtr entry)
        {
            int bytes = (ushort)Marshal.ReadInt16(entry, OffNameLength);
            IntPtr text = Marshal.ReadIntPtr(entry, OffNameBuffer);
            return bytes > 0 && text != IntPtr.Zero ? Marshal.PtrToStringUni(text, bytes / 2) : "";
        }

        // The name the way Process.ProcessName gives it: without ".exe" (and only that extension).
        internal static string ShortName(string image)
        {
            if (image == null) return "";
            int slash = image.LastIndexOf('\\');
            if (slash >= 0) image = image.Substring(slash + 1);
            return image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? image.Substring(0, image.Length - 4) : image;
        }

        private static double TotalRam()
        {
            MEMORYSTATUSEX m = new MEMORYSTATUSEX();
            m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            return GlobalMemoryStatusEx(ref m) ? m.ullTotalPhys : 0;
        }

        private bool SameAsBefore(int pid, Dictionary<int, ProcNode> nodes)
        {
            ProcNode was, now;
            return _nodes.TryGetValue(pid, out was) && nodes.TryGetValue(pid, out now) && was == now;
        }

        // The exe of a process, once: opened with limited query rights - granted for anything running
        // under the user's own account, elevated or not, and for protected processes such as the
        // antivirus, though not for other accounts' processes - and checked to still be the process
        // the list saw (same start time), so a reused ID cannot lend it someone else's exe.
        private void EnsurePath(ProcNode n)
        {
            if (n.PathAsked) return;
            n.PathAsked = true;
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, n.Pid);
            if (h == IntPtr.Zero) return;   // Opened stays false: another account's process
            try
            {
                n.Opened = true;
                long created, exit, kernel, user;
                if (!GetProcessTimes(h, out created, out exit, out kernel, out user) || created != n.Created) return;
                _pathBuf.Length = 0;
                int size = _pathBuf.Capacity;
                if (QueryFullProcessImageName(h, 0, _pathBuf, ref size) && size > 0) n.Path = _pathBuf.ToString();
            }
            finally { CloseHandle(h); }
        }

        // Reads the apps' own names for these keys (the most a pass allows, see FriendlyNames) and
        // returns the namer to name the lines with. The dictionary handed to the UI thread with the
        // last namer is never changed: new names go into a copy.
        private Namer NameLines(Dictionary<int, Who> who, HashSet<string> wanted, bool winOne, params List<Line>[] tops)
        {
            List<string> keys = new List<string>(wanted);
            foreach (List<Line> top in tops) if (top != null) foreach (Line l in top) keys.Add(l.Key);
            Dictionary<string, string> labels = _labels;
            bool copied = false;
            Dictionary<string, ProcNode> nodeOf = null;
            _friendly.NewPass();
            foreach (string key in keys)
            {
                if (key == AppGroups.WindowsKey || key == AppGroups.CompressionName || AppGroups.IsWindowsName(key)
                    || labels.ContainsKey(key)) continue;
                if (nodeOf == null)
                {
                    // One process per name to read the exe of - one that can still be asked.
                    nodeOf = new Dictionary<string, ProcNode>(StringComparer.Ordinal);
                    foreach (Who w in who.Values)
                    {
                        ProcNode have;
                        if (!nodeOf.TryGetValue(w.Key, out have) || (have.PathAsked && have.Path == null && !w.Node.PathAsked))
                            nodeOf[w.Key] = w.Node;
                    }
                }
                ProcNode n;
                if (!nodeOf.TryGetValue(key, out n)) continue;   // gone since
                EnsurePath(n);
                string label = _friendly.Label(n);
                if (label == null) continue;                     // this pass's reads are used up
                if (!copied)
                {
                    labels = labels.Count >= 1024 ? new Dictionary<string, string>(StringComparer.Ordinal)
                                                  : new Dictionary<string, string>(labels, StringComparer.Ordinal);
                    copied = true;
                }
                labels[key] = label;
            }
            _labels = labels;
            return new Namer(true, winOne, labels);
        }

        // TOP VRAM: the GPU memory each process holds, from the counters behind Task Manager's
        // "Dedicated GPU memory" and "Shared GPU memory" columns, which need no administrator. An
        // adapter with memory set aside for it - a graphics card's own, or the share a processor's
        // graphics reserves in the firmware - is listed by that dedicated memory, which is the scarce
        // one; an adapter without any (most processor graphics) by the main memory it shares. Which
        // is which is decided per adapter: a laptop with both adds up dedicated memory on one and
        // shared on the other, and says so. An adapter stays dedicated once seen so, so a graphics
        // card that sleeps when idle does not switch back and forth.
        private List<Line> SampleVram(Dictionary<int, Who> who, out VramKind kind)
        {
            if (_vramQ == null)
            {
                _vramQ = new PdhQuery();
                _vramDedicated = _vramQ.AddCounter(@"\GPU Process Memory(*)\Dedicated Usage");
                _vramShared = _vramQ.AddCounter(@"\GPU Process Memory(*)\Shared Usage");
            }
            kind = VramKind.None;
            if (_vramDedicated == IntPtr.Zero && _vramShared == IntPtr.Zero) return new List<Line>();
            if (!_vramQ.Collect())
            {
                lock (_lock) kind = _vramKind;   // a missed read: keep what is shown
                return null;
            }

            // Both counters have the same instances, one per process and adapter. Read and consumed
            // one at a time: ReadArray reuses its list.
            Dictionary<string, double[]> inst = new Dictionary<string, double[]>(StringComparer.Ordinal);
            foreach (NamedValue nv in _vramQ.ReadArray(_vramDedicated)) Slot(inst, nv.Name)[0] = nv.Value;
            foreach (NamedValue nv in _vramQ.ReadArray(_vramShared)) Slot(inst, nv.Name)[1] = nv.Value;

            Dictionary<int, double> byPid = new Dictionary<int, double>();
            bool anyDedicated = false, anyShared = false;
            foreach (KeyValuePair<string, double[]> kv in inst)
                if (kv.Value[0] > 0) { string a = Adapter(kv.Key); if (a != null) _dedicatedAdapters.Add(a); }
            foreach (KeyValuePair<string, double[]> kv in inst)
            {
                int pid = PidOf(kv.Key);
                string adapter = Adapter(kv.Key);
                if (pid <= 0 || adapter == null) continue;
                bool dedicated = _dedicatedAdapters.Contains(adapter);
                if (dedicated) anyDedicated = true; else anyShared = true;
                double v = dedicated ? kv.Value[0] : kv.Value[1];
                if (v <= 0) continue;
                double acc;
                byPid.TryGetValue(pid, out acc);
                byPid[pid] = acc + v;
            }
            // No process on any adapter (a virtual machine without a graphics driver, say): nothing to
            // list, and the section is better gone than empty.
            if (!anyDedicated && !anyShared) return new List<Line>();
            kind = anyDedicated && anyShared ? VramKind.Mixed : (anyDedicated ? VramKind.Dedicated : VramKind.Shared);
            return TopLines(byPid, who, true, double.MaxValue, _alone);
        }

        private static double[] Slot(Dictionary<string, double[]> inst, string name)
        {
            double[] s;
            if (!inst.TryGetValue(name ?? "", out s)) { s = new double[2]; inst[name ?? ""] = s; }
            return s;
        }

        private void CloseVram()
        {
            if (_vramQ == null) return;
            _vramQ.Dispose();
            _vramQ = null;
            _vramDedicated = _vramShared = IntPtr.Zero;
        }

        // "pid_960_luid_0x00000000_0x00013CF8_phys_0" -> 960; 0 when there is none.
        internal static int PidOf(string instance)
        {
            string s = instance ?? "";
            if (!s.StartsWith("pid_", StringComparison.Ordinal)) return 0;
            int pid = 0, p = 4;
            while (p < s.Length && p < 14 && s[p] >= '0' && s[p] <= '9') { pid = pid * 10 + (s[p] - '0'); p++; }
            return p == 4 ? 0 : pid;
        }

        // ... -> "luid_0x00000000_0x00013CF8_phys_0", the adapter; null when there is none.
        internal static string Adapter(string instance)
        {
            int i = (instance ?? "").IndexOf("_luid_", StringComparison.Ordinal);
            return i < 0 ? null : instance.Substring(i + 1);
        }

        // A line being added up: its key, its total, and how many processes are in it.
        internal sealed class Line
        {
            public string Key;
            public double Value, Up;
            public int Count;
        }

        private static Line Add(Dictionary<string, Line> lines, string key, double value)
        {
            Line l;
            if (!lines.TryGetValue(key, out l)) { l = new Line(); l.Key = key; lines[key] = l; }
            l.Value += value;
            l.Count++;
            return l;
        }

        // Values by process ID added up into lines by what each process is counted as, capped at cap
        // (100 % for GPU use), the largest MaxRows first. In the memory lists (mem) Windows' own
        // processes go into the Windows line - except one holding alone or more, which keeps its own
        // (see AppGroups.AloneBytes). Processes not known (yet) and zero values are left out.
        internal static List<Line> TopLines(Dictionary<int, double> byPid, Dictionary<int, Who> who, bool mem,
            double cap, double alone)
        {
            Dictionary<string, Line> lines = new Dictionary<string, Line>(StringComparer.Ordinal);
            foreach (KeyValuePair<int, double> kv in byPid)
            {
                Who w;
                if (kv.Value <= 0 || !who.TryGetValue(kv.Key, out w)) continue;
                string key = mem && w.Windows && kv.Value < alone ? AppGroups.WindowsKey : w.Key;
                Line l = Add(lines, key, kv.Value);
                if (l.Value > cap) l.Value = cap;
            }
            return Largest(new List<Line>(lines.Values));
        }

        private static List<Line> Largest(List<Line> list)
        {
            list.Sort(delegate(Line a, Line b) { return b.Value.CompareTo(a.Value); });
            if (list.Count > MaxRows) list = list.GetRange(0, MaxRows);
            return list;
        }

        internal static ProcEntry[] Entries(List<Line> lines, Namer namer)
        {
            if (lines == null) return new ProcEntry[0];
            ProcEntry[] r = new ProcEntry[lines.Count];
            for (int i = 0; i < lines.Count; i++)
            {
                r[i].Name = namer.Label(lines[i].Key);
                r[i].Value = lines[i].Value;
                r[i].Up = lines[i].Up;
                r[i].Count = lines[i].Count;
                r[i].Aggregate = namer.IsAggregate(lines[i].Key);
            }
            return r;
        }

        // For the checks: a whole list, named.
        internal static ProcEntry[] TopOf(Dictionary<int, double> byPid, Dictionary<int, Who> who, bool mem,
            double cap, double alone, Namer namer)
        {
            return Entries(TopLines(byPid, who, mem, cap, alone), namer);
        }

        public void Dispose()
        {
            _stop = true;
            Signal();
            try { if (_thread != null) _thread.Join(700); } catch { }   // a thread never started: nothing to wait for
            // The thread's event too, once nothing waits on it: a thread still in a pass keeps it.
            if (_thread == null || !_thread.IsAlive) { try { _wake.Dispose(); } catch { } }
        }
    }
}
