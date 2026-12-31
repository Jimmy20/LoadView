using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace LoadView
{
    // One-time elevated provisioning for the accurate CPU temperature, plus the on-demand trigger
    // the unprivileged overlay uses afterwards.
    //
    // The reader must run as SYSTEM. LibreHardwareMonitor gets the CPU die temperature by opening
    // \\?\GLOBALROOT\Device\PawnIO, and that device's DACL is Administrators/SYSTEM only — from a
    // medium token the open fails with ERROR_ACCESS_DENIED and LHM simply reports no sensor. A task
    // registered with RunLevel=HighestAvailable does NOT fix that for a standard user: with no
    // elevated token to pick up, "highest available" is the ordinary medium one. Registering the
    // task's principal as SYSTEM works regardless of whether the logged-on user is an admin, and
    // still costs only the single UAC prompt at setup time.
    //
    // Because a SYSTEM task that any interactive user can start is a privilege-escalation primitive
    // if it runs code from a place a non-admin can write, setup stages the exe and the sensor
    // library into an admin-only directory, and makes every folder it uses with its final
    // permissions - or refuses one that is not its own (see SecureDir).
    //
    // Since 3.5.0 the same helper also serves TOP NET, which needs administrator rights for a
    // different reason (starting an event trace) and needs neither the driver nor the library. So
    // there are two setups: "--temp-setup" provisions everything, "--net-setup" only the staged exe
    // and the task. Each is one UAC prompt, and an existing driver and library are kept either way.
    //
    // Since 4.1.3 everything here talks to Task Scheduler through its COM API and checks PawnIO's
    // signature in-process: no schtasks.exe and no PowerShell is started, from the overlay or with
    // administrator rights.
    internal static class PawnIoSetup
    {
        public const string TaskName = "LoadView Helper";
        // Up to 3.4.0, when the helper did nothing but the CPU temperature. Setup and removal delete it.
        private const string LegacyTaskName = "LoadView CPU Temp Helper";
        private static readonly string[] TaskNames = { TaskName, LegacyTaskName };

        // Pinned PawnIO release — not /releases/latest/, so the bytes we vouch for cannot change
        // underneath us. LibreHardwareMonitor 0.9.6 ships PawnIO modules 2.2 and version-checks the
        // installed driver, so 2.2.0 is also the minimum that works.
        private const string PawnIoVersion = "2.2.0";
        private const string MinDriverVersion = "2.2.0";
        private const string InstallerUrl =
            "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";
        // PawnIO's author. Requiring the signer — not merely "some valid signature" — means a
        // validly signed installer from anybody else is refused.
        //
        // The subject is compared as a whole RDN, never as a substring: "CN=namazso.eu" occurs
        // inside "CN=namazso.eu.example.org" too, and a certificate for such a domain is obtainable
        // by whoever controls it. The thumbprint (SHA-1 of the certificate, read off the real
        // installer on 2026-08-12) is the exact identity and carries no parsing ambiguity.
        private const string InstallerCn = "namazso.eu";
        private const string InstallerThumbprint = "F380DCC9F706E2756A5047B832FFE719E1BC35F5";
        // SHA-256 of PawnIO_setup.exe 2.2.0 as served by the pinned release URL, measured on
        // 2026-08-12. Checked in addition to the signature, so the exact bytes are pinned too.
        private const string InstallerSha256 =
            "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";

        // SYSTEM + Administrators full control; INTERACTIVE (S-1-5-4) read + execute, i.e. "may
        // start this task, may not modify it". D:P blocks the Tasks folder's inheritable ACEs, and
        // the explicit owner matters because an owner implicitly holds WRITE_DAC.
        //
        // Deliberately not a specific user's SID: nothing has to be passed from the unprivileged
        // overlay into the elevated setup (which would be an SDDL-injection channel), it needs no
        // merging when a second user enables the feature, and INTERACTIVE is tighter than Users
        // since it is absent from service and network logons.
        internal const string TaskSddl = "O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FRFX;;;IU)";
        private const int TaskDontAddPrincipalAce = 0x10;
        private const int TaskCreateOrUpdate = 0x6;
        private const int TaskLogonServiceAccount = 5;   // TASK_LOGON_SERVICE_ACCOUNT

        // Exit codes of "--temp-setup" / "--net-setup" (and "--temp-remove"), for the overlay.
        public const int SetupOk = 0;
        public const int SetupFailed = 1;        // see helper.log
        public const int SetupDataNotOurs = 2;   // %ProgramData%\LoadView (or out\) exists and is not LoadView's own
        public const int SetupProgNotOurs = 3;   // %ProgramFiles%\LoadView (or lib\, stage\) likewise
        public const int SetupPlanted = 4;       // a DLL, .config or .local sits next to LoadView.exe

        // ---- detection ----

        // PawnIO's installed version, "" when absent. This is the same registry value LHM reads.
        private static string DriverVersionString()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("DisplayVersion");
                        if (v != null) return v.ToString();
                    }
                }
            }
            catch { }
            return "";
        }

        public static bool DriverInstalled()
        {
            Version have = ParseVersion(DriverVersionString());
            Version need = ParseVersion(MinDriverVersion);
            return have != null && need != null && have >= need;
        }

        private static Version ParseVersion(string s)
        {
            try { return string.IsNullOrEmpty(s) ? null : new Version(s.Trim()); }
            catch { return null; }
        }

        // Provisioned, current, and pointing where we expect - for the temperature too when it is
        // asked for; TOP NET needs only the staged exe and the task. Ordered cheapest-first so the
        // COM round-trip only happens once the on-disk state already looks right.
        public static bool Ready(bool temperature)
        {
            if (!TempIpc.SetupStampCurrent(temperature)) return false;
            if (!File.Exists(TempIpc.StagedExePath())) return false;
            if (temperature && !TempIpc.LibraryReady()) return false;
            if (temperature && !DriverInstalled()) return false;
            return TaskIsCurrent();
        }

        // The task exists, runs as SYSTEM, and launches the staged (admin-only) exe. Also returns
        // false for the pre-2.10 per-user task, so those installs get re-provisioned.
        private static bool TaskIsCurrent()
        {
            string xml = TaskXml();
            if (xml == null) return false;
            if (xml.IndexOf("S-1-5-18", StringComparison.OrdinalIgnoreCase) < 0) return false;
            return xml.IndexOf(TempIpc.StagedExePath(), StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ---- starting the helper (from the unprivileged overlay) ----

        // Ask Task Scheduler to start the helper — no UAC, because the task carries its own
        // privileges and INTERACTIVE has execute rights on it. before: the task as it was just before
        // the request, so that what Task Scheduler records afterwards can be told apart from what it
        // recorded earlier (HelperStarts.Classify). False when the request could not even be made.
        //
        // The overlay calls this from one place only, OverlayForm.StartHelper, and only as far as its
        // HelperStarts budget allows: at most two starts a session, none after the antivirus refused
        // one. A request while the helper already runs is refused by the task's IgnoreNew, which Task
        // Scheduler records as Last Result 0x800710E0; the task's state then still says Running.
        public static bool RunHelperTask(out TaskSnapshot before)
        {
            TaskSnapshot snap = new TaskSnapshot();
            bool asked = false;
            WithScheduler(delegate(object svc, object folder)
            {
                object task = GetTask(folder, TaskName);
                if (task == null) return;
                object running = null;
                try
                {
                    snap = Snapshot(task);
                    running = Inv(task, "Run", new object[] { null });   // VT_EMPTY: no parameters
                    asked = true;
                }
                catch (Exception ex) { Log.Write("helper task: Run", ex); }
                finally { Release(running); Release(task); }
            });
            before = snap;
            return asked;
        }

        // For the test harness's live modes, which predate the budget. LoadView itself never calls it.
        internal static void RunHelperTask()
        {
            TaskSnapshot ignored;
            RunHelperTask(out ignored);
        }

        // The task as Task Scheduler records it now; Found is false when it is not there or Task
        // Scheduler could not be asked. Read only.
        public static TaskSnapshot HelperTaskState()
        {
            TaskSnapshot snap = new TaskSnapshot();
            WithScheduler(delegate(object svc, object folder)
            {
                object task = GetTask(folder, TaskName);
                if (task == null) return;
                try { snap = Snapshot(task); }
                finally { Release(task); }
            });
            return snap;
        }

        private static TaskSnapshot Snapshot(object task)
        {
            TaskSnapshot s = new TaskSnapshot();
            s.Found = true;
            try { s.State = ToInt(GetProp(task, "State")); } catch { }
            try { s.LastResult = ToInt(GetProp(task, "LastTaskResult")); } catch { }
            try
            {
                object t = GetProp(task, "LastRunTime");
                if (t is DateTime) s.LastRun = (DateTime)t;
            }
            catch { }
            return s;
        }

        // An HRESULT may come back as a signed or an unsigned number, depending on the marshaller.
        private static int ToInt(object o)
        {
            return o == null ? 0 : unchecked((int)Convert.ToInt64(o, CultureInfo.InvariantCulture));
        }

        // ---- one-time elevated setup ----
        //   "LoadView.exe --temp-setup <lhmZipPath> <installerPath>"   everything: driver, library, exe, task
        //   "LoadView.exe --net-setup"                                 TOP NET only: exe and task
        // The two paths are what the overlay downloaded as the logged-on user (see
        // OverlayForm.PromptAndSetup); either may be "" when that part is installed already. The
        // setup itself downloads nothing. (Windows' own check of the installer's signature may still
        // look up online whether its certificate was revoked: see SignatureTrusted.)
        // The exit code is one of the Setup* codes above.

        public static int RunSetup(string[] argv)
        {
            bool temperature = !(argv != null && argv.Length > 1 && argv[1] == "--net-setup");
            string suppliedZip = temperature && argv != null && argv.Length > 2 ? argv[2] : null;
            string suppliedInstaller = temperature && argv != null && argv.Length > 3 ? argv[3] : null;

            // Nothing at all with these rights while something that could have been loaded with them
            // sits next to the exe. The overlay checked before it asked; this is the same check from
            // inside, for whatever arrived in between.
            if (Elevation.PlantedBesideSelf() != null) return SetupPlanted;

            // Notes go into a buffer until out\ - where helper.log lives - is known to be LoadView's
            // own and empty: a log line written into a folder somebody else controls, or onto a file
            // somebody planted there, is exactly the kind of elevated write this is about.
            StringBuilder notes = new StringBuilder();
            bool logReady = false;
            int code;
            try
            {
                // The running helper first: it writes helper.log and looks at in\, both about to change.
                StopHelper(notes);
                code = PrepareFolders(notes, out logReady);
            }
            catch (Exception ex)
            {
                notes.Append("folders: ").Append(ex.GetType().Name).Append(' ').Append(ex.Message).Append('\n');
                code = SetupFailed;
            }

            if (logReady)
            {
                TempIpc.HelperLog("setup: start (" + (temperature ? "temperature and TOP NET" : "TOP NET only")
                    + ", running as " + CurrentIdentity() + ")");
                Flush(notes);
            }
            // Otherwise the notes are dropped - an elevated process never writes the per-user debug
            // log - and the exit code is the whole answer.
            if (code != SetupOk)
            {
                if (logReady) TempIpc.HelperLog("setup: ABORT: the folders could not be prepared (code " + code + ")");
                return code;
            }

            try
            {
                // Ending the task kills the helper, so a network trace it had running outlives it.
                if (NetTrace.StopLeftover()) TempIpc.HelperLog("setup: stopped a leftover network trace session");

                if (!StageBinary()) { TempIpc.HelperLog("setup: ABORT: could not stage the exe"); return SetupFailed; }

                if (temperature)
                {
                    if (!EnsureDriver(suppliedInstaller)) { TempIpc.HelperLog("setup: ABORT: PawnIO not installed"); return SetupFailed; }

                    if (!TempIpc.EnsureLibraryElevated(suppliedZip))
                    { TempIpc.HelperLog("setup: ABORT: sensor library not available"); return SetupFailed; }
                }

                DeleteTask(null);   // drop any older task (incl. the pre-2.10 per-user one)
                if (!CreateSystemTask()) { TempIpc.HelperLog("setup: ABORT: task not created"); return SetupFailed; }

                // A TOP NET setup on a machine that already has the driver and the library keeps the
                // temperature working: the new exe reads it just as well.
                bool tempCapable = temperature || (TempIpc.LibraryReady() && DriverInstalled());
                TempIpc.WriteSetupStamp(tempCapable);
                Verify();
                bool ready = Ready(temperature);
                TempIpc.HelperLog("setup: done (ready for the temperature=" + Ready(true)
                    + ", for TOP NET=" + Ready(false) + ")");
                return ready ? SetupOk : SetupFailed;
            }
            catch (Exception ex)
            {
                TempIpc.HelperLog("setup fatal: " + ex.GetType().Name + " " + ex.Message);
                return SetupFailed;
            }
        }

        // Every folder the setup uses, made with its final permissions where it is missing and checked
        // where it exists - never wiped, re-ACLed or taken over when it is not LoadView's own (see
        // SecureDir). logReady: out\ is ours and empty, so helper.log may be written from now on.
        private static int PrepareFolders(StringBuilder notes, out bool logReady)
        {
            logReady = false;

            // %ProgramFiles%\LoadView: the exe the task runs and the library it loads. Only
            // administrators can make folders in Program Files, so one that is there was made by one;
            // all the same, only one that is admin-only is used.
            int code = Folder(TempIpc.ProgDir(), UsersAccess.ReadExecute, SetupProgNotOurs, notes);
            if (code == SetupOk) code = Folder(TempIpc.LibDir(), UsersAccess.ReadExecute, SetupProgNotOurs, notes);
            // Nothing unprivileged reads stage\ — only this elevated setup writes there. Keeping users
            // out matters because whatever path is handed to --temp-setup gets copied in: with Users:R
            // that turned an elevated run into a way to expose any file it can read.
            if (code == SetupOk) code = Folder(TempIpc.StageDir(), UsersAccess.None, SetupProgNotOurs, notes);
            if (code != SetupOk) return code;

            // %ProgramData%\LoadView: the root first (whoever controls it controls its sub-folders),
            // then out\, where SYSTEM writes the log and users only read.
            string root = TempIpc.SharedDir();
            code = Folder(root, UsersAccess.ReadExecute, SetupDataNotOurs, notes);
            if (code == SetupOk) code = Folder(TempIpc.OutDir(), UsersAccess.ReadExecute, SetupDataNotOurs, notes);
            if (code != SetupOk) return code;
            // out\ starts empty, as it always has: a helper.log from before is the old helper's.
            SecureDir.DeleteFiles(TempIpc.OutDir(), notes);
            logReady = true;

            // in\, where users add files. Up to 4.1.2 it gave all users Modify, sub-folders included,
            // and the setup then deleted the whole tree by path - which somebody who had filled it and
            // swapped a folder in it for a junction at the right moment could turn into an elevated
            // delete anywhere. Such an in\ is not entered by path at all: it is moved aside as it is
            // (by a handle; a link moves as itself), a new one is made in its place with its final
            // permissions, and the old one is deleted by handles that never follow a link. The root is
            // admin-only by now, so nobody else can put anything in its place meanwhile.
            string inDir = TempIpc.InDir();
            if (SecureDir.Exists(inDir) && !(Directory.Exists(inDir) && SecureDir.IsInFolder(inDir, notes)))
            {
                string aside = OldInPrefix + Guid.NewGuid().ToString("N").Substring(0, 12);
                // A folder cannot be renamed while a file in it is open, and the overlay that asked for
                // this setup still writes its heartbeat there every few seconds (a moment each time).
                bool moved = false;
                for (int i = 0; i < 5 && !moved; i++)
                {
                    if (i > 0) Thread.Sleep(400);
                    moved = SecureDir.RenameAside(inDir, aside, notes);
                }
                if (!moved) return SetupFailed;
                notes.Append("moved the old in\\ aside as ").Append(aside).Append('\n');
            }
            // This one, and any an earlier setup could not delete completely.
            RemoveOldIns(root, notes);
            code = Folder(inDir, UsersAccess.AddFiles, SetupDataNotOurs, notes);
            if (code != SetupOk) return code;

            // stage\ is scratch space, empty before use.
            SecureDir.DeleteFiles(TempIpc.StageDir(), notes);
            return SetupOk;
        }

        private const string OldInPrefix = "in.old-";

        private static int Folder(string path, UsersAccess users, int notOurs, StringBuilder notes)
        {
            FolderResult r = SecureDir.Prepare(path, users, notes);
            return r == FolderResult.Ok ? SetupOk : (r == FolderResult.NotOurs ? notOurs : SetupFailed);
        }

        // Older in\ folders moved aside, deleted by handle (see SecureDir.DeleteTree). The root is
        // admin-only, so what is listed here is what gets deleted. Whatever cannot be deleted now -
        // somebody may hold a file in it open - is reported and tried again by the next setup.
        private static bool RemoveOldIns(string root, StringBuilder notes)
        {
            bool all = true;
            try
            {
                foreach (string d in Directory.GetFileSystemEntries(root, OldInPrefix + "*"))
                {
                    if (SecureDir.DeleteTree(d, notes)) notes.Append("deleted ").Append(d).Append('\n');
                    else all = false;
                }
            }
            catch (Exception ex)
            {
                notes.Append("old in\\ folders: ").Append(ex.Message).Append('\n');
                all = false;
            }
            return all;
        }

        private static void Flush(StringBuilder notes)
        {
            foreach (string n in notes.ToString().Split('\n'))
                if (n.Length > 0) TempIpc.HelperLog("  " + n);
            notes.Length = 0;
        }

        // Undo everything setup created ("LoadView.exe --temp-remove", elevated). PawnIO itself is
        // left alone on purpose: other tools (LibreHardwareMonitor, HWiNFO) may be using it.
        //
        // Only what is LoadView's own is deleted, and only by handles that never follow a link (see
        // SecureDir.DeleteTree): a folder that is not admin-only is left where it is and reported.
        // An admin-only folder cannot be removed or replaced by anybody else, so what is opened is
        // what was checked - in\ inside it included, whatever users put there. 0 when all is gone.
        public static int RunRemove()
        {
            if (Elevation.PlantedBesideSelf() != null) return SetupPlanted;
            StringBuilder notes = new StringBuilder();
            bool clean = true;
            try
            {
                if (TempIpc.LogFoldersSafe()) TempIpc.HelperLog("remove: start");
                StopHelper(notes);
                // The task first, and nothing else unless it is gone: a SYSTEM task left behind must never
                // run from a C:\ProgramData\LoadView that anybody could make again once it is deleted.
                if (!DeleteTask(notes))
                {
                    if (TempIpc.LogFoldersSafe()) TempIpc.HelperLog("remove: the scheduled task could not be deleted -> folders left");
                    return SetupFailed;
                }
                if (NetTrace.StopLeftover()) notes.Append("stopped the network trace session\n");
                clean &= RemoveOurs(TempIpc.ProgDir(), notes);
                clean &= RemoveOurs(TempIpc.SharedDir(), notes);
            }
            catch (Exception ex)
            {
                notes.Append("remove failed: ").Append(ex.Message).Append('\n');
                clean = false;
            }
            // helper.log went with its folder, and an elevated process never writes the per-user
            // debug log: the exit code is the answer, 0 = all gone.
            return clean ? SetupOk : SetupFailed;
        }

        private static bool RemoveOurs(string dir, StringBuilder notes)
        {
            if (!SecureDir.Exists(dir)) return true;
            if (!Directory.Exists(dir) || !SecureDir.IsAdminOnly(dir, notes))
            {
                notes.Append(dir).Append(" is not LoadView's own: left alone, delete it by hand\n");
                return false;
            }
            return SecureDir.DeleteTree(dir, notes);
        }

        // ---- setup steps ----

        // Copy ourselves into the admin-only folder and let the task run *that* copy. The source is the
        // file this process was started from, never a path handed to us. (A running exe can still be
        // renamed and a new one put in its place by whoever may write its folder - which could equally
        // have replaced it before the UAC prompt: keep LoadView.exe in a folder of your own.)
        private static bool StageBinary()
        {
            try
            {
                string src;
                using (Process me = Process.GetCurrentProcess()) src = me.MainModule.FileName;
                string dst = TempIpc.StagedExePath();
                File.Copy(src, dst, true);
                TempIpc.HelperLog("setup: staged " + dst);
                return File.Exists(dst);
            }
            catch (Exception ex) { TempIpc.HelperLog("setup: stage exe: " + ex.Message); return false; }
        }

        // The PawnIO installer, as the overlay downloaded it (see DownloadInstallerAsUser): never bigger.
        internal const long MaxInstallerBytes = 16L * 1024 * 1024;

        internal static string InstallerDownloadName() { return "LoadView-PawnIO_setup-" + PawnIoVersion + ".exe"; }

        // Fetch the pinned PawnIO installer as the logged-on user, into dir (see
        // TempIpc.SetupDownloadDir), for the setup to install (see EnsureDriver): this process is the
        // one that has the proxy's credentials, and the elevated setup then downloads nothing itself.
        // The elevated side checks the file's hash and signature itself, so this is a convenience, not
        // a trust decision. A copy from an earlier try is used again when it is still the pinned
        // release. Null when it could not be had.
        public static string DownloadInstallerAsUser(string dir, Func<bool> stop)
        {
            string p = Path.Combine(dir, InstallerDownloadName());
            try
            {
                if (File.Exists(p) && TempIpc.HashEquals(p, InstallerSha256)) return p;
                if (TempIpc.DownloadAsUser(InstallerUrl, p, MaxInstallerBytes, stop) && TempIpc.HashEquals(p, InstallerSha256))
                    return p;
                Log.Write(stop != null && stop() ? "PawnIO pre-download: cancelled"
                    : "PawnIO pre-download: too big, too slow, or not the pinned release");
            }
            catch (Exception ex) { Log.Write("PawnIO pre-download", ex); }
            try { if (File.Exists(p)) File.Delete(p); } catch { }   // an exe that is not the one we vouch for
            return null;
        }

        private static bool EnsureDriver(string suppliedInstaller)
        {
            if (DriverInstalled())
            {
                TempIpc.HelperLog("setup: PawnIO already installed (" + DriverVersionString() + ")");
                return true;
            }

            // The installer the overlay downloaded is checked and copied from one handle - only the
            // pinned release is copied anywhere (see TempIpc.TakeSupplied) - into the hardened staging
            // folder, and checked again and run *there*, where nobody else can swap it between the
            // check and the launch.
            string dst = Path.Combine(TempIpc.StageDir(), "PawnIO_setup.exe");
            try { if (File.Exists(dst)) File.Delete(dst); } catch { }
            if (!TempIpc.TakeSupplied(suppliedInstaller, InstallerSha256, MaxInstallerBytes, dst, "PawnIO installer"))
            {
                TempIpc.HelperLog("setup: no usable PawnIO installer handed over (the overlay could not download it?)");
                try { if (File.Exists(dst)) File.Delete(dst); } catch { }
                return false;
            }

            // Pin the exact bytes as well as the signer. The URL is version-pinned, so a release
            // asset that no longer hashes to this was replaced after the fact — refuse rather than
            // fall back to trusting the signature alone. Both gates must pass.
            string hash = null;
            try { hash = TempIpc.Sha256Hex(dst); } catch (Exception ex) { TempIpc.HelperLog("setup: hashing failed: " + ex.Message); }
            TempIpc.HelperLog("setup: installer sha256 = " + (hash ?? "(unreadable)"));
            if (hash == null || !string.Equals(hash, InstallerSha256, StringComparison.OrdinalIgnoreCase))
            {
                TempIpc.HelperLog("setup: installer hash does not match the pinned "
                    + InstallerSha256 + " -> not running it");
                try { File.Delete(dst); } catch { }
                return false;
            }

            if (!SignatureTrusted(dst))
            {
                TempIpc.HelperLog("setup: installer signature not accepted -> not running it");
                try { File.Delete(dst); } catch { }
                return false;
            }

            TempIpc.HelperLog("setup: installing PawnIO " + PawnIoVersion);
            Run(dst, "-install -silent", 180000);
            for (int i = 0; i < 20 && !DriverInstalled(); i++) Thread.Sleep(500);
            TempIpc.HelperLog("setup: PawnIO install "
                + (DriverInstalled() ? "OK (" + DriverVersionString() + ")" : "FAILED"));
            try { File.Delete(dst); } catch { }
            return DriverInstalled();
        }

        // ---- the installer's signature: WinVerifyTrust in-process ----
        //
        // Up to 4.1.2 this asked PowerShell (Get-AuthenticodeSignature, with -ExecutionPolicy Bypass)
        // from the elevated setup - a PowerShell started with administrator rights by an unsigned exe,
        // which is exactly what security software looks for. The same check is one call to Windows.

        [StructLayout(LayoutKind.Sequential)]
        private struct WinTrustFileInfo
        {
            public int cbStruct;
            public IntPtr pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinTrustData
        {
            public int cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public int dwUIChoice;
            public int fdwRevocationChecks;
            public int dwUnionChoice;
            public IntPtr pFile;                 // WINTRUST_FILE_INFO*
            public int dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public int dwProvFlags;
            public int dwUIContext;
            public IntPtr pSignatureSettings;
        }

        // From System32 only, never the exe's folder: the setup runs with administrator rights from
        // wherever the user keeps LoadView.
        [DllImport("wintrust.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WinTrustData data);
        [DllImport("wintrust.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr WTHelperProvDataFromStateData(IntPtr stateData);
        [DllImport("wintrust.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provData, int signerIndex,
            [MarshalAs(UnmanagedType.Bool)] bool counterSigner, int counterSignerIndex);
        [DllImport("wintrust.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, int certIndex);

        // WINTRUST_ACTION_GENERIC_VERIFY_V2: Authenticode, as Windows checks a program before running it.
        private static readonly Guid GenericVerifyV2 = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        private const int WtdUiNone = 2, WtdChoiceFile = 1;
        private const int WtdRevokeNone = 0, WtdRevokeWholeChain = 1;
        private const int WtdStateActionVerify = 1, WtdStateActionClose = 2;
        private const int WtdRevocationCheckNone = 0x10, WtdRevocationCheckChainExcludeRoot = 0x80,
                          WtdDisableMd2Md4 = 0x2000;
        private const int CryptENoRevocationCheck = unchecked((int)0x80092012);
        private const int CryptERevocationOffline = unchecked((int)0x80092013);
        private const int CertERevocationFailure = unchecked((int)0x800B010E);

        // Windows must call the signature valid AND the signer must be PawnIO's author.
        //
        // The one network access left in the elevated setup is Windows' own, inside WinVerifyTrust:
        // whether the certificate was revoked (and, on a computer that has never needed it, the root
        // certificate it chains to) may be looked up online, as for any signed program. Checking from
        // the cache alone would refuse the installer on a computer that has not looked these up
        // before - the setup would fail where it works today - for little gain, since the exact bytes
        // are pinned by their SHA-256 anyway.
        private static bool SignatureTrusted(string file)
        {
            try
            {
                string subject, thumb;
                int status = VerifySignature(file, true, out subject, out thumb);
                if (status == CryptERevocationOffline || status == CryptENoRevocationCheck || status == CertERevocationFailure)
                {
                    // Behind a proxy that lets the download through but not the certificate checks.
                    // The exact bytes are pinned by the SHA-256 above already, which is what makes
                    // revocation worth little here; a certificate actually revoked still fails below.
                    TempIpc.HelperLog("setup: revocation could not be checked (0x" + status.ToString("X8")
                        + ") -> checking the signature without it");
                    status = VerifySignature(file, false, out subject, out thumb);
                }
                TempIpc.HelperLog("setup: installer signature = 0x" + status.ToString("X8") + "|" + subject + "|" + thumb);

                bool valid = status == 0;
                bool tp = string.Equals(thumb.Replace(" ", ""), InstallerThumbprint, StringComparison.OrdinalIgnoreCase);
                bool cn = SubjectHasCn(subject, InstallerCn);

                if (!valid) TempIpc.HelperLog("setup: WinVerifyTrust says 0x" + status.ToString("X8") + ", not valid");
                if (!tp) TempIpc.HelperLog("setup: certificate thumbprint is not " + InstallerThumbprint);
                if (!cn) TempIpc.HelperLog("setup: signer CN is not " + InstallerCn);
                return valid && tp && cn;
            }
            catch (Exception ex) { TempIpc.HelperLog("setup: signature check failed: " + ex.Message); return false; }
        }

        // WinVerifyTrust's answer for the file (0 = a valid, trusted Authenticode signature), and the
        // subject and thumbprint of the certificate it was signed with ("" when there is none).
        private static int VerifySignature(string file, bool revocation, out string subject, out string thumbprint)
        {
            subject = "";
            thumbprint = "";
            Guid action = GenericVerifyV2;
            IntPtr noUi = new IntPtr(-1);   // INVALID_HANDLE_VALUE: there is no interactive user to ask
            IntPtr path = Marshal.StringToHGlobalUni(file);
            IntPtr fileInfo = IntPtr.Zero;
            WinTrustData data = new WinTrustData();
            bool open = false;
            try
            {
                WinTrustFileInfo fi = new WinTrustFileInfo();
                fi.cbStruct = Marshal.SizeOf(typeof(WinTrustFileInfo));
                fi.pcwszFilePath = path;
                fileInfo = Marshal.AllocHGlobal(fi.cbStruct);
                Marshal.StructureToPtr(fi, fileInfo, false);

                data.cbStruct = Marshal.SizeOf(typeof(WinTrustData));
                data.dwUIChoice = WtdUiNone;
                data.fdwRevocationChecks = revocation ? WtdRevokeWholeChain : WtdRevokeNone;
                data.dwUnionChoice = WtdChoiceFile;
                data.pFile = fileInfo;
                data.dwStateAction = WtdStateActionVerify;
                data.dwProvFlags = (revocation ? WtdRevocationCheckChainExcludeRoot : WtdRevocationCheckNone) | WtdDisableMd2Md4;

                int status = WinVerifyTrust(noUi, ref action, ref data);
                open = true;
                if (data.hWVTStateData != IntPtr.Zero) ReadSigner(data.hWVTStateData, out subject, out thumbprint);
                return status;
            }
            finally
            {
                if (open)
                {
                    data.dwStateAction = WtdStateActionClose;
                    try { WinVerifyTrust(noUi, ref action, ref data); } catch { }
                }
                if (fileInfo != IntPtr.Zero) Marshal.FreeHGlobal(fileInfo);
                Marshal.FreeHGlobal(path);
            }
        }

        // The certificate of the (first) signer, from the state WinVerifyTrust kept.
        private static void ReadSigner(IntPtr state, out string subject, out string thumbprint)
        {
            subject = "";
            thumbprint = "";
            try
            {
                IntPtr prov = WTHelperProvDataFromStateData(state);
                if (prov == IntPtr.Zero) return;
                IntPtr signer = WTHelperGetProvSignerFromChain(prov, 0, false, 0);
                if (signer == IntPtr.Zero) return;
                IntPtr provCert = WTHelperGetProvCertFromChain(signer, 0);
                if (provCert == IntPtr.Zero) return;
                // CRYPT_PROVIDER_CERT: a DWORD cbStruct, then PCCERT_CONTEXT pCert on a pointer boundary.
                IntPtr context = Marshal.ReadIntPtr(provCert, IntPtr.Size);
                if (context == IntPtr.Zero) return;
                X509Certificate2 c = new X509Certificate2(context);   // a copy of the context, ours to free
                try
                {
                    subject = c.Subject ?? "";
                    thumbprint = c.Thumbprint ?? "";
                }
                finally { c.Reset(); }
            }
            catch (Exception ex) { TempIpc.HelperLog("setup: signer certificate unreadable: " + ex.Message); }
        }

        // True when the certificate subject carries exactly CN=<cn> as one of its comma-separated
        // RDNs — so "CN=namazso.eu.example.org" and "O=CN=namazso.eu" both fail, while the real
        // "E=admin@namazso.eu, CN=namazso.eu, O=namazso, L=Debrecen, C=HU" passes.
        internal static bool SubjectHasCn(string subject, string cn)
        {
            if (string.IsNullOrEmpty(subject)) return false;
            string[] rdns = subject.Split(',');
            for (int i = 0; i < rdns.Length; i++)
            {
                string rdn = rdns[i].Trim().Trim('"');
                if (string.Equals(rdn, "CN=" + cn, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // ---- the task ----

        // The task's definition. Everything the reader needs is explicit here rather than left to
        // Task Scheduler's defaults, so a policy-flipped default can't quietly disable it.
        internal static string TaskDefinitionXml(string exe, string workingDir)
        {
            return
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo>\r\n" +
                "    <Description>LoadView helper: reads the CPU temperature and counts each program's network " +
                "traffic for TOP NET, whichever LoadView asks for. Runs on demand while LoadView is open.</Description>\r\n" +
                "  </RegistrationInfo>\r\n" +
                // S-1-5-18 = LOCAL SYSTEM. Note there is deliberately no <LogonType>: the task XML
                // schema's logonType enum only accepts S4U / Password / InteractiveToken /
                // InteractiveTokenOrPassword, so "ServiceAccount" (a COM-only TASK_LOGON_TYPE value)
                // is rejected outright with "(8,33):LogonType:ServiceAccount". For a service account
                // the logon type is implied by the SID — this is exactly how Windows writes its own
                // SYSTEM tasks. (CreateSystemTask sets it on the parsed definition instead.)
                "  <Principals><Principal id=\"Author\">\r\n" +
                "    <UserId>S-1-5-18</UserId>\r\n" +
                "    <RunLevel>HighestAvailable</RunLevel>\r\n" +
                "  </Principal></Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                "    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
                "    <WakeToRun>false</WakeToRun>\r\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
                "    <IdleSettings>\r\n" +
                "      <StopOnIdleEnd>false</StopOnIdleEnd>\r\n" +
                "      <RestartOnIdle>false</RestartOnIdle>\r\n" +
                "    </IdleSettings>\r\n" +
                "    <Priority>7</Priority>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec>\r\n" +
                "    <Command>" + XmlEscape(exe) + "</Command>\r\n" +
                "    <Arguments>--temp-helper</Arguments>\r\n" +
                "    <WorkingDirectory>" + XmlEscape(workingDir) + "</WorkingDirectory>\r\n" +
                "  </Exec></Actions>\r\n" +
                "</Task>\r\n";
        }

        // Register the on-demand task, with its security descriptor in the same call - so there is no
        // moment in which it exists with Task Scheduler's default permissions.
        private static bool CreateSystemTask()
        {
            string xml = TaskDefinitionXml(TempIpc.StagedExePath(), TempIpc.ProgDir());
            // How to name SYSTEM to RegisterTaskDefinition. The account name is the documented form; the
            // SID and "whatever the definition says" are tried if a system does not take it, each with
            // TASK_LOGON_SERVICE_ACCOUNT, which the definition's principal carries as well.
            string[] users = { "SYSTEM", "S-1-5-18", null };
            bool registered = false;
            bool connected = WithScheduler(delegate(object svc, object folder)
            {
                for (int i = 0; i < users.Length && !registered; i++)
                {
                    object def = null, principal = null, task = null;
                    try
                    {
                        def = Inv(svc, "NewTask", 0);
                        SetProp(def, "XmlText", xml);
                        principal = GetProp(def, "Principal");
                        SetProp(principal, "LogonType", TaskLogonServiceAccount);
                        task = Inv(folder, "RegisterTaskDefinition", TaskName, def,
                            TaskCreateOrUpdate | TaskDontAddPrincipalAce, users[i], null, TaskLogonServiceAccount, TaskSddl);
                        registered = task != null;
                        TempIpc.HelperLog("setup: task registered (as " + (users[i] ?? "the definition says") + ")");
                    }
                    catch (Exception ex)
                    {
                        TempIpc.HelperLog("setup: registering the task as " + (users[i] ?? "the definition says")
                            + " failed: " + Message(ex));
                    }
                    finally { Release(task); Release(principal); Release(def); }
                }
            });
            if (!connected) TempIpc.HelperLog("setup: the Task Scheduler could not be reached");
            if (!registered) return false;

            // The descriptor went in with the registration. Should a system have put its default in
            // place anyway, set it the way 4.1.2 did, once the task exists.
            string sd = TaskSecurityDescriptor();
            if (sd == null || sd.IndexOf(";;;IU)", StringComparison.OrdinalIgnoreCase) < 0)
            {
                TempIpc.HelperLog("setup: task security after registering = " + (sd ?? "(unreadable)") + " -> setting it");
                if (!SetTaskSecurity()) TempIpc.HelperLog("setup: WARNING: task security not applied");
            }
            return TaskIsCurrent();
        }

        // Both names (the task was "LoadView CPU Temp Helper" up to 3.4.0). True when neither is left.
        // notes: null to log straight into helper.log.
        public static bool DeleteTask(StringBuilder notes)
        {
            bool gone = true;
            bool connected = WithScheduler(delegate(object svc, object folder)
            {
                foreach (string name in TaskNames)
                {
                    object task = GetTask(folder, name);
                    if (task == null) continue;
                    Release(task);
                    try
                    {
                        Inv(folder, "DeleteTask", name, 0);
                        Note(notes, "deleted the scheduled task \"" + name + "\"");
                    }
                    catch (Exception ex)
                    {
                        gone = false;
                        Note(notes, "could not delete the scheduled task \"" + name + "\": " + Message(ex));
                    }
                }
            });
            if (!connected) { Note(notes, "the Task Scheduler could not be reached"); return false; }
            return gone;
        }

        // End a helper that runs from either task, and give it a moment to let go of the staged exe.
        private static void StopHelper(StringBuilder notes)
        {
            bool stopped = false;
            WithScheduler(delegate(object svc, object folder)
            {
                foreach (string name in TaskNames)
                {
                    object task = GetTask(folder, name);
                    if (task == null) continue;
                    try
                    {
                        if (ToInt(GetProp(task, "State")) != HelperStarts.StateRunning) continue;
                        Inv(task, "Stop", 0);
                        stopped = true;
                        Note(notes, "stopped the running helper (\"" + name + "\")");
                    }
                    catch (Exception ex) { Note(notes, "could not stop \"" + name + "\": " + Message(ex)); }
                    finally { Release(task); }
                }
            });
            if (stopped) Thread.Sleep(1500);   // let the old helper release the staged exe
        }

        // Log what we actually ended up with, so a refusal by policy is diagnosable from the log
        // rather than looking like a silent failure.
        private static void Verify()
        {
            TempIpc.HelperLog("setup: task security = " + (TaskSecurityDescriptor() ?? "(unreadable)"));
            TempIpc.HelperLog("setup: admin-only check: prog=" + SecureDir.IsAdminOnly(TempIpc.ProgDir())
                + " lib=" + SecureDir.IsAdminOnly(TempIpc.LibDir())
                + " out=" + SecureDir.IsAdminOnly(TempIpc.OutDir())
                + " in=" + SecureDir.IsInFolder(TempIpc.InDir(), null));
        }

        // ---- Task Scheduler COM (late-bound, same style as Startup.CreateShortcut) ----

        // By its class ID, not its ProgID: a ProgID is looked up in HKCR, which a user's own
        // HKCU\Software\Classes can shadow.
        private static readonly Guid TaskSchedulerClsid = new Guid("0F87369F-A4E5-4CFC-BD3E-73E6154572DD");

        // Connects and hands over the service and its root folder; false when the service could not
        // be reached (or `work` threw).
        private static bool WithScheduler(Action<object, object> work)
        {
            object svc = null, folder = null;
            try
            {
                Type t = Type.GetTypeFromCLSID(TaskSchedulerClsid);
                if (t == null) return false;
                svc = Activator.CreateInstance(t);
                Inv(svc, "Connect");
                folder = Inv(svc, "GetFolder", "\\");
                work(svc, folder);
                return true;
            }
            catch { return false; }
            finally { Release(folder); Release(svc); }
        }

        // The registered task, or null when there is none (GetTask throws for a missing one).
        private static object GetTask(object folder, string name)
        {
            try { return Inv(folder, "GetTask", name); }
            catch { return null; }
        }

        private static object Inv(object o, string member, params object[] args)
        {
            return o.GetType().InvokeMember(member, BindingFlags.InvokeMethod, null, o, args);
        }

        private static object GetProp(object o, string member)
        {
            return o.GetType().InvokeMember(member, BindingFlags.GetProperty, null, o, null);
        }

        private static void SetProp(object o, string member, object value)
        {
            o.GetType().InvokeMember(member, BindingFlags.SetProperty, null, o, new object[] { value });
        }

        private static void Release(object o)
        {
            try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { }
        }

        private static string Message(Exception ex)
        {
            Exception e = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
            return e.GetType().Name + " " + e.Message;
        }

        private static void Note(StringBuilder notes, string msg)
        {
            if (notes != null) notes.Append(msg).Append('\n');
            else TempIpc.HelperLog("setup: " + msg);
        }

        // Hands the registered task to 'work'; returns work's result, or null on any COM failure.
        private static object WithTask(Func<object, object> work)
        {
            object result = null;
            WithScheduler(delegate(object svc, object folder)
            {
                object task = GetTask(folder, TaskName);
                if (task == null) return;
                try { result = work(task); }
                catch { result = null; }
                finally { Release(task); }
            });
            return result;
        }

        private static string TaskXml()
        {
            object r = WithTask(delegate(object task) { return GetProp(task, "Xml"); });
            return r == null ? null : r.ToString();
        }

        private static string TaskSecurityDescriptor()
        {
            // 7 = OWNER | GROUP | DACL
            object r = WithTask(delegate(object task)
            { return Inv(task, "GetSecurityDescriptor", 7); });
            return r == null ? null : r.ToString();
        }

        // Grant INTERACTIVE the right to *start* the SYSTEM task (and nothing more) on a task that
        // exists. Only a fallback since 4.1.3: the descriptor normally goes in with the registration.
        private static bool SetTaskSecurity()
        {
            object r = WithTask(delegate(object task)
            {
                Inv(task, "SetSecurityDescriptor", TaskSddl, TaskDontAddPrincipalAce);
                return "ok";
            });
            return r != null;
        }

        // ---- process helpers ----

        private static string CurrentIdentity()
        {
            try { return System.Security.Principal.WindowsIdentity.GetCurrent().Name; }
            catch { return "?"; }
        }

        // Runs the PawnIO installer, the one program the setup starts (and only after its hash and
        // signature checked out).
        private static int Run(string file, string args, int timeoutMs)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(file, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                // Never inherit a user-writable working directory into an elevated child - nor a
                // user-writable temporary folder: an elevated run by the same account still carries
                // that account's %TEMP%. stage\ is admin-only.
                psi.WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
                psi.EnvironmentVariables["TEMP"] = TempIpc.StageDir();
                psi.EnvironmentVariables["TMP"] = TempIpc.StageDir();
                // Both pipes must be drained concurrently. Reading stdout to completion and only
                // then stderr is a deadlock: a child that fills the ~4 KB stderr buffer blocks
                // writing, never closes stdout, and ReadToEnd() never returns — so WaitForExit is
                // never reached and the timeout below cannot fire. That would hang an elevated
                // setup indefinitely on a prompt the user already approved.
                StringBuilder outBuf = new StringBuilder(), errBuf = new StringBuilder();
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                    { if (e.Data != null) lock (outBuf) outBuf.Append(e.Data).Append(' '); };
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                    { if (e.Data != null) lock (errBuf) errBuf.Append(e.Data).Append(' '); };
                    if (!p.Start()) return -1;
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return -2; }
                    p.WaitForExit();   // the timed overload doesn't wait for the async readers to finish

                    // Log why it failed — without this a non-zero exit code is a dead end to diagnose.
                    if (p.ExitCode != 0)
                    {
                        string msg;
                        lock (errBuf) lock (outBuf) msg = (errBuf.ToString() + " " + outBuf.ToString());
                        msg = msg.Replace("\r", " ").Replace("\n", " ").Trim();
                        if (msg.Length > 300) msg = msg.Substring(0, 300);
                        TempIpc.HelperLog("  " + Path.GetFileName(file) + " rc=" + p.ExitCode
                            + (msg.Length > 0 ? ": " + msg : ""));
                    }
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                TempIpc.HelperLog("run '" + Path.GetFileName(file) + "' failed: " + ex.Message);
                return -3;
            }
        }

        private static string XmlEscape(string s)
        {
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
                    .Replace("\"", "&quot;").Replace("'", "&apos;");
        }
    }
}
