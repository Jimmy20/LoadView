using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace LoadView
{
    // Whether the microphone that is listened to is muted, as Windows has it. An app's own mute button
    // (Teams', Zoom's) is the app's business: the app goes on taking the sound and throws it away, and
    // nothing outside it can tell.
    internal enum MicMute { Unknown, Muted, NotMuted }

    // One app using the microphone or the camera right now.
    internal sealed class MicUser
    {
        public readonly string Key;    // "pkg:<package family>" or "exe:<path>", lower case: one per app
        public readonly string Name;   // what to show
        public readonly long Since;    // when it started (FILETIME, UTC); 0: seen by the audio engine alone

        public MicUser(string key, string name, long since)
        {
            Key = key ?? "";
            Name = name ?? "";
            Since = since;
        }
    }

    // What MicWatch saw last, whole and never changed afterwards: the overlay reads it on its own thread
    // while the next one is being made.
    internal sealed class MicState
    {
        public static readonly MicState Off = new MicState(new MicUser[0], new MicUser[0], MicMute.Unknown, false, null);

        public readonly MicUser[] Mic, Cam;
        public readonly MicMute Mute;
        public readonly bool HasMic;      // a microphone is connected and switched on in Windows
        public readonly string MicName;   // that microphone's name in Windows, or null

        public MicState(MicUser[] mic, MicUser[] cam, MicMute mute, bool hasMic, string micName)
        {
            Mic = mic ?? new MicUser[0];
            Cam = cam ?? new MicUser[0];
            Mute = mute;
            HasMic = hasMic;
            MicName = micName;
        }

        public bool MicInUse { get { return Mic.Length > 0; } }
        public bool CamInUse { get { return Cam.Length > 0; } }

        // The microphone can be heard right now: something takes its sound, and it is not muted.
        public bool Live { get { return Mic.Length > 0 && Mute != MicMute.Muted; } }

        public bool SameAs(MicState o)
        {
            if (o == null || o.Mute != Mute || o.HasMic != HasMic || o.MicName != MicName) return false;
            return Same(o.Mic, Mic) && Same(o.Cam, Cam);
        }

        private static bool Same(MicUser[] a, MicUser[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i].Key != b[i].Key || a[i].Name != b[i].Name) return false;
            return true;
        }

        // "Microsoft Teams, Zoom Workplace".
        public static string Names(MicUser[] users)
        {
            List<string> n = new List<string>();
            foreach (MicUser u in users) n.Add(u.Name);
            return string.Join(", ", n.ToArray());
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Who uses the microphone or the camera, as Windows records it for the privacy indicator by the
    // clock (and for Settings > Privacy > Microphone, "Recent activity").
    //
    // Under HKCU\...\CapabilityAccessManager\ConsentStore\microphone (and ...\webcam) there is a key
    // per app: a Store app by its package family name, a desktop app under NonPackaged by its exe's
    // path with # for every \. LastUsedTimeStart is written when the app starts using the device and
    // LastUsedTimeStop when it lets go, both as FILETIMEs: a start later than the stop is an app using
    // it right now. HKLM has a copy for programs that run as the system (services).
    //
    // Undocumented, but it is what Windows' own indicator shows, and it has been in the same place since
    // Windows 10 1903. Only ever read: LoadView never writes anything there.
    // ---------------------------------------------------------------------------------------------

    // A registry key as ConsentStore reads it: the real one, or one a test makes up - which can also
    // vanish half way through a read, as an app's key does when the app is uninstalled.
    internal interface IRegNode : IDisposable
    {
        string[] SubKeyNames();      // none when unreadable
        IRegNode Open(string name);  // null when it is not there (any more)
        long Qword(string name);     // 0 when missing or not a number
    }

    internal sealed class RegNode : IRegNode
    {
        private readonly RegistryKey _k;

        private RegNode(RegistryKey k) { _k = k; }

        public static RegNode OpenRead(RegistryKey hive, string path)
        {
            try
            {
                RegistryKey k = hive.OpenSubKey(path, false);
                return k == null ? null : new RegNode(k);
            }
            catch (Exception) { return null; }   // no access, or the hive is going away
        }

        public string[] SubKeyNames()
        {
            try { return _k.GetSubKeyNames(); }
            catch (Exception) { return new string[0]; }   // deleted meanwhile (IOException), no access
        }

        public IRegNode Open(string name)
        {
            try
            {
                RegistryKey k = _k.OpenSubKey(name, false);
                return k == null ? null : new RegNode(k);
            }
            catch (Exception) { return null; }
        }

        public long Qword(string name)
        {
            try
            {
                object v = _k.GetValue(name);
                if (v is long) return (long)v;
                if (v is int) return (int)v;
            }
            catch (Exception) { }
            return 0;
        }

        public void Dispose() { _k.Close(); }
    }

    // An app the record says is using the device: its package family name or its exe's path, as
    // written there (the key's own casing), and when it started.
    internal struct ConsentUse
    {
        public string Id;
        public bool Packaged;
        public long Start;
    }

    internal static class ConsentStore
    {
        public const string Path = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
        public const string Microphone = "microphone", Webcam = "webcam";
        private const string NonPackaged = "NonPackaged";

        // A start before Windows last started cannot be an app still using the device: no program
        // survives a restart, so its stop was simply never written (a crash, the power cut). With a
        // minute's margin, for a clock set forward meanwhile. (Within a session, MicWatch also checks
        // that something is running it: see IProcessView.)
        public const long MarginTicks = 60L * 10000000;

        // A NonPackaged key's name back to the path: "C:#Program Files#Zoom#bin#Zoom.exe". (A folder
        // that really has a # in its name comes back with a \ there; such an exe is then shown by its
        // file name, which is right whenever the # is in a folder's name.)
        public static string DecodePath(string name)
        {
            return (name ?? "").Replace('#', '\\');
        }

        // In use right now: started, not stopped since, and started since Windows did.
        public static bool InUse(long start, long stop, long notBefore)
        {
            return start > 0 && stop < start && start >= notBefore;
        }

        // Adds who uses the device now, as one capability's key in one hive has it, keyed "pkg:<family>"
        // or "exe:<path>" (lower case). An app in both hives keeps its later start. Keys that vanish
        // while being read are skipped: they are apps that just went away.
        public static void Read(IRegNode cap, long notBefore, Dictionary<string, ConsentUse> into)
        {
            if (cap == null) return;
            foreach (string name in cap.SubKeyNames())
            {
                bool np = string.Equals(name, NonPackaged, StringComparison.OrdinalIgnoreCase);
                using (IRegNode sub = cap.Open(name))
                {
                    if (sub == null) continue;
                    if (!np) { Add(into, name, true, sub, notBefore); continue; }
                    foreach (string exe in sub.SubKeyNames())
                        using (IRegNode e = sub.Open(exe))
                            if (e != null) Add(into, DecodePath(exe), false, e, notBefore);
                }
            }
        }

        private static void Add(Dictionary<string, ConsentUse> into, string id, bool packaged, IRegNode k, long notBefore)
        {
            long start = k.Qword("LastUsedTimeStart"), stop = k.Qword("LastUsedTimeStop");
            if (!InUse(start, stop, notBefore) || id.Length == 0) return;
            string key = (packaged ? "pkg:" : "exe:") + id.ToLowerInvariant();
            ConsentUse was;
            if (into.TryGetValue(key, out was) && was.Start >= start) return;
            ConsentUse u = new ConsentUse();
            u.Id = id;
            u.Packaged = packaged;
            u.Start = start;
            into[key] = u;
        }

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        // When Windows started, less the margin, as a FILETIME. GetTickCount64 counts sleep and
        // hibernation too, so this is the last real start.
        public static long NotBefore()
        {
            long now = DateTime.UtcNow.ToFileTimeUtc();
            long up;
            try { up = (long)GetTickCount64() * 10000; }
            catch (Exception) { return 0; }
            return now - up - MarginTicks;
        }
    }

    // What is running, for telling a record of an app still using a device from one whose stop was never
    // written: the real thing, or a test's stand-in.
    internal interface IProcessView
    {
        // A process of this exe (by its path) runs / any process of this package runs. The IDs of the
        // ones found are added to pids, when given.
        bool RunsExe(string path, List<int> pids);
        bool RunsPackage(string family, List<int> pids);
    }

    // One look at the running processes, taken only when the record says something is in use: their
    // exe names from a snapshot (which needs no access to the processes themselves), then - only for
    // the names asked about - their paths, and - only if a Store app is asked about - their packages.
    // A namesake that cannot be looked into (another account's, a protected one) is given the benefit
    // of the doubt: hiding an app that does listen would be worse than showing one that stopped.
    internal sealed class ProcessView : IProcessView
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct PROCESSENTRY32W
        {
            public int dwSize;
            public int cntUsage;
            public int th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public int th32ModuleID;
            public int cntThreads;
            public int th32ParentProcessID;
            public int pcPriClassBase;
            public int dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetLongPathName(string shortPath, StringBuilder longPath, int size);

        private const uint TH32CS_SNAPPROCESS = 0x2;
        private static readonly IntPtr Invalid = new IntPtr(-1);

        private readonly List<KeyValuePair<int, string>> _procs = new List<KeyValuePair<int, string>>();
        private Dictionary<string, List<int>> _families;   // package family -> its processes, once asked

        public int Count { get { return _procs.Count; } }

        // Null when Windows would not give a snapshot (then nothing is judged stale).
        public static IProcessView Take()
        {
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == Invalid || snap == IntPtr.Zero) return null;
            try
            {
                ProcessView v = new ProcessView();
                PROCESSENTRY32W e = new PROCESSENTRY32W();
                e.dwSize = Marshal.SizeOf(typeof(PROCESSENTRY32W));
                for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
                    if (e.th32ProcessID > 0 && !string.IsNullOrEmpty(e.szExeFile))
                        v._procs.Add(new KeyValuePair<int, string>(e.th32ProcessID, e.szExeFile));
                return v._procs.Count > 0 ? v : null;
            }
            finally { CoreAudio.CloseHandle(snap); }
        }

        public bool RunsExe(string path, List<int> pids)
        {
            string full = LongPath(path);
            string name;
            try { name = System.IO.Path.GetFileName(full); }
            catch (ArgumentException) { return true; }   // not a path at all: not judged
            if (string.IsNullOrEmpty(name)) return true;
            List<int> same = new List<int>(), unseen = new List<int>();
            foreach (KeyValuePair<int, string> p in _procs)
            {
                if (!string.Equals(p.Value, name, StringComparison.OrdinalIgnoreCase)) continue;
                string image = ImagePath(p.Key);
                if (image == null) unseen.Add(p.Key);
                else if (string.Equals(LongPath(image), full, StringComparison.OrdinalIgnoreCase)) same.Add(p.Key);
            }
            if (same.Count == 0) same = unseen;
            if (pids != null) pids.AddRange(same);
            return same.Count > 0;
        }

        public bool RunsPackage(string family, List<int> pids)
        {
            if (_families == null)
            {
                _families = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<int, string> p in _procs)
                {
                    string f = FamilyOf(p.Key);
                    if (f == null) continue;
                    List<int> l;
                    if (!_families.TryGetValue(f, out l)) { l = new List<int>(); _families[f] = l; }
                    l.Add(p.Key);
                }
            }
            List<int> found;
            if (!_families.TryGetValue(family ?? "", out found)) return false;
            if (pids != null) pids.AddRange(found);
            return true;
        }

        // The long form of an 8.3 path ("C:\PROGRA~2\..." as the record sometimes has it); as it is when
        // the file is not there.
        private static string LongPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.IndexOf('~') < 0) return path ?? "";
            StringBuilder sb = new StringBuilder(1024);
            int n = GetLongPathName(path, sb, sb.Capacity);
            return n > 0 && n < sb.Capacity ? sb.ToString() : path;
        }

        private static string ImagePath(int pid)
        {
            IntPtr h = CoreAudio.OpenProcess(CoreAudio.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                int size = 1024;
                StringBuilder sb = new StringBuilder(size);
                return CoreAudio.QueryFullProcessImageName(h, 0, sb, ref size) && size > 0 ? sb.ToString() : null;
            }
            finally { CoreAudio.CloseHandle(h); }
        }

        private static string FamilyOf(int pid)
        {
            IntPtr h = CoreAudio.OpenProcess(CoreAudio.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                int len = 256;
                StringBuilder sb = new StringBuilder(len);
                return CoreAudio.GetPackageFamilyName(h, ref len, sb) == 0 && sb.Length > 0 ? sb.ToString() : null;
            }
            catch (EntryPointNotFoundException) { return null; }
            finally { CoreAudio.CloseHandle(h); }
        }
    }

    // A Store app's own name ("Microsoft Teams" for MSTeams_8wekyb3d8bbwe, "Camera" for
    // Microsoft.WindowsCamera_8wekyb3d8bbwe), as the Start menu shows it: from the DisplayName in the
    // package's manifest, which is mostly a pointer into the package's resources. All documented calls,
    // read only; once per package per session, on MicWatch's worker.
    internal static class PackageNames
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr names, ref uint bufferLength, IntPtr buffer);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetPackagePathByFullName(string fullName, ref uint length, StringBuilder path);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int SHLoadIndirectString(string source, StringBuilder output, int capacity, IntPtr reserved);

        private const int ERROR_INSUFFICIENT_BUFFER = 122;
        private static readonly Regex DisplayName = new Regex(@"<Properties>.*?<DisplayName>\s*([^<]*?)\s*</DisplayName>",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);

        // The name, or null when the package cannot be found or says nothing usable.
        public static string Lookup(string family)
        {
            try
            {
                string full = FullName(family);
                if (full == null) return null;
                uint len = 1024;
                StringBuilder dir = new StringBuilder((int)len);
                if (GetPackagePathByFullName(full, ref len, dir) != 0) return null;
                string manifest = System.IO.Path.Combine(dir.ToString(), "AppxManifest.xml");
                if (!File.Exists(manifest)) return null;
                Match m = DisplayName.Match(File.ReadAllText(manifest));
                if (!m.Success) return null;
                string v = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
                if (v.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                    v = Resource(full, family, v);
                return Usable(v);
            }
            catch (Exception) { return null; }   // a Windows without the calls, a package half removed
        }

        private static string FullName(string family)
        {
            uint count = 0, chars = 0;
            int r = GetPackagesByPackageFamily(family, ref count, IntPtr.Zero, ref chars, IntPtr.Zero);
            if (r != ERROR_INSUFFICIENT_BUFFER || count == 0 || chars == 0) return null;
            IntPtr names = Marshal.AllocHGlobal((int)count * IntPtr.Size);
            IntPtr buffer = Marshal.AllocHGlobal((int)chars * 2);
            try
            {
                if (GetPackagesByPackageFamily(family, ref count, names, ref chars, buffer) != 0 || count == 0) return null;
                return Marshal.PtrToStringUni(Marshal.ReadIntPtr(names));
            }
            finally
            {
                Marshal.FreeHGlobal(names);
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static string Resource(string fullName, string family, string value)
        {
            int us = family.IndexOf('_');
            string name = us > 0 ? family.Substring(0, us) : family;
            foreach (string uri in ResourceUris(name, value))
            {
                StringBuilder sb = new StringBuilder(512);
                if (SHLoadIndirectString("@{" + fullName + "?" + uri + "}", sb, sb.Capacity, IntPtr.Zero) == 0)
                {
                    string s = Usable(sb.ToString());
                    if (s != null) return s;
                }
            }
            return null;
        }

        // Where an "ms-resource:" display name points, the ways manifests write it: a full URI, a path
        // in the package, or (most often) a bare name in its Resources.
        internal static string[] ResourceUris(string packageName, string value)
        {
            const string scheme = "ms-resource:";
            if (value.StartsWith(scheme + "//", StringComparison.OrdinalIgnoreCase)) return new string[] { value };
            string rest = value.Substring(scheme.Length);
            if (rest.StartsWith("/")) return new string[] { scheme + "//" + packageName + rest };
            if (rest.IndexOf('/') >= 0)
                return new string[] { scheme + "//" + packageName + "/" + rest, scheme + "//" + packageName + "/Resources/" + rest };
            return new string[] { scheme + "//" + packageName + "/Resources/" + rest, scheme + "//" + packageName + "/" + rest };
        }

        private static string Usable(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            s = s.Trim();
            if (s.Length == 0 || s.Length > 60 || s.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase)) return null;
            foreach (char c in s)
                if (char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) return null;
            return s;
        }

        // Without the package's own name: its name made readable. "MSTeams_8wekyb3d8bbwe" -> "MS Teams",
        // "Microsoft.WindowsCamera_8wekyb3d8bbwe" -> "Windows Camera", "5319275A.WhatsAppDesktop_cv1g1gvanyjgm"
        // -> "WhatsApp Desktop": the publisher's hash and prefix dropped, the words split.
        internal static string Pretty(string family)
        {
            string n = family ?? "";
            int us = n.IndexOf('_');
            if (us > 0) n = n.Substring(0, us);
            int dot = n.LastIndexOf('.');
            if (dot >= 0 && dot < n.Length - 1) n = n.Substring(dot + 1);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < n.Length; i++)
            {
                char c = n[i];
                if (i > 0 && char.IsUpper(c))
                {
                    char p = n[i - 1];
                    bool nextLower = i + 1 < n.Length && char.IsLower(n[i + 1]);
                    if (char.IsLower(p) || (char.IsUpper(p) && nextLower)) sb.Append(' ');
                }
                sb.Append(c);
            }
            string s = sb.ToString().Trim();
            return s.Length > 0 ? s : (family ?? "");
        }
    }

    // A microphone whose mute can be switched: the real endpoint, or a test's stand-in.
    internal interface IMuteTarget
    {
        int Muted { get; }               // -1 not known, 0 not muted, 1 muted
        bool SetMute(bool mute);
    }

    // ---------------------------------------------------------------------------------------------
    // Watches the record above and Windows' audio engine (Core Audio, documented) - while something
    // wants the answer, and not at all otherwise.
    //
    // Nothing is polled. Windows signals a change to the record (RegNotifyChangeKeyValue, waited on by
    // the thread pool), the audio engine calls back when a microphone is muted or unmuted, or one comes
    // or goes; each of those starts one look, a moment later so a burst of them makes one. The look runs
    // on a thread-pool thread, as does everything that talks to the audio engine (its objects are made
    // and released there, never on the UI thread), and its answer is handed over whole (State), with
    // Changed raised on that thread.
    //
    // The audio engine adds what the record cannot say: which microphone is in use - each audio session
    // is on a device, and an active one on a microphone is a program taking its sound - so that the mute
    // shown is that microphone's; and it confirms the record (or stands in for it where the record is
    // missing). Microphones only: Windows has no such view of cameras.
    // ---------------------------------------------------------------------------------------------
    internal sealed class MicWatch : IDisposable
    {
        // A burst of writes (start and stop, microphone and camera together at the start of a call)
        // makes one look.
        private const int RecordPauseMs = 120;
        // A microphone plugged in or switched: Windows announces it in several steps.
        private const int DevicePauseMs = 400;
        // Once more after the apps changed: the audio session of an app that has just started may only
        // become active a moment after the record says so, and it is what says which microphone it is.
        private const int SettleMs = 1500;
        // Only while the record cannot be waited on (nor its parent key, for it to appear) or an app is
        // seen by the audio engine alone: then both are asked this often (see Look).
        private const int FallbackMs = 3000;
        // The audio engine could not be used: tried again this often while the microphone is wanted.
        private const int AudioRetryMs = 30000;
        // The audio engine gone from under the watch: made afresh this soon.
        private const int GoneRetryMs = 1000;
        // The cameras' monitor could not be made: tried again this often while the camera is wanted.
        private const int CamRetryMs = 5 * 60 * 1000;

        private readonly object _gate = new object();   // the requests below
        private bool _wantMic, _wantCam;
        private bool _running, _again, _release, _devicesDirty = true;
        private int _setMute = -1;                        // a click's wish: 1 mute, 0 unmute, -1 none
        private bool _disposed;
        private Timer _timer;
        private DateTime _due = DateTime.MaxValue;        // when the timer's look is due (MaxValue: none)
        private RegWatch _userMic, _userCam, _machineMic, _machineCam;
        // Apps whose use is not shown (see AlwaysListening): exe or package names, replaced whole.
        private HashSet<string> _ignored = Ignore(true, null);

        private volatile MicState _state = MicState.Off;

        // Worker only (Work runs one at a time).
        private AudioSide _audio;
        private DateTime _audioFailedUtc = DateTime.MinValue;
        private CamSide _cams;
        private DateTime _camsFailedUtc = DateTime.MinValue;
        private int _goneRetries;
        private readonly Dictionary<string, string> _names = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly FriendlyNames _friendly = new FriendlyNames();
        private DateTime _settleAt = DateTime.MinValue;   // the look after a change is due then (MinValue: none)
        // The stale check (see Look): what was in use when it last asked what runs, which of it does, and a
        // wait on each process found, which asks for a look when it ends.
        private string _checkedSig;
        private readonly HashSet<string> _notRunning = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<KeyValuePair<RegisteredWaitHandle, WaitHandle>> _exitWaits = new List<KeyValuePair<RegisteredWaitHandle, WaitHandle>>();
        private volatile bool _exited;

        // Test hooks: where the record is read from and waited on (the real registry unless a test
        // stands in), what is running, no audio engine or no waiting at all, how many looks there have
        // been and how long the last one took.
        internal Func<string, bool, IRegNode> OpenCapability = OpenReal;
        internal Func<bool, string, bool, Action, RegWatch> OpenWatch = RegWatch.Open;
        internal Func<IProcessView> Processes = ProcessView.Take;
        internal bool NoAudio, NoWatch, NoCamera;
        // Whether the audio engine and the cameras' monitor are telling of changes (see Look).
        internal bool AudioTells { get { AudioSide a = _audio; return a != null && a.EventsOk; } }
        internal bool CamerasTell { get { return _cams != null; } }
        internal int Looks;
        internal double LastLookMs;

        public MicState State { get { return _state; } }

        // A different answer, on a worker thread.
        public event EventHandler Changed;

        public MicWatch()
        {
            _timer = new Timer(delegate
            {
                lock (_gate) _due = DateTime.MaxValue;
                Request();
            }, null, Timeout.Infinite, Timeout.Infinite);
        }

        private static IRegNode OpenReal(string capability, bool machine)
        {
            return RegNode.OpenRead(machine ? Registry.LocalMachine : Registry.CurrentUser, ConsentStore.Path + capability);
        }

        // What is wanted, from the overlay's settings (UI thread). Nothing wanted is nothing watched: no
        // notifications asked for, no audio objects held.
        public void SetWanted(bool mic, bool cam)
        {
            lock (_gate)
            {
                if (_disposed || (mic == _wantMic && cam == _wantCam)) return;
                if (!mic && _wantMic) _release = true;
                _wantMic = mic;
                _wantCam = cam;
                Watches();
            }
            if (!mic && !cam) Publish(MicState.Off);
            Request();
        }

        // The record's keys watched as wanted (under _gate): each one's notifications asked for, or given
        // back. Called at every look, which is when a watch that has to change is changed (see Watch).
        private void Watches()
        {
            Watch(ref _userMic, _wantMic, false, ConsentStore.Microphone);
            Watch(ref _machineMic, _wantMic, true, ConsentStore.Microphone);
            Watch(ref _userCam, _wantCam, false, ConsentStore.Webcam);
            Watch(ref _machineCam, _wantCam, true, ConsentStore.Webcam);
        }

        // One device in one hive: its key watched, subtree and all. While the key is not there (no app has
        // asked for the device yet) its parent, ConsentStore itself, is watched instead for a key being
        // added - only for that, not its subtree - so the device's key appearing is noticed without asking
        // again and again; at the next look the device's own key takes over. A watch whose key was
        // deleted under it (Dead) is opened afresh.
        private void Watch(ref RegWatch w, bool want, bool machine, string capability)
        {
            if (w != null && (!want || w.Dead)) { w.Dispose(); w = null; }
            if (!want || NoWatch) return;
            if (w != null && !w.Parent) return;
            Action changed = delegate { Kick(RecordPauseMs); };
            RegWatch own = OpenWatch(machine, ConsentStore.Path + capability, true, changed);
            if (own != null)
            {
                if (w != null) w.Dispose();
                w = own;
            }
            else if (w == null) w = OpenWatch(machine, ConsentStore.Path.TrimEnd('\\'), false, changed);
        }

        private static bool Watched(RegWatch w) { return w != null && !w.Dead; }

        // A click on the microphone (Settings > Microphone & camera > Click to mute): muted or unmuted, as
        // decided from what the click was on (see MuteWish) - the microphones in use, or the default one.
        // On the worker, like every call to the audio engine.
        public void SetMute(bool mute)
        {
            lock (_gate)
            {
                if (_disposed || !_wantMic) return;
                _setMute = mute ? 1 : 0;
            }
            Request();
        }

        // What a click on the microphone's line asks for, from the state it showed: unmuted if it was
        // muted, muted otherwise - not knowing included, since muting is the safe way to be wrong.
        internal static bool MuteWish(MicMute shown) { return shown != MicMute.Muted; }

        // The apps not to show (Settings > Microphone & camera): the always-listening ones, and the user's
        // own list. A change is looked at at once.
        public void SetIgnored(bool always, string extra)
        {
            HashSet<string> set = Ignore(always, extra);
            lock (_gate)
            {
                if (_disposed || set.SetEquals(_ignored)) return;
                _ignored = set;
            }
            Request();
        }

        // A look within ms milliseconds. A look already due sooner stays as it is, so a burst of kicks
        // makes one look, and a later wish never puts off a sooner one.
        internal void Kick(int ms)
        {
            ms = Math.Max(0, ms);
            lock (_gate)
            {
                if (_disposed || _timer == null) return;
                DateTime at = DateTime.UtcNow.AddMilliseconds(ms);
                if (_due <= at) return;
                _due = at;
                try { _timer.Change(ms, Timeout.Infinite); }
                catch (ObjectDisposedException) { }
            }
        }

        private void DevicesChanged()
        {
            lock (_gate) _devicesDirty = true;
            Kick(DevicePauseMs);
        }

        private void Request()
        {
            lock (_gate)
            {
                if (_running) { _again = true; return; }
                _running = true;
            }
            bool queued = false;
            try { queued = ThreadPool.QueueUserWorkItem(Work); }
            finally { if (!queued) lock (_gate) _running = false; }
        }

        private void Work(object unused)
        {
            try
            {
                while (true)
                {
                    bool release, devices;
                    int setMute;
                    lock (_gate)
                    {
                        _again = false;
                        release = _release || (_disposed && _audio != null);
                        setMute = _setMute;
                        devices = _devicesDirty;
                        _release = _devicesDirty = false;
                        _setMute = -1;
                    }
                    try
                    {
                        if (release && _audio != null) { _audio.Release(); _audio = null; }
                        if (_disposed) { StopExitWaits(); ReleaseCameras(); }
                        if (!_disposed)
                        {
                            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                            Look(setMute, devices);
                            LastLookMs = sw.Elapsed.TotalMilliseconds;
                            Looks++;
                        }
                    }
                    catch (Exception ex) { Log.Write("microphone watch", ex); }
                    lock (_gate)
                    {
                        if (!_again && !_release) { _running = false; return; }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("microphone watch", ex);
                lock (_gate) _running = false;
            }
        }

        // One look at everything wanted.
        private void Look(int setMute, bool devicesDirty)
        {
            bool mic, cam, micWatched, camWatched;
            HashSet<string> ignored;
            lock (_gate)
            {
                if (_disposed) return;
                mic = _wantMic;
                cam = _wantCam;
                ignored = _ignored;
                Watches();
                micWatched = NoWatch || Watched(_userMic);
                camWatched = NoWatch || Watched(_userCam);
            }
            if (!cam) ReleaseCameras();
            if (!mic && !cam)
            {
                StopExitWaits();
                _checkedSig = null;
                Publish(MicState.Off);
                return;
            }
            long notBefore = ConsentStore.NotBefore();

            Dictionary<string, ConsentUse> micUse = new Dictionary<string, ConsentUse>(StringComparer.Ordinal);
            Dictionary<string, ConsentUse> camUse = new Dictionary<string, ConsentUse>(StringComparer.Ordinal);
            if (mic) ReadRecord(ConsentStore.Microphone, notBefore, micUse);
            if (cam) ReadRecord(ConsentStore.Webcam, notBefore, camUse);
            Stale(micUse, camUse);

            AudioSeen seen = null;
            if (mic && !NoAudio) seen = Audio(setMute, devicesDirty, ignored);
            List<AudioUser> filming = cam && !NoCamera ? Cameras() : null;

            List<MicUser> micUsers = Users(micUse, seen != null ? seen.Users : null, ignored);
            List<MicUser> camUsers = Users(camUse, filming, ignored);
            MicState st = new MicState(micUsers.ToArray(), camUsers.ToArray(),
                seen != null ? seen.Mute : MicMute.Unknown, seen != null && seen.HasMic, seen != null ? seen.MicName : null);

            bool changed = !st.SameAs(_state);
            Publish(st);

            // After a change, or while anything is in use, once more a little later (see SettleMs) - but
            // not again after that one, which would be polling.
            DateTime now = DateTime.UtcNow;
            bool settling = _settleAt != DateTime.MinValue;
            if (settling && now >= _settleAt.AddMilliseconds(-50)) _settleAt = DateTime.MinValue;
            else if (!settling && (changed || st.MicInUse || st.CamInUse)) _settleAt = now.AddMilliseconds(SettleMs);
            int next = _settleAt == DateTime.MinValue ? -1 : Math.Max(0, (int)(_settleAt - now).TotalMilliseconds);
            // Nothing has to be asked again and again while the microphones tell of their sessions (see
            // AudioSide.Sessions) and the cameras of their users (CamSide). Current Windows 11 (since an
            // update in November 2026) no longer writes the record where a user can read it, so it cannot
            // be waited on for a start: should the audio engine not tell, both are asked every few seconds
            // while the microphone is wanted. Without the audio engine at all (a test's NoAudio), only the
            // record is left: asked again while it cannot be waited on, nor its parent for it to appear.
            // The camera, likewise, while neither the monitor nor the record can tell.
            bool audioOnly = false;
            foreach (MicUser u in st.Mic) if (u.Since == 0) audioOnly = true;
            bool audioTells = _audio != null && _audio.EventsOk;
            bool micBlind = mic && !audioTells && (NoAudio ? (!micWatched || audioOnly) : true);
            bool camBlind = cam && !camWatched && _cams == null;
            bool blind = micBlind || camBlind;
            if (blind) next = next < 0 ? FallbackMs : Math.Min(next, FallbackMs);
            if (next >= 0) Kick(next);
        }

        // False when the user's own record of it is not there to read.
        private bool ReadRecord(string capability, long notBefore, Dictionary<string, ConsentUse> into)
        {
            bool found = false;
            for (int machine = 0; machine < 2; machine++)
            {
                IRegNode cap = null;
                try { cap = OpenCapability(capability, machine == 1); } catch (Exception) { }
                if (cap == null) continue;
                using (cap)
                {
                    if (machine == 0) found = true;
                    ConsentStore.Read(cap, notBefore, into);
                }
            }
            return found;
        }

        // The record can say an app is still using a device after it has stopped - a stop never written
        // (a crash, an app killed mid-call). So what it says is in use is checked against what runs: the
        // exe, or something of the package; what does not run is dropped. Asked only when what the record
        // says has changed, or when one of the processes found has ended since (each is waited on, which
        // is what asks for that look) - and not at all while nothing is in use.
        private void Stale(Dictionary<string, ConsentUse> mic, Dictionary<string, ConsentUse> cam)
        {
            List<string> keys = new List<string>();
            foreach (KeyValuePair<string, ConsentUse> e in mic) keys.Add("m" + e.Key + "@" + e.Value.Start);
            foreach (KeyValuePair<string, ConsentUse> e in cam) keys.Add("c" + e.Key + "@" + e.Value.Start);
            keys.Sort(StringComparer.Ordinal);
            string sig = string.Join("|", keys.ToArray());
            if (sig != _checkedSig || _exited)
            {
                _exited = false;
                _checkedSig = sig;
                _notRunning.Clear();
                StopExitWaits();
                if (keys.Count > 0)
                {
                    IProcessView running = null;
                    try { running = Processes(); }
                    catch (Exception ex) { Log.Write("microphone watch: processes", ex); }
                    if (running != null)
                    {
                        List<int> pids = new List<int>();
                        foreach (string k in Running(mic, running, pids)) _notRunning.Add("m" + k);
                        foreach (string k in Running(cam, running, pids)) _notRunning.Add("c" + k);
                        WaitForExits(pids);
                    }
                }
            }
            foreach (string k in _notRunning)
            {
                if (k[0] == 'm') mic.Remove(k.Substring(1));
                else cam.Remove(k.Substring(1));
            }
        }

        // What the record says is in use but nothing runs (those keys); the processes that do, into pids.
        internal static List<string> Running(Dictionary<string, ConsentUse> uses, IProcessView running, List<int> pids)
        {
            List<string> stale = new List<string>();
            foreach (KeyValuePair<string, ConsentUse> e in uses)
            {
                bool runs = e.Value.Packaged ? running.RunsPackage(e.Value.Id, pids) : running.RunsExe(e.Value.Id, pids);
                if (!runs) stale.Add(e.Key);
            }
            return stale;
        }

        // A one-off wait on each process (at most a dozen: an app with many is still caught by its next
        // change), for the moment it ends - no handle is held otherwise, nothing is read from it.
        private void WaitForExits(List<int> pids)
        {
            HashSet<int> seen = new HashSet<int>();
            foreach (int pid in pids)
            {
                if (_exitWaits.Count >= 12 || !seen.Add(pid)) continue;
                IntPtr h = CoreAudio.OpenProcess(CoreAudio.SYNCHRONIZE, false, pid);
                if (h == IntPtr.Zero) continue;   // gone already, or not ours to wait on
                ProcessHandle wh = new ProcessHandle(h);
                RegisteredWaitHandle r = ThreadPool.RegisterWaitForSingleObject(wh, delegate
                {
                    _exited = true;
                    Kick(RecordPauseMs);
                }, null, Timeout.Infinite, true);
                _exitWaits.Add(new KeyValuePair<RegisteredWaitHandle, WaitHandle>(r, wh));
            }
        }

        private void StopExitWaits()
        {
            foreach (KeyValuePair<RegisteredWaitHandle, WaitHandle> w in _exitWaits)
            {
                try { w.Key.Unregister(null); } catch (Exception) { }
                w.Value.Dispose();
            }
            _exitWaits.Clear();
        }

        private sealed class ProcessHandle : WaitHandle
        {
            public ProcessHandle(IntPtr h) { SafeWaitHandle = new SafeWaitHandle(h, true); }
        }

        private AudioSeen Audio(int setMute, bool devicesDirty, HashSet<string> ignored)
        {
            if (_audio == null)
            {
                // The audio engine could not be used (the service missing, or it would not start): the
                // record alone, and the engine tried again every half a minute while this is wanted.
                if (_audioFailedUtc != DateTime.MinValue)
                {
                    double left = AudioRetryMs - (DateTime.UtcNow - _audioFailedUtc).TotalMilliseconds;
                    if (left > 0) { Kick((int)left + 10); return null; }
                }
                try
                {
                    _audio = new AudioSide(delegate { Kick(0); }, DevicesChanged, delegate { Kick(RecordPauseMs); });
                    devicesDirty = true;
                }
                catch (Exception ex)
                {
                    _audio = null;
                    _audioFailedUtc = DateTime.UtcNow;
                    Kick(AudioRetryMs);
                    Log.Write("microphone watch: audio engine", ex);
                    return null;
                }
            }
            try
            {
                AudioSeen seen = _audio.Look(devicesDirty, setMute, ignored);
                _goneRetries = 0;
                return seen;
            }
            catch (Exception ex)
            {
                Log.Write("microphone watch: audio engine", ex);
                try { _audio.Release(); } catch (Exception) { }
                _audio = null;
                // Gone from under it (the service restarted, the microphone pulled out): made afresh in a
                // moment - three times; a service that stays down is then tried every half a minute, like
                // anything else that went wrong.
                COMException com = ex as COMException;
                if (com != null && CoreAudio.Gone(com.ErrorCode) && ++_goneRetries <= 3)
                {
                    _audioFailedUtc = DateTime.MinValue;
                    Kick(GoneRetryMs);
                }
                else
                {
                    _audioFailedUtc = DateTime.UtcNow;
                    Kick(AudioRetryMs);
                }
                return null;
            }
        }

        // Who streams from a camera, as its frame server tells (see CamSide): made at the first look that
        // wants the camera, and tried again five minutes after it could not be (Windows before 10 1703,
        // the frame server not there).
        private List<AudioUser> Cameras()
        {
            if (_cams == null)
            {
                if (_camsFailedUtc != DateTime.MinValue)
                {
                    double left = CamRetryMs - (DateTime.UtcNow - _camsFailedUtc).TotalMilliseconds;
                    if (left > 0) { Kick((int)left + 10); return null; }
                }
                try
                {
                    _cams = new CamSide(delegate { Kick(RecordPauseMs); });
                    _camsFailedUtc = DateTime.MinValue;
                }
                catch (Exception ex)
                {
                    _cams = null;
                    _camsFailedUtc = DateTime.UtcNow;
                    Log.Write("camera watch: sensor activity monitor", ex);
                    Kick(CamRetryMs + 10);
                    return null;
                }
            }
            return _cams.Users();
        }

        private void ReleaseCameras()
        {
            if (_cams == null) return;
            _cams.Release();
            _cams = null;
        }

        // The apps, newest first, each once under its own name: the record's and the audio engine's (or
        // the cameras' monitor's) together - an app may be in either, or both.
        private List<MicUser> Users(Dictionary<string, ConsentUse> record, List<AudioUser> seen, HashSet<string> ignored)
        {
            Dictionary<string, MicUser> byKey = new Dictionary<string, MicUser>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, ConsentUse> e in record)
                if (!Ignored(e.Key, ignored))
                    byKey[e.Key] = new MicUser(e.Key, NameOf(e.Key, e.Value.Id, e.Value.Packaged), e.Value.Start);
            if (seen != null)
                foreach (AudioUser a in seen)
                    if (!byKey.ContainsKey(a.Key) && !Ignored(a.Key, ignored))
                        byKey[a.Key] = new MicUser(a.Key, NameOf(a.Key, a.Id, a.Packaged), 0);
            return Ordered(byKey.Values);
        }

        // Apps that take the microphone for as long as they run, to pass it on processed - noise removal,
        // a voice changer, a mixer - and with it often the camera: they would keep the line red all day,
        // and the app that really listens (through them) shows on its own. By exe name (without .exe).
        internal static readonly string[] AlwaysListening =
        {
            "NVIDIA Broadcast", "NVIDIA RTX Voice", "krisp",
            "voicemeeter", "voicemeeter_x64", "voicemeeterpro", "voicemeeterpro_x64", "voicemeeter8", "voicemeeter8x64",
            "SteelSeriesSonar", "SteelSeriesGG", "WaveLink", "VoicemodDesktop", "Voicemod"
        };

        // The names not to show: with always, the list above; and the user's own, separated by commas,
        // spaces trimmed and ".exe" dropped (a package name works too).
        internal static HashSet<string> Ignore(bool always, string extra)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (always) foreach (string n in AlwaysListening) set.Add(n);
            foreach (string part in (extra ?? "").Split(','))
            {
                string n = part.Trim();
                if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4).Trim();
                if (n.Length > 0) set.Add(n);
            }
            return set;
        }

        // Whether an app ("exe:<path>" or "pkg:<family>") is one of those: an exe by its file name, a
        // package by its name ("Vendor.App") or the last part of it ("App").
        internal static bool Ignored(string key, ICollection<string> names)
        {
            if (names == null || names.Count == 0 || string.IsNullOrEmpty(key)) return false;
            if (key.StartsWith("exe:", StringComparison.Ordinal))
            {
                string path = key.Substring(4);
                int slash = path.LastIndexOf('\\');
                string file = slash >= 0 ? path.Substring(slash + 1) : path;
                if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) file = file.Substring(0, file.Length - 4);
                return names.Contains(file);
            }
            if (key.StartsWith("pkg:", StringComparison.Ordinal))
            {
                string name = key.Substring(4);
                int us = name.IndexOf('_');
                if (us > 0) name = name.Substring(0, us);
                if (names.Contains(name)) return true;
                int dot = name.LastIndexOf('.');
                return dot >= 0 && names.Contains(name.Substring(dot + 1));
            }
            return false;
        }

        internal static List<MicUser> Ordered(IEnumerable<MicUser> users)
        {
            List<MicUser> list = new List<MicUser>(users);
            // Newest first; the ones with no start (the audio engine's alone) after them, by name.
            list.Sort(delegate(MicUser a, MicUser b)
            {
                if (a.Since != b.Since) return b.Since.CompareTo(a.Since);
                int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key);
            });
            // The same app under two keys (an 8.3 path and its long one, two copies of one exe) shows once.
            List<MicUser> once = new List<MicUser>();
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (MicUser u in list) if (names.Add(u.Name)) once.Add(u);
            return once;
        }

        private string NameOf(string key, string id, bool packaged)
        {
            string n;
            if (_names.TryGetValue(key, out n)) return n;
            if (packaged) n = PackageNames.Lookup(id) ?? PackageNames.Pretty(id);
            else n = ExeName(id);
            if (_names.Count >= 256) _names.Clear();   // a long session with many short-lived tools
            _names[key] = n;
            return n;
        }

        private string ExeName(string path)
        {
            ProcNode node = new ProcNode();
            node.Path = path;
            try { node.Name = System.IO.Path.GetFileNameWithoutExtension(path); }
            catch (ArgumentException) { node.Name = path; }   // characters a path cannot have
            if (string.IsNullOrEmpty(node.Name)) node.Name = path;
            _friendly.NewPass();
            return _friendly.Label(node) ?? node.Name;
        }

        private void Publish(MicState st)
        {
            MicState was = _state;
            if (st.SameAs(was)) return;
            _state = st;
            EventHandler h = Changed;
            if (h != null)
            {
                try { h(this, EventArgs.Empty); }
                catch (Exception ex) { Log.Write("microphone watch", ex); }
            }
        }

        // Everything let go: the notifications, and the audio engine's objects on the worker.
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _wantMic = _wantCam = false;
                _release = true;
                Watches();
            }
            Request();   // releases the audio objects where they were made
            Timer t = _timer;
            _timer = null;
            if (t != null) t.Dispose();
        }

        // ---- the mute, worked out ----

        // The mute of the microphones shown: muted when every one of them that says is muted.
        internal static MicMute MuteOf(IList<int> muted)
        {
            bool any = false, all = true;
            foreach (int m in muted)
            {
                if (m < 0) continue;
                any = true;
                if (m == 0) all = false;
            }
            return !any ? MicMute.Unknown : (all ? MicMute.Muted : MicMute.NotMuted);
        }

        // A click's wish, carried out on every microphone shown. Returns how many took it.
        internal static int Apply(IList<IMuteTarget> targets, bool mute)
        {
            int n = 0;
            foreach (IMuteTarget t in targets)
                if (t.SetMute(mute)) n++;
            return n;
        }

        // ---- the record's notifications ----

        // One key watched for changes: Windows signals an event, the thread pool waits on it and calls
        // back, and the watch is armed again before anything is read, so a change made during the read is
        // not missed. Thread-agnostic (Windows 8 and later), so the thread that armed it may come and go.
        // A key deleted under the watch cannot be armed again: the watch is Dead then, says so with one
        // last call back, and MicWatch opens a new one at the next look.
        internal sealed class RegWatch : IDisposable
        {
            [DllImport("advapi32.dll")]
            private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool subtree, int filter, SafeWaitHandle evt, bool async);

            private const int REG_NOTIFY_CHANGE_NAME = 0x1, REG_NOTIFY_CHANGE_LAST_SET = 0x4;
            private const int REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000;

            // The parent's watch: keys added or removed directly under it, nothing deeper.
            public readonly bool Parent;
            private readonly RegistryKey _key;
            private readonly AutoResetEvent _event;
            private readonly Func<bool> _arm;
            private readonly Action _changed;
            private RegisteredWaitHandle _wait;
            private volatile bool _closed, _dead;

            private RegWatch(RegistryKey key, bool subtree, Action changed)
            {
                _key = key;
                Parent = !subtree;
                _changed = changed;
                _event = new AutoResetEvent(false);
                int filter = REG_NOTIFY_CHANGE_NAME | (subtree ? REG_NOTIFY_CHANGE_LAST_SET : 0) | REG_NOTIFY_THREAD_AGNOSTIC;
                _arm = delegate
                {
                    try { return RegNotifyChangeKeyValue(_key.Handle, subtree, filter, _event.SafeWaitHandle, true) == 0; }
                    catch (Exception) { return false; }   // closed meanwhile
                };
            }

            // A test's stand-in: no registry, arm says how arming went.
            internal RegWatch(Func<bool> arm, bool parent, Action changed)
            {
                _arm = arm;
                Parent = parent;
                _changed = changed;
            }

            public bool Dead { get { return _dead; } }

            // machine: HKLM rather than HKCU. subtree: the key and everything under it, values included;
            // otherwise only keys added to or removed from it. Null when the key is not there.
            public static RegWatch Open(bool machine, string path, bool subtree, Action changed)
            {
                RegistryKey k = null;
                try { k = (machine ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(path, false); }
                catch (Exception) { }
                if (k == null) return null;
                RegWatch w = new RegWatch(k, subtree, changed);
                if (!w._arm()) { w.Dispose(); return null; }
                w._wait = ThreadPool.RegisterWaitForSingleObject(w._event, w.Fired, null, Timeout.Infinite, false);
                return w;
            }

            internal void Fired(object state, bool timedOut)
            {
                if (_closed) return;
                if (!_arm()) _dead = true;
                try { _changed(); }
                catch (Exception ex) { Log.Write("microphone watch", ex); }
            }

            // Closing the key ends the pending notification (Windows signals the event one last time,
            // which nothing waits for any more).
            public void Dispose()
            {
                _closed = true;
                if (_wait != null) { _wait.Unregister(null); _wait = null; }
                if (_key != null) try { _key.Close(); } catch (Exception) { }
                if (_event != null) _event.Dispose();
            }
        }

        // ---- the audio engine ----

        internal sealed class AudioUser
        {
            public string Key, Id;
            public bool Packaged;
        }

        internal sealed class AudioSeen
        {
            public readonly List<AudioUser> Users = new List<AudioUser>();
            public MicMute Mute = MicMute.Unknown;
            public bool HasMic;
            public string MicName;
        }

        // ---- the cameras ----

        // Media Foundation's sensor activity monitor: told by the cameras' frame server whenever a process
        // starts or stops streaming from a camera, so nothing is asked again and again. Windows has no
        // other view of the camera's users a user can read now that the record is not kept up to date.
        // Made, used and released on the worker; its reports come on a thread of Media Foundation's.
        private sealed class CamSide
        {
            private MediaSensors.IMFSensorActivityMonitor _monitor;
            private readonly CamClient _client;
            private readonly int _ownPid;
            private bool _started;   // Media Foundation, which this ends again in Release

            // Started, the monitor first reports what streams now, then each change.
            public CamSide(Action changed)
            {
                _ownPid = System.Diagnostics.Process.GetCurrentProcess().Id;
                _client = new CamClient(changed);
                int hr = MediaSensors.MFStartup(MediaSensors.MF_VERSION, MediaSensors.MFSTARTUP_LITE);
                if (hr != 0) throw new COMException("Media Foundation would not start", hr);
                _started = true;
                MediaSensors.IMFSensorActivityMonitor m = null;
                try
                {
                    hr = MediaSensors.MFCreateSensorActivityMonitor(_client, out m);
                    if (hr != 0 || m == null) throw new COMException("no sensor activity monitor", hr);
                    hr = m.Start();
                    if (hr != 0) throw new COMException("the sensor activity monitor would not start", hr);
                    _monitor = m;
                }
                catch
                {
                    AudioSide.Free(m);
                    Shutdown();
                    throw;
                }
            }

            private void Shutdown()
            {
                if (!_started) return;
                _started = false;
                try { MediaSensors.MFShutdown(); } catch (Exception) { }
            }

            // The apps streaming from a camera now: a Store app by its package, anything else by its exe;
            // a process that has ended since its last report is left out.
            public List<AudioUser> Users()
            {
                List<AudioUser> users = new List<AudioUser>();
                HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (int pid in _client.Streaming())
                {
                    if (pid == _ownPid) continue;
                    AudioUser u = AudioSide.UserOf(pid);
                    if (u != null && keys.Add(u.Key)) users.Add(u);
                }
                return users;
            }

            public void Release()
            {
                if (_monitor != null)
                {
                    try { _monitor.Stop(); } catch (Exception) { }
                    AudioSide.Free(_monitor);
                    _monitor = null;
                }
                Shutdown();
            }
        }

        // The monitor's reports: per camera, the processes streaming from it now. A report tells of the
        // cameras it lists; one it does not list keeps what it was last told.
        private sealed class CamClient : MediaSensors.IMFSensorActivitiesReportCallback
        {
            private readonly object _lock = new object();
            private readonly Dictionary<string, int[]> _byCamera = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            private readonly Action _changed;

            public CamClient(Action changed) { _changed = changed; }

            public int OnActivitiesReport(MediaSensors.IMFSensorActivitiesReport report)
            {
                try
                {
                    Dictionary<string, int[]> told = Read(report);
                    string before = Key(Streaming());
                    lock (_lock) foreach (KeyValuePair<string, int[]> e in told) _byCamera[e.Key] = e.Value;
                    if (Key(Streaming()) != before) _changed();   // a report that changes nothing asks for no look
                }
                catch (Exception) { }
                return 0;
            }

            private static string Key(List<int> pids)
            {
                pids.Sort();
                StringBuilder sb = new StringBuilder();
                foreach (int p in pids) sb.Append(p).Append(',');
                return sb.ToString();
            }

            public List<int> Streaming()
            {
                List<int> pids = new List<int>();
                lock (_lock)
                    foreach (int[] list in _byCamera.Values)
                        foreach (int pid in list)
                            if (!pids.Contains(pid)) pids.Add(pid);
                return pids;
            }

            internal static Dictionary<string, int[]> Read(MediaSensors.IMFSensorActivitiesReport report)
            {
                Dictionary<string, int[]> told = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
                int n;
                if (report == null || report.GetCount(out n) != 0) return told;
                for (int i = 0; i < n; i++)
                {
                    MediaSensors.IMFSensorActivityReport r;
                    if (report.GetActivityReport(i, out r) != 0 || r == null) continue;
                    try
                    {
                        string camera = Text(r, true) ?? Text(r, false) ?? ("#" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        List<int> pids = new List<int>();
                        int count;
                        if (r.GetProcessCount(out count) != 0) count = 0;
                        for (int j = 0; j < count; j++)
                        {
                            MediaSensors.IMFSensorProcessActivity a;
                            if (r.GetProcessActivity(j, out a) != 0 || a == null) continue;
                            try
                            {
                                int pid, streaming;
                                if (a.GetProcessId(out pid) == 0 && pid > 0 && a.GetStreamingState(out streaming) == 0
                                    && streaming != 0 && !pids.Contains(pid))
                                    pids.Add(pid);
                            }
                            finally { AudioSide.Free(a); }
                        }
                        told[camera] = pids.ToArray();
                    }
                    finally { AudioSide.Free(r); }
                }
                return told;
            }

            // The camera's symbolic link (one per device), or else its name.
            private static string Text(MediaSensors.IMFSensorActivityReport r, bool link)
            {
                StringBuilder sb = new StringBuilder(1024);
                int written;
                int hr = link ? r.GetSymbolicLink(sb, sb.Capacity, out written) : r.GetFriendlyName(sb, sb.Capacity, out written);
                return hr == 0 && sb.Length > 0 ? sb.ToString() : null;
            }
        }

        // Everything held of the audio engine: the device enumerator (with its callback for microphones
        // coming and going), and per microphone its volume control (with its mute callback) and its
        // session manager. Made, used and released on the worker only.
        private sealed class AudioSide
        {
            private static readonly Guid Context = new Guid("8F6B4F6B-6C3A-4F0E-9B1E-4C6F61645669");   // LoadView's own changes

            private CoreAudio.IMMDeviceEnumerator _en;
            private readonly DeviceClient _client;
            private readonly List<Endpoint> _eps = new List<Endpoint>();
            private string _defaultId;
            private readonly Action _muteChanged, _sessionsChanged;
            private readonly int _ownPid;

            // At most this many sessions watched on one microphone: a session is a program that has opened
            // it, and they go when their programs do (see Sessions).
            private const int MaxWatched = 64;

            // Every microphone tells of its sessions coming and of their state changing (see Sessions): so
            // a program starting to take the sound is known at once, without asking again and again - which
            // the record cannot be relied on for any more. False while one of them could not be asked to.
            public bool EventsOk
            {
                get
                {
                    foreach (Endpoint ep in _eps) if (!ep.EventsOk) return false;
                    return true;
                }
            }

            public AudioSide(Action muteChanged, Action devicesChanged, Action sessionsChanged)
            {
                _muteChanged = muteChanged;
                _sessionsChanged = sessionsChanged;
                _ownPid = System.Diagnostics.Process.GetCurrentProcess().Id;
                _en = (CoreAudio.IMMDeviceEnumerator)new CoreAudio.MMDeviceEnumerator();
                _client = new DeviceClient(devicesChanged);
                if (_en.RegisterEndpointNotificationCallback(_client) != 0)
                    Log.Write("microphone watch: no device notifications; microphones are looked at again on each change of the record");
            }

            // The microphones (afresh after a change), which of them are in use and by whom, a click's
            // wish carried out on the ones shown (setMute: 1 mute, 0 unmute, -1 none) - after the devices
            // are known, so the first click after the engine was set up again works - and the mute.
            // A microphone used only by an ignored app counts as not in use.
            public AudioSeen Look(bool devicesDirty, int setMute, HashSet<string> ignored)
            {
                if (devicesDirty) Devices();
                AudioSeen seen = new AudioSeen();
                Dictionary<int, AudioUser> users = new Dictionary<int, AudioUser>();
                foreach (Endpoint ep in _eps)
                {
                    bool unknown;
                    List<int> pids = Sessions(ep, out unknown);
                    bool used = unknown;
                    foreach (int pid in pids)
                    {
                        AudioUser u;
                        if (!users.TryGetValue(pid, out u)) { u = UserOf(pid); users[pid] = u; }
                        if (u == null || !Ignored(u.Key, ignored)) used = true;
                    }
                    ep.InUse = used;
                }
                if (setMute >= 0)
                {
                    List<IMuteTarget> targets = new List<IMuteTarget>();
                    foreach (Endpoint ep in Shown()) if (ep.Volume != null) targets.Add(ep);
                    int n = Apply(targets, setMute == 1);
                    Log.Write("microphone: " + (setMute == 1 ? "muted" : "unmuted") + " on " + n + " of " + targets.Count + " microphone(s)");
                }
                foreach (Endpoint ep in _eps)
                {
                    bool muted = false;
                    int hr = ep.Volume != null ? ep.Volume.GetMute(out muted) : -1;
                    if (hr == 0) ep.Muted = muted ? 1 : 0;
                    else if (CoreAudio.Gone(hr)) throw new COMException("the audio engine went away", hr);
                }
                seen.HasMic = _eps.Count > 0;
                List<Endpoint> shown = Shown();
                List<int> flags = new List<int>();
                foreach (Endpoint ep in shown) flags.Add(ep.Muted);
                seen.Mute = MuteOf(flags);
                if (shown.Count > 0) seen.MicName = shown[0].Name;
                foreach (AudioUser u in users.Values) if (u != null && !Ignored(u.Key, ignored)) seen.Users.Add(u);
                return seen;
            }

            // The microphones in use, or with none in use the default one.
            private List<Endpoint> Shown()
            {
                List<Endpoint> used = new List<Endpoint>();
                foreach (Endpoint ep in _eps) if (ep.InUse) used.Add(ep);
                if (used.Count > 0) return used;
                foreach (Endpoint ep in _eps) if (ep.Id == _defaultId) { used.Add(ep); break; }
                return used;
            }

            // The microphones now: the ones still there are kept as they are, new ones get their volume
            // control and callback, the ones gone are let go.
            private void Devices()
            {
                List<string> ids = new List<string>();
                CoreAudio.IMMDeviceCollection col = null;
                try
                {
                    if (_en.EnumAudioEndpoints(CoreAudio.eCapture, CoreAudio.DEVICE_STATE_ACTIVE, out col) == 0 && col != null)
                    {
                        int n;
                        if (col.GetCount(out n) != 0) n = 0;
                        for (int i = 0; i < n; i++)
                        {
                            CoreAudio.IMMDevice d;
                            if (col.Item(i, out d) != 0 || d == null) continue;
                            string id;
                            if (d.GetId(out id) != 0 || id == null) { Free(d); continue; }
                            ids.Add(id);
                            if (Find(id) != null) { Free(d); continue; }
                            _eps.Add(NewEndpoint(id, d));
                        }
                    }
                }
                finally { Free(col); }
                for (int i = _eps.Count - 1; i >= 0; i--)
                    if (!ids.Contains(_eps[i].Id)) { _eps[i].Release(); _eps.RemoveAt(i); }

                _defaultId = null;
                CoreAudio.IMMDevice def;
                if (_en.GetDefaultAudioEndpoint(CoreAudio.eCapture, CoreAudio.eConsole, out def) == 0 && def != null)
                {
                    string id;
                    if (def.GetId(out id) == 0) _defaultId = id;
                    Free(def);
                }
            }

            private Endpoint Find(string id)
            {
                foreach (Endpoint ep in _eps) if (ep.Id == id) return ep;
                return null;
            }

            private Endpoint NewEndpoint(string id, CoreAudio.IMMDevice d)
            {
                Endpoint ep = new Endpoint();
                ep.Id = id;
                ep.Device = d;
                ep.Name = FriendlyName(d);
                object o;
                Guid iid = typeof(CoreAudio.IAudioEndpointVolume).GUID;
                if (d.Activate(ref iid, CoreAudio.CLSCTX_ALL, IntPtr.Zero, out o) == 0 && o != null)
                {
                    ep.Volume = (CoreAudio.IAudioEndpointVolume)o;
                    ep.Callback = new VolumeClient(ep, _muteChanged);
                    if (ep.Volume.RegisterControlChangeNotify(ep.Callback) != 0) ep.Callback = null;
                    bool muted;
                    if (ep.Volume.GetMute(out muted) == 0) ep.Muted = muted ? 1 : 0;
                }
                return ep;
            }

            private static string FriendlyName(CoreAudio.IMMDevice d)
            {
                CoreAudio.IPropertyStore ps = null;
                try
                {
                    if (d.OpenPropertyStore(CoreAudio.STGM_READ, out ps) != 0 || ps == null) return null;
                    CoreAudio.PROPERTYKEY key = CoreAudio.PKEY_Device_FriendlyName;
                    CoreAudio.PROPVARIANT v;
                    if (ps.GetValue(ref key, out v) != 0) return null;
                    try { return v.vt == CoreAudio.VT_LPWSTR && v.p != IntPtr.Zero ? Marshal.PtrToStringUni(v.p) : null; }
                    finally { CoreAudio.PropVariantClear(ref v); }
                }
                catch (Exception) { return null; }
                finally { Free(ps); }
            }

            // The programs taking this microphone's sound right now: its active sessions' process IDs.
            // unknown: an active session that belongs to no single process.
            //
            // On the way, the microphone is asked to tell of new sessions (once), and each session of its
            // state changing, so that the next change asks for a look by itself (see MicWatch.Look). Windows
            // only tells of sessions once they have been listed, which this does at every look; a session
            // is watched before its state is read, so a start in between is not missed. A session no longer
            // listed (its program has ended) is let go.
            private List<int> Sessions(Endpoint ep, out bool unknown)
            {
                List<int> pids = new List<int>();
                unknown = false;
                if (ep.Sessions == null)
                {
                    object o;
                    Guid iid = typeof(CoreAudio.IAudioSessionManager2).GUID;
                    if (ep.Device.Activate(ref iid, CoreAudio.CLSCTX_ALL, IntPtr.Zero, out o) != 0 || o == null)
                    {
                        ep.EventsOk = false;
                        return pids;
                    }
                    ep.Sessions = (CoreAudio.IAudioSessionManager2)o;
                }
                CoreAudio.IAudioSessionEnumerator se;
                int hr = ep.Sessions.GetSessionEnumerator(out se);
                if (CoreAudio.Gone(hr)) throw new COMException("the audio engine went away", hr);
                if (hr != 0 || se == null) { ep.EventsOk = false; return pids; }
                if (ep.Notify == null)
                {
                    SessionClient c = new SessionClient(_sessionsChanged);
                    hr = ep.Sessions.RegisterSessionNotification(c);
                    if (CoreAudio.Gone(hr)) { Free(se); throw new COMException("the audio engine went away", hr); }
                    if (hr == 0) ep.Notify = c;
                }
                bool watchedAll = ep.Notify != null;
                HashSet<string> listed = new HashSet<string>(StringComparer.Ordinal);
                try
                {
                    int n;
                    if (se.GetCount(out n) != 0) { ep.EventsOk = false; return pids; }
                    for (int i = 0; i < n; i++)
                    {
                        CoreAudio.IAudioSessionControl2 s;
                        if (se.GetSession(i, out s) != 0 || s == null) continue;
                        bool kept = false;
                        try
                        {
                            string inst = InstanceId(s);
                            if (inst == null) watchedAll = false;
                            else
                            {
                                listed.Add(inst);
                                if (!ep.Watched.ContainsKey(inst) && !ep.Expired.Contains(inst))
                                {
                                    if (ep.Watched.Count >= MaxWatched) watchedAll = false;
                                    else
                                    {
                                        StateClient sc = new StateClient(_sessionsChanged);
                                        int rh = s.RegisterAudioSessionNotification(sc);
                                        if (CoreAudio.Gone(rh)) throw new COMException("the audio engine went away", rh);
                                        if (rh == 0) { ep.Watched[inst] = new WatchedSession(s, sc); kept = true; }
                                        else watchedAll = false;
                                    }
                                }
                            }
                            int state;
                            if (s.GetState(out state) != 0) continue;
                            if (state == CoreAudio.AudioSessionStateExpired && inst != null)
                            {
                                // No streams left. While its program runs (a call over, Teams still open) it
                                // stays watched: the next call may bring it back. Once the program has ended it
                                // is let go, so that holding it does not keep it listed - nor a session of
                                // every program that ever used the microphone.
                                int epid;
                                if (s.GetProcessId(out epid) >= 0 && epid > 0 && !Runs(epid))
                                {
                                    WatchedSession w;
                                    if (ep.Watched.TryGetValue(inst, out w)) { w.Release(); ep.Watched.Remove(inst); }
                                    ep.Expired.Add(inst);
                                }
                                continue;
                            }
                            if (state != CoreAudio.AudioSessionStateActive) continue;
                            if (s.IsSystemSoundsSession() == 0) continue;
                            int pid;
                            if (s.GetProcessId(out pid) < 0 || pid <= 0) unknown = true;
                            else if (pid != _ownPid && !pids.Contains(pid)) pids.Add(pid);
                        }
                        finally { if (!kept) Free(s); }
                    }
                }
                finally { Free(se); }
                ep.Expired.IntersectWith(listed);
                List<string> gone = null;
                foreach (string inst in ep.Watched.Keys)
                    if (!listed.Contains(inst)) { if (gone == null) gone = new List<string>(); gone.Add(inst); }
                if (gone != null)
                    foreach (string inst in gone)
                    {
                        ep.Watched[inst].Release();
                        ep.Watched.Remove(inst);
                    }
                ep.EventsOk = watchedAll;
                return pids;
            }

            // Whether a process still runs - given the benefit of the doubt when it cannot be looked into.
            private static bool Runs(int pid)
            {
                IntPtr h = CoreAudio.OpenProcess(CoreAudio.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h == IntPtr.Zero) return Marshal.GetLastWin32Error() != 87;   // ERROR_INVALID_PARAMETER: no such process
                try
                {
                    int code;
                    return !CoreAudio.GetExitCodeProcess(h, out code) || code == CoreAudio.STILL_ACTIVE;
                }
                finally { CoreAudio.CloseHandle(h); }
            }

            // The session's instance ID: one per program's use of the device, unlike the session ID.
            private static string InstanceId(CoreAudio.IAudioSessionControl2 s)
            {
                IntPtr p;
                if (s.GetSessionInstanceIdentifier(out p) != 0 || p == IntPtr.Zero) return null;
                try { return Marshal.PtrToStringUni(p); }
                finally { Marshal.FreeCoTaskMem(p); }
            }

            // A process by its ID: a Store app by its package, anything else by its exe. Null when it is
            // gone, or not ours to open (a service: the record has those).
            internal static AudioUser UserOf(int pid)
            {
                IntPtr h = CoreAudio.OpenProcess(CoreAudio.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h == IntPtr.Zero) return null;
                try
                {
                    AudioUser u = new AudioUser();
                    int len = 256;
                    StringBuilder fam = new StringBuilder(len);
                    if (CoreAudio.GetPackageFamilyName(h, ref len, fam) == 0 && fam.Length > 0)
                    {
                        u.Id = fam.ToString();
                        u.Packaged = true;
                        u.Key = "pkg:" + u.Id.ToLowerInvariant();
                    }
                    else
                    {
                        int size = 1024;
                        StringBuilder path = new StringBuilder(size);
                        if (!CoreAudio.QueryFullProcessImageName(h, 0, path, ref size) || size == 0) return null;
                        u.Id = path.ToString();
                        u.Key = "exe:" + u.Id.ToLowerInvariant();
                    }
                    return u;
                }
                catch (EntryPointNotFoundException) { return null; }
                finally { CoreAudio.CloseHandle(h); }
            }

            public void Release()
            {
                foreach (Endpoint ep in _eps) ep.Release();
                _eps.Clear();
                if (_en != null)
                {
                    try { _en.UnregisterEndpointNotificationCallback(_client); } catch (Exception) { }
                    Free(_en);
                    _en = null;
                }
            }

            internal static void Free(object o)
            {
                try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
                catch (Exception) { }
            }

            private sealed class Endpoint : IMuteTarget
            {
                public string Id, Name;
                public CoreAudio.IMMDevice Device;
                public CoreAudio.IAudioEndpointVolume Volume;
                public VolumeClient Callback;
                public CoreAudio.IAudioSessionManager2 Sessions;
                public SessionClient Notify;   // told of new sessions (see Sessions); null until it is
                public readonly Dictionary<string, WatchedSession> Watched =
                    new Dictionary<string, WatchedSession>(StringComparer.Ordinal);   // by instance ID
                public bool EventsOk;          // every session it has, and new ones, tell of their changes
                public readonly HashSet<string> Expired = new HashSet<string>(StringComparer.Ordinal);   // their programs ended: not watched again
                public bool InUse;
                private volatile int _muted = -1;   // written by the audio engine's callback too

                public int Muted { get { return _muted; } set { _muted = value; } }

                public bool SetMute(bool mute)
                {
                    if (Volume == null) return false;
                    Guid ctx = Context;
                    return Volume.SetMute(mute, ref ctx) == 0;
                }

                public void Release()
                {
                    foreach (WatchedSession w in Watched.Values) w.Release();
                    Watched.Clear();
                    Expired.Clear();
                    if (Sessions != null && Notify != null)
                        try { Sessions.UnregisterSessionNotification(Notify); } catch (Exception) { }
                    Notify = null;
                    EventsOk = false;
                    if (Volume != null && Callback != null)
                        try { Volume.UnregisterControlChangeNotify(Callback); } catch (Exception) { }
                    Free(Volume);
                    Free(Sessions);
                    Free(Device);
                    Volume = null;
                    Sessions = null;
                    Device = null;
                    Callback = null;
                }
            }

            // Called by the audio engine, on a thread of its own, whenever the volume or the mute of a
            // microphone changes: the new mute is taken from the notice itself and a look follows at once.
            private sealed class VolumeClient : CoreAudio.IAudioEndpointVolumeCallback
            {
                private readonly Endpoint _ep;
                private readonly Action _changed;

                public VolumeClient(Endpoint ep, Action changed) { _ep = ep; _changed = changed; }

                public int OnNotify(IntPtr data)
                {
                    try
                    {
                        if (data != IntPtr.Zero)
                        {
                            int muted = Marshal.ReadInt32(data, CoreAudio.MutedOffset) != 0 ? 1 : 0;
                            if (muted == _ep.Muted) return 0;   // only the volume moved
                            _ep.Muted = muted;
                        }
                        _changed();
                    }
                    catch (Exception) { }
                    return 0;
                }
            }

            // Microphones plugged in, pulled out, switched on or off in Windows, or a new default. Nothing
            // is done here but asking for a look: the audio engine must not be called back from inside its
            // own callback.
            private sealed class DeviceClient : CoreAudio.IMMNotificationClient
            {
                private readonly Action _changed;

                public DeviceClient(Action changed) { _changed = changed; }

                public int OnDeviceStateChanged(IntPtr id, int state) { return Changed(); }
                public int OnDeviceAdded(IntPtr id) { return Changed(); }
                public int OnDeviceRemoved(IntPtr id) { return Changed(); }

                public int OnDefaultDeviceChanged(int flow, int role, IntPtr id)
                {
                    return flow == CoreAudio.eCapture ? Changed() : 0;
                }

                // A name, a format, an enhancement: nothing this watches.
                public int OnPropertyValueChanged(IntPtr id, CoreAudio.PROPERTYKEY key) { return 0; }

                private int Changed()
                {
                    try { _changed(); } catch (Exception) { }
                    return 0;
                }
            }

            // A program has opened a microphone. As with every callback here, nothing is done but asking for
            // a look: the session is looked at - and watched - there, on the worker.
            private sealed class SessionClient : CoreAudio.IAudioSessionNotification
            {
                private readonly Action _changed;

                public SessionClient(Action changed) { _changed = changed; }

                public int OnSessionCreated(IntPtr newSession)
                {
                    try { _changed(); } catch (Exception) { }
                    return 0;
                }
            }

            // One session started or stopped taking the sound, or ended. Its name, icon, volume and
            // grouping are nothing this watches.
            private sealed class StateClient : CoreAudio.IAudioSessionEvents
            {
                private readonly Action _changed;

                public StateClient(Action changed) { _changed = changed; }

                public int OnDisplayNameChanged(IntPtr newDisplayName, IntPtr eventContext) { return 0; }
                public int OnIconPathChanged(IntPtr newIconPath, IntPtr eventContext) { return 0; }
                public int OnSimpleVolumeChanged(float newVolume, int newMute, IntPtr eventContext) { return 0; }
                public int OnChannelVolumeChanged(int channelCount, IntPtr newChannelVolumeArray, int changedChannel, IntPtr eventContext) { return 0; }
                public int OnGroupingParamChanged(IntPtr newGroupingParam, IntPtr eventContext) { return 0; }
                public int OnStateChanged(int newState) { return Changed(); }
                public int OnSessionDisconnected(int disconnectReason) { return Changed(); }

                private int Changed()
                {
                    try { _changed(); } catch (Exception) { }
                    return 0;
                }
            }

            // A session being watched: held, with its callback, until its program is gone or the
            // microphone is let go. Released on the worker, never from inside a callback.
            private sealed class WatchedSession
            {
                private CoreAudio.IAudioSessionControl2 _control;
                private StateClient _client;

                public WatchedSession(CoreAudio.IAudioSessionControl2 control, StateClient client)
                {
                    _control = control;
                    _client = client;
                }

                public void Release()
                {
                    if (_control != null && _client != null)
                        try { _control.UnregisterAudioSessionNotification(_client); } catch (Exception) { }
                    Free(_control);
                    _control = null;
                    _client = null;
                }
            }
        }
    }

    // Windows' audio engine (Core Audio): the interfaces as the Windows SDK declares them -
    // mmdeviceapi.h, endpointvolume.h, audiopolicy.h, propsys.h - every method in its place in the
    // vtable, including the ones LoadView never calls, and every one returning its HRESULT as is.
    internal static class CoreAudio
    {
        public const int eRender = 0, eCapture = 1;
        public const int eConsole = 0, eMultimedia = 1, eCommunications = 2;
        public const int DEVICE_STATE_ACTIVE = 0x1;
        public const int CLSCTX_ALL = 0x17;   // CLSCTX_INPROC_SERVER | INPROC_HANDLER | LOCAL_SERVER | REMOTE_SERVER
        public const int STGM_READ = 0;
        public const int AudioSessionStateActive = 1;
        public const int AudioSessionStateExpired = 2;   // audiosessiontypes.h: no streams left (for now)
        public const int STILL_ACTIVE = 259;
        public const ushort VT_LPWSTR = 31;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint SYNCHRONIZE = 0x00100000;
        // AUDIO_VOLUME_NOTIFICATION_DATA.bMuted, after the 16-byte event context GUID.
        public static readonly int MutedOffset = (int)Marshal.OffsetOf(typeof(AUDIO_VOLUME_NOTIFICATION_DATA), "bMuted");

        public static readonly PROPERTYKEY PKEY_Device_FriendlyName =
            new PROPERTYKEY(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);

        [StructLayout(LayoutKind.Sequential)]
        public struct PROPERTYKEY
        {
            public Guid fmtid;
            public int pid;
            public PROPERTYKEY(Guid f, int p) { fmtid = f; pid = p; }
        }

        // 24 bytes on x64, as PROPVARIANT is: the type, three reserved words, and a 16-byte union.
        [StructLayout(LayoutKind.Sequential)]
        public struct PROPVARIANT
        {
            public ushort vt;
            public ushort r1, r2, r3;
            public IntPtr p;
            public IntPtr p2;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct AUDIO_VOLUME_NOTIFICATION_DATA
        {
            public Guid guidEventContext;
            public int bMuted;
            public float fMasterVolume;
            public uint nChannels;
            public float afChannelVolumes0;   // [nChannels] in fact
        }

        // The audio service restarted (or a microphone was taken away mid-call): everything held of it is
        // dead, and is made afresh at the next look (see MicWatch.Audio).
        public static bool Gone(int hr)
        {
            return hr == unchecked((int)0x80010108)      // RPC_E_DISCONNECTED
                || hr == unchecked((int)0x800706BA)      // RPC_S_SERVER_UNAVAILABLE
                || hr == unchecked((int)0x88890004)      // AUDCLNT_E_DEVICE_INVALIDATED
                || hr == unchecked((int)0x88890010);     // AUDCLNT_E_SERVICE_NOT_RUNNING
        }

        [DllImport("ole32.dll")]
        public static extern int PropVariantClear(ref PROPVARIANT pv);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")]
        public static extern bool GetExitCodeProcess(IntPtr process, out int exitCode);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
        public static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetPackageFamilyName(IntPtr process, ref int length, StringBuilder name);

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        public class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore properties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMMNotificationClient
        {
            [PreserveSig] int OnDeviceStateChanged(IntPtr deviceId, int newState);
            [PreserveSig] int OnDeviceAdded(IntPtr deviceId);
            [PreserveSig] int OnDeviceRemoved(IntPtr deviceId);
            [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, IntPtr defaultDeviceId);
            [PreserveSig] int OnPropertyValueChanged(IntPtr deviceId, PROPERTYKEY key);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IPropertyStore
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
            [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
            [PreserveSig] int Commit();
        }

        [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAudioEndpointVolumeCallback
        {
            [PreserveSig] int OnNotify(IntPtr notifyData);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
            [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
            [PreserveSig] int GetChannelCount(out int count);
            [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
            [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(int channel, float levelDb, ref Guid eventContext);
            [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, ref Guid eventContext);
            [PreserveSig] int GetChannelVolumeLevel(int channel, out float levelDb);
            [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
            [PreserveSig] int GetVolumeStepInfo(out int step, out int stepCount);
            [PreserveSig] int VolumeStepUp(ref Guid eventContext);
            [PreserveSig] int VolumeStepDown(ref Guid eventContext);
            [PreserveSig] int QueryHardwareSupport(out int hardwareSupportMask);
            [PreserveSig] int GetVolumeRange(out float minDb, out float maxDb, out float incrementDb);
        }

        // IAudioSessionManager's two methods first, then IAudioSessionManager2's own.
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAudioSessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int streamFlags, out IntPtr sessionControl);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int streamFlags, out IntPtr audioVolume);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
            [PreserveSig] int RegisterSessionNotification(IAudioSessionNotification sessionNotification);
            [PreserveSig] int UnregisterSessionNotification(IAudioSessionNotification sessionNotification);
            [PreserveSig] int RegisterDuckNotification(IntPtr sessionId, IntPtr duckNotification);
            [PreserveSig] int UnregisterDuckNotification(IntPtr duckNotification);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int sessionCount);
            [PreserveSig] int GetSession(int sessionCount, out IAudioSessionControl2 session);
        }

        // IAudioSessionControl's nine methods first, then IAudioSessionControl2's own five.
        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName(out IntPtr name);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
            [PreserveSig] int GetIconPath(out IntPtr path);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
            [PreserveSig] int GetGroupingParam(out Guid groupingParam);
            [PreserveSig] int SetGroupingParam(ref Guid overrideValue, ref Guid eventContext);
            [PreserveSig] int RegisterAudioSessionNotification(IAudioSessionEvents newNotifications);
            [PreserveSig] int UnregisterAudioSessionNotification(IAudioSessionEvents newNotifications);
            [PreserveSig] int GetSessionIdentifier(out IntPtr id);
            [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
            [PreserveSig] int GetProcessId(out int pid);
            [PreserveSig] int IsSystemSoundsSession();
            [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
        }

        // A session created on a device (a program opening the microphone for the first time). The
        // session itself is not used: it is looked at, with the others, at the look this asks for.
        [ComImport, Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAudioSessionNotification
        {
            [PreserveSig] int OnSessionCreated(IntPtr newSession);
        }

        // One session's changes; only its state (active: the program takes the sound now) and its end
        // matter here.
        [ComImport, Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAudioSessionEvents
        {
            [PreserveSig] int OnDisplayNameChanged(IntPtr newDisplayName, IntPtr eventContext);
            [PreserveSig] int OnIconPathChanged(IntPtr newIconPath, IntPtr eventContext);
            [PreserveSig] int OnSimpleVolumeChanged(float newVolume, int newMute, IntPtr eventContext);
            [PreserveSig] int OnChannelVolumeChanged(int channelCount, IntPtr newChannelVolumeArray, int changedChannel, IntPtr eventContext);
            [PreserveSig] int OnGroupingParamChanged(IntPtr newGroupingParam, IntPtr eventContext);
            [PreserveSig] int OnStateChanged(int newState);
            [PreserveSig] int OnSessionDisconnected(int disconnectReason);
        }
    }

    // Media Foundation's sensor activity monitor (mfidl.h, Windows 10 1703 and later): which processes
    // stream from a camera, as the camera's frame server sees them. It is what tells the camera now that
    // Windows no longer keeps its record of the camera's users up to date where LoadView can read it (see
    // MicWatch). Every method in its place in the vtable, each returning its HRESULT as is.
    internal static class MediaSensors
    {
        // mfapi.h: MF_VERSION for Windows 7 and later (MF_SDK_VERSION 2, MF_API_VERSION 0x70), and
        // MFSTARTUP_LITE - no network sockets. The monitor cannot be made before Media Foundation is started
        // (measured: 0xC00D3E85 without), and each start is ended by a shutdown of its own.
        public const int MF_VERSION = 0x00020070;
        public const int MFSTARTUP_LITE = 0x1;

        // mfplat.dll and mfsensorgroup.dll are no KnownDLLs: from System32 alone, never from beside the exe.
        [DllImport("mfplat.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int MFStartup(int version, int flags);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int MFShutdown();

        [DllImport("mfsensorgroup.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int MFCreateSensorActivityMonitor(IMFSensorActivitiesReportCallback callback,
            out IMFSensorActivityMonitor monitor);

        [ComImport, Guid("D0CEF145-B3F4-4340-A2E5-7A5080CA05CB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFSensorActivityMonitor
        {
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
        }

        [ComImport, Guid("DE5072EE-DBE3-46DC-8A87-B6F631194751"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFSensorActivitiesReportCallback
        {
            [PreserveSig] int OnActivitiesReport(IMFSensorActivitiesReport sensorActivitiesReport);
        }

        [ComImport, Guid("683F7A5E-4A19-43CD-B1A9-DBF4AB3F7777"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFSensorActivitiesReport
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetActivityReport(int index, out IMFSensorActivityReport sensorActivityReport);
            [PreserveSig] int GetActivityReportByDeviceName([MarshalAs(UnmanagedType.LPWStr)] string symbolicName,
                out IMFSensorActivityReport sensorActivityReport);
        }

        [ComImport, Guid("3E8C4BE1-A8C2-4528-90DE-2851BDE5FEAD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFSensorActivityReport
        {
            [PreserveSig] int GetFriendlyName([MarshalAs(UnmanagedType.LPWStr)] StringBuilder friendlyName, int cchFriendlyName, out int written);
            [PreserveSig] int GetSymbolicLink([MarshalAs(UnmanagedType.LPWStr)] StringBuilder symbolicLink, int cchSymbolicLink, out int written);
            [PreserveSig] int GetProcessCount(out int count);
            [PreserveSig] int GetProcessActivity(int index, out IMFSensorProcessActivity processActivity);
        }

        [ComImport, Guid("39DC7F4A-B141-4719-813C-A7F46162A2B8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFSensorProcessActivity
        {
            [PreserveSig] int GetProcessId(out int pid);
            [PreserveSig] int GetStreamingState(out int streaming);
            [PreserveSig] int GetStreamingMode(out int mode);
            [PreserveSig] int GetReportTime(out long reportTime);
        }
    }
}
