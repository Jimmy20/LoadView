using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace LoadView
{
    // Per-program network use for TOP NET, read from Windows' own event tracing (ETW).
    //
    // The Microsoft-Windows-Kernel-Network provider reports every TCP and UDP send and receive with
    // the process it belongs to and the number of bytes - which is how Resource Monitor knows. Only
    // an administrator (or SYSTEM) may start a trace session, so this runs in the SYSTEM helper
    // (DriverTempHelper), never in the overlay itself.
    //
    // What leaves this class is a byte count per process ID, nothing else. The events also carry
    // the addresses and ports, and those are read for one purpose only - to leave out traffic that
    // never leaves the computer (loopback), the same traffic the NET graph does not count - and are
    // never stored.
    //
    // A session outlives a helper that is killed, and the system has a limited number of them, so a
    // fixed name is used: whoever starts it next (the helper, setup, removal) stops a leftover first.
    internal sealed class NetTrace : IDisposable
    {
        public const string SessionName = "LoadView Net";
        private static readonly Guid Provider = new Guid("7dd42a49-5329-4832-8dfd-43d979153a88");
        private const ulong KeywordIpv4 = 0x10, KeywordIpv6 = 0x20;

        // ---- native layout (x64 only; the build is /platform:x64) ----
        // EVENT_TRACE_PROPERTIES: a 120-byte header, followed here by room for the names.
        private const int PropsHeader = 120;
        private const int PropsSize = PropsHeader + 2 * 1024;
        private const int PrBufferSize = 0, PrGuid = 24, PrClientContext = 40, PrFlags = 44;
        private const int PrBufferKb = 48, PrMinBuffers = 52, PrMaxBuffers = 56, PrLogFileMode = 64;
        private const int PrFlushTimer = 68, PrEventsLost = 88, PrRealTimeBuffersLost = 100;
        private const int PrLogFileNameOffset = 112, PrLoggerNameOffset = 116;

        // EVENT_TRACE_LOGFILEW and EVENT_RECORD. Internal so the test harness can check them against
        // a real trace file, which needs no administrator.
        internal const int LogfileSize = 448;
        internal const int LfLogFileName = 0, LfLoggerName = 8, LfProcessTraceMode = 28, LfEventRecordCallback = 424;
        internal const int ErProcessId = 12, ErProviderId = 24, ErId = 40, ErUserDataLength = 86, ErUserData = 96;

        private const uint WnodeFlagTracedGuid = 0x00020000;
        private const uint EventTraceRealTimeMode = 0x00000100;
        internal const uint ProcessTraceModeRealTime = 0x00000100;
        internal const uint ProcessTraceModeEventRecord = 0x10000000;
        private const uint ControlQuery = 0, ControlStop = 1;
        private const uint EnableProvider = 1;
        private const byte LevelInformation = 4;
        internal const ulong InvalidTraceHandle = ulong.MaxValue;
        private const int ErrorAlreadyExists = 183;
        private const int ErrorNotFound = 4201;   // ERROR_WMI_INSTANCE_NOT_FOUND: no such session

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        internal delegate void EventRecordCallback(IntPtr record);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "StartTraceW")]

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int StartTrace(out ulong session, string name, IntPtr properties);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "ControlTraceW")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int ControlTrace(ulong session, string name, IntPtr properties, uint code);
        [DllImport("advapi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int EnableTraceEx2(ulong session, ref Guid provider, uint controlCode,
            byte level, ulong matchAny, ulong matchAll, uint timeout, IntPtr parameters);
        [DllImport("advapi32.dll", EntryPoint = "OpenTraceW", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern ulong OpenTrace(IntPtr logfile);
        [DllImport("advapi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CloseTrace(ulong trace);

        private readonly object _lock = new object();
        private Dictionary<int, long[]> _acc = new Dictionary<int, long[]>();   // pid -> {down, up}
        // Process IDs counted between two Takes (about a second), at most. A computer runs a few hundred
        // processes; the cap is for events that are not what they claim. An event is known only by the
        // provider ID it carries, which a user-mode program may be able to write events under too, so
        // whoever is signed in might send this SYSTEM process a flood of made-up process IDs - each one a
        // row kept, and sorted for the overlay, until the next Take.
        internal const int MaxProcesses = 4096;
        private readonly EventRecordCallback _callback;                         // kept alive for native code
        private readonly long _providerLo, _providerHi;

        private ulong _session;
        private ulong _trace = InvalidTraceHandle;
        private IntPtr _logfile = IntPtr.Zero, _loggerName = IntPtr.Zero;
        private Thread _thread;
        private volatile bool _running;
        private long _events;

        public long Events { get { return Interlocked.Read(ref _events); } }

        // False once the session has ended underneath us (stopped from outside, or the consumer
        // failed); the helper then starts a new one after a pause.
        public bool Running { get { return _running; } }
        public int ProcessTraceResult { get; private set; }
        public uint EventsLost { get; private set; }

        private NetTrace()
        {
            _callback = OnEvent;
            byte[] g = Provider.ToByteArray();
            _providerLo = BitConverter.ToInt64(g, 0);
            _providerHi = BitConverter.ToInt64(g, 8);
        }

        // Starts the session and the thread that reads it. Null and a Win32 error code when Windows
        // refuses (5 = not an administrator).
        public static NetTrace Start(out int error)
        {
            NetTrace t = new NetTrace();
            error = IntPtr.Size == 8 ? t.Open() : 50;   // ERROR_NOT_SUPPORTED: the offsets are x64
            if (error == 0) return t;
            t.Dispose();
            return null;
        }

        // Stops a session of ours that a killed helper left running. True when there was one.
        public static bool StopLeftover()
        {
            IntPtr p = NewProperties();
            try { return ControlTrace(0, SessionName, p, ControlStop) == 0; }
            catch { return false; }
            finally { Marshal.FreeHGlobal(p); }
        }

        // Everything counted since the last call, per process ID: [0] = received, [1] = sent.
        public Dictionary<int, long[]> Take()
        {
            Dictionary<int, long[]> fresh = new Dictionary<int, long[]>();
            lock (_lock)
            {
                Dictionary<int, long[]> was = _acc;
                _acc = fresh;
                return was;
            }
        }

        private int Open()
        {
            IntPtr p = NewProperties();
            try
            {
                int rc = StartTrace(out _session, SessionName, p);
                if (rc == ErrorAlreadyExists)
                {
                    StopLeftover();
                    Marshal.FreeHGlobal(p);
                    p = NewProperties();
                    rc = StartTrace(out _session, SessionName, p);
                }
                if (rc != 0) { _session = 0; return rc; }
            }
            finally { Marshal.FreeHGlobal(p); }

            Guid provider = Provider;
            int en = EnableTraceEx2(_session, ref provider, EnableProvider, LevelInformation,
                KeywordIpv4 | KeywordIpv6, 0, 0, IntPtr.Zero);
            if (en != 0) return en;

            _loggerName = Marshal.StringToHGlobalUni(SessionName);
            _logfile = Marshal.AllocHGlobal(LogfileSize);
            Zero(_logfile, LogfileSize);
            Marshal.WriteIntPtr(_logfile, LfLoggerName, _loggerName);
            Marshal.WriteInt32(_logfile, LfProcessTraceMode,
                unchecked((int)(ProcessTraceModeRealTime | ProcessTraceModeEventRecord)));
            Marshal.WriteIntPtr(_logfile, LfEventRecordCallback, Marshal.GetFunctionPointerForDelegate(_callback));

            _trace = OpenTrace(_logfile);
            if (_trace == InvalidTraceHandle)
            {
                int err = Marshal.GetLastWin32Error();
                return err != 0 ? err : -1;
            }

            _running = true;
            _thread = new Thread(Pump);
            _thread.IsBackground = true;
            _thread.Name = "LoadView.NetTrace";
            _thread.Start();
            return 0;
        }

        // ProcessTrace blocks, delivering events to OnEvent, until the session is stopped.
        private void Pump()
        {
            try { ProcessTraceResult = ProcessTrace(new ulong[] { _trace }, 1, IntPtr.Zero, IntPtr.Zero); }
            catch { ProcessTraceResult = -1; }
            _running = false;
        }

        // Runs on the ETW thread for every event, so it does as little as it can.
        private void OnEvent(IntPtr record)
        {
            try
            {
                if (Marshal.ReadInt64(record, ErProviderId) != _providerLo
                    || Marshal.ReadInt64(record, ErProviderId + 8) != _providerHi) return;
                Interlocked.Increment(ref _events);

                int id = (ushort)Marshal.ReadInt16(record, ErId);
                int len = (ushort)Marshal.ReadInt16(record, ErUserDataLength);
                IntPtr data = Marshal.ReadIntPtr(record, ErUserData);
                int pid; uint bytes; bool sent;
                if (!Parse(id, data, len, out pid, out bytes, out sent)) return;

                lock (_lock) Count(_acc, pid, bytes, sent);
            }
            catch { }
        }

        // Adds one event to the counts, unless it would be a process beyond MaxProcesses.
        internal static void Count(Dictionary<int, long[]> acc, int pid, uint bytes, bool sent)
        {
            long[] a;
            if (!acc.TryGetValue(pid, out a))
            {
                if (acc.Count >= MaxProcesses) return;
                a = new long[2];
                acc[pid] = a;
            }
            a[sent ? 1 : 0] += bytes;
        }

        // One send or receive event's payload. Every one of them starts the same way (read from the
        // provider's manifest): PID (UInt32), size (UInt32), then the destination and source address,
        // 4 bytes each for IPv4 and 16 for IPv6. False for any other event, for loopback, and for
        // anything too short to be what it claims.
        internal static bool Parse(int id, IntPtr data, int len, out int pid, out uint bytes, out bool sent)
        {
            pid = 0; bytes = 0; sent = false;
            bool v6;
            switch (id)
            {
                case 10: case 42: sent = true; v6 = false; break;   // TCP / UDP over IPv4, sent
                case 11: case 43: v6 = false; break;                // ... received
                case 26: case 58: sent = true; v6 = true; break;    // TCP / UDP over IPv6, sent
                case 27: case 59: v6 = true; break;                 // ... received
                default: return false;
            }
            if (data == IntPtr.Zero || len < (v6 ? 40 : 16)) return false;

            pid = Marshal.ReadInt32(data, 0);
            bytes = unchecked((uint)Marshal.ReadInt32(data, 4));
            if (pid <= 0 || bytes == 0) return false;

            bool loop = v6
                ? IsLoopback6(data, 8) || IsLoopback6(data, 24)
                : Marshal.ReadByte(data, 8) == 127 || Marshal.ReadByte(data, 12) == 127;
            return !loop;
        }

        // ::1, or an IPv4 loopback address written the IPv6 way (::ffff:127.x.x.x).
        private static bool IsLoopback6(IntPtr p, int at)
        {
            if (Marshal.ReadInt64(p, at) != 0) return false;
            long low = Marshal.ReadInt64(p, at + 8);
            if (low == 0x0100000000000000L) return true;
            return Marshal.ReadInt16(p, at + 8) == 0
                && (ushort)Marshal.ReadInt16(p, at + 10) == 0xFFFF
                && Marshal.ReadByte(p, at + 12) == 127;
        }

        private static IntPtr NewProperties()
        {
            IntPtr p = Marshal.AllocHGlobal(PropsSize);
            Zero(p, PropsSize);
            Marshal.WriteInt32(p, PrBufferSize, PropsSize);
            Marshal.WriteInt32(p, PrFlags, unchecked((int)WnodeFlagTracedGuid));
            Marshal.WriteInt32(p, PrClientContext, 1);              // query performance counter clock
            byte[] g = Guid.NewGuid().ToByteArray();
            Marshal.Copy(g, 0, new IntPtr(p.ToInt64() + PrGuid), 16);
            Marshal.WriteInt32(p, PrBufferKb, 64);
            Marshal.WriteInt32(p, PrMinBuffers, 4);
            Marshal.WriteInt32(p, PrMaxBuffers, 32);
            Marshal.WriteInt32(p, PrLogFileMode, unchecked((int)EventTraceRealTimeMode));
            Marshal.WriteInt32(p, PrFlushTimer, 1);                 // deliver at least every second
            Marshal.WriteInt32(p, PrLoggerNameOffset, PropsHeader);
            Marshal.WriteInt32(p, PrLogFileNameOffset, PropsHeader + 1024);
            return p;
        }

        internal static void Zero(IntPtr p, int size)
        {
            byte[] z = new byte[size];
            Marshal.Copy(z, 0, p, size);
        }

        public void Dispose()
        {
            if (_session != 0)
            {
                IntPtr p = NewProperties();
                try
                {
                    if (ControlTrace(_session, null, p, ControlStop) == 0)
                        EventsLost = unchecked((uint)(Marshal.ReadInt32(p, PrEventsLost)
                                                      + Marshal.ReadInt32(p, PrRealTimeBuffersLost)));
                }
                catch { }
                finally { Marshal.FreeHGlobal(p); }
                _session = 0;
            }

            // Stopping the session ends ProcessTrace; only then may its handle and buffers go.
            bool done = _thread == null || _thread.Join(3000);
            if (_trace != InvalidTraceHandle) { try { CloseTrace(_trace); } catch { } _trace = InvalidTraceHandle; }
            if (done || (_thread != null && _thread.Join(2000)))
            {
                if (_logfile != IntPtr.Zero) { Marshal.FreeHGlobal(_logfile); _logfile = IntPtr.Zero; }
                if (_loggerName != IntPtr.Zero) { Marshal.FreeHGlobal(_loggerName); _loggerName = IntPtr.Zero; }
            }
            // else: a reader that will not finish keeps its buffers - a small leak in a process that
            // is about to exit, rather than native code writing into freed memory.
        }

        // Query a running session's loss counters without stopping it.
        public uint LostSoFar()
        {
            if (_session == 0) return 0;
            IntPtr p = NewProperties();
            try
            {
                if (ControlTrace(_session, null, p, ControlQuery) != 0) return 0;
                return unchecked((uint)(Marshal.ReadInt32(p, PrEventsLost) + Marshal.ReadInt32(p, PrRealTimeBuffersLost)));
            }
            catch { return 0; }
            finally { Marshal.FreeHGlobal(p); }
        }
    }
}
