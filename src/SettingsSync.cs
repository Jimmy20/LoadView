using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace LoadView
{
    // A file of LoadView's settings for another PC: an export (Settings > Advanced > Export settings), or
    // the one kept in a sync folder. It holds the portable part only (Settings.PortableLines): never a
    // window position, a dock, a folder path, or what belongs to the PC's own hardware and drivers.
    //
    //   ; LoadView settings ...
    //   loadview=4.2.1
    //   saved=2026-12-30T10:15:00.0000000Z     when the settings in it were changed (UTC)
    //   theme=dark
    //   ...
    //   ; end of LoadView settings
    //
    // The last line says the file is whole: a cloud drive can be half way through writing it as it is read.
    internal static class SettingsFile
    {
        public const string FileName = "LoadView-settings.ini";
        // Far more than the settings take (about 6 KB): anything bigger is not LoadView's.
        public const int MaxBytes = 256 * 1024;
        private const string Head = "; LoadView settings - the same on every PC that takes them in. Window positions and";
        private const string Head2 = "; this PC's hardware choices are not in here. Made by LoadView; edit it in LoadView's Settings.";
        internal const string End = "; end of LoadView settings";

        public static string Text(Settings s, string savedUtc)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(Head).Append("\r\n").Append(Head2).Append("\r\n");
            sb.Append("loadview=").Append(AppInfo.Version).Append("\r\n");
            sb.Append("saved=").Append(Settings.Stamp(savedUtc)).Append("\r\n");
            foreach (string line in s.PortableLines()) sb.Append(line).Append("\r\n");
            sb.Append(End).Append("\r\n");
            return sb.ToString();
        }

        // What such a file says: its portable settings and when they were saved. strict (the sync folder):
        // only LoadView's own format, and only whole. Otherwise (an import) also a settings.ini or
        // defaults.ini copied from another PC, which has no such frame. False, with why (in English, for
        // Lang.T), for anything else.
        public static bool TryParse(string text, bool strict, out Dictionary<string, string> kv, out string saved, out string why)
        {
            kv = null;
            saved = "";
            why = null;
            if (string.IsNullOrEmpty(text)) { why = "The file is empty."; return false; }
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            Dictionary<string, string> all = Settings.ReadKv(lines);
            bool ours = all.ContainsKey("loadview");
            bool plain = !strict && !ours && all.ContainsKey("order") && all.ContainsKey("theme");
            if (!ours && !plain) { why = "This is not a file of LoadView's settings."; return false; }
            if (ours && !Whole(lines)) { why = "The file is not complete."; return false; }
            string v;
            if (all.TryGetValue("saved", out v)) saved = Settings.Stamp(v);
            kv = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> e in all)
                if (Settings.PortableKeys.Contains(e.Key)) kv[e.Key] = e.Value;
            if (kv.Count == 0) { why = "This is not a file of LoadView's settings."; kv = null; return false; }
            return true;
        }

        private static bool Whole(string[] lines)
        {
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string t = lines[i].Trim();
                if (t.Length == 0) continue;
                return t == End;
            }
            return false;
        }

        // The file's text, or null with why: missing, unreadable, or too big to be LoadView's. Opened so
        // that a cloud drive (or another PC's LoadView over a network share) can go on writing it.
        public static string Read(string path, out string why)
        {
            why = null;
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length > MaxBytes) { why = "The file is too big to be LoadView's settings."; return null; }
                    byte[] b = new byte[(int)fs.Length];
                    int got = 0;
                    while (got < b.Length)
                    {
                        int n = fs.Read(b, got, b.Length - got);
                        if (n <= 0) break;
                        got += n;
                    }
                    return new UTF8Encoding(false, false).GetString(b, 0, got);
                }
            }
            catch (FileNotFoundException) { why = "The file is not there."; }
            catch (DirectoryNotFoundException) { why = "The folder is not there."; }
            catch (UnauthorizedAccessException) { why = "Windows did not allow reading the file."; }
            catch (IOException) { why = "The file could not be read."; }
            catch (ArgumentException) { why = "The file could not be read."; }
            catch (NotSupportedException) { why = "The file could not be read."; }
            return null;
        }

        // Written in place, as one small write: no temporary file to swap in (a cloud drive would sync that
        // too). A reader that catches it half way finds no End line and tries again later.
        public static void Write(string path, string text)
        {
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }

        // The portable part as one text, for telling whether two settings differ where it counts.
        public static string Portable(Settings s)
        {
            return string.Join("\n", s.PortableLines().ToArray());
        }
    }

    // What one look at the sync folder leads to.
    internal enum SyncStep
    {
        Nothing,   // the file holds this PC's settings already
        Wait,      // the folder is not there (a cloud drive not mounted yet), or the file is being written
        Write,     // this PC's settings go into the folder
        Take       // another PC's, newer, come in
    }

    // The last change wins - a PC's own, or another's through the folder. Pure, so it is tested.
    internal static class SyncRules
    {
        // folderThere: the folder exists; fileThere: so does the file; whole: it was read and is complete;
        // stuck: it has been incomplete, unchanged, for too long to be still being written (a write cut off,
        // which only a new one ends); same: it holds what this PC has. saved: when the file's settings
        // were changed; seen: when the file this PC last took in or wrote was; pending: when this PC's own
        // change was made that the folder has not had yet ("" = none).
        public static SyncStep Decide(bool folderThere, bool fileThere, bool whole, bool stuck, bool same,
            string saved, string seen, string pending)
        {
            if (!folderThere) return SyncStep.Wait;
            if (!fileThere) return SyncStep.Write;
            if (!whole) return stuck ? SyncStep.Write : SyncStep.Wait;
            if (same) return SyncStep.Nothing;
            if (Later(saved, seen)) return Later(pending, saved) ? SyncStep.Write : SyncStep.Take;
            // The file is not newer than what this PC last had of it: this PC's change it has not had yet,
            // or a copy put back from before.
            return SyncStep.Write;
        }

        public static bool Later(string a, string b) { return Time(a) > Time(b); }

        internal static DateTime Time(string stamp)
        {
            DateTime t;
            if (!string.IsNullOrEmpty(stamp) && DateTime.TryParse(stamp, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t))
                return t;
            return DateTime.MinValue;
        }

        public static string Now() { return DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture); }
    }

    // Another PC's settings to take in, as the sync folder had them.
    internal sealed class SyncTake
    {
        public Dictionary<string, string> Settings;
        public string Saved;
    }

    // The sync folder (Settings > Advanced > Keep in sync through a folder): the portable part of the
    // settings kept in one file there, which a cloud drive (OneDrive, Google Drive, Dropbox) or a NAS keeps
    // the same on the user's PCs. LoadView itself sends nothing anywhere: it reads and writes that one file,
    // and the folder is this PC's own setting, so it can be on another drive on each PC.
    //
    // The file is looked at when the overlay starts, when Windows says it changed (a FileSystemWatcher -
    // which a network or cloud drive may not support) and, as a backstop, once a minute: then only its size
    // and time are asked, and it is read only when they changed. A folder that is not there (a cloud drive
    // not mounted yet, a NAS asleep) is waited for, never taken as empty.
    //
    // The overlay owns the settings: this tells it what to take in (Take) and what to remember (State),
    // both on a worker thread, and is told of every save (Update, Differs, Took) on the UI thread. The
    // folder is only ever touched on the worker, as a network path can keep a call waiting for long.
    internal sealed class SettingsSync : IDisposable
    {
        private const int CheckMs = 60000;      // the backstop
        private const int WaitMs = 30000;       // the folder not there, or the file being written
        private const int SettleMs = 2000;      // after Windows says the file changed: the cloud drive writes in steps
        private const int StuckSec = 120;       // an incomplete file this long unchanged is a write cut off

        private readonly object _gate = new object();
        private bool _on;
        private string _folder = "";
        private Settings _local;                 // this PC's settings as last saved (a copy)
        private string _localText;               // their portable part
        private string _fileText;                // what the file holds, as this PC's portable part would read; null: not known
        private string _seen = "", _pending = "";
        private bool _running, _again, _disposed, _force;
        private Timer _timer;
        private FileSystemWatcher _watcher;
        private string _watched;                 // the folder _watcher is on
        private DateTime _statTime = DateTime.MinValue;
        private long _statLength = -1;
        private DateTime _incompleteSince = DateTime.MinValue;

        // Test hooks: the clock for "stuck", and no FileSystemWatcher.
        internal Func<DateTime> UtcNow = delegate { return DateTime.UtcNow; };
        internal bool NoWatcher;
        internal int Looks;

        // Another PC's settings to take in (see OverlayForm.TakeSynced); on a worker thread.
        public event Action<SyncTake> Take;
        // Seen and Pending to remember in settings.ini; on a worker thread.
        public event Action<string, string> State;

        public SettingsSync()
        {
            _timer = new Timer(delegate { Request(false); }, null, Timeout.Infinite, Timeout.Infinite);
        }

        public bool On { get { lock (_gate) return _on; } }

        // The settings as saved (a copy, UI thread): at start, and after every save. A different folder,
        // or sync switched on, starts afresh; a change of the portable part goes to the folder.
        public void Update(Settings s)
        {
            if (s == null) return;
            bool look;
            lock (_gate)
            {
                if (_disposed) return;
                string folder = (s.SyncFolder ?? "").Trim();
                bool on = s.SyncOn && folder.Length > 0;
                bool fresh = on != _on || !string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase);
                _on = on;
                _folder = folder;
                _local = s.Clone();
                _localText = SettingsFile.Portable(_local);
                string seen = s.SyncSeen ?? "", pending = s.SyncPending ?? "";
                if (fresh)
                {
                    _seen = seen;
                    _pending = pending;
                    _fileText = null;
                    _statLength = -1;
                    _incompleteSince = DateTime.MinValue;
                }
                else
                {
                    // What the overlay has may be a step behind what this has done meanwhile (State is
                    // handed over to its thread): only what is newer is taken - a later sync, or a change
                    // of this PC's own made since the last one.
                    if (SyncRules.Later(seen, _seen)) _seen = seen;
                    if (SyncRules.Later(pending, _seen) && SyncRules.Later(pending, _pending)) _pending = pending;
                }
                look = on && (fresh || _fileText == null || _localText != _fileText);
                if (!on) StopWatcher();
            }
            if (look) Request(true);
            else ArmTimer();
        }

        // Whether these settings, about to be saved, are a change of this PC's own that the folder has not
        // had: their portable part is not what it was at the last save, nor what the file holds (UI thread).
        public bool Differs(Settings s)
        {
            lock (_gate)
            {
                if (!_on || s == null) return false;
                string text = SettingsFile.Portable(s);
                if (_localText != null && text == _localText) return false;
                return _fileText == null || text != _fileText;
            }
        }

        // The overlay has taken in another PC's settings (UI thread, before saving them): the file holds
        // these now.
        public void Took(Settings s)
        {
            lock (_gate) _fileText = SettingsFile.Portable(s);
        }

        // A look soon, the file read whatever its size and time (after Settings closes, say).
        public void LookSoon() { Request(true); }

        private void ArmTimer()
        {
            lock (_gate)
            {
                if (_disposed || _timer == null) return;
                try { _timer.Change(_on ? CheckMs : Timeout.Infinite, Timeout.Infinite); }
                catch (ObjectDisposedException) { }
            }
        }

        private void Kick(int ms)
        {
            lock (_gate)
            {
                if (_disposed || _timer == null) return;
                _force = true;
                try { _timer.Change(Math.Max(0, ms), Timeout.Infinite); }
                catch (ObjectDisposedException) { }
            }
        }

        private void Request(bool force)
        {
            lock (_gate)
            {
                if (_disposed) return;
                if (force) _force = true;
                if (_running) { _again = true; return; }
                _running = true;
            }
            bool queued = false;
            try { queued = ThreadPool.QueueUserWorkItem(Work); }
            finally { if (!queued) lock (_gate) _running = false; }
        }

        private void Work(object unused)
        {
            while (true)
            {
                int next = CheckMs;
                try { next = Look(); }
                catch (Exception ex) { Log.Write("sync folder", ex); next = WaitMs; }
                lock (_gate)
                {
                    if (_disposed) { _running = false; return; }
                    if (!_again)
                    {
                        _running = false;
                        try { _timer.Change(_on ? next : Timeout.Infinite, Timeout.Infinite); }
                        catch (ObjectDisposedException) { }
                        return;
                    }
                    _again = false;
                }
            }
        }

        // One look: returns when to look again (ms).
        private int Look()
        {
            bool on, force;
            string folder, seen, pending, localText, fileText;
            Settings local;
            lock (_gate)
            {
                on = _on;
                folder = _folder;
                local = _local;
                localText = _localText;
                fileText = _fileText;
                seen = _seen;
                pending = _pending;
                force = _force;
                _force = false;
            }
            Looks++;
            if (!on || local == null) return CheckMs;

            bool folderThere = false;
            try { folderThere = Directory.Exists(folder); } catch (Exception) { }
            if (!folderThere) return WaitMs;
            Watch(folder);

            string path = Path.Combine(folder, SettingsFile.FileName);
            FileInfo fi = new FileInfo(path);
            bool fileThere = false;
            DateTime time = DateTime.MinValue;
            long length = -1;
            try
            {
                fi.Refresh();
                fileThere = fi.Exists;
                if (fileThere) { time = fi.LastWriteTimeUtc; length = fi.Length; }
            }
            catch (Exception) { }

            // Nothing new, nothing to send: the size and time are enough.
            bool unchanged = fileThere && time == _statTime && length == _statLength;
            if (!force && unchanged && fileText != null && localText == fileText) return CheckMs;

            Dictionary<string, string> kv = null;
            string saved = "";
            bool whole = false, same = false, stuck = false;
            string mergedText = null;
            if (fileThere)
            {
                string why;
                string text = SettingsFile.Read(path, out why);
                if (text != null)
                {
                    whole = SettingsFile.TryParse(text, true, out kv, out saved, out why);
                    if (whole)
                    {
                        mergedText = SettingsFile.Portable(Settings.Merge(local, kv));
                        same = mergedText == localText;
                    }
                }
                DateTime now = UtcNow();
                if (whole) _incompleteSince = DateTime.MinValue;
                else
                {
                    if (!unchanged || _incompleteSince == DateTime.MinValue) _incompleteSince = now;
                    stuck = (now - _incompleteSince).TotalSeconds >= StuckSec;
                }
                _statTime = time;
                _statLength = length;
            }

            SyncStep step = SyncRules.Decide(true, fileThere, whole, stuck, same, saved, seen, pending);
            switch (step)
            {
                case SyncStep.Wait:
                    return WaitMs;
                case SyncStep.Nothing:
                    lock (_gate) _fileText = localText;
                    if (seen != saved || pending.Length > 0) Remember(saved, "");
                    return CheckMs;
                case SyncStep.Take:
                    Action<SyncTake> take = Take;
                    if (take != null)
                    {
                        SyncTake t = new SyncTake();
                        t.Settings = kv;
                        t.Saved = saved;
                        take(t);
                    }
                    return CheckMs;
                default:   // Write
                    string stamp = pending.Length > 0 ? pending : SyncRules.Now();
                    SettingsFile.Write(path, SettingsFile.Text(local, stamp));
                    try
                    {
                        fi.Refresh();
                        _statTime = fi.LastWriteTimeUtc;
                        _statLength = fi.Length;
                    }
                    catch (Exception) { }
                    _incompleteSince = DateTime.MinValue;
                    lock (_gate) _fileText = localText;
                    Remember(Settings.Stamp(stamp), "");
                    return CheckMs;
            }
        }

        private void Remember(string seen, string pending)
        {
            lock (_gate)
            {
                _seen = seen;
                _pending = pending;
            }
            Action<string, string> st = State;
            if (st != null) st(seen, pending);
        }

        // Windows told of the file changing: a look once the cloud drive is likely done writing it.
        private void Watch(string folder)
        {
            if (NoWatcher) return;
            lock (_gate)
            {
                if (_disposed) return;
                if (_watcher != null && string.Equals(_watched, folder, StringComparison.OrdinalIgnoreCase)) return;
                StopWatcher();
                try
                {
                    FileSystemWatcher w = new FileSystemWatcher(folder, SettingsFile.FileName);
                    w.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
                    w.IncludeSubdirectories = false;
                    FileSystemEventHandler changed = delegate { Kick(SettleMs); };
                    w.Changed += changed;
                    w.Created += changed;
                    w.Renamed += delegate { Kick(SettleMs); };
                    w.Error += delegate { Kick(SettleMs); };
                    w.EnableRaisingEvents = true;
                    _watcher = w;
                    _watched = folder;
                }
                catch (Exception ex)
                {
                    // A drive that cannot be watched: the minute's backstop is all there is.
                    Log.Write("sync folder: cannot watch " + folder + ": " + ex.Message);
                    _watcher = null;
                    _watched = null;
                }
            }
        }

        private void StopWatcher()
        {
            if (_watcher == null) return;
            try { _watcher.EnableRaisingEvents = false; _watcher.Dispose(); } catch (Exception) { }
            _watcher = null;
            _watched = null;
        }

        public void Dispose()
        {
            Timer t;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                StopWatcher();
                t = _timer;
                _timer = null;
            }
            if (t != null) t.Dispose();
        }
    }
}
