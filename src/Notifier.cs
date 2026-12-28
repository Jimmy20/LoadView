using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LoadView
{
    // Where a watched condition stands at one look. Between is the hysteresis band just short of the
    // line, and changes nothing: a "for 30 s" keeps counting through a dip into it (a CPU at 93, 93,
    // 93, 89 °C is hot, not four separate episodes), and a condition already told is not re-armed by
    // it. Only Clear - well past the line - ends an episode.
    internal enum AlertLevel { Clear, Between, Active }

    // How one rule paces itself.
    //   Hold:     how long the condition has to last before it is told (one hot second is not "too hot");
    //   ReArm:    how long it then has to be clearly over before it can be told again;
    //   Cooldown: the least time between two notices about the same thing, however it flaps.
    internal struct AlertTiming
    {
        public double HoldSec, ReArmSec, CooldownSec;

        public AlertTiming(double holdSec, double reArmSec, double cooldownSec)
        {
            HoldSec = holdSec;
            ReArmSec = reArmSec;
            CooldownSec = cooldownSec;
        }
    }

    // One notification, waiting or being shown. Title and Text are already in the user's language.
    internal sealed class Notice
    {
        public string Key = "";     // the rule and its subject ("batt:bt:1234", "hot:cpu"), as AlertEngine knows it
        public string Title = "";
        public string Text = "";
        public bool Warning;        // something to act on, rather than news
        public bool Event;          // news, with no condition behind it that could stop being true
        public DateTime QueuedUtc;
        // A balloon as handed out by AlertEngine.Next: the keys of every notice it carries, so that what
        // a rule remembers about having told something is written only once it really has been.
        public string[] ShownKeys;
    }

    // The timing every rule shares, kept apart from Windows so that it can be tested with a clock made
    // up for the purpose. A rule calls Due on every look (EventDue for news); it says yes once per
    // episode and the rule queues its notice; Next hands out what waits, when it may be shown.
    //
    // UI thread only, like everything that feeds it.
    internal sealed class AlertEngine
    {
        // Readings settle for this long after LoadView starts or the PC wakes up: a device reads
        // nothing until it has answered, a drive is missing until it is mounted, the public IP is a
        // failed lookup until the network is back. Nothing is judged in the meantime.
        public const double GraceSec = 60;
        // A gap this long between two ticks means the PC slept (or the clock jumped): grace again, and
        // no "for 30 s" counts across the gap. Backwards, only a real jump counts: the time service
        // nudges the clock back by a fraction of a second now and then.
        public const double ResumeGapSec = 30;
        private const double ClockBackSec = 5;
        // A balloon replaces the one before it, so they are spaced out, and whatever has piled up
        // meanwhile goes out together, one line each.
        public const double GapSec = 10;
        public const int MaxPerBalloon = 4;
        // What Windows keeps of a balloon's title and text.
        public const int MaxTitle = 63, MaxText = 255;
        // News that could not be shown for this long (a game ran all evening) is no longer news. A
        // condition waits for as long as it stays true.
        public const double MaxWaitSec = 1800;
        private const int MaxQueue = 32;

        private sealed class State
        {
            public bool Armed = true;      // may be told; false from being told until clearly over again
            public bool Clear = true;      // clearly over (or gone) at the last look that said either way
            public bool Seen;              // looked at in the current pass
            public bool Pending;           // its notice waits in the queue
            public DateTime ActiveSince = DateTime.MinValue;   // MinValue: no episode running
            public DateTime ClearSince = DateTime.MinValue;    // MinValue: not clearly over right now
            public DateTime LastFired = DateTime.MinValue;
            public DateTime FiredBefore = DateTime.MinValue;   // LastFired before that, for a notice never shown
        }

        private readonly Dictionary<string, State> _states = new Dictionary<string, State>(StringComparer.Ordinal);
        private readonly List<Notice> _queue = new List<Notice>();
        private DateTime _lastTick = DateTime.MinValue;
        private DateTime _quietUntil = DateTime.MinValue;
        private DateTime _lastShown = DateTime.MinValue;

        public int Waiting { get { return _queue.Count; } }

        public bool InGrace(DateTime now) { return now < _quietUntil; }

        // On every tick, before anything else: the grace period starts with the first one, and again
        // after a sleep.
        public void Tick(DateTime now)
        {
            bool first = _lastTick == DateTime.MinValue;
            double gap = first ? 0 : (now - _lastTick).TotalSeconds;
            _lastTick = now;
            if (!first && gap >= -ClockBackSec && gap <= ResumeGapSec) return;

            _quietUntil = now.AddSeconds(GraceSec);
            foreach (State st in _states.Values)
            {
                st.ActiveSince = st.ClearSince = DateTime.MinValue;
                // A clock that went back must not leave a cooldown running for hours.
                if (st.LastFired > now) st.LastFired = now;
                if (st.FiredBefore > now) st.FiredBefore = now;
            }
            if (_lastShown > now) _lastShown = now;
        }

        public void BeginPass()
        {
            foreach (State st in _states.Values) st.Seen = false;
        }

        // Whatever was not looked at in this pass - a device that went away, a rule switched off - is
        // over, so a notice of it that still waits is dropped (see Next). Whether it has been told
        // stays: a mouse that went to sleep and wakes up still low is not told again.
        public void EndPass(DateTime now)
        {
            if (InGrace(now)) return;
            List<string> forget = null;
            foreach (KeyValuePair<string, State> e in _states)
            {
                State st = e.Value;
                if (st.Seen) continue;
                st.Clear = true;
                st.ActiveSince = st.ClearSince = DateTime.MinValue;
                // Nothing worth keeping about a subject that was never told and is gone; keeps the
                // table from growing with every device that ever passed by.
                if (st.Armed && !st.Pending && st.LastFired == DateTime.MinValue)
                {
                    if (forget == null) forget = new List<string>();
                    forget.Add(e.Key);
                }
            }
            if (forget != null) foreach (string k in forget) _states.Remove(k);
        }

        // True exactly once per episode: when the condition is Active and has not been Clear for
        // t.HoldSec, has not been told since it was last clearly over for t.ReArmSec, and was not told
        // within t.CooldownSec. The rule then queues its notice.
        public bool Due(string key, AlertLevel level, AlertTiming t, DateTime now)
        {
            State st = StateOf(key);
            st.Seen = true;
            if (InGrace(now)) return false;
            if (level == AlertLevel.Between) return false;   // changes nothing, see AlertLevel

            if (level == AlertLevel.Clear)
            {
                st.Clear = true;
                st.ActiveSince = DateTime.MinValue;
                if (st.ClearSince == DateTime.MinValue) st.ClearSince = now;
                if ((now - st.ClearSince).TotalSeconds >= t.ReArmSec) st.Armed = true;
                return false;
            }

            st.Clear = false;
            st.ClearSince = DateTime.MinValue;
            if (st.ActiveSince == DateTime.MinValue) st.ActiveSince = now;
            if (!st.Armed || st.Pending) return false;
            if ((now - st.ActiveSince).TotalSeconds < t.HoldSec) return false;
            if (st.LastFired != DateTime.MinValue && (now - st.LastFired).TotalSeconds < t.CooldownSec) return false;
            st.Armed = false;
            st.FiredBefore = st.LastFired;
            st.LastFired = now;
            return true;
        }

        // News rather than a state (the public IP changed): due at once, unless the same news was told
        // within the cooldown.
        public bool EventDue(string key, double cooldownSec, DateTime now)
        {
            State st = StateOf(key);
            st.Seen = true;
            if (InGrace(now)) return false;
            if (st.LastFired != DateTime.MinValue && (now - st.LastFired).TotalSeconds < cooldownSec) return false;
            st.FiredBefore = st.LastFired;
            st.LastFired = now;
            return true;
        }

        public void Queue(Notice n, DateTime now)
        {
            n.QueuedUtc = now;
            if (!n.Event) StateOf(n.Key).Pending = true;
            _queue.Add(n);
            while (_queue.Count > MaxQueue) { Unshown(_queue[0]); _queue.RemoveAt(0); }
        }

        // Everything waiting goes (notifications switched off).
        public void Clear()
        {
            if (_queue.Count == 0) return;
            foreach (Notice n in _queue) Unshown(n);
            _queue.Clear();
        }

        // Everything known about a subject goes, as if it had never been seen: a rule switched off and on
        // again starts afresh. A notice of it still waiting is dropped with it (see Stale).
        public void Forget(string key)
        {
            _states.Remove(key);
        }

        // Whether this condition's notice still waits to be shown.
        public bool IsWaiting(string key)
        {
            State st;
            return _states.TryGetValue(key, out st) && st.Pending;
        }

        // A waiting notice takes the latest wording, so one held through a game says what is true when
        // it is finally shown, not what was true an hour before.
        public void Retext(string key, string text)
        {
            foreach (Notice n in _queue)
                if (!n.Event && n.Key == key) { n.Text = text; return; }
        }

        // Something is waiting and may go out as far as LoadView is concerned; whether Windows lets it
        // is the caller's question, asked only then.
        public bool Ready(DateTime now)
        {
            return _queue.Count > 0 && !InGrace(now)
                && (_lastShown == DateTime.MinValue || (now - _lastShown).TotalSeconds >= GapSec || now < _lastShown);
        }

        // A balloon shown from outside the queue (the test): what waits keeps its distance from it.
        public void MarkShown(DateTime now) { _lastShown = now; }

        // The next balloon: what waits, oldest first, up to MaxPerBalloon lines and Windows' length,
        // in one notice. Null while Windows does not allow one, in the grace period, too soon after the
        // last one, or with nothing (still true) waiting.
        public Notice Next(DateTime now, bool windowsAllows)
        {
            for (int i = _queue.Count - 1; i >= 0; i--)
                if (Stale(_queue[i], now)) { Unshown(_queue[i]); _queue.RemoveAt(i); }
            if (!windowsAllows || !Ready(now)) return null;

            List<Notice> batch = new List<Notice>();
            int length = 0;
            while (batch.Count < MaxPerBalloon && batch.Count < _queue.Count)
            {
                Notice n = _queue[batch.Count];
                int add = n.Text.Length + (batch.Count > 0 ? 1 : 0);
                if (batch.Count > 0 && length + add > MaxText) break;   // the rest go next time
                batch.Add(n);
                length += add;
            }
            _queue.RemoveRange(0, batch.Count);
            foreach (Notice n in batch)
            {
                State st;
                if (!n.Event && _states.TryGetValue(n.Key, out st)) st.Pending = false;
            }
            _lastShown = now;

            Notice shown = new Notice();
            shown.Key = batch[0].Key;
            shown.Title = batch[0].Title;
            shown.QueuedUtc = batch[0].QueuedUtc;
            shown.ShownKeys = new string[batch.Count];
            for (int i = 0; i < batch.Count; i++) shown.ShownKeys[i] = batch[i].Key;
            StringBuilder text = new StringBuilder();
            foreach (Notice n in batch)
            {
                // Several of one kind keep their title ("Battery low"); a mix is just LoadView's.
                if (n.Title != shown.Title) shown.Title = AppInfo.Name;
                if (n.Warning) shown.Warning = true;
                if (text.Length > 0) text.Append('\n');
                text.Append(n.Text);
            }
            shown.Text = text.ToString();
            shown.Title = Cut(shown.Title, MaxTitle);
            shown.Text = Cut(shown.Text, MaxText);
            return shown;
        }

        // No longer worth showing: news too old, or a condition that is over (Clear, or its subject
        // gone). A dip into the band keeps it: the episode has not ended.
        private bool Stale(Notice n, DateTime now)
        {
            if (n.Event) return (now - n.QueuedUtc).TotalSeconds > MaxWaitSec;
            State st;
            return !_states.TryGetValue(n.Key, out st) || st.Clear;
        }

        // A notice dropped without being shown was never told: its condition may be told again, and
        // the cooldown it started is undone.
        private void Unshown(Notice n)
        {
            State st;
            if (!_states.TryGetValue(n.Key, out st)) return;
            if (!n.Event) { st.Pending = false; st.Armed = true; }
            st.LastFired = st.FiredBefore;
        }

        private State StateOf(string key)
        {
            State st;
            if (!_states.TryGetValue(key, out st)) { st = new State(); _states[key] = st; }
            return st;
        }

        internal static string Cut(string s, int max)
        {
            if (s == null) return "";
            return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        }
    }

    // What the rules look at, as the overlay has just read it.
    internal sealed class NotifyInputs
    {
        public BatteryReading[] Devices = new BatteryReading[0];   // as the BATTERIES section picks them
        public BatteryReading? Laptop;                              // the computer's own battery, if any
        public SensorReading[] Sensors = new SensorReading[0];
        public DriveLine[] Drives = new DriveLine[0];
        public string WanIp = "";                                   // "" = lookups off, "—" = the last one failed
        public DiskHealthReading[] Disks = new DiskHealthReading[0];   // each drive's health, at its last reading
        public ConnReading Conn;                                    // null = the connection is not being watched
        // The apps using the microphone and the camera now (see MicWatch); null while not watched.
        public MicUser[] Mic, Cam;
        public DataCapInput Data;                                   // null: no data limit, or no figure yet
    }

    // The data limit, as the DATA section has it (see DataUsage). Whether a notice was told this period
    // is DataUsage's to remember: a period is a month, and LoadView restarts many times in one.
    internal sealed class DataCapInput
    {
        public double Used, Cap;          // bytes this period, and the limit
        public int DaysLeft;
        public Func<int, bool> Told;      // the notice for 80 or 100 (%) was told this period, for this limit
        public Action<int> MarkTold;
    }

    // LoadView's notifications: rules over the readings the overlay already has - nothing is read for
    // them that would not be read anyway, but for the laptop's own battery and the drives' health (every
    // 15 minutes) when a rule about them is on -
    // told as a balloon from its tray icon, which Windows 10 and 11 show as an ordinary notification
    // (and file in the notification centre, and hold back while Do not disturb is on).
    //
    // A balloon and deliberately not a toast of LoadView's own: a toast needs the app registered with
    // Windows - an AppUserModelID under HKCU\Software\Classes - and a portable exe writing there looks
    // exactly like malware hijacking COM. The balloon needs nothing registered.
    //
    // Adding a rule is a few lines in Evaluate: decide its AlertLevel, ask Judge, and Tell it what to say.
    internal sealed class Notifier
    {
        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int state);

        // QUERY_USER_NOTIFICATION_STATE
        internal const int QunsNotPresent = 1;            // locked, screen saver, another user's session
        internal const int QunsBusy = 2;                  // a full-screen app, or presentation settings on
        internal const int QunsD3dFullScreen = 3;         // a full-screen (exclusive) Direct3D game
        internal const int QunsPresentationMode = 4;
        internal const int QunsAcceptsNotifications = 5;
        internal const int QunsQuietTime = 6;             // a new user's first hour, or quiet hours
        internal const int QunsApp = 7;                   // a full-screen Store app

        // The readings behind the rules move every 2-3 s at best, and every rule waits seconds to
        // minutes anyway.
        public const double EvaluateEverySec = 2;
        // While Windows says no (a game is on), it is asked again this often, not on every tick.
        private const double AskAgainSec = 5;
        // A throttling reading older than this has stopped coming: the rule is left alone. Two of the
        // slowest refreshes (10 s) and some, whichever side of the tick the overlay feeds it on.
        private const double ThrottleStaleSec = 25;
        // The CPU throttled row in Settings is there while the reading has come this recently.
        private const double ThrottleRowSec = 60;

        // Each rule's pace (hold, re-arm, cooldown in seconds). Batteries and drives move slowly and
        // their first reading after a device wakes can be junk, so they hold a minute; temperatures and
        // throttling hold for as long as the user chose (see Evaluate). Re-arming waits for the
        // condition to be clearly over for a while - a minute for batteries and drives, five for a
        // temperature, which drops during a loading screen without the episode being over.
        private static readonly AlertTiming DeviceTiming = new AlertTiming(60, 60, 3600);
        private static readonly AlertTiming LaptopTiming = new AlertTiming(10, 60, 1800);
        private static readonly AlertTiming DriveTiming = new AlertTiming(60, 60, 12 * 3600);
        // A drive's health is read every 15 minutes, so both its rules hold for a little longer than that:
        // two readings in a row have to agree before anything is told. A problem is not told again for
        // half a day; an error count that keeps rising, after six hours at the soonest, with the total by then.
        private static readonly AlertTiming DiskTiming = new AlertTiming(DiskHealth.EverySec + 60, 60, 12 * 3600);
        private static readonly AlertTiming DiskErrorsTiming = new AlertTiming(DiskHealth.EverySec + 60, 60, 6 * 3600);
        private const double HotReArmSec = 300, HotCooldownSec = 1800;
        private const double ThrottleReArmSec = 120, ThrottleCooldownSec = 1800;
        private const double IpCooldownSec = 60;
        // Connection lost: told as soon as the outage has lasted the chosen time (it is dated back to its
        // first lost ping, so the hold is in the condition, not here); at most every 10 minutes however
        // it flaps. High ping: like a temperature - held for the chosen time, re-armed after two
        // minutes clearly below the line, at most every half hour.
        private static readonly AlertTiming ConnLostTiming = new AlertTiming(0, 0, 600);
        private const double PingReArmSec = 120, PingCooldownSec = 1800;
        // Clearly below the line: under 80 % of it.
        private const double PingClearShare = 0.8;
        // An app using the microphone or the camera: told after it has kept it for a few seconds (a
        // program that only peeks at the device - a settings page, a test - is not news), again only after
        // it has let go for a minute, and about the same app at most every ten minutes, however many
        // calls start and end meanwhile.
        private static readonly AlertTiming CaptureTiming = new AlertTiming(5, 60, 600);
        // An app that started within that cooldown is not told when the cooldown runs out half way through
        // the call: by then it is not news. (From the end of the start-up grace, for one already on when
        // LoadView started.)
        private const double CaptureLateSec = 30;

        // The data used only grows within a period; the minute's hold lets a start-up figure (LoadView's
        // own count before Windows has answered) settle first.
        private static readonly AlertTiming DataTiming = new AlertTiming(60, 60, 12 * 3600);

        // The hysteresis bands: told below/above the line, clearly over only this far past it.
        private const int DeviceMarginPct = 10;   // a device bounces around a coarse reading
        private const int LaptopMarginPct = 5;
        private const double HotMarginC = 5;
        private const double DriveMarginPct = 3;
        private const double DataMarginPct = 5;   // a higher limit set meanwhile
        // A partition this small with a letter of its own (an EFI or recovery partition some tools
        // mount) is full by design, not running out of space.
        private const double MinDriveGb = 2;

        // When the CPU throttling reading last came (see CpuThrottle), by the real clock. Static because
        // the Settings dialog has no Notifier to ask; the rule's row there is shown only while the
        // reading keeps coming, and goes when it stops.
        internal static DateTime ThrottleFedUtc = DateTime.MinValue;

        internal static bool ThrottleReadingSeen
        {
            get
            {
                double age = (DateTime.UtcNow - ThrottleFedUtc).TotalSeconds;
                return age >= 0 && age < ThrottleRowSec;
            }
        }

        private readonly NotifyIcon _tray;   // the overlay's; null in tests
        private readonly AlertEngine _engine = new AlertEngine();
        private DateTime _lastEval = DateTime.MinValue;
        private DateTime _askAgainUtc = DateTime.MinValue;
        private int _heldState;               // the Windows state notifications are held for (0: none), as logged
        // The public IP the user knows about: the first one seen, or the last one told. A change is
        // measured against this, so going there and back while a notice could not be told is no change.
        private string _toldWan;
        private DateTime _throttleUtc = DateTime.MinValue;
        private bool _throttleSeen;           // limited at any moment since the last look
        private string _throttleDetail;
        // The error count each waiting "more errors" notice counts up from, by drive id (see DiskErrors).
        private readonly Dictionary<string, long> _errorsFrom = new Dictionary<string, long>(StringComparer.Ordinal);
        // The set of problems each drive's were last judged as (see DiskProblems), by drive id.
        private readonly Dictionary<string, string> _diskSigs = new Dictionary<string, string>(StringComparer.Ordinal);
        // What to remember once a notice has really gone out, by notice key (see Release): a notice held
        // through a game and then dropped, or LoadView closed before it could show it, is still news.
        private readonly Dictionary<string, Action> _onShown = new Dictionary<string, Action>(StringComparer.Ordinal);
        // When the outage began that "connection lost" was queued for (MinValue: none), so that "back
        // again" is said for that outage and no other. And how many outages had ended at the last look
        // (-1: not watching), so that a new end is noticed once.
        private DateTime _connTold = DateTime.MinValue;
        private int _connPeriods = -1;
        // The apps seen using the microphone or the camera, and when they last were. One that has let go is
        // looked at as clearly over, so that it re-arms and its next start is news again; once even its
        // cooldown is long past, it is forgotten altogether (here and by the engine) - which also covers a
        // sleep that hid both its stop and its re-arming.
        private readonly Dictionary<string, DateTime> _captureSeen = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        // When each app's current use began, as far as the rules could see it.
        private readonly Dictionary<string, DateTime> _captureSince = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        public Notifier(NotifyIcon tray) { _tray = tray; }

        internal AlertEngine Engine { get { return _engine; } }

        // What has been told about each drive's health, kept across restarts (see DiskHealthMemory). The
        // overlay hands in the one it also feeds the readings to; on its own, a Notifier remembers only
        // for as long as it lives.
        internal DiskHealthMemory DiskMemory = new DiskHealthMemory(null);

        // The last balloon handed to Windows (for the tests, which have no tray icon).
        internal Notice LastShown { get; private set; }

        // The laptop rules need the computer's own battery read, and only that one, even with no
        // battery shown (see BatteryProvider.SetSystemWanted). The wireless devices are watched only
        // while something shows them, so that rule never has anything read for it alone.
        internal static bool WantsSystemBattery(Settings s)
        {
            return s.NotifyOn && (s.NotifyLaptopFull || s.NotifyLaptopLow);
        }

        // Too hot has something to watch: a component with a Highlight when hot temperature.
        internal static bool WantsSensors(Settings s)
        {
            return s.NotifyOn && s.NotifyHot && (s.TempHotCpuC > 0 || s.TempHotGpuC > 0 || s.TempHotDiskC > 0);
        }

        // The CPU's limit (see CpuThrottleTracker) is read for CPU throttled while notifications are on at
        // all - with the rule unticked too: its row in Settings is there only while the reading comes (see
        // ThrottleReadingSeen), and with the reading stopped the rule could not be ticked again. It is a
        // few counters in a query that is read anyway.
        internal static bool WantsThrottleReading(Settings s)
        {
            return s.NotifyOn;
        }

        // The drive health rules need the drives' health read even with no health line shown.
        internal static bool WantsDiskHealth(Settings s)
        {
            return s.NotifyOn && (s.NotifyDiskHealth || s.NotifyDiskErrors);
        }

        // New drive errors is watching: a rise is kept until it is told (see DiskHealthMemory.Observe).
        internal static bool WatchesDiskErrors(Settings s)
        {
            return s.NotifyOn && s.NotifyDiskErrors;
        }

        // From the overlay's tick. read() gathers the inputs, and is only called when the rules are
        // due a look.
        public void Tick(Settings s, DateTime now, Func<NotifyInputs> read)
        {
            _engine.Tick(now);
            if (!s.NotifyOn)
            {
                _engine.Clear();
                _onShown.Clear();  // nothing waiting was told
                _toldWan = null;   // switched on again later, the IP then is the one to compare with
                ForgetCapture("mic:");
                ForgetCapture("cam:");
                return;
            }
            if (_lastEval == DateTime.MinValue || now < _lastEval || (now - _lastEval).TotalSeconds >= EvaluateEverySec)
            {
                _lastEval = now;
                Evaluate(s, read(), now);
            }
            Pump(now);
        }

        // The CPU throttling reading, fed by the overlay on every tick on a machine that provides one:
        // limited = the CPU runs below what it could, held back by heat or a power limit; detail = what
        // to say after "CPU throttled for 60 s:", already in the user's language (null: nothing more).
        // While this keeps being called, the rule has its row in Settings. UI thread.
        public void CpuThrottle(bool limited, string detail) { CpuThrottle(limited, detail, DateTime.UtcNow); }

        internal void CpuThrottle(bool limited, string detail, DateTime now)
        {
            ThrottleFedUtc = DateTime.UtcNow;
            _throttleUtc = now;
            // Latched until the next look: a reading that lets go for a single tick does not restart
            // the count.
            if (limited) { _throttleSeen = true; _throttleDetail = detail; }
        }

        // One look at everything. Each rule says where its condition stands; the engine decides.
        internal void Evaluate(Settings s, NotifyInputs n, DateTime now)
        {
            _engine.BeginPass();
            if (s.NotifyDeviceBattery && n.Devices != null) Devices(s, n.Devices, now);
            if (n.Laptop.HasValue) Laptop(s, n.Laptop.Value, now);
            if (s.NotifyHot && n.Sensors != null) Temperatures(s, n.Sensors, now);
            if (s.NotifyThrottle) Throttle(s, now);
            if (s.NotifyDriveFull && n.Drives != null) Drives(s, n.Drives, now);
            if (s.NotifyDiskHealth && n.Disks != null) DiskProblems(n.Disks, now);
            if (s.NotifyDiskErrors && n.Disks != null) DiskErrors(n.Disks, now);
            if (s.NotifyMic && n.Mic != null) Capture("mic:", n.Mic, "Microphone in use", "{0} is using the microphone.", now);
            else ForgetCapture("mic:");
            if (s.NotifyCam && n.Cam != null) Capture("cam:", n.Cam, "Camera in use", "{0} is using the camera.", now);
            else ForgetCapture("cam:");
            if (s.NotifyDataCap && n.Data != null) DataCap(n.Data, now);
            WanIp(s, n.WanIp, now);
            Connection(s, n.Conn, now);
            _engine.EndPass(now);
        }

        // What one look means for a rule's notice: nothing, a new one to queue, or new wording for the
        // one still waiting (only while the condition is true, so a dip does not reword it).
        private enum Say { Nothing, New, Update }

        private Say Judge(string key, AlertLevel l, AlertTiming t, DateTime now)
        {
            if (_engine.Due(key, l, t, now)) return Say.New;
            return l == AlertLevel.Active && _engine.IsWaiting(key) ? Say.Update : Say.Nothing;
        }

        private void Tell(Say say, string key, string englishTitle, string text, bool warning, DateTime now)
        {
            if (say == Say.New) _engine.Queue(Make(key, englishTitle, text, warning), now);
            else if (say == Say.Update) _engine.Retext(key, text);
        }

        // ---------- the rules ----------

        // Wireless devices, as the BATTERIES section picks them and only while it (or the meter) shows
        // them: below the line and not on charge. Told once per discharge: again only after the device
        // has been charged or has climbed well clear of the line.
        private void Devices(Settings s, BatteryReading[] devices, DateTime now)
        {
            int below = s.NotifyDeviceBatteryPct;
            foreach (BatteryReading r in devices)
            {
                if (r.Kind == BatteryKind.System) continue;   // the laptop has rules of its own
                bool charging = OnCharge(r.State);
                AlertLevel l = !charging && r.Percent < below ? AlertLevel.Active
                    : (charging || r.Percent >= below + DeviceMarginPct ? AlertLevel.Clear : AlertLevel.Between);
                string key = "batt:" + r.Id;
                Say say = Judge(key, l, DeviceTiming, now);
                if (say != Say.Nothing) Tell(say, key, "Battery low", DeviceText(r), true, now);
            }
        }

        // The computer's own battery. Charged: on the charger and at the line or above - but not
        // when it holds below full by itself (Plugged), which is a charge limit already doing this
        // rule's job. Told again after it has been off the charger for a while.
        private void Laptop(Settings s, BatteryReading r, DateTime now)
        {
            if (s.NotifyLaptopFull)
            {
                int at = s.NotifyLaptopFullPct;
                bool onCharger = r.State == ChargeState.Charging || r.State == ChargeState.Full;
                AlertLevel l = onCharger && r.Percent >= at ? AlertLevel.Active
                    : (r.State == ChargeState.Discharging || r.Percent < at - LaptopMarginPct ? AlertLevel.Clear : AlertLevel.Between);
                Say say = Judge("laptop:full", l, LaptopTiming, now);
                if (say != Say.Nothing)
                    Tell(say, "laptop:full", "Battery charged",
                        Lang.F("Battery charged to {0}. Unplug the charger to spare the battery.", Percent(r.Percent, r.Approx)), false, now);
            }
            if (s.NotifyLaptopLow)
            {
                int below = s.NotifyLaptopLowPct;
                bool charging = OnCharge(r.State);
                AlertLevel l = !charging && r.Percent < below ? AlertLevel.Active
                    : (charging || r.Percent >= below + LaptopMarginPct ? AlertLevel.Clear : AlertLevel.Between);
                Say say = Judge("laptop:low", l, LaptopTiming, now);
                if (say != Say.Nothing)
                    Tell(say, "laptop:low", "Battery low",
                        Lang.F("Laptop battery at {0}. Time to plug in the charger.", Percent(r.Percent, r.Approx)), true, now);
            }
        }

        // CPU, GPU and each disk, at the temperature that turns its tile red (Highlight when hot), for
        // the chosen time. A component with no such temperature is not watched, and neither is one
        // the user took off the tiles. Chipset and board sensors are left out: their normal ranges
        // vary too much from board to board to say "too hot" about.
        private void Temperatures(Settings s, SensorReading[] sensors, DateTime now)
        {
            List<string> chosen = s.TempTiles;
            AlertTiming t = new AlertTiming(s.NotifyHotSec, HotReArmSec, HotCooldownSec);
            foreach (SensorReading r in sensors)
            {
                if (r.Kind != SensorKind.Temperature) continue;
                SensorClass c = r.Class;
                if (c == SensorClass.Other) continue;
                if (chosen.Count > 0 && !chosen.Contains(r.Id)) continue;
                double hot = s.HotFor(c);
                if (hot <= 0) continue;
                AlertLevel l = r.Value >= hot ? AlertLevel.Active
                    : (r.Value <= hot - HotMarginC ? AlertLevel.Clear : AlertLevel.Between);
                string key = "hot:" + r.Id;
                Say say = Judge(key, l, t, now);
                if (say != Say.Nothing)
                    Tell(say, key, "Too hot",
                        Lang.F("{0} at {1} for {2} s", SensorName(r), Degrees(r.Value, s.TempFahrenheit), s.NotifyHotSec), true, now);
            }
        }

        private void Throttle(Settings s, DateTime now)
        {
            if (_throttleUtc == DateTime.MinValue || (now - _throttleUtc).TotalSeconds > ThrottleStaleSec) return;
            AlertLevel l = _throttleSeen ? AlertLevel.Active : AlertLevel.Clear;
            _throttleSeen = false;
            AlertTiming t = new AlertTiming(s.NotifyThrottleSec, ThrottleReArmSec, ThrottleCooldownSec);
            Say say = Judge("throttle", l, t, now);
            if (say == Say.Nothing) return;
            string text = string.IsNullOrEmpty(_throttleDetail)
                ? Lang.F("CPU throttled for {0} s", s.NotifyThrottleSec)
                : Lang.F("CPU throttled for {0} s: {1}", s.NotifyThrottleSec, _throttleDetail);
            Tell(say, "throttle", "CPU throttled", text, true, now);
        }

        // An app that has started using the microphone or the camera, once it has kept it for a few
        // seconds. Each app is a condition of its own (in use, or not): told once per use, again only once
        // it has let go for a while (see CaptureTiming).
        private void Capture(string prefix, MicUser[] users, string englishTitle, string englishText, DateTime now)
        {
            HashSet<string> using_ = new HashSet<string>(StringComparer.Ordinal);
            bool grace = _engine.InGrace(now);
            foreach (MicUser u in users)
            {
                string key = prefix + u.Key;
                using_.Add(key);
                _captureSeen[key] = now;
                DateTime since;
                if (grace || !_captureSince.TryGetValue(key, out since)) _captureSince[key] = since = now;
                Say say = Judge(key, AlertLevel.Active, CaptureTiming, now);
                if (say == Say.New && (now - since).TotalSeconds > CaptureLateSec) continue;   // counted as told
                if (say != Say.Nothing) Tell(say, key, englishTitle, Lang.F(englishText, u.Name), false, now);
            }
            List<string> forget = null;
            foreach (KeyValuePair<string, DateTime> e in _captureSeen)
            {
                if (!e.Key.StartsWith(prefix, StringComparison.Ordinal) || using_.Contains(e.Key)) continue;
                _captureSince.Remove(e.Key);
                double gone = (now - e.Value).TotalSeconds;
                if (gone >= 0 && gone <= CaptureTiming.CooldownSec) Judge(e.Key, AlertLevel.Clear, CaptureTiming, now);
                else
                {
                    if (forget == null) forget = new List<string>();
                    forget.Add(e.Key);
                }
            }
            if (forget != null)
                foreach (string k in forget)
                {
                    _captureSeen.Remove(k);
                    _engine.Forget(k);
                }
        }

        // The rule is off, or nothing watches the device: what it knew goes, so that switched on again it
        // tells what is in use then, rather than staying quiet about apps it told about long ago.
        private void ForgetCapture(string prefix)
        {
            if (_captureSeen.Count == 0) return;
            List<string> keys = new List<string>();
            foreach (string k in _captureSeen.Keys) if (k.StartsWith(prefix, StringComparison.Ordinal)) keys.Add(k);
            foreach (string k in keys)
            {
                _captureSeen.Remove(k);
                _captureSince.Remove(k);
                _engine.Forget(k);
            }
        }

        // Fixed drives - Windows counts external USB disks among them - short of both the share and the
        // amount: 10 % of a 2 TB disk is still 200 GB, which is not "almost full". A USB stick, a memory
        // card or a network share is not news worth a notification every time it is plugged in or
        // LoadView starts, and is seldom the user's own to clean up.
        private void Drives(Settings s, DriveLine[] drives, DateTime now)
        {
            int belowPct = s.NotifyDriveFreePct;
            double belowGb = s.NotifyDriveFreeGb;
            double clearGb = belowGb + Math.Max(2.0, belowGb / 4);
            foreach (DriveLine d in drives)
            {
                if (!d.Fixed || d.TotalGB < MinDriveGb) continue;
                double free = 100.0 * d.FreeGB / d.TotalGB;
                AlertLevel l = free < belowPct && d.FreeGB < belowGb ? AlertLevel.Active
                    : (free >= belowPct + DriveMarginPct || d.FreeGB >= clearGb ? AlertLevel.Clear : AlertLevel.Between);
                string key = "drive:" + d.Label;
                Say say = Judge(key, l, DriveTiming, now);
                if (say != Say.Nothing)
                    Tell(say, key, "Drive almost full",
                        Lang.F("{0} has {1} free ({2})", d.Label, Size(d.FreeGB), Percent((int)Math.Floor(free), false)), true, now);
            }
        }

        // What a drive reports wrong with itself (see DiskHealth.Issues), or 90 % of its rated endurance
        // used. Told once per problem, and "once" outlives LoadView: what has been told is remembered in
        // DiskMemory, so a worn drive is not news again at every logon - a new problem on top of it is, and
        // so is the same one coming back after the drive had none. The key carries the set of problems, so
        // a worse set is a new condition rather than one the engine has already told.
        //
        // A reading that lacks a figure (the SMART status did not answer this time, say) changes nothing
        // about the problem judged on it: the problem stands as it was, told or not. Only a reading that
        // says the figure is fine again ends it.
        private void DiskProblems(DiskHealthReading[] disks, DateTime now)
        {
            foreach (DiskHealthReading d in disks)
            {
                if (d == null || string.IsNullOrEmpty(d.Id)) continue;
                string id = d.Id;
                string last;
                _diskSigs.TryGetValue(id, out last);
                string sig = LoadView.DiskHealth.SignatureOf(d, last);
                string told = DiskMemory.Warned(id);
                string still = LoadView.DiskHealth.Without(d, told);
                if (still != told) { DiskMemory.SetWarned(id, still); told = still; }
                if (sig.Length == 0)
                {
                    // Over, by the drive's own figures - once the engine has seen it clearly over too, a
                    // return is news. The set it was is kept for that, and judged clear on every look.
                    if (!string.IsNullOrEmpty(last)) Judge(DiskKey(id, last), AlertLevel.Clear, DiskTiming, now);
                    continue;
                }
                _diskSigs[id] = sig;
                string key = DiskKey(id, sig);
                // Already told (now or before a restart) is Between: no notice, and nothing re-armed.
                AlertLevel l = !LoadView.DiskHealth.Covers(told, sig) || _engine.IsWaiting(key)
                    ? AlertLevel.Active : AlertLevel.Between;
                Say say = Judge(key, l, DiskTiming, now);
                if (say == Say.Nothing) continue;
                string problems = sig;   // what the notice tells, remembered once it has told it
                _onShown[key] = delegate { DiskMemory.SetWarned(id, LoadView.DiskHealth.Union(DiskMemory.Warned(id), problems)); };
                Tell(say, key, "Drive health", LoadView.DiskHealth.WarningText(d), true, now);
            }
        }

        private static string DiskKey(string id, string sig) { return "health:" + id + ":" + sig; }

        // A drive counts more media errors (NVMe) or uncorrectable errors (SATA) than when this was last
        // told - each one is data it could not read back. The count told is remembered in DiskMemory, so a
        // restart does not report the same errors again; one that keeps rising is told again after the
        // cooldown, from where the last notice left off.
        private void DiskErrors(DiskHealthReading[] disks, DateTime now)
        {
            foreach (DiskHealthReading d in disks)
            {
                if (d == null || string.IsNullOrEmpty(d.Id)) continue;
                string id = d.Id;
                string key = "errors:" + id;
                bool waiting = _engine.IsWaiting(key);
                // No count in this reading: a notice already waiting keeps waiting, nothing else happens.
                if (d.Errors < 0) { if (waiting) Judge(key, AlertLevel.Between, DiskErrorsTiming, now); continue; }
                long told = DiskMemory.Told(id);
                if (told < 0) continue;   // not seen by the memory yet: what it has is history
                AlertLevel l = d.Errors > told || waiting ? AlertLevel.Active : AlertLevel.Clear;
                Say say = Judge(key, l, DiskErrorsTiming, now);
                if (say == Say.Nothing) continue;
                long from;
                if (say == Say.New || !_errorsFrom.TryGetValue(id, out from)) { from = told; _errorsFrom[id] = told; }
                long count = d.Errors;   // what the notice says, remembered once it has said it
                _onShown[key] = delegate { if (DiskMemory.Told(id) < count) DiskMemory.SetTold(id, count); };
                Tell(say, key, "Drive health", LoadView.DiskHealth.ErrorsText(d, from), true, now);
            }
        }

        // The data limit: at 80 % (where the DATA section's bar turns amber) and at 100 %, each once per
        // period and limit - a notice shown is remembered across restarts (see DataCapInput), and a higher
        // limit set later can be told about again. Past the limit, the 80 % notice has nothing to add: it
        // is not told, and dropped if it still waits. Remembered only once shown (see Release): one held
        // through a game and LoadView then closed is still told next time.
        private void DataCap(DataCapInput d, DateTime now)
        {
            if (d.Cap <= 0 || d.Used < 0 || d.Told == null || d.MarkTold == null) return;
            double pct = 100.0 * d.Used / d.Cap;
            bool over = pct >= 100;
            DataRule(d, 100, over ? AlertLevel.Active : (pct < 100 - DataMarginPct ? AlertLevel.Clear : AlertLevel.Between), now);
            AlertLevel warn = over ? AlertLevel.Clear : (pct >= DataPeriods.WarnPct ? AlertLevel.Active
                : (pct < DataPeriods.WarnPct - DataMarginPct ? AlertLevel.Clear : AlertLevel.Between));
            DataRule(d, DataPeriods.WarnPct, warn, now);
        }

        private void DataRule(DataCapInput d, int at, AlertLevel l, DateTime now)
        {
            string key = "data:" + at.ToString(CultureInfo.InvariantCulture);
            // Told this period: nothing more to say, but a notice that still waits keeps its place.
            if (d.Told(at) && !_engine.IsWaiting(key)) return;
            Say say = Judge(key, l, DataTiming, now);
            if (say == Say.Nothing) return;
            Action<int> mark = d.MarkTold;
            _onShown[key] = delegate { mark(at); };
            Tell(say, key, "Data limit", DataCapText(d, at), true, now);
        }

        internal static string DataCapText(DataCapInput d, int at)
        {
            const double GiB = 1024.0 * 1024 * 1024;
            string resets = DataText.ResetsSentence(d.DaysLeft);
            if (at >= 100)
                return Lang.F("Data limit of {0} reached: {1} used.", Size(d.Cap / GiB), Size(d.Used / GiB)) + " " + resets;
            return Lang.F("{0} of your {1} data limit used ({2}).", Size(d.Used / GiB), Size(d.Cap / GiB),
                Percent((int)Math.Floor(100.0 * d.Used / d.Cap), false)) + " " + resets;
        }

        // Followed whether the rule is on or not, so switching it on does not report a change from long
        // ago - but not in the grace period: after a sleep the lookup is stale or failing for a while,
        // and the IP from before it is the one to compare the next good one with. A failed lookup is no
        // change. A change that cannot be told yet (the cooldown) is told once it can, against the IP last
        // told, so the notice always ends on where the IP really is - and there-and-back is nothing.
        private void WanIp(Settings s, string ip, DateTime now)
        {
            if (_engine.InGrace(now)) return;
            if (string.IsNullOrEmpty(ip)) { _toldWan = null; return; }   // lookups are off
            IPAddress parsed;
            if (!IPAddress.TryParse(ip, out parsed)) return;              // "—": that lookup failed
            if (_toldWan == null || !s.NotifyIpChange) { _toldWan = ip; return; }
            if (ip == _toldWan || !_engine.EventDue("ip", IpCooldownSec, now)) return;
            Notice n = Make("ip", "Public IP changed", Lang.F("Your public IP is now {0} (was {1}).", ip, _toldWan), false);
            n.Event = true;
            _engine.Queue(n, now);
            _toldWan = ip;
        }

        // The connection, while the CONNECTION section or the meter's PING watches it: lost for the chosen
        // time (dated from its first lost ping, see ConnJudge); back again, only after a "lost" was
        // queued for that outage and only when the connection really came back - not when the network
        // went away or changed, or the watching stopped; and, if wanted, a ping over the red line for
        // the chosen time.
        private void Connection(Settings s, ConnReading c, DateTime now)
        {
            if (c == null) { _connPeriods = -1; _connTold = DateTime.MinValue; return; }
            if (s.NotifyConnLost)
            {
                double down = c.Down ? (now - c.DownSinceUtc).TotalSeconds : 0;
                AlertLevel l = !c.Down ? AlertLevel.Clear : (down >= s.NotifyConnLostSec ? AlertLevel.Active : AlertLevel.Between);
                Say say = Judge("conn:lost", l, ConnLostTiming, now);
                if (say == Say.New) _connTold = c.DownSinceUtc;
                if (say != Say.Nothing) Tell(say, "conn:lost", "Internet connection lost", LostText(c.Kind, down), true, now);
            }
            if (_connPeriods >= 0 && c.Periods != _connPeriods && _connTold != DateTime.MinValue
                && c.LastPeriod.StartUtc == _connTold)
            {
                if (s.NotifyConnLost && c.LastPeriod.End == OutageEnd.Recovered && _engine.EventDue("conn:back", 0, now))
                {
                    Notice n = Make("conn:back", "Connection restored",
                        Lang.F("The internet connection is back after {0}.", ConnText.Duration(c.LastPeriod.Seconds)), false);
                    n.Event = true;
                    _engine.Queue(n, now);
                }
                _connTold = DateTime.MinValue;
            }
            _connPeriods = c.Periods;

            if (s.NotifyHighPing)
            {
                double r = c.RecentRttMs;
                AlertLevel l = c.Down || r < 0 ? AlertLevel.Clear
                    : (c.Failing ? AlertLevel.Between
                    : (r > s.ConnRedMs ? AlertLevel.Active : (r <= s.ConnRedMs * PingClearShare ? AlertLevel.Clear : AlertLevel.Between)));
                AlertTiming t = new AlertTiming(s.NotifyHighPingSec, PingReArmSec, PingCooldownSec);
                Say say = Judge("conn:ping", l, t, now);
                if (say != Say.Nothing)
                    Tell(say, "conn:ping", "High ping", Lang.F("Ping to {0} over {1} for {2} s (now {3}).", c.Target,
                        ConnText.Ms(s.ConnRedMs), s.NotifyHighPingSec, ConnText.Ms(r)), true, now);
            }
        }

        internal static string LostText(OutageKind k, double seconds)
        {
            string d = ConnText.Duration(seconds);
            switch (k)
            {
                case OutageKind.Router:
                    return Lang.F("No connection to the router for {0}. The problem is at home: the Wi-Fi, a cable or the router.", d);
                case OutageKind.Provider:
                    return Lang.F("No internet for {0}, but the router answers: the problem is at the provider.", d);
                case OutageKind.Vpn:
                    return Lang.F("No internet through the VPN for {0}, but the router answers: the VPN or the provider.", d);
            }
            return Lang.F("No internet connection for {0}.", d);
        }

        // ---------- texts ----------

        internal static string DeviceText(BatteryReading r)
        {
            return Lang.F("{0} battery at {1}", BatteryPanel.DisplayName(r), Percent(r.Percent, r.Approx));
        }

        private static Notice Make(string key, string englishTitle, string text, bool warning)
        {
            Notice n = new Notice();
            n.Key = key;
            n.Title = Lang.T(englishTitle);
            n.Text = text;
            n.Warning = warning;
            return n;
        }

        // Number and unit joined by a no-break space, so a balloon never wraps between them.
        internal static string Percent(int pct, bool approx)
        {
            return (approx ? "~" : "") + pct.ToString(CultureInfo.InvariantCulture) + "\u00A0%";
        }

        internal static string Degrees(double celsius, bool fahrenheit)
        {
            double v = fahrenheit ? celsius * 9.0 / 5.0 + 32.0 : celsius;
            return v.ToString("0", CultureInfo.InvariantCulture) + (fahrenheit ? "\u00A0°F" : "\u00A0°C");
        }

        // In the Windows number format, like the battery line under the tiles.
        internal static string Size(double gb)
        {
            return gb.ToString(gb >= 100 ? "0" : "0.0", CultureInfo.CurrentCulture) + "\u00A0GB";
        }

        // "CPU", "GPU", or a disk's letter with its model: "C: (Samsung SSD 980 PRO 1TB)".
        internal static string SensorName(SensorReading r)
        {
            string label = r.Label ?? "";
            if (r.Class == SensorClass.Disk && !string.IsNullOrEmpty(r.Detail) && r.Detail != label)
                return label + " (" + r.Detail + ")";
            return label;
        }

        private static bool OnCharge(ChargeState st)
        {
            return st == ChargeState.Charging || st == ChargeState.Full || st == ChargeState.Plugged;
        }

        // ---------- showing them ----------

        private void Pump(DateTime now)
        {
            // A clock that went back must not leave the next question hours away.
            if (_askAgainUtc > now.AddSeconds(AskAgainSec)) _askAgainUtc = DateTime.MinValue;
            if (!_engine.Ready(now) || now < _askAgainUtc) return;
            int state = QueryState();
            bool allowed = Allowed(state);
            if (!allowed && state != _heldState)
                Log.Write("notifications held: Windows reports state " + state.ToString(CultureInfo.InvariantCulture)
                    + " (" + StateName(state) + ")");
            _heldState = allowed ? 0 : state;
            Notice n = Release(now, allowed);
            if (n == null && !allowed) _askAgainUtc = now.AddSeconds(AskAgainSec);
        }

        // The next balloon, shown - and only then is what its rules wanted remembered about having told it
        // (see _onShown). Pump's step; tests call it in its place.
        internal Notice Release(DateTime now, bool windowsAllows)
        {
            Notice n = _engine.Next(now, windowsAllows);
            if (n == null) return null;
            Show(n);
            if (n.ShownKeys != null)
                foreach (string key in n.ShownKeys)
                {
                    Action done;
                    if (key == null || !_onShown.TryGetValue(key, out done)) continue;
                    _onShown.Remove(key);
                    done();
                }
            return n;
        }

        // "Send a test notification" in Settings: shown at once, whatever the rules and Windows' state,
        // because the user has just asked for it and is looking. Returns what the page says about it:
        // that it went, and whether Windows is in a state in which LoadView holds its own notifications.
        public string ShowTest()
        {
            Notice n = Make("", "Test notification",
                Lang.T("Notifications from LoadView look like this. Click one to bring up the overlay."), false);
            _engine.MarkShown(DateTime.UtcNow);
            Show(n);
            return TestResult(QueryState());
        }

        internal static string TestResult(int state)
        {
            switch (state)
            {
                case QunsD3dFullScreen:
                    return Lang.T("Sent. Windows reports a full-screen game right now: LoadView holds its notifications until it ends.");
                case QunsPresentationMode:
                    return Lang.T("Sent. Windows is in presentation mode right now: LoadView holds its notifications until that ends.");
                case QunsNotPresent:
                    return Lang.T("Sent. Windows reports the screen locked: LoadView holds its notifications until you are back.");
            }
            return Lang.T("Sent. It should appear in a moment.");
        }

        private void Show(Notice n)
        {
            LastShown = n;
            if (_tray == null) return;
            try { _tray.ShowBalloonTip(10000, n.Title, n.Text, n.Warning ? ToolTipIcon.Warning : ToolTipIcon.Info); }
            catch (Exception ex) { Log.Write("notification", ex); }
        }

        // Windows' own answer to "may I interrupt now?": 0 when it cannot be asked.
        internal static int QueryState()
        {
            try
            {
                int state;
                return SHQueryUserNotificationState(out state) == 0 ? state : 0;
            }
            catch (Exception) { return 0; }   // a Windows without the call: no opinion
        }

        // Held, to go out once it is over, only while nobody would see it or it would break into
        // something full screen in the strict sense: the screen locked or the user away, a full-screen
        // (exclusive) Direct3D game, presentation mode. Everything else - other full-screen apps, quiet
        // hours, Do not disturb - is Windows' own call, made by the user's own rules for it: it shows the
        // notification, or files it quietly in the notification centre.
        internal static bool Allowed(int state)
        {
            return state != QunsNotPresent && state != QunsD3dFullScreen && state != QunsPresentationMode;
        }

        private static string StateName(int state)
        {
            switch (state)
            {
                case QunsNotPresent: return "locked or away";
                case QunsD3dFullScreen: return "full-screen Direct3D";
                case QunsPresentationMode: return "presentation mode";
            }
            return "other";
        }
    }
}
