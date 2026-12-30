using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace LoadView
{
    // AirPods and Beats (experimental, off by default). Apple's earbuds tell Windows nothing about their
    // battery, but they announce it to every iPhone nearby in a Bluetooth LE advertisement: Apple's
    // "proximity pairing" message (manufacturer data of company 0x004C, type 0x07) carries each bud's
    // and the case's level in steps of 10 %, which of them charge and which bud sits in an ear. This
    // listens for it - passive scanning: nothing is sent, nothing connects, nothing pairs - and puts it
    // on the paired AirPods' tile, under the name Windows knows them by.
    //
    // The format is the one AirPodsDesktop, OpenPods, LibrePods, CAPod, MagicPodsCore and furiousMAC's
    // continuity notes describe; where they disagree, the majority and their captured examples won.
    // Written anew from those descriptions, nothing copied.
    //
    // Whose AirPods? The advertisement comes from a random address that changes every few minutes and
    // its useful part is not signed, so anybody's AirPods of the same model look alike. A reading is
    // shown only when:
    //   * it is the model of Apple earbuds paired with this PC - their Device ID gives the model in the
    //     same numbers as the advertisement - Windows says they are connected now (so they are out of
    //     the case and close to this PC), and no other connected pair is of the same model (ticked on
    //     the Batteries page or not: its messages would look the same);
    //   * it was heard at least twice in one listening window, no weaker than -80 dBm, and it is not
    //     far from the level Windows itself knows for them, where it knows one;
    //   * it is what one pair says, as it says it: nothing is filled in from another message (two
    //     strangers each knowing one bud do not make a pair, a stranger's case level does not go on
    //     mine), and the case only when every message of that pair says the same;
    //   * with nothing shown yet: it is clearly the loudest of its model (8 dB ahead of any other), and
    //     the next window hears the same - someone walking past is heard once, not twice;
    //   * no other pair of its model about as loud (within 8 dB) in the window: two such pairs cannot
    //     be told apart from the broadcast at all - whichever moved, or was missed once, the other would
    //     take over the tile. So then nothing is shown, the reading shown goes too, and it stays so
    //     until five windows in a row hear one pair alone; then a first reading as above, which must
    //     also be near what was shown before (a battery drains some 10 % in a quarter of an hour) -
    //     the one heard alone may be the other pair, mine having gone quiet;
    //   * with a reading shown: it agrees with it (a battery moves 10 % at a time; more upwards while
    //     a bud charges), and of those that agree the closest to it; a new level only when the next
    //     window hears it too (a window that missed mine and heard a stranger's a step away must not
    //     put theirs on the tile). A louder one that does not agree gives no reading; if it stays
    //     clearly the loudest for three windows in a row, the reading shown is taken to have been
    //     someone else's and dropped, and the choice starts again.
    //   Anything else shows nothing rather than maybe a stranger's battery.
    // The address is never even read. During a window only the parsed levels of the paired model are
    // held, after it only the reading taken; nothing is logged or saved.
    //
    // What it costs: nothing at all until Apple earbuds paired with this PC are connected while their
    // tile is shown and the setting is on. Then one window of 3-15 s a minute, the first one at once,
    // on one watcher started and stopped; less often while windows hear nothing, or hear two pairs of
    // the model as loud (or hear it too thinly to take anything, with nothing shown). Windows itself
    // drops every advertisement that does not begin with Apple's proximity header, so LoadView hears
    // only those. No thread or timer of its own:
    // BatteryProvider's thread ticks it, Windows' watcher calls back on the thread pool, and the timing
    // runs on a monotonic clock, not the wall clock.
    internal sealed class AppleBattery : IDisposable
    {
        internal const int Apple = 0x004C;            // Apple's Bluetooth company ID (and Device ID vendor)
        internal const int MinRssi = -80;             // weaker: too far away to be the ones in your ears
        internal const int Margin = 8;                // dB the loudest must lead by when nothing else decides
        internal const int MinHeard = 2;              // times a candidate must be heard in one window
        internal const int WindowsSlack = 20;         // how far from Windows' own level the buds may be
        internal const int Contradictions = 3;        // windows in a row a louder disagreeing pair takes over
        private const int EnoughHeard = 3;            // ...and this many end a window early
        private const int MaxHeard = 256;             // per window; AirPods send a few a second
        private const long MinWindowMs = 3000, MaxWindowMs = 15000;
        private const long EveryMs = 60000;
        private const long ConfirmMs = 20000;         // a first reading's second window comes sooner
        private static readonly long[] QuietMs = { 60000, 120000, 300000 };   // after windows that heard nothing
        // After windows that heard two pairs of the model as loud (or too little to take anything, with
        // nothing shown): listening every minute for 15 s would change nothing, so less and less often.
        private static readonly long[] UndecidedMs = { 120000, 240000, 480000 };
        // Windows in a row that must hear one pair alone before anything is shown again after two as loud,
        // and how many more when the one heard alone is not near what was shown before.
        internal const int LatchClear = 5;
        private const int LatchAgain = 2;
        // How long two candidates a step apart, each heard from one bud, are taken for a relayed level.
        private const long RelayMs = 90000;
        private const long RetryMs = 300000;          // Bluetooth off, say
        private static readonly long[] BackoffMs = { 300000, 900000, 3600000, 14400000 };   // Start() failing
        // The buds are shown this long after the last window that heard them - one missed window - and
        // the case, which is heard only while a bud is in it, much longer, with its age.
        internal const long BudsHoldMs = 150000;
        internal const long CaseHoldMs = 3600000;
        internal const int CaseFreshMin = 2;
        // How far a reading may be from the last one and still "agree": 10 % within 5 minutes, 20 %
        // within 15; older than that, the last reading says nothing. A first reading waits this long
        // for the window that confirms it.
        private const long AgreeNearMs = 300000, AgreeFarMs = 900000, PendingMs = 180000;
        // How much further a bud on charge (then or now) may have risen and still agree: AirPods charge
        // some 10 % in a few minutes, and the windows that heard nothing in between are minutes too.
        internal const int ChargeRise = 20;

        // Apple's own service on AirPods (their accessory protocol), for "Report a device" only.
        internal static readonly Guid AapService = new Guid("74EC2172-0BAD-4D01-8F77-997B2BE0722A");

        internal enum Shape
        {
            Buds,           // two buds and a charging case
            BudsNoCase,     // two buds; no level for the case (Beats Solo Buds' case has no battery)
            Single          // headphones, or buds on a cord or neckband: one battery
        }

        internal sealed class Model
        {
            public readonly int Id;
            public readonly string Name;      // English, for "Report a device"; the tile shows the paired name
            public readonly Shape Shape;
            // Known from fewer than two of the references, or its layout from none: read the least that
            // can be wrong (no case level), and said so in the report.
            public readonly bool Unverified;
            public Model(int id, string name, Shape shape, bool unverified)
            {
                Id = id; Name = name; Shape = shape; Unverified = unverified;
            }
        }

        // The model numbers, as the advertisement and the Device ID give them. Every one is named by at
        // least two of the references; the last two only by two that are less sure of them.
        private static readonly Dictionary<int, Model> Models = BuildModels();

        private static Dictionary<int, Model> BuildModels()
        {
            Model[] all =
            {
                new Model(0x2002, "AirPods", Shape.Buds, false),
                new Model(0x200F, "AirPods (2nd generation)", Shape.Buds, false),
                new Model(0x2013, "AirPods (3rd generation)", Shape.Buds, false),
                new Model(0x2019, "AirPods 4", Shape.Buds, false),
                new Model(0x201B, "AirPods 4 (ANC)", Shape.Buds, false),
                new Model(0x2030, "AirPods 5 (wireless charging case)", Shape.Buds, false),
                new Model(0x2036, "AirPods 5", Shape.Buds, false),
                new Model(0x200E, "AirPods Pro", Shape.Buds, false),
                new Model(0x2014, "AirPods Pro (2nd generation)", Shape.Buds, false),
                new Model(0x2024, "AirPods Pro (2nd generation, USB-C)", Shape.Buds, false),
                new Model(0x2027, "AirPods Pro 3", Shape.Buds, false),
                new Model(0x200A, "AirPods Max", Shape.Single, false),
                new Model(0x201F, "AirPods Max (USB-C)", Shape.Single, false),
                new Model(0x202D, "AirPods Max 2", Shape.Single, false),
                new Model(0x2003, "Powerbeats3", Shape.Single, false),
                new Model(0x2005, "BeatsX", Shape.Single, false),
                new Model(0x2006, "Beats Solo3", Shape.Single, false),
                new Model(0x2009, "Beats Studio3", Shape.Single, false),
                new Model(0x200B, "Powerbeats Pro", Shape.Buds, false),
                new Model(0x200C, "Beats Solo Pro", Shape.Single, false),
                new Model(0x200D, "Powerbeats (4th generation)", Shape.Single, false),
                new Model(0x2010, "Beats Flex", Shape.Single, false),
                new Model(0x2011, "Beats Studio Buds", Shape.Buds, false),
                new Model(0x2012, "Beats Fit Pro", Shape.Buds, false),
                new Model(0x2016, "Beats Studio Buds +", Shape.Buds, false),
                new Model(0x2017, "Beats Studio Pro", Shape.Single, false),
                new Model(0x201D, "Powerbeats Pro 2", Shape.Buds, false),
                new Model(0x2025, "Beats Solo 4", Shape.Single, false),
                new Model(0x2026, "Beats Solo Buds", Shape.BudsNoCase, false),
                new Model(0x202F, "Powerbeats Fit", Shape.BudsNoCase, true),
                new Model(0x2038, "Beats 360", Shape.Single, true),
            };
            Dictionary<int, Model> d = new Dictionary<int, Model>();
            foreach (Model m in all) d[m.Id] = m;
            return d;
        }

        internal static Model ModelById(int id)
        {
            Model m;
            return Models.TryGetValue(id, out m) ? m : null;
        }

        // Apple earbuds LoadView knows, by the Device ID Windows has for the paired device (Bluetooth SIG
        // numbering, Apple, and the model: 0x2014 = AirPods Pro 2).
        internal static Model ModelOf(BluetoothBattery.BtDevice d)
        {
            if (d == null || !d.Root || d.DidVendor != Apple) return null;
            return ModelById(d.DidProduct);
        }

        // ---------- the message ----------

        // One advertisement, parsed: levels in %, null where the message says it does not know.
        internal sealed class Advert
        {
            public int Model;
            public int? Left, Right, Case, Single;
            public bool LeftCharging, RightCharging, CaseCharging, SingleCharging;
            public bool LeftInEar, RightInEar;
            public bool FromLeft;         // which bud sent it (its own level is first-hand, the other's relayed)
            public int Rssi;
        }

        // The manufacturer data after Apple's company ID: [0] 0x07 proximity pairing, [1] 0x19 = 25 bytes
        // follow, [2] 0x01, [3..4] the model (low byte first), [5] status, [6] the buds' levels, [7]
        // charging bits and the case's level, [8] lid, [9] colour, [10] connection, [11..26] encrypted.
        // Anything else - another Apple message, a pairing-mode or a clone's frame (other [1] or [2]) -
        // is not this.
        internal static bool IsProximity(byte[] d)
        {
            return d != null && d.Length >= 27 && d[0] == 0x07 && d[1] == 0x19 && d[2] == 0x01;
        }

        internal static int ModelIn(byte[] d) { return d[3] | (d[4] << 8); }

        // Null for anything that is not a proximity message of a model LoadView knows, or that knows no
        // level at all.
        internal static Advert Parse(byte[] d)
        {
            if (!IsProximity(d)) return null;
            Model m = ModelById(ModelIn(d));
            if (m == null) return null;
            Advert a = new Advert();
            a.Model = m.Id;
            int status = d[5], levels = d[6], flags = d[7];
            if (m.Shape == Shape.Single)
            {
                // One battery: the sender's own level and charging bit, whichever side it calls itself.
                a.Single = Level(levels & 0x0F);
                a.SingleCharging = (flags & 0x10) != 0;
                return a.Single.HasValue ? a : null;
            }
            // Each bud sends its own level in the low half and the other bud's in the high half, and
            // its own charging bit first: status bit 5 says whether the sender is the left one.
            bool leftSends = (status & 0x20) != 0;
            a.FromLeft = leftSends;
            int own = levels & 0x0F, other = levels >> 4;
            a.Left = Level(leftSends ? own : other);
            a.Right = Level(leftSends ? other : own);
            a.LeftCharging = (flags & (leftSends ? 0x10 : 0x20)) != 0;
            a.RightCharging = (flags & (leftSends ? 0x20 : 0x10)) != 0;
            if (m.Shape == Shape.Buds)
            {
                a.Case = Level(flags & 0x0F);
                a.CaseCharging = (flags & 0x40) != 0;
            }
            // In the ear: bit 1 for the sender, bit 3 for the other bud - turned round once more while
            // the sender sits in the case (bit 6). Nothing shows it yet: read and kept tested so that the
            // message is understood whole, should a later version show which bud is in an ear.
            bool swap = !leftSends ^ ((status & 0x40) != 0);
            a.LeftInEar = (status & (swap ? 0x08 : 0x02)) != 0;
            a.RightInEar = (status & (swap ? 0x02 : 0x08)) != 0;
            return a.Left.HasValue || a.Right.HasValue ? a : null;
        }

        // 0..10 are tens of per cent; 15 means not known (that bud is away); 11..14 mean nothing sure.
        private static int? Level(int nibble) { return nibble <= 10 ? nibble * 10 : (int?)null; }

        // ---------- choosing ----------

        // Advertisements that come from one pair, as far as can be told: the same buds (or the one
        // battery), known or not, as the message that began it says them. A message that knows one bud
        // only may join a whole pair it fits, adding to how often and how loud it was heard but nothing
        // to its levels. Nothing is filled in from another message: a stranger's message must not lend
        // my pair a level it did not send.
        internal sealed class Candidate
        {
            public int? Left, Right, Case, Single;
            public bool LeftCharging, RightCharging, CaseCharging, SingleCharging;
            public int Heard;
            public long RssiSum;
            public bool SentLeft, SentRight;      // heard from the left bud, from the right one
            // The first and last of its messages from each bud, in the order the window heard them.
            public int FirstLeft = int.MaxValue, LastLeft = -1, FirstRight = int.MaxValue, LastRight = -1;
            private int? _case;
            private bool _caseCharging, _caseMixed;
            public int Rssi { get { return Heard == 0 ? -127 : (int)Math.Round((double)RssiSum / Heard); } }

            // The same buds as this candidate's, unknown ones included.
            public bool Same(Advert a) { return Left == a.Left && Right == a.Right && Single == a.Single; }

            // A message knowing less than this whole pair, and the same where it knows.
            public bool Fits(Advert a)
            {
                return In(Left, a.Left) && In(Right, a.Right) && In(Single, a.Single);
            }

            private static bool In(int? mine, int? theirs) { return !theirs.HasValue || mine == theirs; }

            // The levels and charging come from the message that began it (the strongest); the case only
            // when every message says the same - one that does not know it, or knows another, is no
            // agreement (a stranger's message that fits my buds must not give my case its level).
            public void Add(Advert a) { Add(a, 0); }

            public void Add(Advert a, int order)
            {
                if (Heard == 0)
                {
                    Left = a.Left; Right = a.Right; Single = a.Single;
                    LeftCharging = a.LeftCharging; RightCharging = a.RightCharging; SingleCharging = a.SingleCharging;
                    _case = a.Case;
                    _caseCharging = a.CaseCharging;
                }
                else if (a.Case != _case) _caseMixed = true;
                if (a.FromLeft)
                {
                    SentLeft = true;
                    FirstLeft = Math.Min(FirstLeft, order);
                    LastLeft = Math.Max(LastLeft, order);
                }
                else
                {
                    SentRight = true;
                    FirstRight = Math.Min(FirstRight, order);
                    LastRight = Math.Max(LastRight, order);
                }
                Case = _caseMixed ? null : _case;
                CaseCharging = !_caseMixed && _case.HasValue && _caseCharging;
                Heard++;
                RssiSum += a.Rssi;
            }
        }

        // Both buds known, or the one battery.
        private static bool Whole(Advert a) { return a.Single.HasValue || (a.Left.HasValue && a.Right.HasValue); }

        // This window's advertisements of one model, gathered into candidates, loudest first.
        internal static List<Candidate> Group(List<Advert> heard, int model)
        {
            List<Advert> mine = new List<Advert>();
            foreach (Advert a in heard) if (a.Model == model && a.Rssi >= MinRssi && a.Rssi < 0) mine.Add(a);
            // Loudest first, so that a pair's own advertisements gather round its loudest; in the order
            // heard between equals (List.Sort is not stable).
            int[] order = new int[mine.Count];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, delegate(int x, int y)
            {
                int c = mine[y].Rssi.CompareTo(mine[x].Rssi);
                return c != 0 ? c : x.CompareTo(y);
            });
            List<Candidate> whole = new List<Candidate>(), part = new List<Candidate>();
            // The whole messages first: each pair as it says itself.
            foreach (int i in order)
            {
                if (!Whole(mine[i])) continue;
                Candidate into = whole.Find(delegate(Candidate c) { return c.Same(mine[i]); });
                if (into == null) { into = new Candidate(); whole.Add(into); }
                into.Add(mine[i], i);
            }
            // Then those that know one bud: with the loudest whole pair they fit, or among themselves as
            // they are - two that know different buds are two candidates, not one pair.
            foreach (int i in order)
            {
                if (Whole(mine[i])) continue;
                Candidate into = whole.Find(delegate(Candidate c) { return c.Fits(mine[i]); });
                if (into == null) into = part.Find(delegate(Candidate c) { return c.Same(mine[i]); });
                if (into == null) { into = new Candidate(); part.Add(into); }
                into.Add(mine[i], i);
            }
            whole.AddRange(part);
            return Loudest(whole);
        }

        // One pair can say two levels in one window: when a bud's level changes, its own messages switch
        // from the old level to the new one, and the other bud, which relays it, may keep the old one for
        // a few messages more. Two candidates one step apart on one bud are then one pair, the later the
        // fresh one - if the one with the new level was heard from the bud whose level it is, and the
        // other's messages from each bud all came before its messages from that bud (a stranger's pair
        // is heard all through the window, mixed in with mine). At most one step on one bud.
        // Verified: the fresh one was heard from both buds, after the old from each. Otherwise (each heard
        // from one bud only, the old from the relaying one) nothing shows the order, and a stranger heard
        // from one bud a step from mine looks the same: then it is taken as one pair only for RelayMs
        // from when it was first heard so, and what it leaves can wait to be confirmed but confirm nothing.
        // notAgain: such pairs and when first heard, from the windows before (updated with this one's).
        internal static List<Candidate> Fresh(List<Candidate> list)
        {
            List<Candidate> unverified;
            return Fresh(list, null, 0, out unverified);
        }

        internal static List<Candidate> Fresh(List<Candidate> list, Dictionary<string, long> notAgain, long now,
            out List<Candidate> unverified)
        {
            unverified = new List<Candidate>();
            List<Candidate> stale = new List<Candidate>();
            Dictionary<string, long> seen = new Dictionary<string, long>();
            for (int i = 0; i < list.Count; i++)
                for (int j = 0; j < list.Count; j++)
                {
                    bool verified;
                    if (i == j || !StaleOf(list[i], list[j], out verified)) continue;
                    if (!verified)
                    {
                        string key = Levels(list[i]) + ">" + Levels(list[j]);
                        long first;
                        if (notAgain == null || !notAgain.TryGetValue(key, out first)) first = now;
                        seen[key] = first;
                        if (now - first > RelayMs) continue;   // heard so window after window: two pairs
                        if (!unverified.Contains(list[j])) unverified.Add(list[j]);
                    }
                    if (!stale.Contains(list[i])) stale.Add(list[i]);
                }
            if (notAgain != null)
            {
                notAgain.Clear();
                foreach (KeyValuePair<string, long> e in seen) notAgain[e.Key] = e.Value;
            }
            if (stale.Count == 0) return list;
            List<Candidate> rest = new List<Candidate>(list);
            foreach (Candidate c in stale) rest.Remove(c);
            unverified.RemoveAll(delegate(Candidate c) { return stale.Contains(c); });
            return rest;
        }

        private static string Levels(Candidate c) { return c.Left + "/" + c.Right; }

        // Whether x is y's pair saying the old level.
        private static bool StaleOf(Candidate x, Candidate y, out bool verified)
        {
            verified = false;
            if (!x.Left.HasValue || !x.Right.HasValue || !y.Left.HasValue || !y.Right.HasValue) return false;
            if (Math.Abs(x.Rssi - y.Rssi) >= Margin) return false;
            bool right;   // the bud whose level differs
            if (x.Left == y.Left && Math.Abs(x.Right.Value - y.Right.Value) == 10) right = true;
            else if (x.Right == y.Right && Math.Abs(x.Left.Value - y.Left.Value) == 10) right = false;
            else return false;
            // The new level from that bud itself, and none of the old one from it after that.
            if (right ? !y.SentRight : !y.SentLeft) return false;
            if (right ? x.LastRight > y.FirstRight : x.LastLeft > y.FirstLeft) return false;
            // The other bud relays it: its old-level messages before its new-level ones, if it sent both.
            if (right ? (y.SentLeft && x.LastLeft > y.FirstLeft) : (y.SentRight && x.LastRight > y.FirstRight)) return false;
            verified = y.SentLeft && y.SentRight;
            return true;
        }

        // Pairs of the model about as loud as the loudest: how many of those heard twice or more (and not
        // far from Windows' own level), and whether that one is alone - nothing else within 8 dB heard
        // even once.
        internal static int Rivals(List<Candidate> candidates, int windows, out bool alone)
        {
            List<Candidate> ok = new List<Candidate>();
            foreach (Candidate c in candidates) if (c.Heard >= MinHeard && NearWindows(c, windows)) ok.Add(c);
            alone = false;
            if (ok.Count == 0) return 0;
            ok = Loudest(ok);
            int n = 0;
            foreach (Candidate c in ok) if (c.Rssi > ok[0].Rssi - Margin) n++;
            if (n == 1)
            {
                alone = true;
                foreach (Candidate c in candidates) if (c != ok[0] && c.Rssi > ok[0].Rssi - Margin) alone = false;
            }
            return n;
        }

        private static List<Candidate> Loudest(List<Candidate> list)
        {
            int[] order = new int[list.Count];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, delegate(int x, int y)
            {
                int c = list[y].Rssi.CompareTo(list[x].Rssi);
                return c != 0 ? c : x.CompareTo(y);
            });
            List<Candidate> sorted = new List<Candidate>();
            foreach (int i in order) sorted.Add(list[i]);
            return sorted;
        }

        // The reading of one window, or null when nothing can be said; verdict says why, in English, for
        // "Report a device". last: the reading shown, if recent enough to compare with. windows: the
        // level Windows itself has for the device, -1 when it has none. contradicted: a pair that does
        // not agree with the last reading was clearly the loudest.
        internal static Candidate Choose(List<Candidate> candidates, Candidate last, int tolerance, int windows,
            out string verdict, out bool contradicted)
        {
            contradicted = false;
            List<Candidate> ok = new List<Candidate>();
            bool unlike = false;
            foreach (Candidate c in candidates)
            {
                if (c.Heard < MinHeard) continue;
                if (!NearWindows(c, windows)) { unlike = true; continue; }
                ok.Add(c);
            }
            if (ok.Count == 0)
            {
                verdict = candidates.Count == 0 ? "not heard" : unlike ? "not the level Windows has for it" : "heard only once";
                return null;
            }
            ok = Loudest(ok);
            Candidate best = ok[0];
            // Those about as loud as the loudest: the only ones agreeing with the last reading may choose
            // between. A quieter one that agrees does not beat a clearly louder one that does not.
            List<Candidate> close = new List<Candidate>();
            foreach (Candidate c in ok) if (c.Rssi > best.Rssi - Margin) close.Add(c);
            if (last == null)
            {
                if (close.Count > 1) { verdict = "two too close to call"; return null; }
                verdict = ok.Count == 1 ? "taken" : "taken: clearly the loudest";
                return best;
            }
            // Of those that agree, the closest to the reading shown - not the loudest: a stranger's pair as
            // loud as mine and one step away would otherwise become the reading, and the next window's
            // step away from that, and so lead the tile down its own battery. Two as close: no telling.
            Candidate pick = null;
            int nearest = int.MaxValue;
            bool tie = false;
            foreach (Candidate c in close)
            {
                if (!Agrees(c, last, tolerance)) continue;
                int d = Distance(c, last);
                if (d < nearest) { pick = c; nearest = d; tie = false; }
                else if (d == nearest) tie = true;
            }
            if (pick != null && !tie) { verdict = "taken: agrees with the last reading"; return pick; }
            if (pick != null) { verdict = "two agree with the last reading as well"; return null; }
            verdict = "disagrees with the last reading";
            contradicted = close.Count == 1;
            return null;
        }

        // Within the tolerance on every bud both know, and on at least one. The case does not count: it
        // is known only now and then. A bud on charge, then or now, may also have risen by ChargeRise
        // more. With no last reading nothing agrees.
        internal static bool Agrees(Candidate c, Candidate last, int tolerance)
        {
            if (last == null) return false;
            int known = 0;
            if (!Near(c.Left, last.Left, c.LeftCharging || last.LeftCharging, tolerance, ref known)
                || !Near(c.Right, last.Right, c.RightCharging || last.RightCharging, tolerance, ref known)
                || !Near(c.Single, last.Single, c.SingleCharging || last.SingleCharging, tolerance, ref known)) return false;
            return known > 0;
        }

        private static bool Near(int? now, int? was, bool charging, int tolerance, ref int known)
        {
            if (!now.HasValue || !was.HasValue) return true;
            known++;
            int d = now.Value - was.Value;
            return Math.Abs(d) <= tolerance || (charging && d > 0 && d <= tolerance + ChargeRise);
        }

        // How far a candidate is from the last reading, over the buds the last reading knows: the
        // difference where both know a level, half a step where the candidate does not know it (so that
        // the whole pair that matches comes before one that knows a single bud).
        internal static int Distance(Candidate c, Candidate last)
        {
            int d = 0;
            d += Gap(c.Left, last.Left);
            d += Gap(c.Right, last.Right);
            d += Gap(c.Single, last.Single);
            return d;
        }

        private static int Gap(int? now, int? was)
        {
            if (!was.HasValue) return 0;
            return now.HasValue ? Math.Abs(now.Value - was.Value) : 5;
        }

        // Windows' own level for AirPods (the hands-free profile's, in tens too) is one number for both
        // buds - which one, or what mixture, is not documented - so the buds must span it give or take
        // WindowsSlack: from the weaker bud less 20 to the stronger plus 20.
        internal static bool NearWindows(Candidate c, int windows)
        {
            if (windows < 0) return true;
            int lo = 101, hi = -1;
            foreach (int? v in new int?[] { c.Left, c.Right, c.Single })
                if (v.HasValue) { lo = Math.Min(lo, v.Value); hi = Math.Max(hi, v.Value); }
            if (hi < 0) return false;
            return windows >= lo - WindowsSlack && windows <= hi + WindowsSlack;
        }

        // ---------- the paired devices and the listening ----------

        private sealed class Target
        {
            public Model Model;
            public bool Connected, Shown;         // connected now; its tile not unticked
            public int Windows = -1;              // Windows' own level, -1 none
            public Candidate Last;                // the reading shown
            public long LastMs;
            public Candidate Pending;             // a first reading, waiting for the window that confirms it
            public long PendingMs;
            public int Contradicted;              // windows in a row a louder pair disagreed
            public bool Latched;                  // two pairs of the model as loud were heard: nothing shown
            public int Clean;                     // ...and since then, windows in a row hearing one alone
            public Candidate Before;              // ...and what was shown before them, if anything
            public long BeforeMs;
            public Candidate Change;              // a new level, waiting for the window that confirms it
            public long ChangeMs;
            // Candidates taken for a relayed level without the order to show it, and since when.
            public Dictionary<string, long> Merged = new Dictionary<string, long>();
            public int? Case;                     // the case, kept longer than the buds
            public bool CaseCharging;
            public long CaseMs;
            // The last window, for "Report a device".
            public string Verdict;
            public int HeardModel, Loudest;
            public long WindowMs;
            public double WindowSec;
        }

        private readonly object _lock = new object();
        private readonly Dictionary<Guid, Target> _targets = new Dictionary<Guid, Target>();
        private readonly HashSet<int> _models = new HashSet<int>();   // listened for: one connected, shown target each
        private readonly List<Advert> _heard = new List<Advert>();     // this window's, of those models only
        private int _heardOther;                  // proximity messages of other models: counted, not kept
        private int _heardOtherLast;
        private bool _listening;                  // a window is open: OnAdvert keeps what it hears
        private IAdvertSource _source;            // one watcher, started and stopped for each window
        // What listens: null for Windows' watcher (AppleScanner); the tests put a stand-in here, and a
        // clock of their own.
        internal Func<Action<byte[], int>, IAdvertSource> Open;
        internal Func<long> Clock;
        private long _windowStart, _next;
        private int _quiet;                       // windows in a row that heard none of the paired models
        private int _undecided;                   // windows in a row that heard them but took no reading
        private int _failures;                    // Start() failing in a row
        private bool _enabled, _disposed;
        private string _stopped;                  // why it will not listen again in this session
        private string _problem;                  // why the last window could not listen, for the report
        // The kinds of failure written to the log already: each once a session, not again every time it
        // comes back (two kinds taking turns included).
        private readonly HashSet<string> _logged = new HashSet<string>();

        // Milliseconds of a clock that only moves forward (not the wall clock, which can be set back).
        private long Now()
        {
            if (Clock != null) return Clock();
            return Stopwatch.GetTimestamp() / Math.Max(1, Stopwatch.Frequency / 1000);
        }

        // From each pass over the devices (BatteryProvider's thread): who is paired and connected now.
        // chosen: the Batteries page's tiles (empty: every one). Not enabled, or no devices: stop listening
        // and forget everything.
        public void Update(List<BluetoothBattery.BtDevice> devices, bool enabled) { Update(devices, enabled, null); }

        public void Update(List<BluetoothBattery.BtDevice> devices, bool enabled, IList<string> chosen)
        {
            IAdvertSource stop = null;
            lock (_lock)
            {
                long now = Now();
                _enabled = enabled && devices != null && !_disposed;
                if (!_enabled)
                {
                    _targets.Clear();
                    _models.Clear();
                }
                else
                {
                    HashSet<Guid> seen = new HashSet<Guid>();
                    foreach (BluetoothBattery.BtDevice d in devices)
                    {
                        Model m = ModelOf(d);
                        if (m == null) continue;
                        seen.Add(d.Container);
                        Target t;
                        if (!_targets.TryGetValue(d.Container, out t)) { t = new Target(); _targets[d.Container] = t; }
                        t.Model = m;
                        t.Shown = chosen == null || chosen.Count == 0 || chosen.Contains("bt:" + d.Container.ToString("D"));
                        t.Windows = d.Battery >= 0 && d.Battery <= 100 ? d.Battery : -1;
                        // Only when Windows says so: an unknown state is not "connected".
                        bool connected = d.ConnectedKnown && d.Connected;
                        if (connected && !t.Connected)
                        {
                            // Just connected (or first seen): listen at once.
                            _next = now;
                            _quiet = 0;
                            _undecided = 0;
                        }
                        if (!connected)
                        {
                            Forget(t);               // back in the case: the next time is another story
                            t.Latched = false;
                            t.Clean = 0;
                            t.Before = null;
                            t.Merged.Clear();
                        }
                        t.Connected = connected;
                    }
                    List<Guid> gone = new List<Guid>();
                    foreach (Guid g in _targets.Keys) if (!seen.Contains(g)) gone.Add(g);
                    foreach (Guid g in gone) _targets.Remove(g);
                    _models.Clear();
                    foreach (Target t in _targets.Values)
                    {
                        if (!Listened(t)) continue;
                        if (Twin(t))
                        {
                            // Another pair of this model connected: whose message is whose cannot be told
                            // from now on, so what is shown goes now, not when it ages out.
                            Forget(t);
                            continue;
                        }
                        _models.Add(t.Model.Id);
                    }
                }
                if (_models.Count == 0 && _source != null)
                {
                    // Nothing to listen for: the watcher goes, not only the window.
                    stop = _source;
                    _source = null;
                    _listening = false;
                    _heard.Clear();
                }
            }
            if (stop != null) stop.Dispose();
        }

        private static void Forget(Target t)
        {
            t.Last = null;
            t.Pending = null;
            t.Change = null;
            t.Case = null;
            t.Contradicted = 0;
        }

        private static bool Listened(Target t) { return t.Connected && t.Shown; }

        // Another connected pair of the same model, its tile ticked or not: whose advertisement is whose
        // cannot be told.
        private bool Twin(Target t)
        {
            foreach (Target o in _targets.Values)
                if (o != t && o.Connected && o.Model.Id == t.Model.Id) return true;
            return false;
        }

        // Every few seconds from BatteryProvider's thread: opens and closes the listening windows. True
        // when the reading shown changed.
        public bool Tick()
        {
            long now = Now();
            IAdvertSource src;
            bool open0;
            lock (_lock) { src = _source; open0 = _listening; }
            // Asked outside the lock: it is a call into Windows, whose callbacks take the lock.
            string problem = src != null && open0 ? src.Problem : null;
            IAdvertSource stop = null, drop = null;
            bool start = false, changed = false;
            lock (_lock)
            {
                if (_disposed) return false;
                bool wanted = _enabled && _stopped == null && _models.Count > 0;
                if (_listening && _source == src)
                {
                    long open = now - _windowStart;
                    // Far longer than a window: the PC slept (or stalled) in the middle of one.
                    bool spanned = open < 0 || open > 2 * MaxWindowMs;
                    if (!wanted || problem != null || spanned || open >= MaxWindowMs || (open >= MinWindowMs && Enough(now)))
                    {
                        _listening = false;
                        stop = src;
                        if (problem != null) { Failed(problem, false, now); drop = src; _source = null; _heard.Clear(); }
                        else if (spanned) { _next = now; _heard.Clear(); }   // what it heard is old: again at once
                        else if (wanted) changed = Decide(now, open);
                        else _heard.Clear();
                    }
                }
                else if (!_listening && wanted && now >= _next)
                {
                    start = true;
                    _listening = true;
                    _heard.Clear();
                    _heardOther = 0;
                    _windowStart = now;
                }
            }
            // Outside the lock: calls into Windows, whose callbacks take it.
            if (stop != null) try { stop.Stop(); } catch (Exception) { }
            if (drop != null) drop.Dispose();
            if (start) Begin(now);
            return changed;
        }

        // Starts the window Tick has opened: on the watcher it already has, or a new one.
        private void Begin(long now)
        {
            IAdvertSource s;
            lock (_lock) s = _source;
            bool made = false;
            Exception failure = null;
            try
            {
                if (s == null) { s = Listen(); made = true; }
                s.Start();
            }
            catch (Exception ex) { failure = ex; }
            bool keep = false;
            lock (_lock)
            {
                if (failure == null && _listening && !_disposed)
                {
                    _source = s;
                    _problem = null;
                    _failures = 0;
                    keep = true;
                }
                else
                {
                    _listening = false;
                    if (failure != null) Failed(failure.GetType().Name, true, now, failure);
                    if (_source == s) _source = null;
                }
            }
            if (!keep && s != null && (made || failure != null)) s.Dispose();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private IAdvertSource Listen() { return Open != null ? Open(OnAdvert) : new AppleScanner(OnAdvert); }

        // Why a window could not listen, and when to try again (under the lock): not again in this
        // session when Windows says it never will (Bluetooth scanning turned off by policy or by the
        // user, no consent, not supported) or the watcher cannot exist here; later and later when
        // starting it fails; in 5 minutes when the radio is just off. Logged once per kind of failure.
        private void Failed(string problem, bool thrown, long now, Exception ex = null)
        {
            _problem = problem;
            bool never = problem == "DisabledByPolicy" || problem == "DisabledByUser" || problem == "ConsentRequired"
                || problem == "NotSupported" || problem == "TransportNotSupported"
                || ex is UnauthorizedAccessException || ex is TypeLoadException || ex is System.IO.FileNotFoundException
                || ex is MissingMethodException || ex is NotSupportedException || ex is InvalidCastException;
            if (never) _stopped = problem;
            else if (thrown)
            {
                _next = now + BackoffMs[Math.Min(_failures, BackoffMs.Length - 1)];
                _failures++;
            }
            else _next = now + RetryMs;
            if (_logged.Add(problem))
            {
                Log.Write("airpods: cannot listen (" + problem + ")" + (never ? ", not again in this session" : ""));
            }
        }

        // From Windows' watcher, on a thread-pool thread: the manufacturer data of one advertisement
        // Windows let through (its filter wants Apple's proximity header).
        private void OnAdvert(byte[] data, int rssi)
        {
            if (!IsProximity(data)) return;
            int model = ModelIn(data);
            lock (_lock)
            {
                if (!_listening) return;
                if (!_models.Contains(model)) { _heardOther++; return; }
                if (_heard.Count >= MaxHeard) return;
            }
            Advert a = Parse(data);
            if (a == null) return;
            a.Rssi = rssi;
            lock (_lock) if (_listening && _heard.Count < MaxHeard) _heard.Add(a);
        }

        // Whether every target listened for already has a clear reading of at least EnoughHeard.
        // A window ends before its 15 s only when it can no longer change anything: one pair alone (no
        // other of the model within 8 dB heard even once), heard EnoughHeard times, saying what is shown
        // or waiting to be confirmed - or a first reading. A new level gets the whole window, in which
        // another pair about as loud would be heard too; and so do the windows after two as loud.
        private bool Enough(long now)
        {
            foreach (Target t in _targets.Values)
            {
                if (!_models.Contains(t.Model.Id) || !Listened(t)) continue;
                if (t.Latched) return false;
                List<Candidate> unverified;
                List<Candidate> cands = Fresh(Group(_heard, t.Model.Id), new Dictionary<string, long>(t.Merged), now, out unverified);
                bool alone;
                if (Rivals(cands, t.Windows, out alone) != 1 || !alone) return false;
                Candidate last = Recent(t, now);
                string verdict;
                bool contradicted;
                Candidate c = Choose(cands, last, Tolerance(t, now), t.Windows, out verdict, out contradicted);
                if (c == null || c.Heard < EnoughHeard || unverified.Contains(c)) return false;
                Candidate was = t.Change != null && now - t.ChangeMs <= PendingMs ? t.Change
                    : last ?? (t.Pending != null && now - t.PendingMs <= PendingMs ? t.Pending : null);
                if (was != null && !SameLevels(c, was)) return false;
            }
            return true;
        }

        private static bool SameLevels(Candidate a, Candidate b) { return Distance(a, b) == 0 && Distance(b, a) == 0; }

        // How far the first reading after two pairs as loud may be from what was shown before them: a
        // step, and a step more for every quarter of an hour since (a battery drains, and may charge).
        private static int Drift(long ageMs) { return (int)Math.Min(100, 10 + 10 * Math.Max(0, ageMs) / 900000); }

        private static Candidate Recent(Target t, long now)
        {
            return t.Last != null && now - t.LastMs <= AgreeFarMs ? t.Last : null;
        }

        private static int Tolerance(Target t, long now) { return now - t.LastMs <= AgreeNearMs ? 10 : 20; }

        // The end of a window: a reading for each target listened for, or the old one left to age.
        private bool Decide(long now, long open)
        {
            // steady: a reading taken, kept or worked towards - the next window in a minute (20 s to
            // confirm a first one); otherwise, after two pairs as loud or too little heard with nothing
            // shown, less and less often.
            bool changed = false, any = false, pending = false, steady = false;
            foreach (Target t in _targets.Values)
            {
                if (!Listened(t)) continue;
                string before = Signature(t, now);
                t.WindowMs = now;
                t.WindowSec = open / 1000.0;
                if (Twin(t))
                {
                    // Two connected pairs of one model: no telling whose advertisement is whose.
                    Forget(t);
                    t.Verdict = "two paired devices of this model connected: nothing shown";
                    t.HeardModel = 0;
                    if (Signature(t, now) != before) changed = true;
                    continue;
                }
                int count = 0, loudest = -127;
                foreach (Advert a in _heard)
                    if (a.Model == t.Model.Id) { count++; loudest = Math.Max(loudest, a.Rssi); }
                t.HeardModel = count;
                t.Loudest = loudest;
                if (count > 0) any = true;
                bool shown = Recent(t, now) != null;
                List<Candidate> unverified;
                Dictionary<string, long> merged = new Dictionary<string, long>(t.Merged);
                List<Candidate> cands = Fresh(Group(_heard, t.Model.Id), merged, now, out unverified);
                if (count > 0) t.Merged = merged;
                bool alone;
                int rivals = Rivals(cands, t.Windows, out alone);
                string verdict;
                if (rivals >= 2)
                {
                    // Two pairs of this model about as loud: the broadcast cannot tell them apart. Whichever
                    // is mine, the other would take the tile the moment mine moved or went unheard once.
                    if (shown) { t.Before = t.Last; t.BeforeMs = t.LastMs; }
                    Forget(t);
                    t.Latched = true;
                    t.Clean = 0;
                    t.Verdict = rivals + " pairs of this model as loud: nothing shown until one is heard alone";
                    if (Signature(t, now) != before) changed = true;
                    continue;
                }
                bool released = false;
                if (t.Latched)
                {
                    if (rivals == 1 && alone) t.Clean++;
                    if (t.Clean < LatchClear)
                    {
                        t.Verdict = "after two pairs as loud: " + t.Clean.ToString(CultureInfo.InvariantCulture) + " of "
                            + LatchClear.ToString(CultureInfo.InvariantCulture) + " windows with one alone";
                        if (rivals == 1 && alone) steady = true;
                        if (Signature(t, now) != before) changed = true;
                        continue;
                    }
                    t.Latched = false;     // one alone, window after window: a first reading, as at the start
                    t.Clean = 0;
                    released = true;
                }
                Candidate last = Recent(t, now);
                bool contradicted;
                Candidate pick = Choose(cands, last, Tolerance(t, now), t.Windows, out verdict, out contradicted);
                if (pick != null && released && t.Before != null && !Agrees(pick, t.Before, Drift(now - t.BeforeMs)))
                {
                    // Not near what was shown before the two were as loud: the one heard alone may be the
                    // other pair, mine having gone quiet. More windows, and by then more drift allowed.
                    t.Latched = true;
                    t.Clean = LatchClear - LatchAgain;
                    t.Verdict = "after two pairs as loud: the one heard alone is far from what was shown before, "
                        + LatchAgain.ToString(CultureInfo.InvariantCulture) + " more windows";
                    steady = true;
                    if (Signature(t, now) != before) changed = true;
                    continue;
                }
                // Left by a relayed level taken as one pair without the order to show it: it may wait to be
                // confirmed, but confirms nothing.
                bool unsure = pick != null && unverified.Contains(pick);
                if (pick != null && last == null)
                {
                    // A first reading is shown only when the next window hears the same: someone walking
                    // past is heard in one window, not in two.
                    if (!unsure && t.Pending != null && now - t.PendingMs <= PendingMs && Agrees(pick, t.Pending, 10))
                    {
                        verdict += ", confirmed";
                        t.Pending = null;
                    }
                    else
                    {
                        t.Pending = pick;
                        t.PendingMs = now;
                        verdict += ", to be confirmed by the next window";
                        pick = null;
                        pending = true;
                    }
                    steady = true;
                }
                else if (last == null) t.Pending = null;
                if (pick != null && last != null && !SameLevels(pick, last))
                {
                    // A new level: shown when the next window hears it too - a window that missed mine and
                    // heard a stranger's pair a step away must not put theirs on the tile. Meanwhile the
                    // reading shown stays.
                    if (!unsure && t.Change != null && now - t.ChangeMs <= PendingMs && SameLevels(pick, t.Change))
                    {
                        verdict += ", confirmed";
                        t.Change = null;
                    }
                    else
                    {
                        if (t.Change == null || !SameLevels(pick, t.Change) || now - t.ChangeMs > PendingMs) t.ChangeMs = now;
                        t.Change = pick;
                        verdict += ", a new level to be confirmed by the next window";
                        pick = null;
                        pending = true;
                        steady = true;
                    }
                }
                else if (pick != null) t.Change = null;
                if (pick != null)
                {
                    steady = true;
                    t.Last = pick;
                    t.LastMs = now;
                    t.Contradicted = 0;
                    t.Before = null;
                    if (pick.Case.HasValue) { t.Case = pick.Case; t.CaseCharging = pick.CaseCharging; t.CaseMs = now; }
                }
                else if (contradicted)
                {
                    // Clearly louder and not what is shown, window after window: what is shown was
                    // someone else's after all. Drop it and choose afresh - at the usual pace, so that
                    // the right one comes back soon.
                    if (++t.Contradicted >= Contradictions)
                    {
                        Forget(t);
                        verdict += "; the reading shown dropped";
                    }
                    steady = true;
                }
                else
                {
                    t.Contradicted = 0;
                    if (shown) steady = true;      // heard too little this time: keep the reading shown alive
                }
                t.Verdict = verdict;
                if (Signature(t, now) != before) changed = true;
            }
            _heardOtherLast = _heardOther;
            _heard.Clear();
            _quiet = any ? 0 : _quiet + 1;
            _undecided = !any ? _undecided : steady ? 0 : _undecided + 1;
            long gap;
            if (pending) gap = ConfirmMs;
            else if (!any) gap = QuietMs[Math.Min(_quiet, QuietMs.Length) - 1];
            else if (steady) gap = EveryMs;
            else gap = UndecidedMs[Math.Min(_undecided, UndecidedMs.Length) - 1];
            _next = now + gap;
            return changed;
        }

        // What Get shows, as text: a change of it is a change of the tile.
        private static string Signature(Target t, long now)
        {
            int caseAge;
            EarbudBattery.Result r = Shown(t, now, out caseAge);
            if (r == null) return "";
            return r.Left + "/" + r.LeftState + " " + r.Right + "/" + r.RightState + " " + r.Single + "/" + r.SingleState
                + " " + r.Case + "/" + r.CaseState;
        }

        // The reading for a paired device's tile, while it is connected, shown and recent enough; null
        // otherwise. caseAgeMin: how old the case's level is, 0 while it is fresh.
        public EarbudBattery.Result Get(Guid container, out int caseAgeMin)
        {
            caseAgeMin = 0;
            lock (_lock)
            {
                Target t;
                if (!_enabled || !_targets.TryGetValue(container, out t) || !Listened(t)) return null;
                return Shown(t, Now(), out caseAgeMin);
            }
        }

        private static EarbudBattery.Result Shown(Target t, long now, out int caseAgeMin)
        {
            caseAgeMin = 0;
            Candidate c = t.Last;
            if (c == null || now - t.LastMs > BudsHoldMs || now < t.LastMs) return null;
            EarbudBattery.Result r = new EarbudBattery.Result();
            r.Ok = true;
            r.Protocol = "Apple";
            if (c.Single.HasValue)
            {
                r.Single = c.Single;
                r.SingleState = State(c.SingleCharging, c.Single.Value);
                return r;
            }
            if (c.Left.HasValue) { r.Left = c.Left; r.LeftState = State(c.LeftCharging, c.Left.Value); }
            if (c.Right.HasValue) { r.Right = c.Right; r.RightState = State(c.RightCharging, c.Right.Value); }
            if (t.Case.HasValue && now - t.CaseMs <= CaseHoldMs && now >= t.CaseMs)
            {
                int age = (int)((now - t.CaseMs) / 60000);
                r.Case = t.Case;
                // An old level is shown with its age, and without "charging": the case may have been
                // put on or off its charger since.
                if (age >= CaseFreshMin) { caseAgeMin = age; r.CaseState = ChargeState.Unknown; }
                else r.CaseState = State(t.CaseCharging, t.Case.Value);
            }
            return r;
        }

        private static ChargeState State(bool charging, int level)
        {
            return charging ? (level >= 100 ? ChargeState.Full : ChargeState.Charging) : ChargeState.Discharging;
        }

        // For "Report a device": how the listening went for this device. No addresses, nobody's levels.
        public List<string> ReportLines(Guid container)
        {
            List<string> lines = new List<string>();
            lock (_lock)
            {
                Target t;
                if (!_enabled) { lines.Add("listening: off (switched off in Settings, or its tile not shown)"); return lines; }
                if (_stopped != null) { lines.Add("listening: stopped for this session (" + _stopped + ")"); return lines; }
                if (!_targets.TryGetValue(container, out t)) { lines.Add("listening: not for this device"); return lines; }
                if (t.Model.Unverified) lines.Add("model " + t.Model.Id.ToString("X4") + " is known from few sources: read without the case");
                if (!t.Connected) lines.Add("listening: only while it is connected");
                else if (!t.Shown) lines.Add("listening: not while its tile is unticked");
                else if (Twin(t)) lines.Add("listening: not while another pair of this model is connected");
                if (_problem != null) lines.Add("last attempt to listen failed: " + _problem);
                if (t.Verdict == null) { lines.Add("no window yet"); return lines; }
                long ago = Math.Max(0, (Now() - t.WindowMs) / 1000);
                lines.Add("last window " + ago.ToString(CultureInfo.InvariantCulture) + " s ago, "
                    + t.WindowSec.ToString("0", CultureInfo.InvariantCulture) + " s: "
                    + t.HeardModel.ToString(CultureInfo.InvariantCulture) + " of this model"
                    + (t.HeardModel > 0 ? " (loudest " + t.Loudest.ToString(CultureInfo.InvariantCulture) + " dBm)" : "")
                    + ", " + _heardOtherLast.ToString(CultureInfo.InvariantCulture) + " of other Apple earbuds; " + t.Verdict);
            }
            return lines;
        }

        public void Dispose()
        {
            IAdvertSource stop;
            lock (_lock)
            {
                _disposed = true;
                _listening = false;
                stop = _source;
                _source = null;
            }
            if (stop != null) stop.Dispose();
        }
    }

    // Something that hears advertisements for AppleBattery while started: Windows' watcher, or a
    // stand-in in the tests. One lives as long as there is anything to listen for.
    internal interface IAdvertSource : IDisposable
    {
        void Start();
        void Stop();
        // Why it stopped listening by itself (Bluetooth off, say), or null while it listens.
        string Problem { get; }
    }

    // Windows' Bluetooth LE advertisement watcher, kept in a class of its own so that its WinRT types
    // are loaded only when AppleBattery listens - never on a PC without Apple earbuds. Passive scanning
    // (the default, set anyway): the radio only listens, it sends no scan requests. Windows filters by
    // the first bytes of the manufacturer data - Apple's company ID, the proximity message and its
    // length - so nothing else reaches LoadView at all.
    internal sealed class AppleScanner : IAdvertSource
    {
        private readonly BluetoothLEAdvertisementWatcher _w;
        private readonly TypedEventHandler<BluetoothLEAdvertisementWatcher, BluetoothLEAdvertisementReceivedEventArgs> _received;
        private readonly TypedEventHandler<BluetoothLEAdvertisementWatcher, BluetoothLEAdvertisementWatcherStoppedEventArgs> _stopped;
        private readonly Action<byte[], int> _heard;
        private volatile string _problem;
        private volatile bool _closed;
        private int _events;                      // advertisements Windows passed on, for measuring the cost

        public AppleScanner(Action<byte[], int> heard) : this(heard, true) { }

        // filter false: whatever Windows hears - only for measuring what the filter saves.
        internal AppleScanner(Action<byte[], int> heard, bool filter)
        {
            _heard = heard;
            _w = new BluetoothLEAdvertisementWatcher();
            _w.ScanningMode = BluetoothLEScanningMode.Passive;
            if (filter)
            {
                BluetoothLEAdvertisementBytePattern p = new BluetoothLEAdvertisementBytePattern();
                p.DataType = 0xFF;          // manufacturer specific data
                p.Offset = 0;
                using (DataWriter dw = new DataWriter())
                {
                    dw.WriteBytes(new byte[] { 0x4C, 0x00, 0x07, 0x19 });
                    p.Data = dw.DetachBuffer();
                }
                _w.AdvertisementFilter.BytePatterns.Add(p);
            }
            _received = OnReceived;
            _stopped = OnStopped;
            _w.Received += _received;
            _w.Stopped += _stopped;
        }

        public void Start()
        {
            if (_closed) return;   // LoadView closing meanwhile
            _problem = null;
            _w.Start();
        }

        public void Stop() { if (!_closed) _w.Stop(); }

        // Bluetooth off, turned off by policy, ...: Windows' own words for it.
        public string Problem
        {
            get
            {
                if (_problem != null) return _problem;
                try { return _w.Status == BluetoothLEAdvertisementWatcherStatus.Aborted ? "aborted" : null; }
                catch (Exception ex) { return ex.GetType().Name; }
            }
        }

        internal int Events { get { return _events; } }

        private void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            Interlocked.Increment(ref _events);
            if (_closed) return;
            try
            {
                int rssi = args.RawSignalStrengthInDBm;
                foreach (BluetoothLEManufacturerData md in args.Advertisement.GetManufacturerDataByCompanyId(AppleBattery.Apple))
                {
                    IBuffer b = md.Data;
                    uint n = b.Length;
                    if (n < 2 || n > 64) continue;
                    byte[] bytes = new byte[n];
                    using (DataReader r = DataReader.FromBuffer(b)) r.ReadBytes(bytes);
                    _heard(bytes, rssi);
                }
            }
            catch (Exception) { }   // one odd advertisement: the next one will do
        }

        // Stopped by LoadView (no error), or by Windows - Bluetooth off, policy - with one.
        private void OnStopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
        {
            if (_closed) return;
            try { if (args.Error != BluetoothError.Success) _problem = args.Error.ToString(); }
            catch (Exception ex) { _problem = ex.GetType().Name; }
        }

        public void Dispose()
        {
            if (_closed) return;
            _closed = true;
            try { _w.Stop(); } catch (Exception) { }
            try { _w.Received -= _received; } catch (Exception) { }
            try { _w.Stopped -= _stopped; } catch (Exception) { }
        }
    }
}
