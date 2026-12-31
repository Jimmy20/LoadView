using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace LoadView
{
    // Time that stands still while the computer sleeps or hibernates.
    //
    // Everything that decides whether the helper or the overlay is still there is measured in this,
    // never in wall-clock time. On 27 Dec 2026 a PC woke from three days of hibernation: the helper
    // compared the heartbeat's wall-clock stamp with "now", saw it three days old and quit, and the
    // overlay, seeing no readings, started it again every 15 s - which Microsoft Defender took for an
    // attack. Asleep, nobody is late.
    internal static class AwakeClock
    {
        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);

        // Seconds of awake time since Windows started (the API counts 100 ns units).
        public static double Now()
        {
            try
            {
                ulong t;
                if (QueryUnbiasedInterruptTime(out t)) return t / 1e7;
            }
            catch { }
            return Environment.TickCount / 1000.0;   // not reached on Windows 7 and later
        }
    }

    // The SYSTEM helper's side of the heartbeat: is the overlay still there?
    //
    // The overlay gives in\helper.run a new time every few seconds (see TempIpc.WriteHeartbeat). The
    // helper never opens that file's content (it sits in the one folder a standard user may write) and
    // never trusts the time on it: it only notices that the time has CHANGED, and keeps its own count,
    // in awake time, of how long ago that was. So a heartbeat written seconds after a resume is fresh
    // however long the computer slept, and a clock set backwards or forwards changes nothing either.
    //
    // Modern Standby (S0 low-power idle, as on most current laptops) is different from sleep: the
    // computer counts as awake, so awake time runs on, but Windows freezes desktop programs - the
    // overlay among them - for minutes or hours, and the helper's own loop with them. A gap between
    // two looks that is far longer than the helper ever leaves between them means it was frozen
    // itself; the overlay was too, and gets the full limit again to write its next heartbeat.
    internal sealed class HeartbeatWatch
    {
        public const double LimitSec = 8.0;
        // The helper looks every 0.5 s (a step or two longer while it opens the sensors): a gap this
        // long can only be a freeze.
        public const double FrozenSec = 3.0;

        private readonly double _limit;
        private bool _seen;
        private long _stamp;
        private double _since;   // awake seconds when the stamp last changed, or when watching began
        private double _last;    // awake seconds of the previous look

        public HeartbeatWatch(double limitSec, double awakeNow)
        {
            _limit = limitSec;
            _since = _last = awakeNow;
        }

        // stamp: the heartbeat file's last-write time, or -1 when there is no such file.
        // False once the overlay has gone quiet for the limit, or has taken the file away.
        public bool Alive(long stamp, double awakeNow)
        {
            if (awakeNow - _last > FrozenSec) _since = awakeNow;   // frozen together: start counting again
            _last = awakeNow;
            if (stamp < 0)
            {
                // Seen and then deleted: the overlay is asking this helper to stop (it closed, or it
                // restarts it with new requests). Not there yet at all: the overlay writes it just
                // before it asks Task Scheduler for the helper, and the limit allows for the rest.
                if (_seen) return false;
            }
            else if (!_seen || stamp != _stamp)
            {
                _seen = true;
                _stamp = stamp;
                _since = awakeNow;
            }
            return awakeNow - _since < _limit;
        }
    }

    // What every mode that runs with administrator rights - the one-time setup, the removal and the
    // SYSTEM helper - does before anything else, and the check the overlay makes before it asks for
    // those rights.
    internal static class Elevation
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetDefaultDllDirectories(uint directoryFlags);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetDllDirectory(string lpPathName);

        private const uint LoadLibrarySearchUserDirs = 0x00000400;
        private const uint LoadLibrarySearchSystem32 = 0x00000800;

        // The command-line switches of the elevated modes (see Program).
        public static bool IsElevatedSwitch(string arg)
        {
            return arg == "--temp-helper" || arg == "--temp-setup" || arg == "--net-setup" || arg == "--temp-remove";
        }

        // First thing in an elevated mode:
        //  * native DLLs loaded by bare name from System32 (and folders added explicitly) - not from the
        //    exe's folder, which for the setup is wherever the user keeps LoadView (Downloads as likely
        //    as not). The CLR's own P/Invoke probing looks next to the exe first unless a DllImport says
        //    otherwise, so those the elevated modes use carry DefaultDllImportSearchPaths(System32);
        //    and nothing elevated starts while a DLL sits there at all (PlantedFile);
        //  * never the per-user debug log: it lives in a folder the user can write, where an elevated
        //    append could be redirected. (Off unless the overlay's settings turn it on, and these
        //    modes never load the settings - stated here so it stays that way.)
        //  * English, invariant: the log is for the author, and with no UI culture to match, no
        //    satellite resource assembly is ever looked for in a culture folder next to the exe.
        public static void EnterElevatedMode()
        {
            HardenDllSearch();
            Log.Enabled = false;
            try
            {
                CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
                Thread.CurrentThread.CurrentUICulture = CultureInfo.InvariantCulture;
            }
            catch { }
        }

        // System32 and nothing else for a native DLL loaded by name. Up to 4.1.2 the helper asked for
        // LOAD_LIBRARY_SEARCH_DEFAULT_DIRS, which puts the application's own folder back in front.
        public static void HardenDllSearch()
        {
            try
            {
                if (SetDefaultDllDirectories(LoadLibrarySearchSystem32 | LoadLibrarySearchUserDirs))
                    return;
            }
            catch { }
            try { SetDllDirectory(""); } catch { }
        }

        // A file beside LoadView.exe that Windows or .NET could load into an elevated process before
        // LoadView's own code runs, by name; null when there is none.
        //
        // LoadView is a portable exe, so it is often started from Downloads - a folder that anything
        // the browser saves lands in. Before Main runs, the .NET runtime loads system DLLs such as
        // version.dll by name, and Windows looks for those in the exe's folder first; a file of that
        // name planted there (a classic drive-by trick) would run with the administrator rights the
        // user just granted to the setup. No code of ours can stop a load that happens before our code
        // exists, so the setup is not started while any DLL sits next to the exe - and while a .config
        // does (it can make the runtime load an assembly of its own choosing at start) or a .local
        // redirection is there.
        public static string PlantedFile(string exePath)
        {
            try
            {
                if (string.IsNullOrEmpty(exePath)) return null;
                string dir = Path.GetDirectoryName(exePath);
                if (string.IsNullOrEmpty(dir)) return null;
                // "*.dll" also matches longer extensions ("x.dllold"): only real .dll names count.
                foreach (string f in Directory.GetFiles(dir, "*.dll"))
                    if (f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return Path.GetFileName(f);
                if (File.Exists(exePath + ".config")) return Path.GetFileName(exePath) + ".config";
                if (File.Exists(exePath + ".local") || Directory.Exists(exePath + ".local"))
                    return Path.GetFileName(exePath) + ".local";
            }
            catch (Exception ex) { Log.Write("planted-file check", ex); }
            return null;
        }

        // Both names this process may go by: the path it was started with, and where that finally
        // leads (a link to the exe has its own folder). Null when neither folder has anything.
        public static string PlantedBesideSelf()
        {
            string started = null, final = null;
            try { started = System.Windows.Forms.Application.ExecutablePath; } catch { }
            try { final = Updater.ExePath(); } catch { }
            string p = PlantedFile(started);
            if (p == null && final != null && !string.Equals(final, started, StringComparison.OrdinalIgnoreCase))
                p = PlantedFile(final);
            return p;
        }
    }
}
