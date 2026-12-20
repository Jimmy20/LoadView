using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace LoadView
{
    internal struct ProcEntry
    {
        public string Name;
        public double Value; // CPU or GPU percent, RAM bytes, or disk or network bytes per second
        public double Up;    // TOP NET only: the part of Value that was sent
    }

    // Background sampler for the top processes by CPU, RAM and disk, aggregated by process
    // name. Runs off the UI thread (process enumeration is relatively expensive). CPU% is
    // the delta of TotalProcessorTime over wall-time, normalized across all cores, so the
    // figures sum toward the overall CPU usage.
    //
    // Disk is each process's own read + write traffic (GetProcessIoCounters), which needs no
    // administrator: the same figure Process Explorer calls I/O. It is what the process asked to
    // read and write, so a file served from the cache counts too, and so does I/O to devices other
    // than disks; network traffic mostly does not (sockets go through "other" I/O). Close to Task
    // Manager's per-process Disk column, not identical to it.
    internal sealed class ProcessSampler : IDisposable
    {
        // The lists keep this many; the overlay shows as many of them as the user asked for.
        public const int MaxRows = 15;

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")]
        private static extern bool GetProcessIoCounters(IntPtr process, out IO_COUNTERS counters);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        private readonly object _lock = new object();
        private ProcEntry[] _topCpu = new ProcEntry[0];
        private ProcEntry[] _topRam = new ProcEntry[0];
        private ProcEntry[] _topDisk = new ProcEntry[0];
        private Dictionary<int, string> _names = new Dictionary<int, string>();
        private Dictionary<int, ulong> _prevIo = new Dictionary<int, ulong>();

        private readonly Thread _thread;
        private volatile bool _stop;

        private Dictionary<int, long> _prevCpu = new Dictionary<int, long>();
        private DateTime _prevTime = DateTime.MinValue;

        public ProcessSampler()
        {
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "LoadView.Procs";
            _thread.Start();
        }

        public ProcEntry[] TopCpu() { lock (_lock) { return _topCpu; } }
        public ProcEntry[] TopRam() { lock (_lock) { return _topRam; } }
        public ProcEntry[] TopDisk() { lock (_lock) { return _topDisk; } }

        // Per-process values gathered elsewhere (GPU use, from the GPU counters the graph already
        // reads), turned into a top list by name the same way as the others. Processes started since
        // the last pass have no name yet and wait for the next one, two seconds at most.
        public ProcEntry[] TopByPid(Dictionary<int, double> byPid, double cap)
        {
            Dictionary<int, string> names;
            lock (_lock) { names = _names; }
            Dictionary<string, double> byName = new Dictionary<string, double>();
            foreach (KeyValuePair<int, double> kv in byPid)
            {
                string name;
                if (kv.Value <= 0 || !names.TryGetValue(kv.Key, out name)) continue;
                double acc;
                byName.TryGetValue(name, out acc);
                byName[name] = Math.Min(cap, acc + kv.Value);
            }
            return TopN(byName, MaxRows);
        }

        // TOP NET: received and sent bytes per second by process ID, from the helper (see NetTrace),
        // added up by name like the other lists. Value is the total, Up the sent part of it.
        public ProcEntry[] TopNet(Dictionary<int, double[]> byPid)
        {
            if (byPid == null) return new ProcEntry[0];
            Dictionary<int, string> names;
            lock (_lock) { names = _names; }
            Dictionary<string, double[]> byName = new Dictionary<string, double[]>();
            foreach (KeyValuePair<int, double[]> kv in byPid)
            {
                string name;
                if (kv.Value == null || kv.Value.Length < 2 || !names.TryGetValue(kv.Key, out name)) continue;
                double[] acc;
                if (!byName.TryGetValue(name, out acc)) { acc = new double[2]; byName[name] = acc; }
                acc[0] += kv.Value[0];
                acc[1] += kv.Value[1];
            }

            List<ProcEntry> list = new List<ProcEntry>();
            foreach (KeyValuePair<string, double[]> kv in byName)
            {
                ProcEntry e;
                e.Name = kv.Key;
                e.Value = kv.Value[0] + kv.Value[1];
                e.Up = kv.Value[1];
                if (e.Value > 0) list.Add(e);
            }
            list.Sort(delegate(ProcEntry a, ProcEntry b) { return b.Value.CompareTo(a.Value); });
            if (list.Count > MaxRows) list = list.GetRange(0, MaxRows);
            return list.ToArray();
        }

        private void Loop()
        {
            while (!_stop)
            {
                try { Sample(); } catch { }
                for (int i = 0; i < 20 && !_stop; i++) Thread.Sleep(100); // ~2 s
            }
        }

        private void Sample()
        {
            Dictionary<string, long> ramByName = new Dictionary<string, long>();
            Dictionary<int, long> curCpu = new Dictionary<int, long>();
            Dictionary<int, string> curName = new Dictionary<int, string>();
            Dictionary<int, ulong> curIo = new Dictionary<int, ulong>();

            Process[] procs = Process.GetProcesses();
            foreach (Process p in procs)
            {
                try
                {
                    int pid = p.Id;
                    string name = p.ProcessName;
                    long ws = p.WorkingSet64;
                    long acc;
                    ramByName.TryGetValue(name, out acc);
                    ramByName[name] = acc + ws;

                    curName[pid] = name;
                    long cpuTicks = -1;
                    try { cpuTicks = p.TotalProcessorTime.Ticks; } catch { }
                    if (cpuTicks >= 0) curCpu[pid] = cpuTicks;
                    ulong io;
                    if (ReadIo(pid, out io)) curIo[pid] = io;
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }

            DateTime now = DateTime.UtcNow;
            double wallMs = (_prevTime == DateTime.MinValue) ? 0 : (now - _prevTime).TotalMilliseconds;
            int cores = Environment.ProcessorCount; if (cores < 1) cores = 1;

            Dictionary<string, double> cpuByName = new Dictionary<string, double>();
            if (wallMs > 0)
            {
                foreach (KeyValuePair<int, long> kv in curCpu)
                {
                    long prev;
                    if (!_prevCpu.TryGetValue(kv.Key, out prev) || !curName.ContainsKey(kv.Key)) continue;
                    long deltaTicks = kv.Value - prev;
                    if (deltaTicks <= 0) continue;
                    double cpuMs = deltaTicks / 10000.0;             // 100 ns ticks -> ms
                    double pct = cpuMs / (wallMs * cores) * 100.0;
                    string name = curName[kv.Key];
                    double acc;
                    cpuByName.TryGetValue(name, out acc);
                    cpuByName[name] = acc + pct;
                }
            }

            Dictionary<string, double> diskByName = new Dictionary<string, double>();
            if (wallMs > 0)
            {
                foreach (KeyValuePair<int, ulong> kv in curIo)
                {
                    ulong prev;
                    if (!_prevIo.TryGetValue(kv.Key, out prev) || kv.Value <= prev) continue;
                    double bps = (kv.Value - prev) / (wallMs / 1000.0);
                    string name = curName[kv.Key];
                    double acc;
                    diskByName.TryGetValue(name, out acc);
                    diskByName[name] = acc + bps;
                }
            }

            _prevCpu = curCpu;
            _prevIo = curIo;
            _prevTime = now;

            ProcEntry[] topRam = TopN(ramByName, MaxRows);
            ProcEntry[] topCpu = TopN(cpuByName, MaxRows);
            ProcEntry[] topDisk = TopN(diskByName, MaxRows);

            lock (_lock)
            {
                _topRam = topRam;
                _topCpu = topCpu;
                _topDisk = topDisk;
                _names = curName;
            }
        }

        // Bytes read + written by the process so far. Limited query rights are enough, and are granted
        // even for protected processes such as the antivirus engine; the idle process has none.
        private static bool ReadIo(int pid, out ulong total)
        {
            total = 0;
            if (pid <= 0) return false;
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                IO_COUNTERS c;
                if (!GetProcessIoCounters(h, out c)) return false;
                total = c.ReadTransferCount + c.WriteTransferCount;
                return true;
            }
            finally { CloseHandle(h); }
        }

        private static ProcEntry[] TopN<T>(Dictionary<string, T> map, int n) where T : IConvertible
        {
            List<ProcEntry> list = new List<ProcEntry>();
            foreach (KeyValuePair<string, T> kv in map)
            {
                ProcEntry e;
                e.Name = kv.Key;
                e.Value = Convert.ToDouble(kv.Value);
                e.Up = 0;
                list.Add(e);
            }
            list.Sort(delegate(ProcEntry a, ProcEntry b) { return b.Value.CompareTo(a.Value); });
            if (list.Count > n) list = list.GetRange(0, n);
            return list.ToArray();
        }

        public void Dispose()
        {
            _stop = true;
            try { if (_thread != null) _thread.Join(700); } catch { }
        }
    }
}
