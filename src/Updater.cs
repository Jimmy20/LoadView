using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace LoadView
{
    // "Update now" on the New version page: replaces this exe with the release's and restarts.
    //
    // Nothing happens until that button is clicked. Then, on a worker thread:
    //   1. Download LoadView.exe from the release (github.com, which hands over to GitHub's own
    //      download host), into the folder this exe is in - a rename later, never a copy.
    //   2. Check it against the SHA-256 GitHub publishes for the asset, and that it really is
    //      LoadView of the announced version.
    //   3. Start it once with --selftest, which loads it, writes one line to a file and exits: an
    //      exe that Windows or security software will not run is found out here, while nothing has
    //      been changed yet.
    // Back on the UI thread, once Settings has closed:
    //   4. Rename this exe to LoadView.exe.old (Windows allows renaming a running exe, not deleting
    //      it), the new one into its place, start it with --after-update, and close normally, which
    //      saves the settings. The new one waits for this process to be gone, then deletes the .old.
    // Any failure before step 4 leaves everything as it was; a failure in it puts the old exe back.
    internal static class Updater
    {
        private const string AssetPrefix = "https://github.com/Jimmy20/LoadView/releases/download/";
        internal const long MaxBytes = 20L * 1024 * 1024;
        internal const string StagedName = "LoadView.update.exe";

        // The outcome of Prepare, on the worker thread. Error is English, translated by the page.
        internal sealed class Result
        {
            public string StagedPath;   // null on failure
            public string Error;
            public string ErrorArg;
        }

        private static volatile bool _cancel;

        // progress: 0..100 while downloading, -1 while checking. done: once, at the end.
        public static void Prepare(UpdateInfo u, Action<int> progress, Action<Result> done)
        {
            _cancel = false;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Result r;
                try { r = PrepareNow(u, progress); }
                catch (Exception ex)
                {
                    Log.Write("update prepare", ex);
                    r = Fail("The download did not finish. Check the connection and try again, or use the download page.");
                }
                done(r);
            });
        }

        // The dialog went away while downloading: stop, and leave nothing behind.
        public static void Cancel() { _cancel = true; }

        private static Result Fail(string error) { Result r = new Result(); r.Error = error; return r; }

        private static Result PrepareNow(UpdateInfo u, Action<int> progress)
        {
            if (u == null || !Usable(u))
                return Fail("This release has no file LoadView can update itself from. Use the download page.");

            string exe = ExePath();
            string dir = Path.GetDirectoryName(exe);
            string staged = Path.Combine(dir, StagedName);
            string partial = staged + ".part";
            if (!CanWrite(dir))
            {
                Result r = Fail("LoadView cannot write to its own folder ({0}). Use the download page instead.");
                r.ErrorArg = dir;
                return r;
            }

            try
            {
                if (!Download(u.AssetUrl, partial, u.AssetSize, u.AssetSha256, progress))
                    return Fail(_cancel ? "Cancelled." : "The downloaded file does not match the release's checksum. Nothing was changed.");
                if (_cancel) return Fail("Cancelled.");
                progress(-1);

                Version want = UpdateCheck.ParseVersion(u.Version);
                if (!IsLoadView(partial, want))
                {
                    Result r = Fail("The downloaded file is not LoadView {0}. Nothing was changed.");
                    r.ErrorArg = u.Version;
                    return r;
                }

                if (File.Exists(staged)) File.Delete(staged);
                File.Move(partial, staged);
                if (!SelfTest(staged, u.Version))
                {
                    TryDelete(staged);
                    return Fail("The new version did not start - Windows or security software may have blocked it. Nothing was changed.");
                }
                Result ok = new Result();
                ok.StagedPath = staged;
                return ok;
            }
            finally { TryDelete(partial); }
        }

        // The asset as UpdateCheck read it: from this project's releases, with a digest to check.
        internal static bool Usable(UpdateInfo u)
        {
            return u.AssetUrl != null && u.AssetUrl.StartsWith(AssetPrefix, StringComparison.Ordinal)
                && u.AssetSha256 != null && u.AssetSha256.Length == 64
                && u.AssetSize > 0 && u.AssetSize <= MaxBytes;
        }

        internal static bool Download(string url, string path, long size, string sha256, Action<int> progress)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 20000;
            req.ReadWriteTimeout = 30000;
            req.UserAgent = "LoadView/" + AppInfo.Version;
            req.AllowAutoRedirect = true;
            req.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                // github.com sends the browser on to GitHub's download host; anything else is not ours.
                string host = resp.ResponseUri.Host.ToLowerInvariant();
                if (resp.ResponseUri.Scheme != "https" || !(host == "github.com" || host.EndsWith(".githubusercontent.com", StringComparison.Ordinal)))
                    throw new InvalidDataException("download redirected to " + host);
                using (Stream rs = resp.GetResponseStream())
                using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                using (SHA256 hash = new SHA256CryptoServiceProvider())
                {
                    byte[] buf = new byte[65536];
                    long total = 0;
                    int n, last = -2;
                    while ((n = rs.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (_cancel) return false;
                        total += n;
                        if (total > size || total > MaxBytes) return false;
                        hash.TransformBlock(buf, 0, n, null, 0);
                        fs.Write(buf, 0, n);
                        int pct = (int)(total * 100 / size);
                        if (pct != last) { last = pct; progress(pct); }
                    }
                    hash.TransformFinalBlock(new byte[0], 0, 0);
                    if (total != size) return false;
                    return Hex(hash.Hash) == sha256.ToLowerInvariant();
                }
            }
        }

        internal static string Hex(byte[] b)
        {
            StringBuilder sb = new StringBuilder(b.Length * 2);
            foreach (byte x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        // Its own metadata, read without running it: the assembly's name and version.
        internal static bool IsLoadView(string path, Version want)
        {
            try
            {
                AssemblyName an = AssemblyName.GetAssemblyName(path);
                return an.Name == "LoadView" && want != null && an.Version != null
                    && an.Version.Major == want.Major && an.Version.Minor == want.Minor && an.Version.Build == want.Build;
            }
            catch (Exception ex) { Log.Write("update check file", ex); return false; }
        }

        // Runs the new exe with --selftest <file> and waits for the line it writes. An exe that does
        // not know the switch never writes it (every version since 4.0.0 does).
        internal static bool SelfTest(string exe, string version)
        {
            string result = Path.Combine(Path.GetTempPath(), "LoadView-selftest-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, "--selftest \"" + result + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                using (Process p = Process.Start(psi))
                {
                    if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } return false; }
                    if (p.ExitCode != 0) return false;
                }
                return File.Exists(result) && File.ReadAllText(result).Trim() == SelfTestLine(version);
            }
            catch (Exception ex) { Log.Write("update self-test", ex); return false; }
            finally { TryDelete(result); }
        }

        internal static string SelfTestLine(string version) { return "LoadView " + version + " ok"; }

        // The new exe, asked by the old one: load the parts that run first, write one line, exit.
        // Touches nothing of the running LoadView's (no mutex, no window, no helper).
        public static int RunSelfTest(string resultPath)
        {
            try
            {
                Settings s = Settings.Load();       // reads settings.ini; never writes it
                Lang.Apply(s.Language);
                Theme.Apply(s.Theme);
                File.WriteAllText(resultPath, SelfTestLine(AppInfo.Version));
                return 0;
            }
            catch { return 1; }
        }

        // Step 4, on the UI thread with Settings closed. False (with the old exe back in place) if
        // anything fails.
        public static bool Swap(string staged, out string error)
        {
            error = null;
            string exe = ExePath();
            string old = exe + ".old";
            try
            {
                if (File.Exists(old))
                {
                    try { File.Delete(old); }
                    catch { old = exe + "." + DateTime.UtcNow.Ticks.ToString() + ".old"; }
                }
                File.Move(exe, old);
                try { File.Move(staged, exe); }
                catch { File.Move(old, exe); throw; }
            }
            catch (Exception ex)
            {
                Log.Write("update swap", ex);
                TryDelete(staged);
                error = ex.Message;
                return false;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe,
                    "--after-update " + Process.GetCurrentProcess().Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
                psi.UseShellExecute = false;
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                Process.Start(psi).Dispose();
                return true;
            }
            catch (Exception ex)
            {
                // The new exe is in place but would not start: put the old one back.
                Log.Write("update start", ex);
                try { File.Delete(exe); File.Move(old, exe); } catch { }
                error = ex.Message;
                return false;
            }
        }

        // At every start: what an update leaves behind - the previous exe, and a staged copy that
        // never got used. Only these exact names next to this exe, and never the running exe itself.
        public static void CleanUp()
        {
            try
            {
                string exe = ExePath();
                string dir = Path.GetDirectoryName(exe);
                foreach (string f in Directory.GetFiles(dir, Path.GetFileName(exe) + "*.old"))
                    TryDelete(f);
                string staged = Path.Combine(dir, StagedName);
                if (!string.Equals(staged, exe, StringComparison.OrdinalIgnoreCase)) TryDelete(staged);
                TryDelete(staged + ".part");
            }
            catch (Exception ex) { Log.Write("update clean-up", ex); }
        }

        // The new exe started by Swap: wait until the old process has gone (it saves the settings on
        // its way out), so the two never run at once.
        public static void WaitForOld(string pidText)
        {
            int pid;
            if (!int.TryParse(pidText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out pid)) return;
            try
            {
                using (Process p = Process.GetProcessById(pid)) p.WaitForExit(30000);
            }
            catch (ArgumentException) { }          // already gone
            catch (Exception ex) { Log.Write("update wait", ex); }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        internal static bool CanWrite(string dir)
        {
            string probe = Path.Combine(dir, "LoadView.write-test." + Guid.NewGuid().ToString("N"));
            try
            {
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch { return false; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder buf, int len, int flags);

        // The exe's real path. Started through a link (winget puts one in its Links folder), the path
        // Windows reports is the link's; renaming that would replace the link, not LoadView.
        internal static string ExePath()
        {
            string path = Process.GetCurrentProcess().MainModule.FileName;
            return FinalPath(path) ?? path;
        }

        internal static string FinalPath(string path)
        {
            try
            {
                using (SafeFileHandle h = CreateFileW(path, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    StringBuilder sb = new StringBuilder(1024);
                    int n = GetFinalPathNameByHandleW(h, sb, sb.Capacity, 0);
                    if (n <= 0 || n >= sb.Capacity) return null;
                    string s = sb.ToString();
                    if (s.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + s.Substring(8);
                    if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) return s.Substring(4);
                    return s;
                }
            }
            catch { return null; }
        }
    }
}
