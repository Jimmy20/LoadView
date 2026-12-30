using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;
using Windows.Foundation;
using Windows.Networking.Connectivity;

namespace LoadView
{
    // Windows' own count of the data each network moved, and which apps moved it - what Settings ›
    // Network › Data usage shows - read through Windows.Networking.Connectivity. Read only: nothing is
    // set, reset or sent. Runs on a worker thread (DataUsage), one query at a time.
    //
    // What it costs, and why it asks so little. Every usage question is answered by Windows' data usage
    // service from its usage database, and each one costs that service about three seconds of processor
    // time (measured: 26 s for nine questions), whatever the span or the network. A computer keeps a
    // profile for every network it has ever joined - this one has eleven, a travelling laptop may have
    // fifty - so:
    //  - one question per network for the period (its usage day by day, which gives today as well, see
    //    DayBuckets), one for its apps if it moved anything, and the last period once a period - from
    //    what LoadView kept of it where that is final (see PrevTotal), otherwise one question. The period's
    //    figure and its apps are kept for the next start too (NetFigures), so a start asks only about the
    //    networks that moved since;
    //  - only the networks that can have changed: connected now, or seen connected (DataUsage watches
    //    that cheaply) since they were last asked about. A network LoadView never saw connected this
    //    period moved nothing - unless LoadView was not watching (its first run, or a gap with traffic
    //    while it was closed): then every network not asked about since is, a few per look
    //    (MaxUnknownPerLook, fewer while looks keep running out of time);
    //  - three questions at a time at most, each network's answers kept as they come, everything still
    //    outstanding cancelled when the look ends; a question the look's own time cut short is left for
    //    the next look, and one network's failure is not the others': its period question is let go
    //    after MaxFailures in a row (for this period's look at every network), its apps or last period
    //    for the day.
    // Which networks are connected and metered is a different, cheap matter (Look): the network list
    // service answers that in a fraction of a second, without the data usage service.
    //
    // The docs mention a capability for the per-app figures that desktop apps are not held to today;
    // should Windows ever refuse them, the totals still come and the app list stays empty.
    internal sealed class WinUsage
    {
        public const int AskDays = 0, AskTotal = 1, AskApps = 2;
        public const int InFlight = 3;
        public const int MaxUnknownPerLook = 6;
        public const int MaxFailures = 3;      // a network's period question failing this often in a row: let go
        public const int CallTimeoutMs = 30000;
        public const int QueryTimeoutMs = 120000;

        // One network's figures as last known. Plain types only.
        private sealed class Cached
        {
            public string PeriodKey = "", TodayKey = "";
            public bool Known;                // the period's figure is Windows' (this run or one before)
            public double Period, Today = -1, Last = -1;
            public double[] Days;             // the period day by day, as last answered (null: not this run)
            public DateTime AnsweredUtc = DateTime.MinValue;
            public List<WinApp> Apps;         // null: not known (this run, or kept from one before)
            public DateTime AppsUtc = DateTime.MinValue;
            // What keeps failing is not asked again and again: the period question after MaxFailures in a
            // row (this period, while every network is looked at), the apps and the last period for the day.
            public int Failures;
            public string AppsFailed = "", LastFailed = "";
        }

        // One question of a look, for the scheduler in Query.
        private sealed class Task
        {
            public int Net, Kind;
            public object Question;
        }

        private readonly IUsageSource _src;
        internal int TimeoutMs = QueryTimeoutMs;   // a look's whole budget (tests shorten it)
        private readonly Dictionary<string, Cached> _cache = new Dictionary<string, Cached>(StringComparer.Ordinal);
        private readonly DataAppNames _names = new DataAppNames();
        private int _unknownPerLook = MaxUnknownPerLook;   // fewer while looks keep running out of time
        private int _outOfTime;                             // looks in a row that did

        public WinUsage() : this(new WinRtSource()) { }

        internal WinUsage(IUsageSource source) { _src = source; }

        internal DataAppNames Names { get { return _names; } }

        // Which networks are connected now, and which of them are metered. Null when Windows would not say.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public NetLook Look(DateTime nowUtc)
        {
            try
            {
                NetLook l = new NetLook();
                l.StartedUtc = nowUtc;
                foreach (NetInfo n in _src.Networks(true))
                {
                    if (!n.Info.Connected) continue;
                    if (n.Info.Metered && n.Info.HasAdapter) l.MeteredAdapters.Add(n.Info.AdapterId);
                    if (!n.Counts || l.Connected.ContainsKey(n.Id)) continue;
                    l.Connected[n.Id] = n.Info.Metered;
                }
                return l;
            }
            catch (Exception ex) { Log.Write("data usage: networks", ex); return null; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public WinResult Run(WinQuery q)
        {
            WinResult r = new WinResult();
            r.StartedUtc = q.NowUtc;
            r.PeriodKey = DataPeriods.Key(q.PeriodStart);
            r.TodayKey = DataPeriods.Key(q.TodayStart);
            r.MeteredOnly = q.MeteredOnly;
            r.WasFull = q.Full;
            r.Continuation = q.Continuation;
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                Query(q, r);
                // A failure: questions about the period asked and not one answered. Apps or last-period
                // questions failing are those networks' matter (see Cached), not the whole look's.
                r.Ok = r.DaysAsked == 0 || r.DaysAnswered > 0;
                if (!r.Ok) r.Error = "no answer";
            }
            catch (Exception ex)
            {
                r.Ok = false;
                r.Error = ex.GetType().Name + ": " + ex.Message;
                Log.Write("data usage: Windows' figures", ex);
            }
            r.Seconds = sw.Elapsed.TotalSeconds;
            Log.Write("data usage: " + r.Questions + " question(s) to Windows about " + r.Asked + " of " + r.Counted + " networks"
                + (q.Full ? " (looking at every one)" : "") + ", " + r.Failed + " failed, " + r.Remaining + " left"
                + (r.OutOfTime ? " (out of time)" : "") + ", in " + r.Seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
            return r;
        }

        private void Query(WinQuery q, WinResult r)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(TimeoutMs);
            string pk = r.PeriodKey, tk = r.TodayKey;
            // A time ahead of now is from before the clock was set back: taken as now.
            DateTime since = q.FullSinceUtc > q.NowUtc ? q.NowUtc : q.FullSinceUtc;

            // The networks that count, by their adapter (see DataProfiles), and which are metered now.
            List<NetInfo> nets = new List<NetInfo>();
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (NetInfo n in _src.Networks(false))
            {
                r.Profiles++;
                if (n.Info.Metered && n.Info.HasAdapter && n.Info.Connected) r.MeteredAdapters.Add(n.Info.AdapterId);
                if (!n.Counts || !ids.Add(n.Id)) continue;
                nets.Add(n);
            }
            r.MeteredKnown = true;
            r.Counted = nets.Count;

            // What is known already: this run's answers, or what LoadView kept from before.
            Cached[] cs = new Cached[nets.Count];
            for (int i = 0; i < nets.Count; i++)
            {
                Cached c;
                if (!_cache.TryGetValue(nets[i].Id, out c) || c.PeriodKey != pk)
                {
                    c = new Cached();
                    c.PeriodKey = pk;
                    _cache[nets[i].Id] = c;
                }
                NetFigures k;
                bool appsOlder = c.Apps != null && c.AppsUtc < c.AnsweredUtc;   // this run's apps, from before its figure
                if (q.Known != null && q.Known.TryGetValue(nets[i].Id, out k) && k.Period == pk)
                {
                    if (!c.Known)
                    {
                        c.Known = k.Bytes >= 0;
                        c.Period = Math.Max(0, k.Bytes);
                        if (c.Last < 0) c.Last = k.Last;
                        c.AnsweredUtc = k.AnsweredUtc;
                        // Its apps too, when they were asked with that figure or after it: as right as the figure
                        // is, and asked again with it once the network moves.
                        if (c.Known && c.Apps == null && k.Apps != null && k.AppsUtc >= k.AnsweredUtc)
                        {
                            c.Apps = new List<WinApp>(k.Apps);
                            c.AppsUtc = k.AppsUtc;
                        }
                    }
                    // An answer ahead of now: the clock went back, and what LoadView kept of this run's answers
                    // was set back with it (see DataStore.Clamp) - that, rather than now.
                    else if (c.AnsweredUtc > q.NowUtc && k.AnsweredUtc < c.AnsweredUtc) c.AnsweredUtc = k.AnsweredUtc;
                }
                if (c.AnsweredUtc > q.NowUtc) c.AnsweredUtc = q.NowUtc;
                if (c.AppsUtc > q.NowUtc) c.AppsUtc = q.NowUtc;
                // Times moved by a clock gone back must not make apps older than the figure pass for as new as
                // it (kept for the next start, see DataStore.AppsLines): asked again instead.
                if (appsOlder && c.AppsUtc >= c.AnsweredUtc) { c.Apps = null; c.AppsUtc = DateTime.MinValue; }
                cs[i] = c;
            }
            List<string> gone = new List<string>();
            foreach (string id in _cache.Keys) if (!ids.Contains(id)) gone.Add(id);
            foreach (string id in gone) _cache.Remove(id);

            // Which to ask about (see the class comment).
            List<Task> todo = new List<Task>();
            int unknownLeft = q.Full ? _unknownPerLook : 0;
            int lastLeft = MaxUnknownPerLook;
            bool[] asked = new bool[nets.Count];
            DateTime todayUtc = DataPeriods.ToUtc(q.TodayStart, q.Zone ?? TimeZoneInfo.Local);
            for (int i = 0; i < nets.Count; i++)
            {
                Cached c = cs[i];
                string id = nets[i].Id;
                DateTime seen = DateTime.MinValue;
                bool wasSeen = q.Seen != null && q.Seen.TryGetValue(id, out seen);
                bool moved = nets[i].Info.Connected || (wasSeen && seen >= c.AnsweredUtc);
                // Known from before a restart, used today: its period figure is right, today's is not
                // known this run, and it is asked about once more for that.
                bool todayGap = q.WantToday && c.TodayKey != tk && wasSeen && seen >= todayUtc;
                // Metered only, counted from the day it became metered: that needs its days.
                bool meteredGap = c.Days == null && MeteredFrom(q, id) > q.PeriodStart.Date;
                // A look that only goes on with what the last one left asks nothing again that it answered,
                // and nothing that moved since the figure in use was read (that waits for the next proper
                // look, which reads them all at one moment).
                bool movedSinceAnchor = nets[i].Info.Connected || (wasSeen && seen >= q.AnchorUtc);
                if (q.Continuation && (movedSinceAnchor || (c.Known && !Stale(q, c, since)))) { }
                else if (c.Known ? (moved || todayGap || meteredGap) : (nets[i].Info.Connected || wasSeen)) asked[i] = true;
                else if (Stale(q, c, since) && unknownLeft > 0) { unknownLeft--; asked[i] = true; }
                if (asked[i]) todo.Add(NewTask(i, AskDays));
                else if (q.WantApps && c.Known && c.Period > 0 && c.Apps == null && c.AppsFailed != tk) todo.Add(NewTask(i, AskApps));
                // The last period, once a period for every network (it does not change): from what LoadView
                // kept of it where that is final, otherwise asked, a few per look.
                if (q.WantLast && c.Last < 0)
                {
                    double prev = nets[i].Info.Connected ? -1 : PrevTotal(q, id, since);   // connected: its last minutes too
                    if (prev >= 0) c.Last = prev;
                    else if (c.LastFailed != tk && lastLeft > 0) { lastLeft--; todo.Add(NewTask(i, AskTotal)); }
                }
            }
            for (int i = 0; i < nets.Count; i++) if (asked[i]) r.Asked++;

            // Three questions at a time; each answer goes into its network's figures as it comes, an
            // answer for the period brings the question for its apps after it (if it moved anything), and
            // whatever is still out when the look ends is cancelled. A question the look's own time cut
            // short is left for the next look - not a failure, which would hold every question back.
            List<Task> out_ = new List<Task>();
            bool[] answered = new bool[nets.Count], failed = new bool[nets.Count];
            try
            {
                while (todo.Count > 0 || out_.Count > 0)
                {
                    if (DateTime.UtcNow >= deadline) { r.OutOfTime = true; break; }   // the rest waits for the next look
                    while (out_.Count < InFlight && todo.Count > 0)
                    {
                        Task t = todo[0];
                        todo.RemoveAt(0);
                        try
                        {
                            DateTime from = t.Kind == AskTotal ? q.PrevStart : q.PeriodStart;
                            DateTime to = t.Kind == AskTotal ? q.PeriodStart : q.Now;
                            t.Question = _src.Ask(nets[t.Net], t.Kind, from, to);
                            r.Questions++;
                            if (t.Kind == AskDays) r.DaysAsked++;
                            out_.Add(t);
                        }
                        catch (Exception ex) { Failed(t, cs[t.Net], tk, r, failed); Log.Write("data usage: asking Windows", ex); }
                    }
                    if (out_.Count == 0) break;
                    Task next = out_[0];
                    int ms = (int)Math.Max(0, Math.Min(CallTimeoutMs, (deadline - DateTime.UtcNow).TotalMilliseconds));
                    object answer;
                    try { answer = _src.Answer(next.Question, ms); }
                    catch (Exception ex)
                    {
                        out_.RemoveAt(0);   // let go by Answer either way
                        if (ex is TimeoutException && DateTime.UtcNow >= deadline.AddMilliseconds(-20))
                        {
                            r.OutOfTime = true;
                            r.Cut++;
                            continue;
                        }
                        Failed(next, cs[next.Net], tk, r, failed);
                        Log.Write("data usage: Windows' answer", ex);
                        continue;
                    }
                    out_.RemoveAt(0);
                    r.Answered++;
                    Cached c = cs[next.Net];
                    if (next.Kind == AskDays)
                    {
                        r.DaysAnswered++;
                        answered[next.Net] = true;
                        double[] b = (double[])answer;
                        DaySplit s = DayBuckets.Split(b, q.PeriodStart, q.PeriodStart, q.TodayStart, q.Now, q.Zone ?? TimeZoneInfo.Local);
                        c.Known = true;
                        c.Period = s.Period;
                        c.Days = b;
                        c.Today = s.Today;   // below 0 across a clock change: LoadView's own count for today then
                        c.TodayKey = tk;
                        c.AnsweredUtc = q.NowUtc;
                        c.Failures = 0;
                        if (q.WantApps && c.Period > 0 && c.AppsFailed != tk) todo.Insert(0, NewTask(next.Net, AskApps));
                        else if (c.Period <= 0) { c.Apps = new List<WinApp>(); c.AppsUtc = q.NowUtc; }
                    }
                    else if (next.Kind == AskTotal) c.Last = (double)answer;
                    else { c.Apps = (List<WinApp>)answer; c.AppsUtc = q.NowUtc; }
                }
            }
            finally
            {
                foreach (Task t in out_)
                    try { _src.Cancel(t.Question); } catch (Exception) { }
            }
            // Looks that keep running out of time ask about fewer networks they do not know (one can be
            // bad luck: a busy moment of the service's).
            if (r.OutOfTime)
            {
                if (++_outOfTime >= 2 && q.Full) _unknownPerLook = Math.Max(1, _unknownPerLook / 2);
            }
            else
            {
                _outOfTime = 0;
                if (q.Full && _unknownPerLook < MaxUnknownPerLook) _unknownPerLook++;
            }

            // What is left for the next look: networks not asked since LoadView last looked away (Stale,
            // until each is known or let go), questions not answered in time, last periods not known.
            for (int i = 0; i < nets.Count; i++)
            {
                Cached c = cs[i];
                bool stale = Stale(q, c, since);
                if (stale) r.Stale++;
                if ((asked[i] && !answered[i] && !failed[i]) || (stale && !asked[i])) r.Remaining++;
                if (q.WantLast && c.Last < 0 && c.LastFailed != tk) r.Remaining++;
            }

            // Added up over the networks that count (with metered only, those metered when last seen
            // connected). Today: a network not asked about moved nothing today; one whose question did not
            // come back is not known (and asked again next time).
            Dictionary<string, WinApp> byId = new Dictionary<string, WinApp>(StringComparer.OrdinalIgnoreCase);
            r.AppsOk = true;
            r.Today = q.WantToday ? 0 : -1;
            r.Last = q.WantLast ? 0 : -1;
            for (int i = 0; i < nets.Count; i++)
            {
                Cached c = cs[i];
                string id = nets[i].Id;
                if (c.TodayKey != tk && !asked[i]) { c.Today = 0; c.TodayKey = tk; }
                if (c.Known || c.Last >= 0) r.Figures[id] = MakeFigures(pk, c);
                if (q.MeteredOnly && !IsMetered(q, nets[i])) continue;
                if (q.WantLast) r.Last = r.Last < 0 || c.Last < 0 ? -1 : r.Last + c.Last;
                if (!c.Known) continue;   // never connected this period while LoadView watched: nothing used
                r.Period += MeteredPart(q, id, c);
                if (q.WantToday) r.Today = r.Today < 0 || c.TodayKey != tk || c.Today < 0 ? -1 : r.Today + c.Today;
                if (c.Period > 0 && c.Apps == null) r.AppsOk = false;
                if (c.Apps == null) continue;
                foreach (WinApp a in c.Apps)
                {
                    // The same app on two networks (Wi-Fi at home, the phone's hotspot) is one line.
                    WinApp m;
                    if (byId.TryGetValue(a.Id, out m)) { m.Bytes += a.Bytes; continue; }
                    m = new WinApp();
                    m.Id = a.Id;
                    m.Name = a.Name;
                    m.Bytes = a.Bytes;
                    byId[a.Id] = m;
                }
            }
            if (q.WantApps)
            {
                // Named all four ways (Group by app, Windows as one), so that switching either in Settings
                // shows the other naming at once rather than asking Windows again.
                List<WinApp> all = new List<WinApp>(byId.Values);
                r.AppsBy = new DataApp[4][];
                for (int v = 0; v < 4; v++) r.AppsBy[v] = _names.Top(all, q.Apps, (v & 2) != 0, (v & 1) != 0);
                r.Apps = r.AppsFor(q.ByApp, q.WinOne);
            }
        }

        // A look at every network: one not asked about since LoadView last looked away (or never) - unless
        // its question has failed too often in a row this period.
        private static bool Stale(WinQuery q, Cached c, DateTime since)
        {
            return q.Full && c.Failures < MaxFailures && (!c.Known || c.AnsweredUtc < since);
        }

        private static void Failed(Task t, Cached c, string today, WinResult r, bool[] failed)
        {
            r.Failed++;
            if (t.Kind == AskDays) { r.DaysFailed++; c.Failures++; failed[t.Net] = true; }
            else if (t.Kind == AskApps) c.AppsFailed = today;
            else c.LastFailed = today;
        }

        // Whether a network counts as metered: as it is now while connected, otherwise as it was the last
        // time LoadView saw it connected (Windows may call a hotspot unmetered once it is gone), otherwise
        // as its profile says.
        private static bool IsMetered(WinQuery q, NetInfo n)
        {
            if (n.Info.Connected) return n.Info.Metered;
            bool m;
            if (q.SeenMetered != null && q.SeenMetered.TryGetValue(n.Id, out m)) return m;
            return n.Info.Metered;
        }

        // The day from which a network counts as metered (MinValue: the whole period).
        private static DateTime MeteredFrom(WinQuery q, string id)
        {
            DateTime d;
            return q.MeteredOnly && q.MeteredSince != null && q.MeteredSince.TryGetValue(id, out d) ? d.Date : DateTime.MinValue;
        }

        // Its days not known (not asked this run, or the question failed): nothing until they are - never the
        // whole period, which is what "metered from that day" is not.
        private static double MeteredPart(WinQuery q, string id, Cached c)
        {
            DateTime from = MeteredFrom(q, id);
            if (from <= q.PeriodStart.Date) return c.Period;
            if (c.Days == null) return 0;
            int first = (from - q.PeriodStart.Date).Days;
            double sum = 0;
            for (int i = Math.Max(0, first); i < c.Days.Length; i++) sum += c.Days[i];
            return sum;
        }

        // The last period from what LoadView kept of it: final when it was answered after LoadView last
        // looked away and the network was not seen connected after that; nothing at all when LoadView
        // watched the whole period and never saw it. Below 0: to be asked.
        private static double PrevTotal(WinQuery q, string id, DateTime since)
        {
            NetFigures f = null;
            DateTime seen = DateTime.MinValue;
            bool kept = q.Prev != null && q.Prev.TryGetValue(id, out f) && f.Bytes >= 0;
            bool wasSeen = q.PrevSeen != null && q.PrevSeen.TryGetValue(id, out seen);
            if (kept)
                return f.AnsweredUtc > DateTime.MinValue && f.AnsweredUtc >= since && !(wasSeen && seen > f.AnsweredUtc) ? f.Bytes : -1;
            return !wasSeen && q.PrevWatched ? 0 : -1;
        }

        private static Task NewTask(int net, int kind)
        {
            Task t = new Task();
            t.Net = net;
            t.Kind = kind;
            return t;
        }

        private static NetFigures MakeFigures(string period, Cached c)
        {
            NetFigures f = new NetFigures();
            f.Period = period;
            f.Bytes = c.Known ? c.Period : -1;
            f.Last = c.Last;
            f.AnsweredUtc = c.AnsweredUtc;
            if (c.Known && c.Apps != null)
            {
                f.Apps = new List<WinApp>(c.Apps);   // kept by DataUsage (see DataStore.AppsLines)
                f.AppsUtc = c.AppsUtc;
            }
            return f;
        }
    }

    // Where WinUsage's answers come from: Windows (WinRtSource), or a stand-in in the tests.
    internal interface IUsageSource
    {
        // Every network Windows keeps a profile for, as it stands now - or only those connected now, which
        // asks Windows less. Cheap either way: no usage question.
        List<NetInfo> Networks(bool connectedOnly);
        // A usage question started (WinUsage.AskDays, AskTotal or AskApps).
        object Ask(NetInfo net, int kind, DateTime from, DateTime to);
        // Its answer - double[] days, a double total or a List<WinApp> - waited for at most ms; throws
        // when there is none. The question is let go either way.
        object Answer(object question, int ms);
        void Cancel(object question);
    }

    // A network as WinUsage knows it. Handle is the source's own (a ConnectionProfile), as an object.
    internal sealed class NetInfo
    {
        public string Id = "";
        public ProfileInfo Info;
        public bool Counts;
        public object Handle;
    }

    // The cheap look: the networks connected now (by id, whether metered) and the metered adapters.
    internal sealed class NetLook
    {
        public DateTime StartedUtc;
        public Dictionary<string, bool> Connected = new Dictionary<string, bool>(StringComparer.Ordinal);
        public HashSet<Guid> MeteredAdapters = new HashSet<Guid>();
    }

    // The only class that names WinRT types, and only in its methods: creating it loads nothing of WinRT,
    // and should a Windows ever lack it, the failure comes out of a call as an ordinary exception and
    // LoadView counts on its own (see DataUsage).
    internal sealed class WinRtSource : IUsageSource
    {
        private sealed class Question
        {
            public int Kind;
            public object Op;   // the IAsyncOperation, as an object (see above)
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public List<NetInfo> Networks(bool connectedOnly)
        {
            List<IfRow> rows = new List<IfRow>();
            Dictionary<Guid, IfRow> adapters = new Dictionary<Guid, IfRow>();
            if (NetIfs.Read(rows))
                foreach (IfRow x in rows)
                    if (!x.Filter && !adapters.ContainsKey(x.Guid)) adapters[x.Guid] = x;
            List<NetInfo> list = new List<NetInfo>();
            foreach (ConnectionProfile p in NetworkInformation.GetConnectionProfiles())
            {
                // Whether it is connected first: most profiles are networks joined some other time, and
                // for those that is all the cheap look needs to know.
                bool connected = false;
                try { connected = p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None; } catch (Exception) { }
                if (connectedOnly && !connected) continue;
                NetInfo n = new NetInfo();
                n.Info = Describe(p);
                n.Info.Connected = connected;
                string name = "";
                try { name = p.ProfileName ?? ""; } catch (Exception) { }
                n.Id = DataProfiles.Id(name, n.Info.AdapterId);
                n.Counts = DataProfiles.Counts(n.Info, adapters, false);
                n.Handle = p;
                list.Add(n);
            }
            return list;
        }

        // Each part asked on its own: what one profile will not say costs only that part.
        private static ProfileInfo Describe(ConnectionProfile p)
        {
            ProfileInfo i = new ProfileInfo();
            NetworkAdapter a = null;
            try { a = p.NetworkAdapter; } catch (Exception) { }
            if (a != null)
            {
                i.HasAdapter = true;
                try { i.AdapterId = a.NetworkAdapterId; i.Iana = (int)a.IanaInterfaceType; } catch (Exception) { i.HasAdapter = false; }
            }
            try { i.IsWlan = p.IsWlanConnectionProfile; i.IsWwan = p.IsWwanConnectionProfile; } catch (Exception) { }
            try
            {
                NetworkCostType c = p.GetConnectionCost().NetworkCostType;
                i.Metered = c == NetworkCostType.Fixed || c == NetworkCostType.Variable;
            }
            catch (Exception) { }
            return i;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public object Ask(NetInfo net, int kind, DateTime from, DateTime to)
        {
            ConnectionProfile p = (ConnectionProfile)net.Handle;
            NetworkUsageStates st = new NetworkUsageStates();
            st.Roaming = TriStates.DoNotCare;
            st.Shared = TriStates.DoNotCare;
            Question q = new Question();
            q.Kind = kind;
            if (kind == WinUsage.AskApps) q.Op = p.GetAttributedNetworkUsageAsync(new DateTimeOffset(from), new DateTimeOffset(to), st);
            else q.Op = p.GetNetworkUsageAsync(new DateTimeOffset(from), new DateTimeOffset(to),
                kind == WinUsage.AskDays ? DataUsageGranularity.PerDay : DataUsageGranularity.Total, st);
            return q;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public object Answer(object question, int ms)
        {
            Question q = (Question)question;
            if (q.Kind == WinUsage.AskApps)
            {
                List<WinApp> list = new List<WinApp>();
                foreach (AttributedNetworkUsage u in Wait((IAsyncOperation<IReadOnlyList<AttributedNetworkUsage>>)q.Op, ms))
                {
                    WinApp w = new WinApp();
                    w.Id = u.AttributionId ?? "";
                    w.Name = u.AttributionName ?? "";
                    w.Bytes = (double)u.BytesReceived + u.BytesSent;
                    list.Add(w);
                }
                return list;
            }
            IReadOnlyList<NetworkUsage> l = Wait((IAsyncOperation<IReadOnlyList<NetworkUsage>>)q.Op, ms);
            double[] b = new double[l.Count];
            double sum = 0;
            for (int i = 0; i < b.Length; i++) { b[i] = (double)l[i].BytesReceived + l[i].BytesSent; sum += b[i]; }
            if (q.Kind == WinUsage.AskDays) return b;
            return sum;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Cancel(object question)
        {
            IAsyncInfo i = ((Question)question).Op as IAsyncInfo;
            if (i == null) return;
            try { i.Cancel(); } catch (Exception) { }
            try { i.Close(); } catch (Exception) { }
        }

        // Waits for Windows' answer without the Task machinery (System.Runtime.WindowsRuntime stays out
        // of the build): the Completed handler, which Windows also calls when the answer is already in.
        private static T Wait<T>(IAsyncOperation<T> op, int ms)
        {
            ManualResetEvent done = new ManualResetEvent(false);
            op.Completed = delegate
            {
                try { done.Set(); }
                catch (ObjectDisposedException) { }   // the wait gave up and went
            };
            bool ok = done.WaitOne(ms);
            done.Close();
            try
            {
                if (!ok) throw new TimeoutException("Windows did not answer within " + (ms / 1000) + " s");
                return op.GetResults();
            }
            finally
            {
                if (!ok) { try { op.Cancel(); } catch (Exception) { } }
                try { op.Close(); } catch (Exception) { }
            }
        }
    }

    // A network's usage day by day, split into the period and today. Windows' days run 24 hours from the
    // start asked for, so they are the local days only while the clock's offset from UTC stays the same;
    // across a daylight saving change the last day is an hour out, and today is then left to LoadView's
    // own count rather than asked for on its own. The total is right either way.
    internal struct DaySplit
    {
        public double All;      // everything since 'from'
        public double Period;   // since the period start; below 0: not in the days (ask the last period on its own)
        public double Last;     // the period before, when the days began there; below 0 = not in them
        public double Today;    // the last day; below 0 = not known from the days
    }

    internal static class DayBuckets
    {
        public static DaySplit Split(double[] b, DateTime from, DateTime periodStart, DateTime todayStart, DateTime now, TimeZoneInfo z)
        {
            DaySplit s = new DaySplit();
            s.Last = -1;
            s.Today = -1;
            for (int i = 0; i < b.Length; i++) s.All += b[i];
            TimeSpan oFrom = z.GetUtcOffset(from);
            int pIdx = (periodStart.Date - from.Date).Days, tIdx = (todayStart.Date - from.Date).Days;
            if (pIdx <= 0) s.Period = s.All;
            else if (oFrom == z.GetUtcOffset(periodStart) && pIdx <= b.Length)
            {
                s.Last = 0;
                for (int i = 0; i < pIdx; i++) s.Last += b[i];
                s.Period = s.All - s.Last;
            }
            else s.Period = -1;
            // A day for each calendar day, the last one today's - and no clock change in between.
            if (oFrom == z.GetUtcOffset(now) && tIdx >= 0 && b.Length == tIdx + 1) s.Today = b[tIdx];
            return s;
        }
    }

    // What the Windows query is asked for, and what comes back. Plain types only.
    internal sealed class WinQuery
    {
        public DateTime PeriodStart, PrevStart, TodayStart, Now;   // local
        public DateTime NowUtc;
        public TimeZoneInfo Zone;
        public bool MeteredOnly, WantToday, WantApps, WantLast, ByApp, WinOne;
        // LoadView was not watching for some of this period (its first run, or traffic while it was closed):
        // every network not asked about since FullSinceUtc is, a few per look. FullSinceUtc is also when
        // LoadView last looked away (see PrevTotal).
        public bool Full;
        public DateTime FullSinceUtc = DateTime.MinValue;
        public bool Continuation;                         // only going on with what the last look left
        public DateTime AnchorUtc = DateTime.MinValue;    // when the look the figure in use comes from was made
        public int Apps = 3;
        public Dictionary<string, NetFigures> Known;      // what LoadView kept for this period, by network
        public Dictionary<string, DateTime> Seen;         // networks seen connected this period: when last
        public Dictionary<string, bool> SeenMetered;      // ...metered the last time they were
        public Dictionary<string, DateTime> MeteredSince; // ...metered from this day on (local), not the whole period
        public Dictionary<string, NetFigures> Prev;       // what LoadView kept for the last period
        public Dictionary<string, DateTime> PrevSeen;     // networks seen connected in the last period: when last
        public bool PrevWatched;                          // LoadView watched the whole last period
    }

    internal sealed class WinResult
    {
        public bool Ok;
        public string Error;
        public string PeriodKey = "", TodayKey = "";
        public bool MeteredOnly, WasFull, Continuation;
        public double Period, Today = -1, Last = -1;
        public DataApp[] Apps = new DataApp[0];
        public DataApp[][] AppsBy;   // the same list named each way (see AppsFor); null: only Apps
        public bool AppsOk;
        public HashSet<Guid> MeteredAdapters = new HashSet<Guid>();
        public bool MeteredKnown;
        // Every known network's figures, for LoadView to keep.
        public Dictionary<string, NetFigures> Figures = new Dictionary<string, NetFigures>(StringComparer.Ordinal);
        public int Profiles, Counted, Asked, Questions, Answered, Failed, Remaining;
        public int DaysAsked, DaysAnswered, DaysFailed, Cut, Stale;   // Stale: networks still to look at (Full)
        public bool OutOfTime;
        public double Seconds;
        public DateTime StartedUtc;

        // The app list named as the options are now: with Group by app (the apps' own names) or by their
        // exe names, with Windows' own processes as one line or apart.
        public DataApp[] AppsFor(bool byApp, bool winOne)
        {
            if (AppsBy != null && AppsBy.Length == 4)
            {
                DataApp[] a = AppsBy[(byApp ? 2 : 0) + (winOne ? 1 : 0)];
                if (a != null) return a;
            }
            return Apps ?? new DataApp[0];
        }
    }

    // An app as Windows reports it: an exe by its device path ("\device\harddiskvolume3\...\vlc.exe"),
    // a Store app by its package family, or nothing at all for what Windows itself sent.
    internal sealed class WinApp
    {
        public string Id = "";
        public string Name = "";
        public double Bytes;
    }
}
