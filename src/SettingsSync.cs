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

        // ... as read back - what another PC would make of it - so a value written in a form of its own
        // compares equal to the same value read from the file.
        public static string Normal(Settings s) { return Portable(Settings.Merge(s, null)); }
    }

    // Whose settings go on when Settings has just chosen the sync folder (see Settings.SyncStart).
    internal enum SyncStart { None, Folder, Mine }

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
        // folderThere: the folder exists. fileThere: so does the file; missingLong: it has been missing too
        // long to be on its way (a cloud drive still bringing it, or swapping it for a new copy). readable:
        // it could be read at all (not offline, not locked, not too big) - an unreadable file is never
        // written over. whole: it is complete; stuck: it has stayed incomplete, unchanged, too long to be
        // still being written (a write cut off). same: it holds what this PC has. saved: when its settings
        // were changed; seen: when the file this PC last took in or wrote was; pending: when this PC's own
        // change was made that the folder has not had yet ("" = none).
        //
        // With nothing of its own to send, a PC takes in whatever differs - whatever the stamps say, so a
        // clock that is wrong on one PC cannot make another PC's older settings win. Stamps decide only
        // when both PCs have changed something: then the later change wins.
        public static SyncStep Decide(bool folderThere, bool fileThere, bool missingLong, bool readable, bool whole,
            bool stuck, bool same, string saved, string seen, string pending)
        {
            if (!folderThere) return SyncStep.Wait;
            if (!fileThere) return missingLong ? SyncStep.Write : SyncStep.Wait;
            if (!readable) return SyncStep.Wait;
            if (!whole) return stuck ? SyncStep.Write : SyncStep.Wait;
            if (same) return SyncStep.Nothing;
            if (string.IsNullOrEmpty(pending)) return SyncStep.Take;
            if (Later(saved, seen)) return Later(pending, saved) ? SyncStep.Write : SyncStep.Take;
            // Nobody has written since this PC last synced: its own change goes in.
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
        internal int Generation;   // which folder, which start of syncing (see SettingsSync.Took)
        internal int Changes;      // how many changes of this PC's own there had been when it was offered
    }

    // The sync folder (Settings > Advanced > Keep in sync through a folder): the portable part of the
    // settings kept in one file there, which a cloud drive (OneDrive, Google Drive, Dropbox) or a NAS keeps
    // the same on the user's PCs. LoadView itself sends nothing anywhere: it reads and writes that one file,
    // and the folder is this PC's own setting, so it can be on another drive on each PC.
    //
    // The file is looked at when the overlay starts, when Windows says it changed (a FileSystemWatcher -
    // which a network or cloud drive may not support) and, as a backstop, once a minute: then only its size
    // and time are asked, and it is read only when they changed. A folder that is not there (a cloud drive
    // not mounted yet, a NAS asleep) is waited for, never taken as empty; so is a file that is missing for a
    // while, or cannot be read.
    //
    // How far the folder has got - Seen and Pending - is this class's alone: it is told of every save
    // (Update), tells a change of this PC's own from one taken in, and hands the overlay what to take in
    // (Take, which the overlay confirms with Took) and when to save Seen and Pending for the next start
    // (State) - both on a worker thread. The folder is only ever touched on the worker, the watcher too,
    // as a network path can keep a call waiting for long; the lock is never held while it is.
    internal sealed class SettingsSync : IDisposable
    {
        private const int CheckMs = 60000;      // the backstop
        private const int WaitMs = 30000;       // the folder not there, the file missing, unreadable or being written
        private const int SettleMs = 2000;      // after Windows says the file changed: the cloud drive writes in steps
        private const int StuckSec = 120;       // an incomplete file this long unchanged is a write cut off
        private const int FirstMissingSec = 90; // no file yet in a folder never synced: this long, it is not on its way
        private const int MissingSec = 600;     // a file that was there and is gone: a cloud drive re-syncing takes longer

        private static readonly System.Diagnostics.Stopwatch Mono = System.Diagnostics.Stopwatch.StartNew();

        private readonly object _gate = new object();
        private bool _on;
        private string _folder = "";
        private int _gen;                        // a new one for each folder, and each time syncing starts afresh
        private Settings _local;                 // this PC's settings as last saved (a copy)
        private string _localText;               // their portable part, as read back (SettingsFile.Normal)
        private string _fileText;                // what the file holds, likewise; null: not known
        private string _seen = "", _pending = "";
        private bool _forceWrite;                // Settings chose this PC's settings for the folder
        private bool _takeFirst;                 // Settings chose the folder's, whose file could not be read then
        private int _changes;                    // changes of this PC's own so far (see Took)
        private bool _running, _again, _disposed, _force;
        private Timer _timer;
        private long _dueMs = -1;                // when the timer is due (Mono), -1: not set
        private FileSystemWatcher _watcher;
        private string _watched;                 // the folder _watcher is on
        private bool _watcherBroken;
        private int _watchFailures;              // in a row, for this folder: after a few, the backstop alone
        private long _watchFailedMs = -1;        // when the last one was (Mono)
        private long _watcherMadeMs = -1;        // when the watcher in use was made (Mono)
        // The worker's own.
        private DateTime _statTime = DateTime.MinValue;
        private long _statLength = -1;
        private int _statGen = -1;
        private DateTime _incompleteSince = DateTime.MinValue, _missingSince = DateTime.MinValue;

        // Test hooks: the clock for "stuck" and "missing", and no FileSystemWatcher.
        internal Func<DateTime> UtcNow = delegate { return DateTime.UtcNow; };
        internal bool NoWatcher;
        internal int Looks;

        // Another PC's settings to take in (see OverlayForm.TakeSynced); on a worker thread.
        public event Action<SyncTake> Take;
        // Seen or Pending changed, to be saved for the next start; on a worker thread.
        public event EventHandler State;

        public SettingsSync()
        {
            _timer = new Timer(delegate
            {
                lock (_gate) _dueMs = -1;
                Request(false);
            }, null, Timeout.Infinite, Timeout.Infinite);
        }

        public bool On { get { lock (_gate) return _on; } }
        public string Seen { get { lock (_gate) return _seen; } }
        public string Pending { get { lock (_gate) return _pending; } }

        // The settings as saved (a copy, UI thread): at start, and after every save. A different folder,
        // sync switched on, or a folder chosen in Settings (SyncStart) starts afresh, from the Seen and
        // Pending these carry; otherwise a change of the portable part that is not what the file holds is a
        // change of this PC's own, to go to the folder.
        public void Update(Settings s)
        {
            if (s == null) return;
            bool look, stop, onNow;
            string text = SettingsFile.Normal(s);
            lock (_gate)
            {
                if (_disposed) return;
                string folder = (s.SyncFolder ?? "").Trim();
                bool on = s.SyncOn && folder.Length > 0;
                bool fresh = on != _on || s.SyncStart != SyncStart.None
                    || !string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase);
                if (fresh)
                {
                    _gen++;
                    _seen = s.SyncSeen ?? "";
                    _pending = s.SyncPending ?? "";
                    _fileText = null;
                    _forceWrite = s.SyncStart == SyncStart.Mine;
                    // "The folder's" while its file could not be read: taken in once it can be, whatever this
                    // PC changes meanwhile - that is what was asked for.
                    _takeFirst = s.SyncStart == SyncStart.Folder && s.SyncBase == null;
                    _watchFailures = 0;
                    _changes++;
                    if (_forceWrite && _pending.Length == 0) _pending = SyncRules.Now();
                    // The folder's settings were taken in, and changed in the same dialog after that.
                    if (s.SyncStart == SyncStart.Folder && s.SyncBase != null && text != s.SyncBase) _pending = SyncRules.Now();
                }
                else if (on && _localText != null && text != _localText && text != _fileText)
                {
                    _pending = SyncRules.Now();
                    _changes++;
                }
                _on = on;
                _folder = folder;
                _local = s.Clone();
                _local.SyncStart = SyncStart.None;
                _local.SyncBase = null;
                _localText = text;
                look = on && (fresh || _fileText == null || _localText != _fileText || _pending.Length > 0);
                stop = !on && _watcher != null;
                onNow = on;
            }
            if (look || stop) Request(true);
            else if (onNow) Schedule(CheckMs);
        }

        // The overlay takes in another PC's settings (UI thread, before saving them): the file holds these
        // now, and nothing of this PC's own is pending. False - not to be taken, and looked at again - when
        // syncing has started afresh since (another folder), or a change of this PC's own came in after the
        // look that offered them: whose change wins is decided again, with it.
        public bool Took(SyncTake t, Settings merged)
        {
            if (t == null || merged == null) return false;
            string text = SettingsFile.Normal(merged);
            bool ok;
            lock (_gate)
            {
                ok = !_disposed && _on && t.Generation == _gen && t.Changes == _changes;
                if (ok)
                {
                    _fileText = text;
                    _seen = t.Saved ?? "";
                    _pending = "";
                    _takeFirst = false;
                }
            }
            if (!ok) Request(true);
            return ok;
        }

        // A look soon, the file read whatever its size and time (after Settings closes, say).
        public void LookSoon() { Request(true); }

        // The timer set for ms from now - unless a look is due sooner already. On a clock of its own, which
        // the wall clock being set does not move.
        private void Schedule(int ms)
        {
            ms = Math.Max(0, ms);
            lock (_gate)
            {
                if (_disposed || _timer == null) return;
                long now = Mono.ElapsedMilliseconds, at = now + ms;
                if (_dueMs >= now && _dueMs <= at) return;
                _dueMs = at;
                try { _timer.Change(ms, Timeout.Infinite); }
                catch (ObjectDisposedException) { }
            }
        }

        private void Kick(int ms)
        {
            lock (_gate) _force = true;
            Schedule(ms);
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
                bool on;
                lock (_gate)
                {
                    if (_disposed) { _running = false; return; }
                    if (_again) { _again = false; continue; }
                    _running = false;
                    on = _on;
                }
                if (on && next > 0) Schedule(next);
                return;
            }
        }

        // One look: returns when to look again (ms; 0: not at all).
        private int Look()
        {
            bool on, force, forceWrite, takeFirst;
            string folder, seen, pending, localText, fileText;
            Settings local;
            int gen, changes;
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
                forceWrite = _forceWrite;
                takeFirst = _takeFirst;
                gen = _gen;
                changes = _changes;
                _force = false;
            }
            Looks++;
            if (!on || local == null) { StopWatcher(); return 0; }
            if (gen != _statGen)
            {
                _statGen = gen;
                _statTime = DateTime.MinValue;
                _statLength = -1;
                _incompleteSince = _missingSince = DateTime.MinValue;
            }

            bool folderThere = false;
            try { folderThere = Directory.Exists(folder); } catch (Exception) { }
            if (!folderThere) return WaitMs;
            Watch(folder, gen);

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
            if (!force && unchanged && fileText != null && localText == fileText && pending.Length == 0) return CheckMs;

            DateTime now = UtcNow();
            Dictionary<string, string> kv = null;
            string saved = "";
            bool readable = false, whole = false, same = false, stuck = false, missingLong = false;
            if (!fileThere)
            {
                if (_missingSince == DateTime.MinValue) _missingSince = now;
                missingLong = (now - _missingSince).TotalSeconds >= (seen.Length == 0 ? FirstMissingSec : MissingSec);
                _incompleteSince = DateTime.MinValue;
            }
            else
            {
                _missingSince = DateTime.MinValue;
                string why;
                string text = SettingsFile.Read(path, out why);
                readable = text != null;
                if (readable)
                {
                    whole = SettingsFile.TryParse(text, true, out kv, out saved, out why);
                    if (whole)
                    {
                        string held = SettingsFile.Normal(Settings.Merge(local, kv));
                        same = held == localText;
                        // What the file holds now, for telling a change of this PC's own (see Update).
                        lock (_gate) if (gen == _gen) _fileText = held;
                    }
                }
                if (!readable || whole) _incompleteSince = DateTime.MinValue;
                else
                {
                    if (!unchanged || _incompleteSince == DateTime.MinValue) _incompleteSince = now;
                    stuck = (now - _incompleteSince).TotalSeconds >= StuckSec;
                }
                if (!readable) Log.Write("sync folder: " + why);
                _statTime = time;
                _statLength = length;
            }

            SyncStep step;
            // Settings chose this PC's settings for the folder: they go in, whatever the file says - once it
            // can be read (or there is none), never over a file that cannot.
            if (forceWrite && (!fileThere || readable)) step = SyncStep.Write;
            else if (takeFirst && whole) step = same ? SyncStep.Nothing : SyncStep.Take;
            else step = SyncRules.Decide(true, fileThere, missingLong, readable, whole, stuck, same, saved, seen, pending);
            switch (step)
            {
                case SyncStep.Wait:
                    return WaitMs;
                case SyncStep.Nothing:
                    lock (_gate)
                    {
                        if (gen != _gen) return CheckMs;
                        _fileText = localText;
                        _takeFirst = false;
                    }
                    if (seen != saved || pending.Length > 0) Remember(gen, saved, pending);
                    return CheckMs;
                case SyncStep.Take:
                    Action<SyncTake> take = Take;
                    if (take != null && Current(gen))
                    {
                        SyncTake t = new SyncTake();
                        t.Settings = kv;
                        t.Saved = saved;
                        t.Generation = gen;
                        t.Changes = changes;
                        take(t);
                    }
                    return CheckMs;
                default:   // Write: this PC's change with its own time; else (a file missing or cut off) the
                           // settings this PC last synced, with the time they had - not passed off as new
                    string stamp = pending.Length > 0 ? pending : (seen.Length > 0 ? seen : SyncRules.Now());
                    // What the file is about to hold, before it does: a change made while it is being written -
                    // undoing this one, say - is then this PC's own, and goes in next.
                    lock (_gate)
                    {
                        if (_disposed || gen != _gen) return CheckMs;
                        _fileText = localText;
                    }
                    try { SettingsFile.Write(path, SettingsFile.Text(local, stamp)); }
                    catch
                    {
                        // Not written (the cloud drive had it open, say): what it holds is not known now, so the
                        // next look reads it rather than taking it as written.
                        lock (_gate) if (gen == _gen) _fileText = null;
                        throw;
                    }
                    try
                    {
                        fi.Refresh();
                        _statTime = fi.LastWriteTimeUtc;
                        _statLength = fi.Length;
                    }
                    catch (Exception) { }
                    _incompleteSince = _missingSince = DateTime.MinValue;
                    lock (_gate) if (gen == _gen) _forceWrite = false;
                    Remember(gen, Settings.Stamp(stamp), pending);
                    return CheckMs;
            }
        }

        private bool Current(int gen) { lock (_gate) return !_disposed && gen == _gen; }

        // How far the folder has got: seen; and the pending change this look was about is done - unless
        // a newer one came in meanwhile, which stays pending (and is looked at next).
        private void Remember(int gen, string seen, string done)
        {
            bool again;
            lock (_gate)
            {
                if (gen != _gen) return;
                _seen = seen;
                if (_pending == done) _pending = "";
                again = _pending.Length > 0 || _localText != _fileText;
            }
            EventHandler st = State;
            if (st != null) st(this, EventArgs.Empty);
            if (again) Request(true);
        }

        // Windows told of the file changing: a look once the cloud drive is likely done writing it. Made
        // on the worker and outside the lock, as opening a folder on a network drive can take long.
        private void Watch(string folder, int gen)
        {
            if (NoWatcher) return;
            FileSystemWatcher old;
            lock (_gate)
            {
                if (_disposed || gen != _gen) return;
                if (_watcher != null && !_watcherBroken && string.Equals(_watched, folder, StringComparison.OrdinalIgnoreCase))
                {
                    // Working for ten minutes since it was made again: earlier failures are history (a NAS
                    // rebooted, a laptop resumed), and the next one may be made afresh too.
                    if (_watchFailures > 0 && Mono.ElapsedMilliseconds - _watcherMadeMs > 600000) _watchFailures = 0;
                    return;
                }
                // A drive that cannot tell of changes (some NAS and cloud drives): tried again a minute after
                // it failed, and after three failures not at all - the minute's backstop is all there is.
                if (_watchFailures >= 3) return;
                if (_watchFailures > 0 && Mono.ElapsedMilliseconds - _watchFailedMs < CheckMs) return;
                old = _watcher;
                _watcher = null;
                _watched = null;
                _watcherBroken = false;
            }
            Drop(old);
            FileSystemWatcher w = null;
            try
            {
                w = new FileSystemWatcher(folder, SettingsFile.FileName);
                w.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
                w.IncludeSubdirectories = false;
                FileSystemEventHandler changed = delegate
                {
                    lock (_gate) _watchFailures = 0;   // it does tell of changes
                    Kick(SettleMs);
                };
                w.Changed += changed;
                w.Created += changed;
                w.Deleted += changed;
                w.Renamed += delegate { Kick(SettleMs); };
                // The watch has failed (the share went away, or the drive cannot watch): a look soon, in case
                // a change was missed, and the watcher made afresh later (see above) - not straight away.
                w.Error += delegate
                {
                    bool first;
                    lock (_gate)
                    {
                        first = !_watcherBroken;
                        _watcherBroken = true;
                        _watchFailures++;
                        _watchFailedMs = Mono.ElapsedMilliseconds;
                        if (_watchFailures == 3) Log.Write("sync folder: Windows cannot watch the folder; it is looked at once a minute");
                    }
                    if (first) Kick(SettleMs);
                };
                w.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                // A drive that cannot be watched: the minute's backstop is all there is - counted like a watch
                // that fails later, so it is not tried at every look.
                bool tell;
                lock (_gate)
                {
                    _watchFailures++;
                    _watchFailedMs = Mono.ElapsedMilliseconds;
                    tell = _watchFailures == 1 || _watchFailures == 3;
                }
                if (tell) Log.Write("sync folder: cannot watch " + folder + ": " + ex.Message);
                Drop(w);
                return;
            }
            lock (_gate)
            {
                if (!_disposed && gen == _gen && _watcher == null)
                {
                    _watcher = w;
                    _watched = folder;
                    _watcherMadeMs = Mono.ElapsedMilliseconds;
                    w = null;
                }
            }
            Drop(w);   // syncing started afresh meanwhile
        }

        private void StopWatcher()
        {
            FileSystemWatcher old;
            lock (_gate)
            {
                old = _watcher;
                _watcher = null;
                _watched = null;
            }
            Drop(old);
        }

        private static void Drop(FileSystemWatcher w)
        {
            if (w == null) return;
            try { w.EnableRaisingEvents = false; w.Dispose(); } catch (Exception) { }
        }

        public void Dispose()
        {
            Timer t;
            FileSystemWatcher old;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                old = _watcher;
                _watcher = null;
                t = _timer;
                _timer = null;
            }
            if (old != null) ThreadPool.QueueUserWorkItem(delegate { Drop(old); });   // not on the UI thread
            if (t != null) t.Dispose();
        }
    }
}
