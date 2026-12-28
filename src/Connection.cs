using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;

namespace LoadView
{
    internal enum PingTarget { Router = 0, Internet = 1 }

    // The last minute or two of pings to one target, and what they add up to.
    internal sealed class PingSeries
    {
        public const int Capacity = 60;

        private readonly double[] _rtt = new double[Capacity];      // ms; below 0 = no reply
        private readonly DateTime[] _at = new DateTime[Capacity];   // when each was sent (UTC)
        private int _count, _next;
        private readonly double[] _sort = new double[Capacity];     // scratch for the median

        public int Count { get { return _count; } }
        public int RunLost { get; private set; }        // pings in a row without a reply, at the end
        public int RunOk { get; private set; }          // replies in a row, at the end
        public DateTime OkSince { get; private set; }   // when the first of those replies was sent
        public DateTime LastOkAt { get; private set; }  // when the latest reply's ping was sent
        public DateTime FirstAt { get; private set; }   // when the first ping since the last Reset was sent
        public double LastRtt { get; private set; }     // the latest reply's round trip; below 0 before the first
        public bool Answered { get; private set; }      // has replied since the last Reset, i.e. on this network

        public PingSeries() { Reset(); }

        public void Add(DateTime sentUtc, double rttMs)
        {
            _rtt[_next] = rttMs;
            _at[_next] = sentUtc;
            _next = (_next + 1) % Capacity;
            if (_count < Capacity) _count++;
            if (FirstAt == DateTime.MinValue) FirstAt = sentUtc;
            if (rttMs >= 0)
            {
                if (RunOk == 0) OkSince = sentUtc;
                LastOkAt = sentUtc;
                RunOk++;
                RunLost = 0;
                LastRtt = rttMs;
                Answered = true;
            }
            else
            {
                RunLost++;
                RunOk = 0;
            }
        }

        public void Reset()
        {
            _count = _next = 0;
            RunLost = RunOk = 0;
            OkSince = LastOkAt = FirstAt = DateTime.MinValue;
            LastRtt = -1;
            Answered = false;
        }

        private int Index(int back) { return ((_next - 1 - back) % Capacity + Capacity) % Capacity; }

        // The share of the pings in the window that got no reply, in percent; below 0 with none yet.
        public double LossPct()
        {
            if (_count == 0) return -1;
            int lost = 0;
            for (int i = 0; i < _count; i++) if (_rtt[Index(i)] < 0) lost++;
            return 100.0 * lost / _count;
        }

        // Jitter: the mean difference between one reply's round trip and the next (the lost ones in
        // between skipped) - how much the delay wanders, which calls and games feel more than the delay
        // itself. Below 0 with fewer than two replies.
        public double JitterMs()
        {
            double sum = 0, prev = -1;
            int pairs = 0;
            for (int i = _count - 1; i >= 0; i--)   // oldest first
            {
                double v = _rtt[Index(i)];
                if (v < 0) continue;
                if (prev >= 0) { sum += Math.Abs(v - prev); pairs++; }
                prev = v;
            }
            return pairs == 0 ? -1 : sum / pairs;
        }

        // The median of the last n replies (lost pings not counted); below 0 with none. Steadier than
        // the latest one for deciding whether the delay is high.
        public double Median(int n)
        {
            int k = 0;
            for (int i = 0; i < _count && k < n; i++)
            {
                double v = _rtt[Index(i)];
                if (v >= 0) _sort[k++] = v;
            }
            if (k == 0) return -1;
            Array.Sort(_sort, 0, k);
            return k % 2 == 1 ? _sort[k / 2] : (_sort[k / 2 - 1] + _sort[k / 2]) / 2.0;
        }

        // How many pings at the end went unanswered, counting only those sent at or after from, and
        // when the first of them was sent.
        public int TrailingLost(DateTime from, out DateTime first)
        {
            first = DateTime.MinValue;
            int n = 0;
            for (int i = 0; i < _count; i++)
            {
                int j = Index(i);
                if (_rtt[j] >= 0 || _at[j] < from) break;
                first = _at[j];
                n++;
            }
            return n;
        }

        // The round trips, oldest first, into dest (lost ones below 0); returns how many.
        public int CopyTo(double[] dest)
        {
            int n = Math.Min(_count, dest.Length);
            for (int i = 0; i < n; i++) dest[i] = _rtt[Index(n - 1 - i)];
            return n;
        }
    }

    internal enum ConnVerdict
    {
        Off,        // not watching
        Starting,   // too few pings yet to say anything
        Ok,
        NoReply,    // the internet target has not answered a ping on this network, but nothing says the internet is down
        Limited,    // ...and Windows finds no internet either, but never found it on this network: a sign-in page?
        Offline,    // not connected to any network
        Down        // an outage: see Kind
    }

    // What an outage is put down to. In the log as "router", "isp", "vpn" and "internet".
    internal enum OutageKind
    {
        Router,     // the router does not answer either: the problem is at home
        Provider,   // the router answers, the internet does not: the provider's side (or the router's line to it)
        Vpn,        // the same behind a VPN: the VPN's server or the provider - from here there is no telling which
        Internet    // the internet does not answer, and the router cannot tell which (it never answers pings)
    }

    // How an outage ended. Only Recovered is the connection coming back; the others are where watching
    // it stopped making sense - which is why "back after 4 min" is told only for Recovered. In the log
    // as "back", "then", "offline", "network", "target", "stopped", "asleep" and "clock".
    internal enum OutageEnd
    {
        Recovered,  // the internet answered again
        Continued,  // where it failed changed: the next entry goes on from here
        Offline,    // the network went away (a cable pulled, Wi-Fi off)
        Network,    // another network, or another path to the internet (a VPN came or went)
        Target,     // another internet target was chosen
        Stopped,    // the watching stopped (switched off, LoadView closing)
        Asleep,     // the PC slept
        Clock       // the clock was moved back
    }

    internal struct Outage
    {
        public DateTime StartUtc, EndUtc;
        public OutageKind Kind;
        public OutageEnd End;

        public Outage(DateTime startUtc, DateTime endUtc, OutageKind kind, OutageEnd end)
        {
            StartUtc = startUtc;
            EndUtc = endUtc < startUtc ? startUtc : endUtc;
            Kind = kind;
            End = end;
        }

        public double Seconds { get { return (EndUtc - StartUtc).TotalSeconds; } }
    }

    // Decides from the pings whether the connection works, and if not, where it fails - and keeps the
    // outages for the log. Pure: it is told the time, so the tests can make it up.
    //
    // The rules, and why:
    //  - An outage needs evidence: at least 3 pings in a row to the internet target without a reply,
    //    over at least 5 seconds. One lost ping is ordinary packet loss; a few seconds of them while
    //    Wi-Fi reconnects is not an outage either.
    //  - And the target must have answered before on this network, or Windows must have found the
    //    internet on this network before and no longer does. A target that has never answered here is
    //    more likely blocked (a company network that drops pings to the outside) than down: NoReply.
    //    Windows finding no internet on a network where it never found any is most often a sign-in
    //    page (a hotel, a train) or a network that lets nothing out: Limited. Neither is an outage.
    //  - Where it fails: the router counts only once it has answered on this network (many routers
    //    never answer pings to themselves). The router not answering either: at home. The router
    //    answering a ping sent after the internet's first loss: at the provider - or, with a VPN up,
    //    at the VPN or the provider. Not asked since: not known yet. While the outage's first entry
    //    is young (two internet intervals and a little), what it is put down to is corrected in
    //    place as the router's pings come back; later, a change is a new entry from then on.
    //  - A slow router reply is never a problem: routers answer pings to themselves last, after
    //    everything they pass on. Only a router that stops answering while the internet fails too.
    //  - An outage ends with two replies in a row (one alone in the middle of an outage is a fluke),
    //    and is dated from the first of them back to the first lost ping. It is cut short, with the
    //    reason kept, when the network goes away or changes, the target changes, the watching stops,
    //    or the PC sleeps or the clock moves.
    //  - Nothing is judged for 15 s after the watching starts, the PC wakes up or the network changes:
    //    the pings that fail while Windows reconnects say nothing. A gap of 30 s between looks (the PC
    //    slept, or the clock was moved) ends an outage at the last look before it.
    internal sealed class ConnJudge
    {
        public const int DownAfterLost = 3;
        public const double DownAfterSec = 5;
        public const int UpAfterOk = 2;
        public const double SettleSec = 15;
        public const double GapSec = 30;
        public const double ClockBackSec = 5;

        public readonly PingSeries Router = new PingSeries();
        public readonly PingSeries Internet = new PingSeries();

        // How long a new outage's first entry may still be relabelled in place: set by the monitor to two
        // of the internet's intervals and 2 s for the timeouts.
        public double RelabelSec = 12;

        public ConnVerdict Verdict { get; private set; }
        public OutageKind Kind { get; private set; }          // while Down
        public DateTime DownSinceUtc { get; private set; }    // while Down: when the whole outage began
        public DateTime EntrySinceUtc { get; private set; }   // ...and the part of it of this Kind
        public DateTime SettleUntil { get; private set; }

        // Outages that have ended, for the log; split where the kind changed. And the whole outages
        // that have ended, as one each, for the notifications.
        private readonly List<Outage> _ended = new List<Outage>();
        public int Periods { get; private set; }
        public Outage LastPeriod { get; private set; }

        private string _network;
        private bool _online = true, _hasRouter, _vpn, _vpnAtStart, _sawInternet;
        private NetReach _reach = NetReach.Unknown;
        private DateTime _lastTick = DateTime.MinValue, _openedAt = DateTime.MinValue;

        public ConnJudge() { Verdict = ConnVerdict.Off; }

        public bool Down { get { return Verdict == ConnVerdict.Down; } }

        // Watching begins (or begins again): everything from before is forgotten.
        public void Start(DateTime now)
        {
            Router.Reset();
            Internet.Reset();
            _network = null;
            _online = true;
            _sawInternet = false;
            _reach = NetReach.Unknown;
            _lastTick = now;
            SettleUntil = now.AddSeconds(SettleSec);
            Verdict = ConnVerdict.Starting;
        }

        // Watching stops: an outage still running ends now, as far as the log knows.
        public void Stop(DateTime now)
        {
            Close(now, OutageEnd.Stopped);
            Verdict = ConnVerdict.Off;
        }

        // The internet target was changed: its pings so far were to something else.
        public void NewTarget(DateTime now)
        {
            Close(now, OutageEnd.Target);
            Internet.Reset();
            SettleUntil = now.AddSeconds(SettleSec);
            Evaluate(now);
        }

        // A new look at the network (see ConnEnv). Another network - another interface or router, or
        // none - ends an outage there and starts afresh.
        public void Network(DateTime now, string id, bool online, bool hasRouter, NetReach reach, bool vpn)
        {
            if (_network != null && id != _network)
            {
                Close(now, online ? OutageEnd.Network : OutageEnd.Offline);
                Router.Reset();
                Internet.Reset();
                _sawInternet = false;
                SettleUntil = now.AddSeconds(SettleSec);
            }
            _network = id;
            _online = online;
            _hasRouter = hasRouter;
            _reach = reach;
            _vpn = vpn;
            if (reach == NetReach.Internet) _sawInternet = true;
            Evaluate(now);
        }

        public void Sample(PingTarget t, DateTime sentUtc, double rttMs, DateTime now)
        {
            (t == PingTarget.Router ? Router : Internet).Add(sentUtc, rttMs);
            Evaluate(now);
        }

        // On every look, whether or not a ping came back: notices a sleep, and lets time pass.
        public void Tick(DateTime now)
        {
            if (_lastTick != DateTime.MinValue)
            {
                double gap = (now - _lastTick).TotalSeconds;
                if (gap > GapSec || gap < -ClockBackSec)
                {
                    // On the old clock, like the start it ends: a moved clock cannot stretch it.
                    Close(_lastTick, gap > 0 ? OutageEnd.Asleep : OutageEnd.Clock);
                    SettleUntil = now.AddSeconds(SettleSec);
                    // A clock moved back leaves the pings so far dated ahead of it, where they would hold up
                    // the next outage until the clock caught up with them: they go.
                    if (gap < -ClockBackSec) { Router.Reset(); Internet.Reset(); }
                }
            }
            _lastTick = now;
            Evaluate(now);
        }

        public List<Outage> TakeEnded()
        {
            if (_ended.Count == 0) return null;
            List<Outage> l = new List<Outage>(_ended);
            _ended.Clear();
            return l;
        }

        private void Evaluate(DateTime now)
        {
            if (Verdict == ConnVerdict.Off) return;
            if (!_online)
            {
                Close(now, OutageEnd.Offline);
                Verdict = ConnVerdict.Offline;
                return;
            }

            DateTime iFirst, rFirst;
            int iLost = Internet.TrailingLost(SettleUntil, out iFirst);
            int rLost = Router.TrailingLost(SettleUntil, out rFirst);
            bool settled = now >= SettleUntil;
            bool inetFailing = settled && iLost >= DownAfterLost && (now - iFirst).TotalSeconds >= DownAfterSec;
            bool routerKnown = _hasRouter && Router.Answered;
            bool routerFailing = routerKnown && settled && rLost >= DownAfterLost && (now - rFirst).TotalSeconds >= DownAfterSec;

            if (Verdict == ConnVerdict.Down)
            {
                if (Internet.RunOk >= UpAfterOk) Close(Internet.OkSince, OutageEnd.Recovered);
                else
                {
                    Rejudge(now, routerKnown, routerFailing, rFirst);
                    return;
                }
            }

            bool windowsSaysNo = _reach == NetReach.None || _reach == NetReach.Local;
            bool evidence = Internet.Answered || (_sawInternet && windowsSaysNo);
            if (inetFailing && evidence)
            {
                bool sure;
                _vpnAtStart = _vpn;
                Kind = KindNow(iFirst, routerKnown, routerFailing, out sure);
                Verdict = ConnVerdict.Down;
                DownSinceUtc = EntrySinceUtc = iFirst;
                _openedAt = now;
                return;
            }
            if (inetFailing && windowsSaysNo) Verdict = ConnVerdict.Limited;
            else if (Internet.Count == 0 || (!Internet.Answered && iLost < DownAfterLost)) Verdict = ConnVerdict.Starting;
            else if (!Internet.Answered) Verdict = ConnVerdict.NoReply;
            else Verdict = ConnVerdict.Ok;
        }

        // Where it fails, as far as the router tells, for an outage since the given time. sure is false
        // when the router has answered on this network but has not been asked since the internet
        // stopped: it may still turn out either way.
        private OutageKind KindNow(DateTime since, bool routerKnown, bool routerFailing, out bool sure)
        {
            sure = true;
            if (routerFailing) return OutageKind.Router;
            if (routerKnown && Router.LastOkAt > since) return _vpnAtStart ? OutageKind.Vpn : OutageKind.Provider;
            sure = !routerKnown;   // a router that never answers pings will not tell later either
            return OutageKind.Internet;
        }

        // An outage running: what it is put down to, as the router's pings come in.
        private void Rejudge(DateTime now, bool routerKnown, bool routerFailing, DateTime rFirst)
        {
            bool sure;
            OutageKind k = KindNow(DownSinceUtc, routerKnown, routerFailing, out sure);
            // Back from "at home" only once the router has answered twice in a row, like the end of an
            // outage: one reply as the router comes back is not yet where it fails.
            if (Kind == OutageKind.Router && k != OutageKind.Router && Router.RunOk < UpAfterOk) return;
            if (k == Kind || !sure) return;
            if (EntrySinceUtc == DownSinceUtc && (now - _openedAt).TotalSeconds <= RelabelSec)
            {
                // Still being worked out: the first entry takes the new label, no second entry.
                Kind = k;
                return;
            }
            if (Internet.RunOk != 0) return;   // the internet answering again: not a new cause now
            // Where it fails changed in the middle of it (the router came back, the provider did not):
            // one entry up to then, another from then.
            DateTime at = k == OutageKind.Router ? rFirst : (Router.RunOk > 0 ? Router.OkSince : now);
            if (at < EntrySinceUtc) at = EntrySinceUtc;
            if (at > now) at = now;
            _ended.Add(new Outage(EntrySinceUtc, at, Kind, OutageEnd.Continued));
            EntrySinceUtc = at;
            Kind = k;
        }

        // Ends an outage that is running, at the given time, for the given reason.
        private void Close(DateTime end, OutageEnd why)
        {
            if (Verdict != ConnVerdict.Down) return;
            Outage last = new Outage(EntrySinceUtc, end, Kind, why);
            _ended.Add(last);
            LastPeriod = new Outage(DownSinceUtc, last.EndUtc, Kind, why);
            Periods++;
            Verdict = ConnVerdict.Ok;
        }
    }

    // The outage log: %APPDATA%\LoadView\outages.txt, one outage a line - start and end in UTC, what
    // failed and how it ended - for the last 90 days and at most 1000 of them, so it never grows without
    // end. A line that does not read is skipped and goes at the next rewrite; a file that cannot be
    // read is only ever appended to, never rewritten, so nothing in it is lost to a passing lock.
    internal sealed class OutageLog
    {
        public const int MaxEntries = 1000;
        public const int MaxDays = 90;
        private const long MaxReadBytes = 1024 * 1024;
        private const string Header = "# LoadView outages: start and end (UTC), what failed (router, isp = the provider's side, vpn = "
            + "the VPN or the provider, internet = not known which), how it ended (back, then = went on as the next line, "
            + "offline, network, target, stopped, asleep, clock)";

        private readonly string _path;
        private readonly List<Outage> _items = new List<Outage>();   // by start, oldest first
        private bool _loaded, _appendOnly;
        // Today's figures, worked out again only when the day or the list changes: the section asks
        // every second.
        private int _version, _todayVersion = -1, _todayCount;
        private DateTime _todayDate;
        private double _todaySeconds;

        public OutageLog(string path) { _path = path; }

        public static string DefaultPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LoadView", "outages.txt");
        }

        public string FilePath { get { return _path; } }

        public List<Outage> Entries(DateTime nowUtc)
        {
            Load(nowUtc);
            return new List<Outage>(_items);
        }

        public void Load(DateTime nowUtc)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (!File.Exists(_path)) return;
                FileInfo fi = new FileInfo(_path);
                string[] lines;
                if (fi.Length > MaxReadBytes)
                {
                    // Far bigger than LoadView ever writes it: read the end, where the newest are.
                    using (FileStream fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        fs.Seek(-MaxReadBytes, SeekOrigin.End);
                        using (StreamReader r = new StreamReader(fs, Encoding.UTF8))
                            lines = r.ReadToEnd().Split('\n');
                    }
                }
                else lines = File.ReadAllLines(_path);
                foreach (string line in lines)
                {
                    Outage o;
                    if (TryParse(line, out o)) _items.Add(o);
                }
                _items.Sort(delegate(Outage a, Outage b) { return a.StartUtc.CompareTo(b.StartUtc); });
                Prune(nowUtc);
                _version++;
            }
            catch (Exception ex)
            {
                Log.Write("outage log: read", ex);
                _appendOnly = true;
            }
        }

        public void Add(Outage o, DateTime nowUtc)
        {
            Load(nowUtc);
            _items.Add(o);
            _version++;
            bool pruned = Prune(nowUtc);
            try
            {
                string dir = Path.GetDirectoryName(_path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                if (pruned && !_appendOnly && Rewrite()) return;
                if (_items.Contains(o))   // not when it is itself too old or dated ahead
                {
                    bool fresh = !File.Exists(_path);
                    File.AppendAllText(_path, (fresh ? Header + "\r\n" : "") + Format(o) + "\r\n", Encoding.UTF8);
                }
            }
            catch (Exception ex) { Log.Write("outage log: write", ex); }
        }

        // Over 90 days old, more than 1000, or dated more than a day ahead (the clock was wrong when it
        // was written, and it would otherwise never age out).
        private bool Prune(DateTime nowUtc)
        {
            int before = _items.Count;
            DateTime oldest = nowUtc.AddDays(-MaxDays), newest = nowUtc.AddDays(1);
            _items.RemoveAll(delegate(Outage o) { return o.EndUtc < oldest || o.StartUtc > newest; });
            if (_items.Count > MaxEntries) _items.RemoveRange(0, _items.Count - MaxEntries);
            return _items.Count != before;
        }

        // The whole file anew, through a temporary file so that a crash half way leaves the old one.
        // False when that could not be done (the file held open elsewhere, say): the caller appends
        // instead, and the old lines go at a later rewrite.
        private bool Rewrite()
        {
            string tmp = _path + ".tmp";
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.Append(Header).Append("\r\n");
                foreach (Outage o in _items) sb.Append(Format(o)).Append("\r\n");
                File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
                if (File.Exists(_path)) File.Replace(tmp, _path, null);
                else File.Move(tmp, _path);
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("outage log: rewrite", ex);
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                return false;
            }
        }

        // Today's outages (by the local calendar), and how long they lasted in all - an outage still
        // running included, up to now.
        public void Today(DateTime nowUtc, Outage? running, out int count, out double seconds)
        {
            Load(nowUtc);
            DateTime today = nowUtc.ToLocalTime().Date;
            if (today != _todayDate || _version != _todayVersion)
            {
                _todayDate = today;
                _todayVersion = _version;
                List<Outage> mine = new List<Outage>();
                foreach (Outage o in _items) if (o.StartUtc.ToLocalTime().Date == today) mine.Add(o);
                _todayCount = Count(mine);
                _todaySeconds = 0;
                foreach (Outage o in mine) _todaySeconds += o.Seconds;
            }
            count = _todayCount;
            seconds = _todaySeconds;
            if (running.HasValue && running.Value.StartUtc.ToLocalTime().Date == today)
            {
                count++;
                seconds += running.Value.Seconds;
            }
            // (A running outage is shown as such, never also as an entry: it only goes in once it ends.)
        }

        // How many outages the entries are: one that changed where it failed in the middle is an entry
        // that went on ("then") and the next one, and one outage. (In start order.)
        internal static int Count(List<Outage> entries)
        {
            int n = 0;
            for (int i = 0; i < entries.Count; i++)
                if (i == 0 || entries[i - 1].End != OutageEnd.Continued || entries[i].StartUtc != entries[i - 1].EndUtc) n++;
            return n;
        }

        internal static string Format(Outage o)
        {
            return o.StartUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) + " "
                + o.EndUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) + " " + KindName(o.Kind)
                + " " + EndName(o.End);
        }

        internal static bool TryParse(string line, out Outage o)
        {
            o = new Outage();
            if (line == null) return false;
            string[] p = line.Trim().Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if ((p.Length != 3 && p.Length != 4) || p[0].StartsWith("#")) return false;
            DateTime s, e;
            OutageKind k;
            OutageEnd end = OutageEnd.Recovered;   // a line without one: it came back
            const DateTimeStyles st = DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal;
            if (!DateTime.TryParseExact(p[0], "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, st, out s)) return false;
            if (!DateTime.TryParseExact(p[1], "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, st, out e)) return false;
            if (!ParseKind(p[2], out k) || e < s || (e - s).TotalDays > MaxDays) return false;
            if (p.Length == 4 && !ParseEnd(p[3], out end)) return false;
            o = new Outage(s, e, k, end);
            return true;
        }

        private static readonly string[] KindNames = { "router", "isp", "vpn", "internet" };
        private static readonly string[] EndNames = { "back", "then", "offline", "network", "target", "stopped", "asleep", "clock" };

        internal static string KindName(OutageKind k) { return KindNames[(int)k]; }
        internal static string EndName(OutageEnd e) { return EndNames[(int)e]; }

        private static bool ParseKind(string s, out OutageKind k)
        {
            int i = Array.IndexOf(KindNames, s.ToLowerInvariant());
            k = i >= 0 ? (OutageKind)i : OutageKind.Internet;
            return i >= 0;
        }

        private static bool ParseEnd(string s, out OutageEnd e)
        {
            int i = Array.IndexOf(EndNames, s.ToLowerInvariant());
            e = i >= 0 ? (OutageEnd)i : OutageEnd.Recovered;
            return i >= 0;
        }
    }

    // What the notification rules look at (see Notifier), as the monitor has it at that moment.
    internal sealed class ConnReading
    {
        public bool Down;
        public OutageKind Kind;
        public DateTime DownSinceUtc;
        public int Periods;                 // outages that have ended so far: a new one, a new number
        public Outage LastPeriod;           // the last of them, whole, with how it ended
        public double RecentRttMs = -1;     // the internet target's median over its last replies; below 0: none
        public bool Failing;                // its latest pings went unanswered
        public string Target = "";
    }

    // Why the pings go slower than set (see ConnectionMonitor.Period).
    internal enum Frugal { None, Metered, Saver }

    // When each target is next pinged. Each has its own interval and keeps to it: the next ping is due
    // one interval after the last was due, not after it went, so a ping held up for a moment does not
    // shift the ones after it; only one more than an interval late starts afresh from now. No random
    // spread - the cadence is the one Settings says. Pure, so the tests can run it on a made-up clock.
    internal sealed class PingClock
    {
        private DateTime _routerDue = DateTime.MinValue, _inetDue = DateTime.MinValue;

        // The internet a second after the router at the start, so that the two seldom fall due together.
        public void Start(DateTime now)
        {
            _routerDue = now;
            _inetDue = now.AddSeconds(1);
        }

        // Which target to ping now - the one longer overdue, when both are - or null for none; its next
        // time is set. A target that cannot be pinged (no router known, no address for the internet
        // target) is not due, and is due at once when it can be.
        public PingTarget? Next(DateTime now, double routerSec, double inetSec, bool routerReady, bool inetReady)
        {
            bool r = routerReady && now >= _routerDue, i = inetReady && now >= _inetDue;
            if (!r && !i) return null;
            PingTarget t = r && (!i || _routerDue <= _inetDue) ? PingTarget.Router : PingTarget.Internet;
            if (t == PingTarget.Router) _routerDue = Advance(_routerDue, routerSec, now);
            else _inetDue = Advance(_inetDue, inetSec, now);
            return t;
        }

        private static DateTime Advance(DateTime due, double sec, DateTime now)
        {
            DateTime next = due.AddSeconds(sec);
            return next <= now ? now.AddSeconds(sec) : next;
        }
    }

    // Pings the router and an internet target and feeds the replies to a ConnJudge; looks at the
    // network now and then on a worker thread (see ConnEnv); writes the outages to the log.
    //
    // What is sent, where and how often - nothing else:
    //   - an ICMP echo request with Windows' own ping payload (32 bytes, as ping.exe sends), to the
    //     router (the gateway, on the local network) at most every 2 s, and to the internet target
    //     (1.1.1.1 unless chosen otherwise) every 5 s by default (Settings: 1 to 10 s). That is about
    //     2 MB a day of the internet connection at the default;
    //   - on a metered connection or with battery saver on, both at most every 10 s;
    //   - a target that has not answered a single ping on this network for 3 minutes (one that blocks
    //     pings) only once a minute, until it answers again;
    //   - nothing at all while the computer is offline, or for an IPv4 target on a network that only
    //     has IPv6;
    //   - a host name as the target is looked up with Windows' own resolver on a worker thread (at
    //     the start, every 5 minutes, and when the network changes or the target stops answering),
    //     and its address pinged.
    //
    // Everything but the network look and the name lookup runs on the UI thread: the pings are sent
    // from a timer on it and answered there too (Ping.SendAsync completes on the thread that started
    // it, through its message loop), and none of them waits for anything - a ping is a request Windows
    // answers later. One Ping, one ping at a time: a target whose turn comes while the last ping is
    // still out waits for the next tick.
    internal sealed class ConnectionMonitor : IDisposable
    {
        public const string DefaultTarget = "1.1.1.1";
        public const int MinIntervalSec = 1, MaxIntervalSec = 10;
        public const int RouterSec = 2;          // the router: at most this often (local, costs nothing)
        public const int FrugalSec = 10;         // metered or battery saver: at least this far apart
        public const int QuietSec = 60;          // a target that never answers here: once a minute...
        public const double QuietAfterSec = 180; // ...after 3 minutes of that
        private const int TickMs = 500;
        // The network is looked at this often anyway, and sooner when pings start to fail.
        private const double EnvEverySec = 10, EnvSoonSec = 2;
        // A host name is looked up again this often, and sooner (but not more often than the second)
        // when it stops answering.
        private const double ResolveEverySec = 300, ResolveSoonSec = 30;
        // A reply this much later than its timeout spent the time asleep, and says nothing.
        private const double LateSec = 5;
        private const int MedianOf = 5;

        private sealed class Token
        {
            public PingTarget Target;
            public DateTime SentUtc;
            public int Generation;
            public int TimeoutMs;
        }

        private readonly ConnJudge _judge = new ConnJudge();
        private readonly PingClock _clock = new PingClock();
        private readonly OutageLog _log;
        private readonly Token _routerToken = new Token(), _inetToken = new Token();
        private System.Windows.Forms.Timer _timer;
        private Ping _ping;
        private bool _on, _busy, _logOn = true, _wantWifi = true;
        private int _generation, _intervalSec = 5;
        private string _target = DefaultTarget;
        private bool _targetIsName;
        private volatile IPAddress[] _targetIps;       // the target's own address, or its name's (see Address)
        private volatile bool _resolveFailed;
        private DateTime _envAskedUtc = DateTime.MinValue, _resolveAskedUtc = DateTime.MinValue;
        private int _envBusy, _dnsBusy;
        private volatile NetEnv _env;
        private volatile bool _envFresh;
        private int _addressChanges, _addressSeen;
        private long _sent;

        public ConnectionMonitor() : this(OutageLog.DefaultPath()) { }

        public ConnectionMonitor(string logPath) { _log = new OutageLog(logPath); }

        public ConnJudge Judge { get { return _judge; } }
        public OutageLog Outages { get { return _log; } }
        public NetEnv Env { get { return _env; } }
        public bool On { get { return _on; } }
        public string Target { get { return _target; } }
        public long Sent { get { return _sent; } }
        // A host name that could not be looked up, with no earlier address to fall back on.
        public bool ResolveFailed { get { return _targetIsName && _resolveFailed && _targetIps == null; } }

        // The address to ping: an IPv4 one where the network has an IPv4 route (or before the first look),
        // else an IPv6 one; null while a name has not been looked up.
        internal static IPAddress Address(IPAddress[] all, NetEnv env)
        {
            if (all == null || all.Length == 0) return null;
            bool v4 = env == null || env.Ipv4;
            foreach (IPAddress a in all)
                if ((a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) == v4) return a;
            return all[0];
        }

        // The target can only be pinged over IPv4, and this network has IPv6 alone.
        public bool NoIpv4Route
        {
            get
            {
                NetEnv e = _env;
                IPAddress a = Address(_targetIps, e);
                return e != null && e.Online && !e.Ipv4 && a != null && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
            }
        }

        // Whether Windows refused part of the Wi-Fi details (location access off). Static because the
        // Settings dialog, which mentions it, has no monitor to ask.
        internal static volatile bool WifiDenied;

        // ---------- how often ----------

        // Why the pings go slower than set, if they do.
        public Frugal Frugal
        {
            get
            {
                NetEnv e = _env;
                if (e == null) return Frugal.None;
                return e.Saver ? Frugal.Saver : (e.Metered ? Frugal.Metered : Frugal.None);
            }
        }

        // A target that has not answered a single ping on this network for 3 minutes.
        public bool Quiet(PingTarget t, DateTime now)
        {
            PingSeries ps = t == PingTarget.Router ? _judge.Router : _judge.Internet;
            return !ps.Answered && ps.FirstAt != DateTime.MinValue && (now - ps.FirstAt).TotalSeconds >= QuietAfterSec;
        }

        // How far apart a target's pings are now, in seconds.
        public double Period(PingTarget t, DateTime now)
        {
            return Period(t, _intervalSec, Frugal != Frugal.None, Quiet(t, now));
        }

        internal static double Period(PingTarget t, int internetSec, bool frugal, bool quiet)
        {
            if (quiet) return QuietSec;
            double sec = t == PingTarget.Router ? Math.Min(RouterSec, internetSec) : internetSec;
            return frugal ? Math.Max(sec, FrugalSec) : sec;
        }

        // How long a ping may take: most of the shorter interval, at least 0.9 s and at most 2 s.
        private int TimeoutMs(DateTime now)
        {
            double shorter = Math.Min(Period(PingTarget.Router, now), Period(PingTarget.Internet, now));
            return (int)Math.Min(2000, Math.Max(900, shorter * 1000 - 500));
        }

        // ---------- on and off ----------

        public void Apply(bool on, string target, int intervalSec, bool logOn, bool wantWifi)
        {
            DateTime now = DateTime.UtcNow;
            intervalSec = Math.Max(MinIntervalSec, Math.Min(MaxIntervalSec, intervalSec));
            target = CleanTarget(target);
            bool newTarget = target != _target;
            if (newTarget || !_on) SetTarget(target);
            _intervalSec = intervalSec;
            _wantWifi = wantWifi;
            if (_logOn && !logOn) Drain(now);   // what has ended so far still goes in
            _logOn = logOn;
            if (on && !_on) Start(now);
            else if (!on && _on) Stop(now);
            else if (on && newTarget)
            {
                _generation++;
                _judge.NewTarget(now);
                AskResolve(now, true);
                AskEnv(now, true);
            }
        }

        private void SetTarget(string target)
        {
            _target = target;
            IPAddress ip;
            _targetIsName = !IPAddress.TryParse(target, out ip);
            _targetIps = _targetIsName ? null : new IPAddress[] { ip };
            _resolveFailed = false;
            _resolveAskedUtc = DateTime.MinValue;
        }

        private void Start(DateTime now)
        {
            _on = true;
            _generation++;
            _busy = false;
            _ping = new Ping();
            _ping.PingCompleted += OnCompleted;
            _judge.Start(now);
            _clock.Start(now);
            _envAskedUtc = DateTime.MinValue;
            AskEnv(now, false);
            AskResolve(now, true);
            try { NetworkChange.NetworkAddressChanged += OnAddressChanged; }
            catch (Exception ex) { Log.Write("connection: address changes", ex); }
            if (_timer == null)
            {
                _timer = new System.Windows.Forms.Timer();
                _timer.Interval = TickMs;
                // Nothing that goes wrong here may reach the message loop: the overlay would show an error.
                _timer.Tick += delegate
                {
                    try { Step(DateTime.UtcNow); }
                    catch (Exception ex) { Log.Write("connection: step", ex); }
                };
            }
            _timer.Start();
        }

        private void Stop(DateTime now)
        {
            _on = false;
            _generation++;
            if (_timer != null) _timer.Stop();
            try { NetworkChange.NetworkAddressChanged -= OnAddressChanged; } catch { }
            if (_ping != null)
            {
                // Not SendAsyncCancel: Windows has no way to cancel a ping, so that would hold the UI thread
                // until it came back. A Ping disposed while one is out puts itself away when it does, and
                // the answer goes nowhere.
                _ping.PingCompleted -= OnCompleted;
                try { _ping.Dispose(); } catch (Exception ex) { Log.Write("connection: ping put away", ex); }
                _ping = null;
            }
            _busy = false;
            _judge.Stop(now);
            Drain(now);
        }

        // Windows announces a changed address on any interface: a link went down or up, a VPN came or
        // went. A fresh look tells which.
        private void OnAddressChanged(object sender, EventArgs e) { Interlocked.Increment(ref _addressChanges); }

        // ---------- one tick ----------

        internal void Step(DateTime now)
        {
            if (!_on) return;
            _judge.RelabelSec = 2 * Period(PingTarget.Internet, now) + 2;
            _judge.Tick(now);
            int changes = Thread.VolatileRead(ref _addressChanges);
            if (changes != _addressSeen)
            {
                _addressSeen = changes;
                AskEnv(now, true);
                AskResolve(now, false);
            }
            TakeEnv(now);
            AskEnv(now, false);
            AskResolve(now, false);
            Send(now);
            Drain(now);
        }

        private void TakeEnv(DateTime now)
        {
            if (!_envFresh) return;
            _envFresh = false;
            NetEnv e = _env;
            if (e == null) return;
            WifiDenied = e.Wifi != null && e.Wifi.Denied;
            _judge.Network(now, e.NetworkId, e.Online, e.Router != null, e.Reach, e.Vpn);
        }

        private void AskEnv(DateTime now, bool soon)
        {
            double since = (now - _envAskedUtc).TotalSeconds;
            if (_envAskedUtc != DateTime.MinValue && since >= 0 && since < (soon ? EnvSoonSec : EnvEverySec)) return;
            if (Interlocked.CompareExchange(ref _envBusy, 1, 0) != 0) return;
            _envAskedUtc = now;
            IPAddress hint = Address(_targetIps, _env);
            bool wifi = _wantWifi;
            bool queued = false;
            try
            {
                queued = ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        // A look that failed is no news: the last one stands (it would otherwise read as offline).
                        NetEnv e = ConnEnv.Read(hint, wifi);
                        if (e != null) { _env = e; _envFresh = true; }
                    }
                    catch (Exception ex) { Log.Write("connection: network look", ex); }
                    finally { Interlocked.Exchange(ref _envBusy, 0); }
                });
            }
            finally { if (!queued) Interlocked.Exchange(ref _envBusy, 0); }
        }

        // A host name's address, on a worker thread: at the start (force), when none could be found yet
        // (every 30 s), every 5 minutes, and soon after it stops answering. The last good address stays
        // in use until a new one is found.
        private void AskResolve(DateTime now, bool force)
        {
            if (!_targetIsName) return;
            double since = (now - _resolveAskedUtc).TotalSeconds;
            bool due = force || _resolveAskedUtc == DateTime.MinValue || since < 0
                || since >= (_targetIps == null ? ResolveSoonSec : ResolveEverySec);
            if (!due) return;
            if (Interlocked.CompareExchange(ref _dnsBusy, 1, 0) != 0) return;
            _resolveAskedUtc = now;
            string name = _target;
            int generation = _generation;
            bool queued = false;
            try
            {
                queued = ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        IPAddress[] a = ConnEnv.Resolve(name);
                        if (generation != _generation || name != _target) return;   // the target changed meanwhile
                        if (a != null) { _targetIps = a; _resolveFailed = false; }
                        else _resolveFailed = true;
                    }
                    catch (Exception ex) { Log.Write("connection: resolving", ex); }
                    finally { Interlocked.Exchange(ref _dnsBusy, 0); }
                });
            }
            finally { if (!queued) Interlocked.Exchange(ref _dnsBusy, 0); }
        }

        // Nothing goes out while offline, or to an IPv4 target where there is no IPv4 route. Before the
        // first look at the network only the internet target is known.
        internal bool CanPing(NetEnv env, IPAddress inet, out bool router, out bool internet)
        {
            router = internet = false;
            if (_judge.Verdict == ConnVerdict.Offline) return false;
            if (env == null) { internet = inet != null; return internet; }
            router = env.Router != null;
            internet = inet != null && (env.Ipv4 || inet.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6);
            return router || internet;
        }

        private void Send(DateTime now)
        {
            if (_busy || _ping == null) return;   // the last one is still out: the next tick
            NetEnv env = _env;
            IPAddress inet = Address(_targetIps, env);
            bool routerReady, inetReady;
            if (!CanPing(env, inet, out routerReady, out inetReady)) return;
            PingTarget? next = _clock.Next(now, Period(PingTarget.Router, now), Period(PingTarget.Internet, now), routerReady, inetReady);
            if (!next.HasValue) return;
            PingTarget t = next.Value;
            Token tk = t == PingTarget.Router ? _routerToken : _inetToken;
            tk.Target = t;
            tk.SentUtc = now;
            tk.Generation = _generation;
            tk.TimeoutMs = TimeoutMs(now);
            try
            {
                _busy = true;
                // No buffer given: .NET then sends what ping.exe sends, 32 bytes of the alphabet.
                _ping.SendAsync(t == PingTarget.Router ? env.Router : inet, tk.TimeoutMs, tk);
                _sent++;
            }
            catch (Exception ex)
            {
                // Refused before it went (no ICMP at all, say): a ping without an answer all the same.
                _busy = false;
                Log.Write("connection: ping", ex);
                _judge.Sample(t, now, -1, now);
            }
        }

        private void OnCompleted(object sender, PingCompletedEventArgs e)
        {
            try
            {
                if (sender != _ping) return;   // a Ping since put away
                _busy = false;
                Token tk = e.UserState as Token;
                if (tk == null || tk.Generation != _generation || !_on) return;
                double rtt = -1;
                if (!e.Cancelled && e.Error == null && e.Reply != null && e.Reply.Status == IPStatus.Success)
                    rtt = e.Reply.RoundtripTime;
                Completed(tk.Target, tk.SentUtc, tk.TimeoutMs, rtt, DateTime.UtcNow);
            }
            catch (Exception ex) { Log.Write("connection: reply", ex); }
        }

        internal void Completed(PingTarget t, DateTime sentUtc, int timeoutMs, double rtt, DateTime now)
        {
            if ((now - sentUtc).TotalSeconds > timeoutMs / 1000.0 + LateSec) return;
            _judge.Sample(t, sentUtc, rtt, now);
            if (LossIsNews(t == PingTarget.Router ? _judge.Router : _judge.Internet, rtt))
            {
                AskEnv(now, true);
                if (t == PingTarget.Internet && (now - _resolveAskedUtc).TotalSeconds >= ResolveSoonSec) AskResolve(now, true);
            }
            Drain(now);
        }

        // The first loss of a run, from a target that has answered on this network: news, worth a fresh
        // look at the network (and the name) before calling it an outage. The losses after it in the
        // run, or from a target that never answers here, are not.
        internal static bool LossIsNews(PingSeries ps, double rtt)
        {
            return rtt < 0 && ps.RunLost == 1 && ps.Answered;
        }

        private void Drain(DateTime now)
        {
            List<Outage> ended = _judge.TakeEnded();
            if (ended == null || !_logOn) return;
            foreach (Outage o in ended) _log.Add(o, now);
        }

        // For the notification rules.
        public ConnReading Reading()
        {
            ConnReading r = new ConnReading();
            r.Down = _judge.Down;
            r.Kind = _judge.Kind;
            r.DownSinceUtc = _judge.DownSinceUtc;
            r.Periods = _judge.Periods;
            r.LastPeriod = _judge.LastPeriod;
            r.RecentRttMs = _judge.Internet.Median(MedianOf);
            r.Failing = _judge.Internet.RunLost > 0;
            r.Target = _target;
            return r;
        }

        // A target as typed: an IP address or a host name, trimmed; anything else (spaces, a URL, a
        // path) falls back to the default rather than being sent to the resolver. An IPv4 address has
        // to be written out in full: Windows would read "8.8" as 8.0.0.8, a stranger's address. Nor
        // anything that is no single host to ping - 0.0.0.0, a broadcast or multicast address. A host
        // name needs a dot: a single word would be asked of the local network (LLMNR, NetBIOS) as well.
        internal static string CleanTarget(string s)
        {
            string t = (s ?? "").Trim();
            if (t.Length == 0 || t.Length > 253) return DefaultTarget;
            IPAddress ip;
            if (t.IndexOf(':') >= 0)
            {
                if (!IPAddress.TryParse(t, out ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6
                    || ip.IsIPv6Multicast || ip.Equals(IPAddress.IPv6Any)) return DefaultTarget;
                return ip.ToString();
            }
            bool numeric = true;
            foreach (char c in t)
            {
                if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '-' || c == '.'))
                    return DefaultTarget;
                if (c != '.' && (c < '0' || c > '9')) numeric = false;
            }
            if (numeric)
            {
                string[] parts = t.Split('.');
                if (parts.Length != 4 || !IPAddress.TryParse(t, out ip)) return DefaultTarget;
                byte[] b = ip.GetAddressBytes();
                if (b[0] == 0 || b[0] >= 224) return DefaultTarget;   // "this network", multicast, reserved, broadcast
                return ip.ToString();
            }
            if (t.IndexOf('.') < 0 || t.StartsWith(".") || t.StartsWith("-") || t.EndsWith("-") || t.EndsWith(".")
                || t.Contains("..")) return DefaultTarget;
            return t.ToLowerInvariant();
        }

        public void Dispose()
        {
            if (_on) Stop(DateTime.UtcNow);
            if (_timer != null) { _timer.Dispose(); _timer = null; }
        }
    }
}
