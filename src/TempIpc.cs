using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace LoadView
{
    // Shared plumbing between the overlay (per-user, medium integrity) and the CPU-temperature
    // helper, which runs as SYSTEM through a scheduled task.
    //
    // Why SYSTEM: LibreHardwareMonitor reads the CPU die temperature by opening
    // \\?\GLOBALROOT\Device\PawnIO, whose DACL is Administrators/SYSTEM only. From a medium
    // token that CreateFile returns ERROR_ACCESS_DENIED and LHM degrades silently — which is why
    // the temperature stayed blank for standard (non-admin) users, who have no elevated token for
    // Task Scheduler's "HighestAvailable" to pick up.
    //
    // Layout, and why it is split three ways:
    //   %ProgramFiles%\LoadView\      Users:RX  the exe copy the task runs + LibreHardwareMonitor.
    //                                          Admin-only because SYSTEM executes and loads it;
    //                                          also the path shape default AppLocker/WDAC allow.
    //   %ProgramData%\LoadView\out\   Users:R   SYSTEM writes helper.log, user reads. (The readings
    //                                          themselves went through files here up to 3.4.0; they
    //                                          now go through shared memory, see SharedBlock.)
    //   %ProgramData%\LoadView\in\    Users:   list it and add files - no folders - and each file is
    //                                          its maker's alone (CREATOR OWNER); see SecureDir. The
    //                                          overlay writes helper.run and the request flags here;
    //                                          SYSTEM only ever looks at their metadata, by a handle
    //                                          that does not follow links - never writing into a
    //                                          user-writable folder is what stops a planted hard
    //                                          link from becoming an arbitrary SYSTEM write. (Up to
    //                                          4.1.2 Users had Modify here, folders included.)
    //   %APPDATA%\LoadView\                     unchanged per-user state (settings.ini, flags\).
    //
    // Since 3.5.0 the helper does two jobs, each on request: the CPU temperature (with chipset and
    // fans) and TOP NET, the network use per program. TOP NET needs no driver and no library, so a
    // setup for it alone skips both and says so in its stamp.
    internal static class TempIpc
    {
        // Bumped whenever this on-disk layout changes, so an older setup is detected and redone.
        // 3: the request flags in in\, readings in shared memory, the task renamed to "LoadView Helper".
        // 4: in\ lets users add files only (no folders), each file its maker's.
        public const string SetupSchema = "4";

        // Pinned LibreHardwareMonitor release (net472 build) and its verified SHA-256. This zip
        // bundles LibreHardwareMonitorLib.dll together with all of its runtime dependencies.
        public const string LhmVersion = "v0.9.6";
        private const string LhmUrl =
            "https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/download/v0.9.6/LibreHardwareMonitor.zip";
        private const string LhmSha256 =
            "086D9F1B5A99E643EDC2CFAAAC16051685B551E4C5AC0B32A57C58C0E529C001";
        // Sanity cap for a caller-supplied zip: the real one is ~1.5 MB, so anything near this is
        // already wrong and not worth hashing.
        private const long MaxLhmZipBytes = 64L * 1024 * 1024;

        // ---- paths: code (admin-only) ----

        public static string ProgDir()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LoadView");
        }
        public static string LibDir() { return Path.Combine(ProgDir(), "lib"); }
        public static string StageDir() { return Path.Combine(ProgDir(), "stage"); }
        public static string StagedExePath() { return Path.Combine(ProgDir(), "LoadView.exe"); }
        public static string LhmDllPath() { return Path.Combine(LibDir(), "LibreHardwareMonitorLib.dll"); }
        private static string OkMarker() { return Path.Combine(LibDir(), "lhm-" + LhmVersion + ".ok"); }
        private static string SetupStampPath() { return Path.Combine(ProgDir(), "setup.txt"); }

        // ---- paths: data channel, split by direction ----

        private static string SharedRoot()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LoadView");
        }
        public static string SharedDir() { return SharedRoot(); }
        public static string OutDir() { return Path.Combine(SharedRoot(), "out"); }
        public static string InDir() { return InDirForTest ?? Path.Combine(SharedRoot(), "in"); }
        // The test harness's own folder in place of in\ (LoadView itself never sets it).
        internal static string InDirForTest;

        // The overlay's heartbeat and requests are each account's own files: helper.run.<SID>,
        // wanttemp.<SID> and so on. in\ lets an account change and delete only the files it made, so
        // with one shared name two people signed in at once (fast user switching) could neither renew
        // the other's heartbeat nor take back the other's request. The helper takes the newest
        // heartbeat and a request anyone has made (see NewestOf).
        private static string _mySid;
        private static string Mine(string path)
        {
            if (_mySid == null)
            {
                try { _mySid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value; }
                catch { _mySid = "user"; }
            }
            return path + "." + _mySid;
        }

        private const string HeartbeatName = "helper.run";
        private static string HeartbeatPath() { return Mine(Path.Combine(InDir(), HeartbeatName)); }
        // Requests, by presence alone. In in\, the one folder the unprivileged overlay may write; the
        // SYSTEM helper only ever checks whether they exist and never opens them.
        //   wanttemp     read the CPU temperature (through the driver)
        //   widesensors  ... and probe the chipset and fans too
        //   wantnet      count the network use per program (TOP NET)
        public static string TempFlagPath() { return Path.Combine(InDir(), "wanttemp"); }
        public static string WideSensorsFlagPath() { return Path.Combine(InDir(), "widesensors"); }
        public static string NetFlagPath() { return Path.Combine(InDir(), "wantnet"); }
        public static string HelperLogPath() { return Path.Combine(OutDir(), "helper.log"); }

        // ---- setup stamp: what the elevated setup provisioned, so we can spot a stale install ----

        // Everything: the helper can read temperatures and the network.
        public static string ExpectedStamp()
        {
            return SetupSchema + "|" + AppInfo.Version + "|" + LhmVersion;
        }

        // TOP NET only: no driver, no sensor library.
        public static string NetOnlyStamp()
        {
            return SetupSchema + "|" + AppInfo.Version + "|none";
        }

        public static void WriteSetupStamp(bool withTemperature)
        {
            try { File.WriteAllText(SetupStampPath(), withTemperature ? ExpectedStamp() : NetOnlyStamp()); }
            catch (Exception ex) { HelperLog("write setup stamp: " + ex.Message); }
        }

        // What is installed now, as schema | version | library ("none" for TOP NET alone), or null.
        public static string[] InstalledStamp()
        {
            try
            {
                if (!File.Exists(SetupStampPath())) return null;
                string[] f = File.ReadAllText(SetupStampPath()).Trim().Split('|');
                return f.Length == 3 ? f : null;
            }
            catch { return null; }
        }

        // Current for this version, and - when the temperature is wanted - set up for it too. Either
        // stamp serves TOP NET.
        public static bool SetupStampCurrent(bool needTemperature)
        {
            try
            {
                if (!File.Exists(SetupStampPath())) return false;
                return StampServes(File.ReadAllText(SetupStampPath()).Trim(), needTemperature);
            }
            catch { return false; }
        }

        internal static bool StampServes(string stamp, bool needTemperature)
        {
            if (stamp == ExpectedStamp()) return true;
            return !needTemperature && stamp == NetOnlyStamp();
        }

        // ---- library provisioning (elevated setup only — never the SYSTEM helper) ----

        public static bool LibraryReady()
        {
            try { return File.Exists(OkMarker()) && File.Exists(LhmDllPath()); }
            catch { return false; }
        }

        // Put the pinned LibreHardwareMonitor build into the admin-only lib dir. The zip is the one the
        // overlay downloaded as the logged-on user (see DownloadLhmZipAsUser): the elevated setup
        // downloads nothing itself. It is checked and copied into the hardened staging dir from one
        // handle (see TakeSupplied), and the *copy* is hashed again before it is extracted.
        public static bool EnsureLibraryElevated(string suppliedZip)
        {
            try
            {
                if (LibraryReady()) return true;
                string lib = LibDir(), stage = StageDir();
                if (!Directory.Exists(lib) || !Directory.Exists(stage))
                { HelperLog("lib/stage dir missing -- harden step failed?"); return false; }

                string zip = Path.Combine(stage, "lhm-" + LhmVersion + ".zip");
                try { if (File.Exists(zip)) File.Delete(zip); } catch { }

                if (!TakeSupplied(suppliedZip, LhmSha256, MaxLhmZipBytes, zip, "sensor library zip"))
                {
                    HelperLog("lib: no usable zip handed over (the overlay could not download it?)");
                    try { if (File.Exists(zip)) File.Delete(zip); } catch { }
                    return false;
                }
                HelperLog("lib: using the zip the overlay downloaded");

                if (!HashEquals(zip, LhmSha256))
                {
                    HelperLog("lib: zip hash mismatch -- aborting");
                    try { File.Delete(zip); } catch { }
                    return false;
                }

                // Extract only the top-level *.dll entries (skip exe/pdb/xml/localized resources).
                // Entries containing a separator are skipped, which also rules out zip-slip.
                using (ZipArchive za = ZipFile.OpenRead(zip))
                {
                    foreach (ZipArchiveEntry e in za.Entries)
                    {
                        if (e.FullName.IndexOf('/') >= 0 || e.FullName.IndexOf('\\') >= 0) continue;
                        if (!e.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                        e.ExtractToFile(Path.Combine(lib, e.Name), true);
                    }
                }
                try { File.Delete(zip); } catch { }

                if (!File.Exists(LhmDllPath())) { HelperLog("lib: extract missing LHM dll"); return false; }
                File.WriteAllText(OkMarker(), LhmSha256);
                return true;
            }
            catch (Exception ex) { HelperLog("EnsureLibraryElevated: " + ex.Message); return false; }
        }

        // Copies a file handed to "--temp-setup" (the sensor library's zip, the PawnIO installer) to
        // dst in the staging folder - only when it is the pinned release. False, and nothing copied,
        // otherwise.
        //
        // This runs elevated with a caller-supplied path, so it is the one place where an
        // unprivileged (or merely careless) caller picks a file a privileged process will read. The
        // file is opened once (see SecureDir.OpenLocalPlainFile: a plain file on a local disk, no link,
        // not too big, readers only while it is open) and hashed and copied from that one handle: a
        // file that isn't the pinned release is never copied anywhere (naming something like
        // C:\Windows\System32\config\SAM puts none of its bytes into stage\), and nothing can be
        // swapped in between. The caller hashes the copy again all the same. Only a drive-letter path on
        // a fixed drive is opened at all: a share or a device path would have this elevated process
        // sign in to another computer, or read from somewhere nobody looked.
        internal static bool TakeSupplied(string path, string sha256, long maxBytes, string dst, string what)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                if (!OnLocalFixedDrive(path))
                { HelperLog("setup: supplied " + what + " is not on a local drive -> ignoring it"); return false; }
                string why;
                using (FileStream src = SecureDir.OpenLocalPlainFile(path, maxBytes, out why))
                {
                    if (src == null) { HelperLog("setup: supplied " + what + " refused: " + why); return false; }
                    string hash;
                    using (SHA256 sha = SHA256.Create()) hash = Hex(sha.ComputeHash(src));
                    if (!string.Equals(hash, sha256, StringComparison.OrdinalIgnoreCase))
                    { HelperLog("setup: supplied " + what + " is not the pinned release -> ignoring it"); return false; }
                    src.Position = 0;
                    using (FileStream copy = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
                        src.CopyTo(copy);
                    return true;
                }
            }
            catch (Exception ex) { HelperLog("setup: supplied " + what + " rejected: " + ex.Message); return false; }
        }

        // A plain drive-letter path on a fixed (local) drive: no share (\\server\...), no device or
        // \\?\ path, no mapped network drive, no removable or optical drive.
        internal static bool OnLocalFixedDrive(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || path.StartsWith("\\", StringComparison.Ordinal)
                    || path.StartsWith("//", StringComparison.Ordinal)) return false;
                if (path.Length < 3 || path[1] != ':' || (path[2] != '\\' && path[2] != '/')) return false;
                char d = char.ToUpperInvariant(path[0]);
                if (d < 'A' || d > 'Z') return false;
                return new DriveInfo(d.ToString()).DriveType == DriveType.Fixed;
            }
            catch { return false; }
        }

        // Where the overlay may put what it downloads for the setup, in order: %TEMP%, then
        // LoadView's own folder in %LOCALAPPDATA%.
        internal static string[] SetupDownloadDirs()
        {
            if (SetupDirsForTest != null) return SetupDirsForTest;
            return new string[] { Path.GetTempPath(),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LoadView") };
        }
        // The test harness's own folders in place of those (LoadView itself never sets it).
        internal static string[] SetupDirsForTest;

        // The first of those the elevated side will take files from: a drive-letter path on a fixed
        // drive (see OnLocalFixedDrive) that leads to a disk volume of this computer (see
        // SecureDir.FolderOnLocalDisk - not a RAM disk, an encrypted container's device or a share
        // behind a link). Null when none is: then there is no point in asking for administrator
        // rights at all.
        public static string SetupDownloadDir()
        {
            foreach (string d in SetupDownloadDirs())
            {
                try
                {
                    if (!OnLocalFixedDrive(d)) continue;
                    Directory.CreateDirectory(d);
                    if (SecureDir.FolderOnLocalDisk(d)) return d;
                }
                catch { }
            }
            return null;
        }

        // The names the overlay downloads to (see DownloadLhmZipAsUser, PawnIoSetup.DownloadInstallerAsUser).
        internal static string LhmDownloadName() { return "LoadView-lhm-" + LhmVersion + ".zip"; }

        // Once the setup has used them: they are not needed again unless it is (and then fetched
        // anew). Only LoadView's own names, in either folder SetupDownloadDir may have chosen.
        public static void DeleteSetupDownloads()
        {
            string[] names = { LhmDownloadName(), PawnIoSetup.InstallerDownloadName() };
            foreach (string d in SetupDownloadDirs())
                foreach (string n in names)
                {
                    try { string p = Path.Combine(d, n); if (File.Exists(p)) File.Delete(p); } catch { }
                }
        }

        // Fetch the pinned zip in the *user's* context, into dir (see SetupDownloadDir), for the setup
        // (see EnsureLibraryElevated). An elevated process — possibly running under a different admin
        // account — may not have the credentials a corporate proxy wants, whereas this one demonstrably
        // does, and the elevated setup downloads nothing itself. The elevated side re-hashes whatever
        // it is handed, so this is a convenience, not a trust decision. A copy from an earlier try is
        // used again when it is still the pinned release. Null when it could not be had.
        public static string DownloadLhmZipAsUser(string dir, Func<bool> stop)
        {
            string p = Path.Combine(dir, LhmDownloadName());
            try
            {
                if (File.Exists(p) && HashEquals(p, LhmSha256)) return p;
                if (DownloadAsUser(LhmUrl, p, MaxLhmZipBytes, stop) && HashEquals(p, LhmSha256)) return p;
                Log.Write(stop != null && stop() ? "LHM pre-download: cancelled"
                    : "LHM pre-download: too big, too slow, or not the pinned release");
            }
            catch (Exception ex) { Log.Write("LHM pre-download", ex); }
            try { if (File.Exists(p)) File.Delete(p); } catch { }
            return null;
        }

        // How long one download for the setup may take in all, whatever the server does.
        internal const int DownloadLimitSec = 180;

        // One download for the setup, as the logged-on user, on a worker thread (see
        // OverlayForm.PromptAndSetup): never more than maxBytes (a reply that keeps going is cut off and
        // its file deleted), never longer than DownloadLimitSec in all, and never waiting long on a
        // stalled reply. The system proxy, with this account's credentials for it alone: set on the
        // client they would also answer a sign-in challenge from the server itself, handing a Net-NTLM
        // hash to whatever answers for that host. (They are sent only when the proxy asks for them.)
        // True when the whole file arrived; whether it is the right file is the caller's question.
        // stop (may be null): asked between reads - the user cancelled - and the download given up.
        internal static bool DownloadAsUser(string url, string path, long maxBytes, Func<bool> stop)
        {
            // OR it in: this property is process-global, so assigning would drop TLS 1.3 and whatever
            // else the system default enables.
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            bool done = false;
            System.Diagnostics.Stopwatch took = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                WebRequest req = WebRequest.Create(url);
                req.Timeout = 30000;
                HttpWebRequest http = req as HttpWebRequest;   // always, but for the test harness's file: URLs
                if (http != null)
                {
                    http.ReadWriteTimeout = 30000;
                    http.AllowAutoRedirect = true;   // GitHub's release links redirect to its download host
                    http.MaximumAutomaticRedirections = 5;
                }
                try
                {
                    IWebProxy px = WebRequest.GetSystemWebProxy();
                    px.Credentials = CredentialCache.DefaultCredentials;
                    req.Proxy = px;
                }
                catch { }
                using (WebResponse resp = req.GetResponse())
                {
                    if (resp.ContentLength > maxBytes) return false;
                    using (Stream src = resp.GetResponseStream())
                    using (FileStream dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        byte[] buf = new byte[81920];
                        long total = 0;
                        int n;
                        while ((n = src.Read(buf, 0, buf.Length)) > 0)
                        {
                            total += n;
                            if (total > maxBytes) return false;
                            if (took.Elapsed.TotalSeconds > DownloadLimitSec || (stop != null && stop())) { req.Abort(); return false; }
                            dst.Write(buf, 0, n);
                        }
                    }
                }
                done = true;
                return true;
            }
            finally
            {
                if (!done) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
            }
        }

        // Drop the pre-2.10 per-user copies. These were written by the overlay's own account, so the
        // overlay is the right place to remove them — an elevated setup can't reliably find another
        // user's profile. settings.ini and flags\ are per-user state and stay.
        public static void CleanLegacyUserFiles()
        {
            try
            {
                string old = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LoadView");
                string lib = Path.Combine(old, "lib");
                if (Directory.Exists(lib)) Directory.Delete(lib, true);
                string[] stale = new string[] { "cputemp", "helper.run", "helper.log" };
                for (int i = 0; i < stale.Length; i++)
                {
                    string p = Path.Combine(old, stale[i]);
                    if (File.Exists(p)) File.Delete(p);
                }
            }
            catch (Exception ex) { Log.Write("legacy temp-file cleanup", ex); }
        }

        public static string Sha256Hex(string file)
        {
            using (FileStream fs = File.OpenRead(file))
            using (SHA256 sha = SHA256.Create())
                return Hex(sha.ComputeHash(fs));
        }

        private static string Hex(byte[] h)
        {
            StringBuilder sb = new StringBuilder(h.Length * 2);
            for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("X2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        internal static bool HashEquals(string file, string expectedHex)
        {
            return string.Equals(Sha256Hex(file), expectedHex, StringComparison.OrdinalIgnoreCase);
        }

        // ---- the readings: SYSTEM publishes, the overlay reads (see SharedBlock) ----
        //
        // Three blocks of shared memory, one per reading, each holding the same text the files in out\
        // held up to 3.4.0. out\ keeps only helper.log.
        private const string CpuTempBlock = "LoadView.CpuTemp";
        private const string SensorsBlock = "LoadView.Sensors";
        private const string NetBlock = "LoadView.Net";

        private static SharedBlock _wCpu, _wSensors, _wNet;   // the helper's
        private static SharedBlock _rCpu, _rSensors, _rNet;   // the overlay's, kept open once found
        private static bool _publishLogged;

        private static void Publish(ref SharedBlock block, string name, string text)
        {
            try
            {
                if (block == null)
                {
                    int err;
                    block = SharedBlock.Create(name, out err);
                    if (block == null)
                    {
                        if (!_publishLogged) HelperLog("publish: shared block " + name + " not created (error " + err + ")");
                        _publishLogged = true;
                        return;
                    }
                }
                block.Write(text);
            }
            catch { }
        }

        private static string Fetch(ref SharedBlock block, string name, out DateTime whenUtc)
        {
            whenUtc = DateTime.MinValue;
            try
            {
                if (block == null) block = SharedBlock.Open(name);
                return block == null ? null : block.Read(out whenUtc);
            }
            catch { return null; }
        }

        // ---- CPU temperature ----

        public static void WriteCpuTemp(double celsius)
        {
            Publish(ref _wCpu, CpuTempBlock, celsius.ToString("0.0", CultureInfo.InvariantCulture));
        }

        public static bool TryReadCpuTemp(out double celsius, out DateTime whenUtc)
        {
            celsius = 0;
            string text = Fetch(ref _rCpu, CpuTempBlock, out whenUtc);
            double c;
            if (text != null && text.Length <= 64
                && double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out c)
                && c > -50 && c < 150)
            { celsius = c; return true; }
            return false;
        }

        // ---- chipset temperatures and fan speeds ----
        //
        // One sensor per line after a version marker:
        //     v1
        //     t|/lpc/nct6797d/temperature/2|Chipset|54.0
        //     f|/lpc/nct6797d/fan/1|CPU Fan|2412
        // Written by SYSTEM, so it is trusted input — but it is still parsed defensively (size cap,
        // line cap, id charset, value range), because a parser that trusts its input is a parser nobody
        // can safely change later.
        private const int MaxSensorBytes = 64 * 1024;
        private const int MaxSensorLines = 200;

        public static void WriteSensors(SensorReading[] readings)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("v1\n");
            int n = 0;
            for (int i = 0; i < readings.Length && n < MaxSensorLines; i++)
            {
                SensorReading r = readings[i];
                if (string.IsNullOrEmpty(r.Id)) continue;
                sb.Append(r.Kind == SensorKind.Fan ? 'f' : 't').Append('|')
                  .Append(Clean(r.Id)).Append('|')
                  .Append(Clean(r.Label)).Append('|')
                  .Append(r.Value.ToString("0.0", CultureInfo.InvariantCulture)).Append('\n');
                n++;
            }
            Publish(ref _wSensors, SensorsBlock, sb.ToString());
        }

        public static SensorReading[] ReadSensors(out DateTime whenUtc)
        {
            string body = Fetch(ref _rSensors, SensorsBlock, out whenUtc);
            SensorReading[] r = ParseSensors(body);
            if (r == null) { whenUtc = DateTime.MinValue; return new SensorReading[0]; }
            return r;
        }

        internal static SensorReading[] ParseSensors(string body)
        {
            if (body == null || body.Length > MaxSensorBytes) return null;
            string[] lines = body.Split('\n');
            if (lines.Length == 0 || lines[0].Trim() != "v1") return new SensorReading[0];

            List<SensorReading> list = new List<SensorReading>();
            for (int i = 1; i < lines.Length && list.Count < MaxSensorLines; i++)
            {
                string[] f = lines[i].TrimEnd('\r').Split('|');
                if (f.Length != 4) continue;
                bool fan = f[0] == "f";
                if (!fan && f[0] != "t") continue;
                if (f[1].Length == 0 || f[1].Length > 120) continue;

                double v;
                if (!double.TryParse(f[3], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) continue;
                if (fan) { if (v < 0 || v > 20000) continue; }
                else { if (v <= 0 || v >= 150) continue; }

                SensorReading r;
                r.Id = f[1];
                r.Label = f[2].Length > 0 ? f[2] : f[1];
                r.Detail = "";
                r.Kind = fan ? SensorKind.Fan : SensorKind.Temperature;
                r.Value = v;
                list.Add(r);
            }
            return list.ToArray();
        }

        // ---- network: bytes per second by process, for TOP NET ----
        //
        //     v1
        //     ok|1.00            the window the rates cover, in seconds - or err|<Win32 code>
        //     1234|52340|1200    pid | received B/s | sent B/s
        //
        // Process IDs and numbers only. Names are looked up by the overlay, which already knows them,
        // and nothing about where the traffic went is kept anywhere. Published on every pass, empty or
        // not, so its age also tells the overlay the helper is alive.
        private const int MaxNetBytes = 16 * 1024;
        public const int MaxNetLines = 200;
        private const double MaxNetRate = 1e11;   // 100 GB/s: anything above is not a reading

        public static void WriteNet(Dictionary<int, long[]> bytes, double seconds)
        {
            Publish(ref _wNet, NetBlock, FormatNet(bytes, seconds));
        }

        internal static string FormatNet(Dictionary<int, long[]> bytes, double seconds)
        {
            if (seconds <= 0) seconds = 1;
            List<KeyValuePair<int, long[]>> rows = new List<KeyValuePair<int, long[]>>(bytes);
            rows.Sort(delegate(KeyValuePair<int, long[]> a, KeyValuePair<int, long[]> b)
            { return (b.Value[0] + b.Value[1]).CompareTo(a.Value[0] + a.Value[1]); });

            StringBuilder sb = new StringBuilder();
            sb.Append("v1\nok|").Append(seconds.ToString("0.00", CultureInfo.InvariantCulture)).Append('\n');
            for (int i = 0; i < rows.Count && i < MaxNetLines; i++)
            {
                long[] v = rows[i].Value;
                if (v[0] + v[1] <= 0) continue;
                sb.Append(rows[i].Key.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(Math.Round(v[0] / seconds).ToString("0", CultureInfo.InvariantCulture)).Append('|')
                  .Append(Math.Round(v[1] / seconds).ToString("0", CultureInfo.InvariantCulture)).Append('\n');
            }
            return sb.ToString();
        }

        // The trace could not be started: say why, so the overlay can tell the user rather than wait.
        public static void WriteNetError(int code)
        {
            Publish(ref _wNet, NetBlock, "v1\nerr|" + code.ToString(CultureInfo.InvariantCulture) + "\n");
        }

        // Received and sent bytes per second by process ID; null when there is nothing usable.
        // `error` is the helper's Win32 code when it reported that it could not trace.
        public static Dictionary<int, double[]> ReadNet(out DateTime whenUtc, out int error)
        {
            error = 0;
            DateTime when;
            string body = Fetch(ref _rNet, NetBlock, out when);
            Dictionary<int, double[]> d = ParseNet(body, out error);
            whenUtc = d != null || error != 0 ? when : DateTime.MinValue;
            return d;
        }

        // Written by SYSTEM into memory users can only read, so it is trusted - and parsed as if it
        // were not, for the same reason as the sensors.
        internal static Dictionary<int, double[]> ParseNet(string body, out int error)
        {
            error = 0;
            if (body == null || body.Length > MaxNetBytes) return null;
            string[] lines = body.Split('\n');
            if (lines.Length < 2 || lines[0].Trim() != "v1") return null;

            string[] head = lines[1].Trim().Split('|');
            if (head.Length == 2 && head[0] == "err")
            {
                int code;
                error = int.TryParse(head[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out code)
                        && code != 0 ? code : -1;
                return null;
            }
            if (head.Length != 2 || head[0] != "ok") return null;

            Dictionary<int, double[]> d = new Dictionary<int, double[]>();
            for (int i = 2; i < lines.Length && d.Count < MaxNetLines; i++)
            {
                string[] f = lines[i].TrimEnd('\r').Split('|');
                if (f.Length != 3) continue;
                int pid; double down, up;
                if (!int.TryParse(f[0], NumberStyles.None, CultureInfo.InvariantCulture, out pid) || pid <= 0) continue;
                if (!double.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out down)) continue;
                if (!double.TryParse(f[2], NumberStyles.None, CultureInfo.InvariantCulture, out up)) continue;
                if (down > MaxNetRate || up > MaxNetRate || d.ContainsKey(pid)) continue;
                d[pid] = new double[] { down, up };
            }
            return d;
        }

        // Keep the separator and newlines out of a field, so one odd sensor name cannot corrupt the
        // whole file.
        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length && sb.Length < 120; i++)
            {
                char c = s[i];
                if (c == '|' || c == '\r' || c == '\n') { sb.Append(' '); continue; }
                if (c < ' ') continue;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        // ---- heartbeat (the overlay writes to in\ while enabled; SYSTEM only looks at its metadata) ----

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "MoveFileExW")]

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool MoveFileEx(string from, string to, int flags);
        private const int MoveFileReplaceExisting = 1;

        // Prefix of the overlay's own new heartbeat files, before one is moved over helper.run.<SID> (see
        // WriteHeartbeat: only when there is no file of this process's own there to renew).
        // (It starts with a dot, so the helper's look for helper.run.* never takes one for a heartbeat.)
        private const string HeartbeatTempPrefix = ".helper.run.";

        // The heartbeat file this process put in place last, known by its identity (see
        // SecureDir.FileId). Up to 4.3.0 every heartbeat was a new file moved over the old one: every
        // 3 s while a job was on, about 28,800 new files a day, each a create, a write and a rename in a
        // row - the pattern antivirus models take for ransomware. Now a heartbeat gives that one file a
        // new time, and a new file is made only when it is not there any more (the first heartbeat of a
        // session, after ClearHeartbeat, after a setup made in\ afresh).
        private static SecureDir.FileId _beatFile;

        // A heartbeat. The SYSTEM helper watches only the time on the file (see HeartbeatWatch).
        //
        // The file this process made, if the name still leads to it, gets a new time - checked by its
        // identity through a handle that does not follow a link, and never opened for its content (see
        // SecureDir.TouchIfSame). Otherwise a new file under a name nobody else can have picked is moved
        // over helper.run. Nothing in in\ is ever written through a name that might be somebody else's:
        // another user may make files there, and a name made by somebody else may be a link that leads
        // anywhere. Moving a file over a name replaces that entry, link or not; it never writes through
        // it. (Nobody else can take the name from this process's file once it is in place: in\ lets an
        // account delete or replace only its own files, so only an administrator - a setup making in\
        // afresh - changes where it leads.)
        public static void WriteHeartbeat()
        {
            string dir = InDir();
            string tmp = null;
            try
            {
                if (!Directory.Exists(dir)) return;   // provisioned by the elevated setup
                if (_beatFile.Known && SecureDir.TouchIfSame(HeartbeatPath(), _beatFile)) return;
                _beatFile = new SecureDir.FileId();

                tmp = Path.Combine(dir, HeartbeatTempPrefix + Guid.NewGuid().ToString("N") + ".tmp");
                byte[] text = Encoding.ASCII.GetBytes(DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
                SecureDir.FileId made;
                using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(text, 0, text.Length);
                    fs.Flush();
                    SecureDir.IdOf(fs.SafeFileHandle, out made);
                }
                if (MoveFileEx(tmp, HeartbeatPath(), MoveFileReplaceExisting))
                {
                    tmp = null;
                    _beatFile = made;   // a rename keeps a file's identity
                }
            }
            catch { }
            finally
            {
                if (tmp != null) { try { File.Delete(tmp); } catch { } }
            }
        }

        // New heartbeat files this account left behind when something stopped it between writing one
        // and moving it into place. Only its own: everyone else's are theirs, and cannot be deleted
        // by this account anyway.
        public static void CleanHeartbeatTemps()
        {
            try
            {
                string dir = InDir();
                if (!Directory.Exists(dir)) return;
                string me = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
                foreach (string f in Directory.GetFiles(dir, HeartbeatTempPrefix + "*.tmp"))
                {
                    try
                    {
                        System.Security.Principal.IdentityReference owner = File.GetAccessControl(f,
                            System.Security.AccessControl.AccessControlSections.Owner)
                            .GetOwner(typeof(System.Security.Principal.SecurityIdentifier));
                        if (owner != null && owner.Value == me) File.Delete(f);
                    }
                    catch { }
                }
            }
            catch { }
        }

        // Ask the helper for (or stop asking for) chipset and fan probing. Takes effect when the
        // helper next opens the sensors, which is why the caller restarts it.
        public static void SetWideSensors(bool on) { SetFlag(WideSensorsFlagPath(), on); }

        // The two jobs. The helper looks at these on every pass, so they take effect within seconds.
        // Re-applied with every heartbeat: a setup that replaces an older in\ starts it empty.
        public static void SetWants(bool temperature, bool net)
        {
            SetFlag(TempFlagPath(), temperature);
            SetFlag(NetFlagPath(), net);
        }

        // A flag is its presence alone, so it is made as a new, empty file - CreateNew never opens a
        // name that already exists, whatever it is - and taken away by deleting the entry, which for a
        // link removes the link. This account's own (see Mine).
        private static void SetFlag(string p, bool on)
        {
            p = Mine(p);
            try
            {
                if (on)
                {
                    if (!Directory.Exists(InDir())) return;   // provisioned by the elevated setup
                    if (!File.Exists(p))
                        using (new FileStream(p, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                }
                else if (File.Exists(p)) File.Delete(p);
            }
            catch { }
        }

        // The helper's side: a plain file by that name, of any account, judged by its metadata alone
        // through a handle that does not follow links (SecureDir.ProbeFile). A folder or a link is no
        // flag.
        public static bool FlagSet(string p)
        {
            return NewestOf(Path.GetFileName(p)) >= 0;
        }

        // Looked at, at most, per name: whoever fills in\ with names is not owed an unbounded look by a
        // SYSTEM process.
        private const int MaxPerName = 64;

        // The newest last-write time among the plain files in in\ called `name` or `name.<anything>`
        // (one per account), or -1 when there is none. Listed by name, then each looked at by its
        // metadata alone, by a handle that does not follow a link - never opened for its content.
        private static long NewestOf(string name)
        {
            long newest = -1;
            try
            {
                string dir = InDir();
                if (!Directory.Exists(dir)) return -1;
                long stamp;
                if (SecureDir.ProbeFile(Path.Combine(dir, name), out stamp)) newest = stamp;
                int n = 0;
                foreach (string f in Directory.EnumerateFiles(dir, name + ".*"))
                {
                    if (++n > MaxPerName) break;
                    if (SecureDir.ProbeFile(f, out stamp) && stamp > newest) newest = stamp;
                }
            }
            catch { }
            return newest;
        }

        public static void ClearHeartbeat()
        {
            _beatFile = new SecureDir.FileId();   // the next heartbeat is a new file
            try { if (File.Exists(HeartbeatPath())) File.Delete(HeartbeatPath()); } catch { }
        }

        // The helper's side of the heartbeat: the newest heartbeat's last-write time, of any account, or
        // -1 when there is none. Read like a flag, by metadata alone; HeartbeatWatch decides from how it
        // changes, in awake time, whether an overlay is still there. (So while two people use LoadView
        // at once, one closing it - or restarting the helper for a new setting - leaves the helper to
        // the other.)
        public static long HeartbeatStamp()
        {
            return NewestOf(HeartbeatName);
        }

        // ---- diagnostics ----

        // Written by the elevated setup and the SYSTEM helper. The unprivileged overlay can only
        // read out\, so its own calls fall back to the opt-in per-user debug log.
        //
        // Deliberately never creates the directory. Users may create subfolders under
        // C:\ProgramData and CREATOR OWNER gets full control there, so a non-elevated caller
        // creating out\ would leave a user-owned folder with no hardened DACL — a folder the setup
        // would then have to refuse as not LoadView's own. Only the elevated setup makes these
        // folders (SecureDir.Create), which keeps "the feature off touches nothing under
        // C:\ProgramData" a property of the code rather than of which log lines happen to be
        // reachable today.
        // helper.log may be written with administrator or system rights: the ProgramData root and out\
        // are LoadView's own (admin-owned, no user may write, rename or delete them - see
        // SecureDir.IsAdminOnly, which judges each through one handle).
        public static bool LogFoldersSafe()
        {
            StringBuilder quiet = new StringBuilder();
            return SecureDir.IsAdminOnly(SharedDir(), quiet) && SecureDir.IsAdminOnly(OutDir(), quiet);
        }

        public static void HelperLog(string msg)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + "  " + msg + "\r\n";
            try
            {
                if (!Directory.Exists(OutDir())) { Log.Write("temp: " + msg); return; }
                // Self-truncate like Log.Write: this file lives in out\, which is read-only for
                // users, so nobody but an administrator could ever clean it up by hand.
                try
                {
                    FileInfo fi = new FileInfo(HelperLogPath());
                    if (fi.Exists && fi.Length > 256 * 1024) File.Delete(HelperLogPath());
                }
                catch { }
                File.AppendAllText(HelperLogPath(), line);
            }
            catch { Log.Write("temp: " + msg); }
        }
    }
}
