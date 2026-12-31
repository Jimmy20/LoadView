using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace LoadView
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("kernel32.dll", SetLastError = true)]

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetDefaultDllDirectories(uint directoryFlags);

        private const uint LoadLibrarySearchUserDirs = 0x00000400;
        private const uint LoadLibrarySearchSystem32 = 0x00000800;

        // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (HANDLE)-4
        private static readonly IntPtr PerMonitorV2 = new IntPtr(-4);

        // Held for the lifetime of the process to enforce a single running instance.
        private static Mutex _instanceMutex;

        [STAThread]
        private static void Main()
        {
            // Before anything can trigger a native load. Hardening the search order helps for
            // loads that go through the normal search (including DLLs the vendor libraries pull in
            // themselves), but on its own it does NOT stop a DLL planted next to the exe: .NET
            // resolves DllImport by probing the application directory with an explicit full path,
            // which no search-order flag applies to. NativeGuard is what actually closes that —
            // see the measurement described there.
            try { SetDefaultDllDirectories(LoadLibrarySearchSystem32 | LoadLibrarySearchUserDirs); }
            catch { }

            string[] argv = Environment.GetCommandLineArgs();
            bool elevated = argv.Length > 1 && Elevation.IsElevatedSwitch(argv[1]);
            // NativeGuard also loads the graphics vendors' libraries (NVIDIA, AMD, Intel), the battery
            // readers' and the performance counters' from System32 at once. The modes that run with
            // administrator rights or as SYSTEM use none of them - the helper reads the CPU through
            // PawnIO and counts the network, the setup copies files and registers a task - so they are
            // not loaded there: their start-up code would run with those rights for nothing, and a
            // SYSTEM process loading graphics drivers is one more thing for security software to wonder
            // about. Those modes have a guard of their own against a planted DLL: the setup and the
            // removal do not run at all with one beside the exe (Elevation.PlantedBesideSelf), and the
            // helper refuses to run from a folder anybody but administrators may write, or with one
            // beside it - so it runs only from %ProgramFiles%\LoadView, even when started by hand.
            if (!elevated) NativeGuard.Init();

            // The modes below run with administrator rights or as SYSTEM: System32 alone for DLLs,
            // no per-user log, no culture folders (see Elevation.EnterElevatedMode).
            if (elevated) Elevation.EnterElevatedMode();
            // Elevated CPU-temperature driver helper (opt-in). Runs headless, no message loop,
            // and does not take the overlay's single-instance mutex.
            if (argv.Length > 1 && argv[1] == "--temp-helper") { DriverTempHelper.Run(argv); return; }
            // One-time elevated setup: install the PawnIO driver + register the SYSTEM helper task -
            // or, for TOP NET alone, just the task. The exit code tells the overlay how it went.
            if (argv.Length > 1 && (argv[1] == "--temp-setup" || argv[1] == "--net-setup"))
            { Environment.ExitCode = PawnIoSetup.RunSetup(argv); return; }
            // Elevated undo: remove the task and everything the setup installed.
            if (argv.Length > 1 && argv[1] == "--temp-remove") { Environment.ExitCode = PawnIoSetup.RunRemove(); return; }
            // Asked by an older LoadView that is updating itself to this one (see Updater): prove this
            // exe runs, then exit. No mutex, no window.
            if (argv.Length > 2 && argv[1] == "--selftest") { Environment.ExitCode = Updater.RunSelfTest(argv[2]); return; }

            // Started by the LoadView this one replaced: it is closing (and saving its settings) right
            // now, so wait for it rather than find its single-instance mutex and quit.
            bool afterUpdate = argv.Length > 2 && argv[1] == "--after-update";
            if (afterUpdate) Updater.WaitForOld(argv[2]);

            _instanceMutex = new Mutex(false, @"Local\LoadView_SingleInstance");
            bool owned;
            try { owned = _instanceMutex.WaitOne(afterUpdate ? 15000 : 0); }
            catch (AbandonedMutexException) { owned = true; }   // its owner ended without letting go
            if (!owned) return; // another LoadView is already running

            Updater.CleanUp();   // the previous exe after an update, or an update that never ran

            // Belt-and-suspenders with the manifest: ignored on Windows < 1703.
            try { SetProcessDpiAwarenessContext(PerMonitorV2); }
            catch { }

            // Tidy up the per-user CPU-temp files that versions before 2.10 kept in %APPDATA%
            // (the helper now runs as SYSTEM and uses %ProgramFiles% / %ProgramData% instead).
            TempIpc.CleanLegacyUserFiles();

            // Resolve the theme and the language before the first window exists, so nothing flashes
            // dark - or in English - on the way in.
            try
            {
                Settings boot = Settings.Load();
                Theme.Apply(boot.Theme);
                Lang.Apply(boot.Language);
            }
            catch { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new OverlayForm());

            GC.KeepAlive(_instanceMutex);
        }
    }
}
