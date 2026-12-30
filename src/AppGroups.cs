using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace LoadView
{
    // One process as the lists know it beyond its exe name: who started it, when, and - once asked
    // for - where its exe lives. ProcessSampler keeps one per running process and reuses it for as
    // long as the process lives, so nothing about it is looked up twice.
    internal sealed class ProcNode
    {
        public int Pid;
        public string Name;       // as Process.ProcessName would give it: the exe name without ".exe"
        public long Created;      // start time (FILETIME); 0 = not known
        public int Parent;        // the ID of the process that started it, as Windows recorded it
        // Its exe, read on demand (ProcessSampler.EnsurePath): only for the processes that may be
        // Windows' own, and for the apps whose name is about to be shown.
        public bool PathAsked;
        public bool Opened;       // LoadView could open it with limited query rights
        public string Path;       // null when not readable

        // What it is counted as, for the options it was worked out for (see AppGroups.Classify).
        public Who Who;
        public string WhoSig;
    }

    // What a process is counted as: Key groups it (its own exe name, or by app its host's); Windows
    // marks one of Windows' own processes, which the memory lists may fold into one line. Node is the
    // process the answer is about - the host, for a helper.
    internal sealed class Who
    {
        public string Key;
        public bool Windows;
        public ProcNode Node;
    }

    // Who really uses the memory: which processes belong to an app, and which are Windows itself.
    //
    // Two ideas, each behind its own switch in Settings:
    //
    // By app. Some programs show their windows through a browser engine that many unrelated apps
    // share under one exe name: the WebView2 runtime is how Teams, Outlook, OneDrive, Windows Search
    // and many VPN clients draw, and every one of their helpers is called msedgewebview2.exe. Added
    // up by exe name they make one big anonymous line, so each helper is counted under the app that
    // started it instead: the first process up its chain of parents that is not a helper itself.
    // Apps built on Chromium or Electron need none of this - their helpers carry the app's own exe
    // name and add up under it already - and neither do helpers named after their app (Steam's
    // steamwebhelper). With it on, a line also gets the app's own name from its exe ("Microsoft
    // Teams" for ms-teams.exe) instead of the file name.
    //
    // Windows as one line. In the memory lists, the processes that are Windows itself - the ones that
    // run whether or not anything was started, and that nobody can close - become one line, so the
    // apps that can be closed are the ones left to look at. See IsWindows for what counts, and
    // AloneBytes for the one exception: a part of Windows grown large keeps a line of its own.
    internal static class AppGroups
    {
        public const string WindowsKey = "\u0001windows";
        public const string CompressionName = "Memory Compression";

        // The shared engines whose exe name says nothing about the app using them. Interpreters
        // (node, python, java) are not on it: what starts them is as often a terminal or an editor
        // as the app they belong to.
        private static readonly HashSet<string> Helpers = Set(
            "msedgewebview2",               // Microsoft Edge WebView2 (Teams, Outlook, OneDrive, Search, ...)
            "CefSharp.BrowserSubprocess",   // the Chromium Embedded Framework in .NET apps
            "QtWebEngineProcess",           // Qt WebEngine
            "jcef_helper",                  // JetBrains' Chromium (IntelliJ and the other IDEs)
            "crashpad_handler");            // Chromium's crash reporter, which many apps ship as is

        // Processes that start programs rather than show them. A helper whose nearest non-helper
        // parent is one of these was started on someone's behalf (a service, the shell, a script),
        // and counting it there would be a guess - so it keeps its own name, as before.
        private static readonly HashSet<string> Launchers = Set(
            "explorer", "svchost", "services", "wininit", "winlogon", "userinit", "sihost", "taskhostw",
            "RuntimeBroker", "dllhost", "rundll32", "cmd", "powershell", "pwsh", "conhost", "OpenConsole",
            "WindowsTerminal");

        // Processes that are not programs at all: the kernel's own, which have no exe to check.
        private static readonly HashSet<string> Kernel = Set("System", "Registry", "Secure System", "Idle");

        // Windows itself: the processes that run whether or not anything was started, and that cannot
        // be closed short of signing out - the session and logon processes, the service hosts, the
        // compositor, the shell's own background hosts, input, search and the security sandboxes.
        //
        // Deliberately not on the list, so they keep a line of their own:
        //  - explorer: what it holds depends on the open windows and on other vendors' shell
        //    extensions loaded into it, and restarting it is a real remedy;
        //  - Microsoft Defender (MsMpEng, NisSrv, MpDefenderCoreService, the Sense processes): a
        //    security product that can be swapped for another one, which would show by name too;
        //  - Memory Compression: it holds other programs' memory, squeezed, not Windows' own (it gets
        //    a line of its own, "Compressed memory");
        //  - anything you start yourself even though it comes with Windows (Task Manager, Notepad,
        //    PowerShell, Remote Desktop, Settings), and the apps that ship with it (Edge, OneDrive,
        //    Widgets, Phone Link), which can all be closed or switched off.
        private static readonly HashSet<string> WindowsNames = Set(
            // session, logon, security
            "smss", "csrss", "wininit", "winlogon", "services", "lsass", "LsaIso", "NgcIso", "LogonUI",
            "fontdrvhost", "consent", "SgrmBroker", "SecurityHealthService", "SecurityHealthSystray",
            // service hosts and brokers
            "svchost", "WUDFHost", "dasHost", "dllhost", "RuntimeBroker", "taskhostw", "sihost", "conhost",
            "WmiPrvSE", "unsecapp", "spoolsv", "audiodg", "wlanext", "msdtc", "vds", "VSSVC", "sppsvc",
            "CompPkgSrv", "AggregatorHost", "backgroundTaskHost", "UserOOBEBroker", "DataExchangeHost",
            "SystemSettingsBroker", "smartscreen",
            // updates
            "MoUsoCoreWorker", "usocoreworker", "TiWorker", "TrustedInstaller", "upfc", "MusNotification",
            "MusNotifyIcon",
            // the shell's background hosts, input and search
            "dwm", "ctfmon", "TextInputHost", "StartMenuExperienceHost", "ShellExperienceHost", "ShellHost",
            "ApplicationFrameHost", "LockApp", "SearchHost", "SearchApp", "SearchIndexer",
            "SearchProtocolHost", "SearchFilterHost");

        private static HashSet<string> Set(params string[] names)
        {
            return new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        }

        public static bool IsHelper(string name) { return name != null && Helpers.Contains(name); }

        // A name that may be Windows' own: whether it is depends on where its exe is (IsWindows).
        public static bool IsWindowsName(string name)
        {
            return name != null && (WindowsNames.Contains(name) || Kernel.Contains(name));
        }

        private static string _windir;

        private static string WinDir()
        {
            if (_windir == null)
            {
                string w = "";
                try { w = Environment.GetFolderPath(Environment.SpecialFolder.Windows); } catch { }
                _windir = w.TrimEnd('\\') + "\\";
            }
            return _windir;
        }

        // Whether a process is Windows itself (see WindowsNames). The name alone is not enough: any
        // program can call itself svchost.exe, and hiding one like that inside "Windows" is the last
        // thing a monitor should do. So a named process counts only when its exe is in one of
        // Windows' own folders (InWindowsFolders) - or when LoadView cannot open it at all, which
        // means it runs under another account (the system, a service). Anything running under the
        // user's own account, elevated or not, opens with the limited rights LoadView asks for, so an
        // impostor started by the user is always judged by its path; one running as the system would
        // need administrator rights first.
        public static bool IsWindows(ProcNode n) { return IsWindows(n, WinDir()); }

        internal static bool IsWindows(ProcNode n, string windir)
        {
            if (n == null || n.Name == null) return false;
            if (Kernel.Contains(n.Name)) return n.PathAsked && (!n.Opened || n.Path == null);
            if (!WindowsNames.Contains(n.Name) || !n.PathAsked) return false;
            if (!n.Opened) return true;
            return n.Path != null && InWindowsFolders(n.Path, windir);
        }

        // The folders Windows' own processes run from, none of which a user can write to. Not "anywhere
        // under C:\Windows": Temp, Tasks, tracing and System32\spool\drivers\color, for instance, are
        // open to every user, and an exe placed there must not pass for Windows. So: the Windows folder
        // itself, System32 and SysWOW64 (and their wbem folders, where the WMI hosts live, and
        // System32\oobe, UserOOBEBroker's), exactly - and anything under SystemApps (the shell's
        // hosts), WinSxS and servicing (the update workers), which only the installer can touch.
        internal static bool InWindowsFolders(string path, string windir)
        {
            if (path == null || windir == null || windir.Length < 2) return false;
            int slash = path.LastIndexOf('\\');
            if (slash < 0) return false;
            string dir = path.Substring(0, slash + 1);
            if (!dir.StartsWith(windir, StringComparison.OrdinalIgnoreCase)) return false;
            string rest = dir.Substring(windir.Length);
            foreach (string exact in ExactDirs)
                if (string.Equals(rest, exact, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (string under in UnderDirs)
                if (rest.StartsWith(under, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static readonly string[] ExactDirs =
            { "", @"System32\", @"SysWOW64\", @"System32\wbem\", @"SysWOW64\wbem\", @"System32\oobe\" };
        private static readonly string[] UnderDirs = { @"SystemApps\", @"WinSxS\", @"servicing\" };

        // A part of Windows holding this much keeps a line of its own even with Windows as one line:
        // the window manager, the audio engine, the WMI and print hosts and the service hosts all run
        // other vendors' code (drivers, effects, providers, services), and one of them grown large is
        // exactly what the list is for. 2 % of the memory, but at least 128 MB - below that the usual
        // ones live (here: dwm 76 MB, the largest svchost 55 MB) - and at most 300 MB, which no part
        // of Windows needs on any machine.
        public static double AloneBytes(double totalRam)
        {
            const double MB = 1024.0 * 1024.0;
            double v = totalRam * 0.02;
            if (v < 128 * MB) v = 128 * MB;
            if (v > 300 * MB) v = 300 * MB;
            return v;
        }

        // The process a helper is counted under: its nearest ancestor that is not a helper, as long as
        // every step up is sure. A parent must still be running and must have started before its
        // child - otherwise the ID is a reused one that now belongs to something unrelated. Anything
        // unsure, an ancestor that only launches programs (Launchers) included, leaves the helper
        // where it was: counted under its own name, exactly as without the option.
        public static int HostOf(int pid, Dictionary<int, ProcNode> nodes)
        {
            ProcNode n;
            if (!nodes.TryGetValue(pid, out n) || !IsHelper(n.Name)) return pid;
            int cur = pid;
            for (int depth = 0; depth < 8; depth++)
            {
                ProcNode c = nodes[cur];
                ProcNode p;
                if (c.Parent <= 0 || c.Parent == cur || !nodes.TryGetValue(c.Parent, out p)) return pid;
                if (c.Created == 0 || p.Created == 0 || p.Created > c.Created) return pid;
                if (!IsHelper(p.Name)) return Launchers.Contains(p.Name) ? pid : c.Parent;
                cur = c.Parent;
            }
            return pid;
        }

        // What every process is counted as, by process ID: by app, a helper as its host. The answer
        // is kept on the node it came from for as long as the options stay the same, so a steady
        // process costs a lookup, not a rethink. With winOne the caller has read the exes of the
        // processes named like Windows' own (IsWindows needs them).
        public static Dictionary<int, Who> Classify(Dictionary<int, ProcNode> nodes, bool byApp, bool winOne)
        {
            string sig = (byApp ? "a" : "-") + (winOne ? "w" : "-");
            Dictionary<int, Who> who = new Dictionary<int, Who>(nodes.Count);
            foreach (KeyValuePair<int, ProcNode> kv in nodes)
            {
                ProcNode host = byApp ? nodes[HostOf(kv.Key, nodes)] : kv.Value;
                if (host.WhoSig != sig)
                {
                    Who w = new Who();
                    w.Key = host.Name;
                    w.Windows = winOne && IsWindows(host);
                    w.Node = host;
                    host.Who = w;
                    host.WhoSig = sig;
                }
                who[kv.Key] = host.Who;
            }
            return who;
        }
    }

    // What a line is called. Grouping is by exe name; the name shown is worked out from it at the
    // end, for the few lines that are shown - so an app's own name is read only for those (see
    // FriendlyNames). Immutable once handed out: the UI thread reads it while the sampler builds the
    // next one.
    internal sealed class Namer
    {
        public readonly bool ByApp, WinOne;
        private readonly Dictionary<string, string> _friendly;   // exe name -> the app's own name

        public Namer(bool byApp, bool winOne, Dictionary<string, string> friendly)
        {
            ByApp = byApp;
            WinOne = winOne;
            _friendly = friendly ?? new Dictionary<string, string>();
        }

        public string Label(string key)
        {
            if (key == AppGroups.WindowsKey) return Lang.T("Windows");
            bool grouped = ByApp || WinOne;
            if (key == AppGroups.CompressionName && grouped) return Lang.T("Compressed memory");
            string f;
            string l = ByApp && _friendly.TryGetValue(key, out f) && f != null ? f : key;
            // An exe that happens to be called Windows.exe must not pass for the line of that name.
            if (grouped && IsReserved(l)) l = key + ".exe";
            return l;
        }

        // A line that is not one app: the Windows line, Compressed memory.
        public bool IsAggregate(string key)
        {
            return key == AppGroups.WindowsKey || (key == AppGroups.CompressionName && (ByApp || WinOne));
        }

        // Whether the name for this key is settled; by app, the others are read on a later pass.
        public bool Known(string key)
        {
            return !ByApp || key == AppGroups.WindowsKey || key == AppGroups.CompressionName
                || AppGroups.IsWindowsName(key) || _friendly.ContainsKey(key);
        }

        private static HashSet<string> _reserved;

        // LoadView's own two line names, in every language.
        public static bool IsReserved(string label)
        {
            if (label == null) return false;
            HashSet<string> r = _reserved;
            if (r == null)
            {
                r = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string s in Lang.AllForms("Windows")) r.Add(s);
                foreach (string s in Lang.AllForms("Compressed memory")) r.Add(s);
                _reserved = r;
            }
            return r.Contains(label.Trim());
        }
    }

    // Apps' own names, from their exe's version information ("Microsoft Teams" for ms-teams.exe,
    // "Microsoft Outlook" for olk.exe), cached by path: each exe is read once per session, on the
    // sampler's thread, and only when its line is about to be shown. Anything unhelpful falls back to
    // the exe name.
    //
    // At most ReadsPerPass exes are read in one pass, so the first pass after starting stays as quick
    // as the others, and the rest follow on the next (shown by their exe names meanwhile). Only exes
    // on fixed drives are read: a network share that has gone away, or a USB stick or disc that is
    // slow to answer, could hold a read up for many seconds, and the lists with it.
    internal sealed class FriendlyNames
    {
        public const int ReadsPerPass = 32;
        // A cap for a long session with many short-lived tools; past it the cache simply starts over.
        private const int MaxCached = 512;
        // Descriptions too generic to tell one app from another (an Electron app that never set its
        // own, say).
        private static readonly HashSet<string> Generic = new HashSet<string>(
            new string[] { "electron", "application", "app", "launcher", "helper", "host", "service", "main" },
            StringComparer.OrdinalIgnoreCase);

        [DllImport("kernel32.dll")]
        private static extern uint GetLogicalDrives();

        private readonly Dictionary<string, string> _byPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<char, bool> _readable = new Dictionary<char, bool>();
        private uint _drives;
        private int _budget = ReadsPerPass;
        // Test hook: reads of the version information so far.
        public int Reads;
        // Where the description comes from, and what kind of drive a letter is; a test can stand in
        // for both.
        public Func<string, string> Describe = ReadDescription;
        public Func<char, DriveType> DriveTypeOf = TypeOfDrive;
        public Func<uint> Drives = GetLogicalDrives;

        // A new pass: a new allowance of reads, and the drive types looked at again if drives have come
        // or gone since (a stick plugged in, a share mapped to a letter).
        public void NewPass()
        {
            _budget = ReadsPerPass;
            uint d = 0;
            try { d = Drives(); } catch { }
            if (d != _drives) { _drives = d; _readable.Clear(); }
        }

        // The name to show for the app this process runs, or null when its exe has not been read yet
        // and the pass has used up its reads - the caller shows the exe name for now and asks again.
        public string Label(ProcNode n)
        {
            if (n.Path == null || !OnFixedDrive(n.Path)) return n.Name;
            string d;
            if (!_byPath.TryGetValue(n.Path, out d))
            {
                if (_budget <= 0) return null;
                _budget--;
                if (_byPath.Count >= MaxCached) _byPath.Clear();
                string raw = null;
                Reads++;
                try { raw = Describe(n.Path); } catch { }
                d = Clean(raw, n.Name);
                _byPath[n.Path] = d;
            }
            return d ?? n.Name;
        }

        // A drive letter's path on a fixed (or RAM) drive: only those are looked at on disk (see the class
        // comment). DataAppNames goes by it too.
        internal bool OnFixedDrive(string path)
        {
            if (path.Length < 3 || path[1] != ':' || path[2] != '\\') return false;   // \\server\share too
            char drive = char.ToUpperInvariant(path[0]);
            bool ok;
            if (!_readable.TryGetValue(drive, out ok))
            {
                DriveType t = DriveType.Unknown;
                try { t = DriveTypeOf(drive); } catch { }
                ok = t == DriveType.Fixed || t == DriveType.Ram;
                _readable[drive] = ok;
            }
            return ok;
        }

        private static DriveType TypeOfDrive(char drive)
        {
            return new DriveInfo(drive.ToString()).DriveType;
        }

        // The description, unless it is no name at all; null then. One that only repeats the exe name
        // is still taken for its capitals ("Notepad", "Firefox"); a file name ("Something.UI.dll") is
        // not a name, and a version number on the end ("... Synchronizer 26.3") is dropped. Refused
        // outright: invisible or direction-changing characters, and LoadView's own line names in any
        // language - an exe describing itself as "Windows" must not pass for the Windows line.
        internal static string Clean(string raw, string name)
        {
            if (raw == null) return null;
            string d = raw.Trim();
            for (int i = 0; i < d.Length; i++)
            {
                if (char.IsControl(d[i])) return null;
                if (char.GetUnicodeCategory(d[i]) == UnicodeCategory.Format) return null;
            }
            int sp = d.LastIndexOf(' ');
            if (sp > 0 && IsVersion(d.Substring(sp + 1))) d = d.Substring(0, sp).TrimEnd();
            if (d.Length == 0 || d.Length > 60 || Generic.Contains(d)) return null;
            if (d.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || d.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                return null;
            if (Namer.IsReserved(d)) return null;
            return d;
        }

        // "26.3", "v1.2.0": digits with at least one dot.
        private static bool IsVersion(string s)
        {
            int i = s.Length > 0 && (s[0] == 'v' || s[0] == 'V') ? 1 : 0;
            bool dot = false, digit = false;
            for (; i < s.Length; i++)
            {
                if (s[i] >= '0' && s[i] <= '9') digit = true;
                else if (s[i] == '.' && digit) dot = true;
                else return false;
            }
            return digit && dot;
        }

        private static string ReadDescription(string path)
        {
            if (!File.Exists(path)) return null;
            return FileVersionInfo.GetVersionInfo(path).FileDescription;
        }
    }
}
