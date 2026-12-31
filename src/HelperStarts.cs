using System;

namespace LoadView
{
    // What Task Scheduler says about one start of the helper, a few seconds after the overlay asked
    // for it.
    internal enum TaskStartResult
    {
        Pending,   // nothing to tell yet (still queued, or nothing recorded since the request)
        Running,   // the helper runs (this start, or one already running that IgnoreNew kept)
        Blocked,   // the antivirus refused to let it run (0x800700E1 / 0x800700E2)
        Failed     // anything else: it did not start, or ended at once
    }

    // The registered task as Task Scheduler last recorded it (see PawnIoSetup.HelperTaskState).
    internal struct TaskSnapshot
    {
        public bool Found;
        public int State;          // TASK_STATE: 2 queued, 3 ready, 4 running
        public int LastResult;     // HRESULT of the last run
        public DateTime LastRun;   // when it last ran (or tried to)
    }

    // Why the helper is not doing its job, for the overlay's panels, its menu and Settings.
    internal enum HelperTrouble
    {
        None,
        Blocked,        // the antivirus would not let it start (remembered for this version)
        Failed,         // the automatic starts are used up and it is not running (it did not start, or stopped)
        SetupRefused,   // the setup stopped: one of its folders exists and is not LoadView's own
        SetupFailed,    // the setup ran and did not finish (see helper.log)
        Planted,        // a DLL (or .config / .local) next to LoadView.exe: no elevated setup from there
        Offline         // what the setup installs could not be downloaded, so it was not started
    }

    // When the overlay may ask Task Scheduler to start the helper - the guard against what happened on
    // 27 Dec 2026, when a helper that would not start was asked for again every 15 s, and every one of
    // those starts was a fresh Defender detection.
    //
    // The rule: at most MaxAttempts automatic starts, SpacingSec of awake time apart, and none at all
    // once the antivirus has refused one (which the overlay also remembers in settings.ini for this
    // version, so later sessions do not try either). The user gives the budget back: Try again,
    // switching a job on, a setting that needs a new helper, a completed setup. The one other thing
    // that does is Modern Standby: Windows freezes the overlay, the helper - not frozen - sees no
    // heartbeat and ends. So after a freeze the budget is whole again, if the helper had been seen
    // running for GoodRunSec since its last start, and at most MaxRefills times a session. A helper
    // that security software ends after a while (no freeze) is not started again more than twice.
    // Every time here is awake time (AwakeClock), so neither sleep nor hibernation counts.
    //
    // No clock, no I/O and no Task Scheduler of its own: the overlay feeds it what it sees and does what
    // it allows, so every path can be tested without starting anything.
    internal sealed class HelperStarts
    {
        public const int MaxAttempts = 2;
        public const double SpacingSec = 20;     // between two automatic starts
        public const double CheckAfterSec = 5;   // look at the task's result this long after Run
        public const int MaxChecks = 3;          // and again while it is still queued: 15 s in all
        public const double QuietSec = 15;       // no sign of life for this long: ask whether it still runs
        public const double ProbeEverySec = 60;  // ... and no more often than this while it runs quietly
        // The overlay looks once a tick (a second, ten at the slowest refresh): a gap much longer than
        // that means it was frozen itself (Modern Standby), and so was the helper - nobody was quiet.
        public const double FrozenSec = 15;
        // Seen running this long after a start: that start worked, and a freeze after it gives the
        // budget back - at most MaxRefills times a session.
        public const double GoodRunSec = 300;
        public const int MaxRefills = 48;

        // What Task Scheduler records as the task's last result when the antivirus stops the start.
        public const int VirusInfected = unchecked((int)0x800700E1);   // ERROR_VIRUS_INFECTED
        public const int VirusDeleted = unchecked((int)0x800700E2);    // ERROR_VIRUS_DELETED
        public const int TaskRunning = 0x00041301;                     // SCHED_S_TASK_RUNNING
        public const int StateQueued = 2, StateRunning = 4;            // TASK_STATE

        private int _attempts;
        private double _lastAttempt;
        private bool _checkPending;
        private double _checkAt;
        private int _checks;
        private bool _blocked;
        private bool _alive;            // a sign of life seen this session
        private double _life;           // awake time of the last one
        private double _lastTick = -1;
        private double _nextProbe;
        private double _runSince = -1;  // first sign of life since the last start (-1: none yet)
        private double _seen = -1;      // the last real sign of life (not the forgiveness after a freeze)
        private int _refills;
        private TaskStartResult _last = TaskStartResult.Pending;

        public int Attempts { get { return _attempts; } }
        public bool Blocked { get { return _blocked; } }
        public bool CheckPending { get { return _checkPending; } }
        public TaskStartResult LastResult { get { return _last; } }

        public int Refills { get { return _refills; } }

        // Once a tick, before anything else.
        public void Tick(double now) { Tick(now, true); }

        // wholeProcess: the overlay's other threads saw the same gap - Windows froze the process
        // (Modern Standby), rather than its window being stuck for a while (a hung network drive, say).
        public void Tick(double now, bool wholeProcess)
        {
            if (_lastTick >= 0 && now - _lastTick > FrozenSec)
            {
                // The overlay was frozen (Modern Standby), and the helper, which was not, may have ended
                // for want of a heartbeat. If it had been running well, the starts are whole again.
                if (wholeProcess && _attempts > 0 && _runSince >= 0 && _seen - _runSince >= GoodRunSec
                    && _refills < MaxRefills)
                {
                    _attempts = 0;
                    _refills++;
                    _nextProbe = Math.Min(_nextProbe, now);
                }
                if (_alive) _life = now;   // nobody was quiet: frozen together
            }
            _lastTick = now;
        }

        // An automatic start may happen now.
        public bool MayStart(double now)
        {
            if (_blocked || _checkPending || _attempts >= MaxAttempts) return false;
            return _attempts == 0 || now - _lastAttempt >= SpacingSec;
        }

        // A start was asked for. accepted: Task Scheduler took the request (Run did not fail outright).
        public void Started(double now, bool accepted)
        {
            _attempts++;
            _runSince = -1;
            _lastAttempt = now;
            _checks = 0;
            _checkPending = accepted;
            _checkAt = now + CheckAfterSec;
            _nextProbe = now + SpacingSec;
            _last = accepted ? TaskStartResult.Pending : TaskStartResult.Failed;
        }

        public bool CheckDue(double now) { return _checkPending && now >= _checkAt; }

        // What Task Scheduler said after a start. Returns the verdict: Pending while it is still worth
        // asking again, then Running, Blocked or Failed.
        public TaskStartResult Checked(double now, TaskStartResult r)
        {
            if (!_checkPending) return _last;
            if (r == TaskStartResult.Pending && ++_checks < MaxChecks)
            {
                _checkAt = now + CheckAfterSec;
                return r;
            }
            _checkPending = false;
            if (r == TaskStartResult.Pending) r = TaskStartResult.Failed;
            _last = r;
            if (r == TaskStartResult.Blocked) _blocked = true;
            else if (r == TaskStartResult.Running) Life(now);
            return r;
        }

        // Fresh readings arrived from the helper.
        public void Alive(double now) { Life(now); }

        private void Life(double now)
        {
            _alive = true;
            _life = now;
            _seen = now;
            if (_attempts > 0 && _runSince < 0) _runSince = now;
        }

        // No sign of life for QuietSec (or none yet this session).
        public bool Quiet(double now) { return !_alive || now - _life >= QuietSec; }

        // Time to ask Task Scheduler whether the helper still runs: it has been quiet, no start is being
        // checked, and the answer could still matter.
        public bool ProbeDue(double now)
        {
            return Quiet(now) && !_checkPending && !_blocked && now >= _nextProbe;
        }

        // It runs, it just publishes nothing (a job with no reading on this machine, say).
        public void FoundRunning(double now)
        {
            Life(now);
            _nextProbe = now + ProbeEverySec;
        }

        // It does not run, and no start followed: when to look again. Never, once the starts are used
        // up - nothing would come of it.
        public void NotRunning(double now)
        {
            _nextProbe = _attempts >= MaxAttempts ? double.PositiveInfinity
                : Math.Max(now + 1, _lastAttempt + SpacingSec);
        }

        // The user's doing: a fresh budget for this session. An antivirus refusal stays unless
        // clearBlock - Try again, or a setup the user has just run. A start still being checked keeps
        // being checked: its verdict - a refusal included - still counts, and no new start goes out
        // before it.
        public void Reset(bool clearBlock)
        {
            _attempts = 0;
            _nextProbe = 0;
            if (!_checkPending) _last = TaskStartResult.Pending;
            if (clearBlock) _blocked = false;
        }

        // A refusal remembered from an earlier session of this same version.
        public void RememberBlocked() { _blocked = true; }

        public HelperTrouble Trouble(double now)
        {
            if (_blocked) return HelperTrouble.Blocked;
            if (_attempts >= MaxAttempts && !_checkPending && Quiet(now)) return HelperTrouble.Failed;
            return HelperTrouble.None;
        }

        // Task Scheduler's account of a start: the task as it was just before Run, and as it is now.
        internal static TaskStartResult Classify(TaskSnapshot before, TaskSnapshot after)
        {
            if (!after.Found) return TaskStartResult.Failed;   // gone, or Task Scheduler not answering
            if (after.State == StateRunning) return TaskStartResult.Running;
            // Something recorded since the request. Only that counts: a refusal from an earlier day is
            // still the task's last result until its next run is recorded.
            bool news = after.LastRun != before.LastRun || after.LastResult != before.LastResult;
            if (news && (after.LastResult == VirusInfected || after.LastResult == VirusDeleted)) return TaskStartResult.Blocked;
            if (news && after.LastResult == TaskRunning) return TaskStartResult.Running;
            if (after.State == StateQueued) return TaskStartResult.Pending;
            // Nothing recorded since the request: it has not got as far as a run yet.
            if (!news) return TaskStartResult.Pending;
            return TaskStartResult.Failed;   // ran and ended at once, or could not be launched
        }
    }

    // Where the overlay's helper state meets the Settings dialog, which has no reference to the
    // overlay - the same arrangement as UpdateCheck's. UI thread only.
    internal static class HelperLink
    {
        private static HelperTrouble _trouble = HelperTrouble.None;
        private static string _detail = "";

        public static HelperTrouble Trouble { get { return _trouble; } }
        public static string Detail { get { return _detail; } }

        // The state changed: a dialog showing it refreshes.
        public static event EventHandler Changed;
        // Try again was pressed in the dialog: the overlay acts on it.
        public static event EventHandler TryAgainRequested;
        // Set by the overlay as it acts on Try again: the helper needs its setup, which waits for Settings to
        // close (a setup's prompts do not go up over the open dialog) - so the dialog says to click OK.
        public static bool SetupWaits { get; internal set; }

        public static void Publish(HelperTrouble t, string detail)
        {
            if (detail == null) detail = "";
            if (t == _trouble && detail == _detail) return;
            _trouble = t;
            _detail = detail;
            EventHandler h = Changed;
            if (h != null) h(null, EventArgs.Empty);
        }

        public static void RequestTryAgain()
        {
            EventHandler h = TryAgainRequested;
            if (h != null) h(null, EventArgs.Empty);
        }

        // The sentence for each trouble, in the current language: TOP NET's list, the line under the
        // temperature tiles, and Settings. Empty for none.
        public static string Text(HelperTrouble t, string detail)
        {
            switch (t)
            {
                case HelperTrouble.Blocked:
                    return Lang.T("The helper could not start - probably blocked by your antivirus.");
                case HelperTrouble.Failed:
                    return Lang.T("The helper is not running.");
                case HelperTrouble.SetupRefused:
                    return Lang.F("The setup stopped: {0} already exists, and LoadView did not make it. "
                        + "Delete that folder as an administrator, then try again.", Short(detail));
                case HelperTrouble.SetupFailed:
                    return Lang.T("The setup did not finish. What happened is in C:\\ProgramData\\LoadView\\out\\helper.log.");
                case HelperTrouble.Offline:
                    return Lang.T("LoadView could not download what the setup installs, or what arrived was not the expected file. Check the internet connection, then try again.");
                case HelperTrouble.Planted:
                    return Lang.F("LoadView cannot set this up from where it is: {0} sits next to LoadView.exe, "
                        + "and Windows could load it with administrator rights. Move LoadView.exe to a folder of "
                        + "its own, then try again.", Short(detail));
            }
            return "";
        }

        // What LoadView does about it now, for Settings under the sentence above.
        public static string Advice(HelperTrouble t)
        {
            switch (t)
            {
                case HelperTrouble.Blocked:
                    return Lang.T("LoadView will not start it again by itself until you click Try again or LoadView is updated.");
                case HelperTrouble.Failed:
                    return Lang.T("LoadView has stopped trying for now. Try again starts it once more.");
                case HelperTrouble.SetupFailed:
                case HelperTrouble.Offline:
                    return Lang.T("Try again offers the setup once more.");
            }
            return "";
        }

        // A file or folder name in a sentence: never more than a line's worth.
        private static string Short(string s)
        {
            if (string.IsNullOrEmpty(s)) return "?";
            return s.Length > 48 ? s.Substring(0, 45) + "..." : s;
        }
    }
}
