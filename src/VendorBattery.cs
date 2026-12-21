using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace LoadView
{
    // What one answer from a device came to.
    internal struct VendorLevel
    {
        public int Percent;          // -1: the device did not say (charging, and it keeps the level to itself)
        public ChargeState State;
        public bool Approx;          // a coarse level (steps of 10 or 20 %), not a percentage
        public bool Asleep;          // the receiver answered; the device behind it is off or asleep
        public string Name;          // the device's own name where its answer carries one, else null
        public int? Left, Right;     // earbuds on a receiver

        public static VendorLevel Of(int pct, ChargeState s)
        {
            VendorLevel l = new VendorLevel();
            l.Percent = pct;
            l.State = s;
            return l;
        }

        public static VendorLevel Coarse(int pct, ChargeState s)
        {
            VendorLevel l = Of(pct, s);
            l.Approx = true;
            return l;
        }

        public static VendorLevel Sleeping()
        {
            VendorLevel l = Of(-1, ChargeState.Unknown);
            l.Asleep = true;
            return l;
        }

        // On the charger or a cable: charging, or full at 100 %.
        public static ChargeState Powered(int pct) { return pct >= 100 ? ChargeState.Full : ChargeState.Charging; }

        // Bit 7 "on power", bits 0..6 the percentage: several makers' packed byte. Zero is refused -
        // a device that has just woken often says 0 before it has measured.
        public static VendorLevel? Packed(int v)
        {
            int pct = v & 0x7F;
            if (pct == 0 || pct > 100) return null;
            return Of(pct, (v & 0x80) != 0 ? Powered(pct) : ChargeState.Discharging);
        }

        public override string ToString()
        {
            if (Asleep) return "asleep";
            string s = (Percent < 0 ? "?" : Percent.ToString(CultureInfo.InvariantCulture)) + " %" + (Approx ? " approx" : "") + " " + State;
            if (Left.HasValue || Right.HasValue)
                s += " (L " + (Left.HasValue ? Left.Value.ToString(CultureInfo.InvariantCulture) : "-")
                   + " R " + (Right.HasValue ? Right.Value.ToString(CultureInfo.InvariantCulture) : "-") + ")";
            return s;
        }
    }

    // One HID collection as a protocol sees it. The real one is HidPort; the tests use scripted ones,
    // so every protocol's whole conversation can be checked without the device.
    internal interface IVendorPort
    {
        HidInfo Info { get; }
        void Flush();
        bool Write(byte[] report);                  // exactly Info.OutLen bytes
        int Read(byte[] buf, int timeoutMs);        // bytes, or -1 when nothing came in time
        bool SetFeature(byte[] report);
        bool GetFeature(byte[] report);             // report[0] = the report ID on entry
        bool GetInput(byte[] report);               // the same, through the control channel
        IVendorPort Sibling(Func<HidInfo, bool> which);   // another collection of the same device interface
        bool DeviceHas(Func<HidInfo, bool> which);        // whether the same physical device has such a collection
        void Reopen();                                    // fresh handles (a receiver that takes one question per handle)
        void Wait(int ms);
        void Note(string line);                     // for "Report a device"
    }

    internal delegate VendorLevel? VendorAsk(IVendorPort p, VendorModel m);

    // How to talk to a family of devices.
    internal sealed class VendorProto
    {
        public string Name;                     // "GameSir Connect", for the device report
        public string Source;                   // the maker, for the Settings list
        public Func<HidInfo, bool> Fits;        // the collection the protocol speaks on
        public VendorAsk Ask;
        public int EveryMin = 2;                // how often; a chatty receiver less often
        public bool ListenOnly;                 // only listens or reads (sends nothing that is a command)
    }

    // One device model: its IDs, its name, and its protocol.
    internal sealed class VendorModel
    {
        public ushort Vid;
        public ushort[] Pids;
        public string Name;
        public BatteryKind Kind;
        public bool Receiver;                   // a 2.4 GHz receiver, not a cable or Bluetooth
        public VendorProto Proto;
        public Func<HidInfo, bool> Gate;        // more than the IDs: a product string, an interface
        public int Variant;                     // protocol-specific
        public object Data;                     // protocol-specific, more than a number
        public string PreferIface;              // "mi_03": the interface to try first, where there are several
        public bool NameFromProduct;            // the product string names it better (one ID, several models)

        public bool Matches(HidInfo hi)
        {
            if (hi.Vid != Vid || Array.IndexOf(Pids, hi.Pid) < 0) return false;
            if (Gate != null && !Gate(hi)) return false;
            return Proto.Fits(hi);
        }
    }

    // The other makers' own battery protocols over their USB receivers and cables, and a few
    // controllers (experimental; Settings -> Batteries -> Other makers).
    //
    // Written from what BatTray (github.com/MertBak/battray, MIT) found out, each protocol checked
    // against what else is published about it - the Linux kernel and SDL for game controllers,
    // HaloBattery and BatteryHub for mice and headsets - and corrected where those disagree (see
    // VendorProtocols). Facts only: no code is copied. Rules none of them may break:
    //   * a device is asked only when its vendor and product ID are on the list - never probed;
    //   * only the questions its maker's own app asks to show the battery: nothing that changes a
    //     setting, a mode or a profile. A PlayStation or Switch controller is only listened to -
    //     asking one over Bluetooth switches it into a mode other games then cannot read;
    //   * the collection Xbox-compatible controllers are read through (&IG_ in its path) is never
    //     opened: reading it can make XInput drop the controller;
    //   * every question has a time limit, and a device that does not answer is asked less and
    //     less often; a handle is held only for one question.
    // Runs on its own thread, so a receiver that takes seconds to answer never holds up the others
    // or the overlay. The thread exists only while such a device is plugged in.
    internal sealed class VendorBattery : IDisposable
    {
        internal static readonly List<VendorModel> Models = VendorCatalog.All();

        private sealed class Slot
        {
            public VendorModel Model;
            public List<HidInfo> Collections = new List<HidInfo>();
            public string Preferred;                 // the collection that answered last time
            public DateTime NextUtc;
            public int Misses;
            public bool HadReading;
            public bool HasLast;
            public BatteryReading Last;
            public DateTime LastUtc;
            public int LastPercent = -1;
            public DateTime AskedUtc;
            public string Outcome = "not asked yet";
            public List<string> Log = new List<string>();
        }

        private readonly object _lock = new object();
        private readonly Dictionary<string, Slot> _slots = new Dictionary<string, Slot>();
        private List<HidInfo> _all = new List<HidInfo>();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private Thread _thread;
        private volatile bool _stop;
        private bool _listed;        // the first device list has been seen: later ones bring devices just plugged in

        // The model LoadView knows this collection as, or null. Never a collection Xbox-compatible
        // controllers are read through.
        public static VendorModel Match(HidInfo hi)
        {
            if (hi == null || (hi.Path ?? "").IndexOf("&ig_", StringComparison.OrdinalIgnoreCase) >= 0) return null;
            foreach (VendorModel m in Models)
                if (m.Matches(hi)) return m;
            return null;
        }

        // What LoadView knows a device as, for "Report a device"; null when nothing.
        public static string Describe(ushort vid, ushort pid)
        {
            if (vid == 0x046D) return "Logitech HID++";
            List<string> names = new List<string>();
            foreach (VendorModel m in Models)
            {
                if (m.Vid != vid || Array.IndexOf(m.Pids, pid) < 0) continue;
                string s = m.Name + " (" + m.Proto.Name + ")";
                if (!names.Contains(s)) names.Add(s);
            }
            return names.Count == 0 ? null : string.Join(" or ", names.ToArray());
        }

        // The latest device list, from the battery provider's pass. enabled = Settings -> Batteries ->
        // Other makers.
        public void Update(List<HidInfo> hid, bool enabled)
        {
            bool due = false;
            lock (_lock)
            {
                if (!enabled) { _slots.Clear(); _all = new List<HidInfo>(); return; }
                if (hid == null) return;
                _all = hid;
                Dictionary<string, List<HidInfo>> found = new Dictionary<string, List<HidInfo>>();
                Dictionary<string, VendorModel> models = new Dictionary<string, VendorModel>();
                foreach (HidInfo hi in hid)
                {
                    VendorModel m = Match(hi);
                    if (m == null) continue;
                    string key = DeviceKey(hi) + "|" + m.Name + "|" + m.Proto.Name;
                    List<HidInfo> l;
                    if (!found.TryGetValue(key, out l)) { l = new List<HidInfo>(); found[key] = l; models[key] = m; }
                    l.Add(hi);
                }
                List<string> gone = new List<string>();
                foreach (string k in _slots.Keys) if (!found.ContainsKey(k)) gone.Add(k);
                foreach (string k in gone) _slots.Remove(k);
                foreach (KeyValuePair<string, List<HidInfo>> e in found)
                {
                    Slot s;
                    if (!_slots.TryGetValue(e.Key, out s))
                    {
                        s = new Slot();
                        s.Model = models[e.Key];
                        // A receiver just plugged in pairs with its device first: asked in 15 s, not
                        // at once (a HyperX receiver has been seen to drop its headset otherwise).
                        if (_listed && s.Model.Receiver) s.NextUtc = DateTime.UtcNow.AddSeconds(15);
                        _slots[e.Key] = s;
                        due = true;
                    }
                    s.Collections = e.Value;
                }
                _listed = true;
                if (_slots.Count > 0 && _thread == null && !_stop)
                {
                    _thread = new Thread(Loop);
                    _thread.IsBackground = true;
                    _thread.Name = "LoadView.VendorBatteries";
                    _thread.Start();
                }
            }
            if (due) _wake.Set();
        }

        // Every collection of one physical device shares its container; a device Windows puts in no
        // container of its own is told apart by its interface.
        private static string DeviceKey(HidInfo hi)
        {
            if (hi.Container != Guid.Empty && hi.Container != NoContainer) return hi.Container.ToString("N");
            return hi.Physical;
        }
        private static readonly Guid NoContainer = new Guid("00000000-0000-0000-ffff-ffffffffffff");

        // The last good reading of each device still within its hold time. Two ways to one device (its
        // receiver and its cable at once) show as one: the latest, the more precise.
        public List<BatteryReading> Readings()
        {
            List<BatteryReading> list = new List<BatteryReading>();
            DateTime now = DateTime.UtcNow;
            lock (_lock)
            {
                foreach (Slot s in _slots.Values)
                {
                    if (!s.HasLast || (now - s.LastUtc).TotalMinutes > HoldMin(s.Model)) continue;
                    int same = -1;
                    for (int i = 0; i < list.Count; i++)
                        if (string.Equals(list[i].Name, s.Last.Name, StringComparison.OrdinalIgnoreCase)) { same = i; break; }
                    if (same < 0) list.Add(s.Last);
                    else if (Better(s.Last, list[same])) list[same] = s.Last;
                }
            }
            return list;
        }

        private static bool Better(BatteryReading a, BatteryReading b)
        {
            if (a.Approx != b.Approx) return !a.Approx;
            return a.State != ChargeState.Unknown && b.State == ChargeState.Unknown;
        }

        private static double HoldMin(VendorModel m) { return 2 * m.Proto.EveryMin + 1.5; }

        // For "Report a device": what LoadView made of this device interface, with the last
        // conversation (the headers of the replies, no serial numbers or addresses).
        public List<string> ReportLines(List<HidInfo> collections)
        {
            List<string> lines = new List<string>();
            HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HidInfo h in collections) paths.Add(h.Path);
            DateTime now = DateTime.UtcNow;
            lock (_lock)
            {
                foreach (Slot s in _slots.Values)
                {
                    bool mine = false;
                    foreach (HidInfo h in s.Collections) if (paths.Contains(h.Path)) { mine = true; break; }
                    if (!mine) continue;
                    lines.Add("LoadView knows it as " + s.Model.Name + " (" + s.Model.Proto.Name + ", experimental)");
                    lines.Add("last asked: " + (s.AskedUtc == DateTime.MinValue ? "never"
                        : ((int)(now - s.AskedUtc).TotalSeconds).ToString(CultureInfo.InvariantCulture) + " s ago") + ", " + s.Outcome);
                    foreach (string l in s.Log) lines.Add("  " + l);
                }
            }
            return lines;
        }

        private void Loop()
        {
            while (!_stop)
            {
                Slot due = null;
                List<HidInfo> all;
                DateTime now = DateTime.UtcNow;
                int waitMs = 30000;
                lock (_lock)
                {
                    all = _all;
                    foreach (Slot s in _slots.Values)
                    {
                        if (s.NextUtc <= now) { if (due == null || s.NextUtc < due.NextUtc) due = s; }
                        else waitMs = Math.Min(waitMs, (int)Math.Ceiling((s.NextUtc - now).TotalMilliseconds));
                    }
                }
                if (due == null) { _wake.WaitOne(Math.Max(50, waitMs)); continue; }
                try { Ask(due, all); }
                catch (Exception ex) { Log.Write("vendor battery " + due.Model.Name, ex); lock (_lock) due.NextUtc = DateTime.UtcNow.AddMinutes(30); }
            }
        }

        private void Ask(Slot s, List<HidInfo> all)
        {
            VendorModel m = s.Model;
            List<HidInfo> order;
            lock (_lock)
            {
                order = new List<HidInfo>(s.Collections);
                string pref = s.Preferred, iface = m.PreferIface;
                // The collection that answered last time, then the model's own interface, then the rest.
                order.Sort(delegate(HidInfo a, HidInfo b)
                {
                    bool pa = a.Path == pref, pb = b.Path == pref;
                    if (pa != pb) return pa ? -1 : 1;
                    bool ia = iface != null && a.Iface.StartsWith(iface, StringComparison.Ordinal);
                    bool ib = iface != null && b.Iface.StartsWith(iface, StringComparison.Ordinal);
                    if (ia != ib) return ia ? -1 : 1;
                    return string.CompareOrdinal(a.Path, b.Path);
                });
            }

            List<string> log = new List<string>();
            VendorLevel? got = null;
            HidInfo used = null;
            bool blocked = false;
            foreach (HidInfo hi in order)
            {
                if (_stop) return;
                using (HidPort p = new HidPort(hi, all, log))
                {
                    try { got = m.Proto.Ask(p, m); }
                    catch (Exception ex) { log.Add("error: " + ex.GetType().Name); }
                    if (p.Blocked) blocked = true;
                }
                if (got.HasValue) { used = hi; break; }
            }

            DateTime now = DateTime.UtcNow;
            lock (_lock)
            {
                s.AskedUtc = now;
                s.Log = log;
                double every = m.Proto.EveryMin;
                if (!got.HasValue)
                {
                    s.Misses++;
                    s.Outcome = blocked ? "could not open it" : "no answer";
                    // A device that has answered before is most likely asleep: ask again at the usual
                    // time. One that never has costs a timeout each time: less and less often.
                    double back = s.HadReading ? every : BackoffMin(s.Misses);
                    if (blocked) back = Math.Max(back, 30);
                    s.NextUtc = now.AddMinutes(Math.Max(every, back));
                    return;
                }
                s.Misses = 0;
                s.Preferred = used.Path;
                s.NextUtc = now.AddMinutes(every);
                VendorLevel l = got.Value;
                if (l.Asleep) { s.Outcome = "asleep or switched off"; return; }
                int pct = l.Percent;
                if (pct < 0)
                {
                    // Charging, and the device does not say how far: the last level it gave, if any.
                    if (s.LastPercent < 0) { s.Outcome = l.State + ", level not reported"; return; }
                    pct = s.LastPercent;
                }
                else s.LastPercent = pct;
                s.Outcome = "ok: " + l;
                s.HadReading = true;
                s.HasLast = true;
                s.LastUtc = now;
                s.Last = ToReading(m, used, l, pct);
            }
        }

        internal static double BackoffMin(int misses)
        {
            switch (misses)
            {
                case 0: case 1: return 2;
                case 2: return 5;
                case 3: return 10;
                default: return 30;
            }
        }

        internal static BatteryReading ToReading(VendorModel m, HidInfo hi, VendorLevel l, int pct)
        {
            string name = l.Name;
            if (string.IsNullOrEmpty(name) && m.NameFromProduct && hi != null && Specific(hi.Product)) name = hi.Product;
            if (string.IsNullOrEmpty(name)) name = m.Name;
            BatteryReading r = new BatteryReading();
            r.Id = "dev:" + m.Vid.ToString("x4") + ":" + (hi != null ? hi.Pid : m.Pids[0]).ToString("x4") + ":" + BatteryReading.IdPart(name);
            r.Name = name;
            r.Kind = m.Kind;
            r.Percent = Math.Max(0, Math.Min(100, pct));
            r.Approx = l.Approx;
            r.State = l.State;
            r.Source = m.Proto.Source;
            r.Left = l.Left;
            r.Right = l.Right;
            return r;
        }

        // A product string that names the device, not "2.4G Dongle" or "USB Receiver".
        internal static bool Specific(string product)
        {
            string p = (product ?? "").Trim().ToLowerInvariant();
            if (p.Length < 3) return false;
            foreach (string g in new string[] { "dongle", "receiver", "2.4g", "usb", "wireless device", "hid device" })
                if (p.Contains(g)) return false;
            return true;
        }

        public void Dispose()
        {
            _stop = true;
            _wake.Set();
            Thread t;
            lock (_lock) t = _thread;
            if (t != null) try { t.Join(2000); } catch { }
        }
    }

    // The building blocks every protocol is made of: a question and the reply that belongs to it,
    // listening, feature reports, checksums.
    internal static class VendorIo
    {
        // A report of the collection's output size with these first bytes; null if they do not fit.
        public static byte[] Out(IVendorPort p, params byte[] head) { return Pad(head, p.Info.OutLen); }

        public static byte[] Pad(byte[] head, int len)
        {
            if (len <= 0 || head.Length > len) return null;
            byte[] b = new byte[len];
            Array.Copy(head, b, head.Length);
            return b;
        }

        // Sends a question and waits for the reply that belongs to it: replies to other programs'
        // questions and the device's own reports go by. Null when none came in time.
        public static byte[] Ask(IVendorPort p, byte[] head, int ms, Func<byte[], bool> mine)
        {
            byte[] req = Out(p, head);
            if (req == null) { p.Note("no room for the question"); return null; }
            p.Flush();
            if (!p.Write(req)) { p.Note("> " + Hex(head, 8) + "  not sent"); return null; }
            p.Note("> " + Hex(head, 8));
            return Hear(p, ms, mine);
        }

        public static VendorLevel? Query(IVendorPort p, byte[] head, int ms, Func<byte[], VendorLevel?> parse)
        {
            VendorLevel? got = null;
            Ask(p, head, ms, delegate(byte[] f) { got = parse(f); return got.HasValue; });
            return got;
        }

        // Listens only.
        public static VendorLevel? Listen(IVendorPort p, int ms, Func<byte[], VendorLevel?> parse)
        {
            VendorLevel? got = null;
            Hear(p, ms, delegate(byte[] f) { got = parse(f); return got.HasValue; });
            return got;
        }

        public static byte[] Hear(IVendorPort p, int ms, Func<byte[], bool> mine)
        {
            int len = p.Info.InLen;
            if (len <= 0) return null;
            Stopwatch sw = Stopwatch.StartNew();
            string last = null;
            int other = 0;
            for (int i = 0; i < 200; i++)
            {
                int left = ms - (int)sw.ElapsedMilliseconds;
                if (left <= 0) break;
                byte[] buf = new byte[len];
                int n = p.Read(buf, left);
                if (n < 0) break;
                if (mine(buf)) { p.Note("< " + Hex(buf, 8)); return buf; }
                other++;
                last = Hex(buf, 8);
            }
            p.Note(other == 0 ? "< nothing" : "< " + other + " other report(s), last " + last);
            return null;
        }

        // Set a feature report, give the device a moment, read the answer back under the same ID.
        // Windows wants feature buffers as long as the collection's longest feature report, even for
        // a shorter one (as hidapi does it): padded with zeros.
        public static byte[] Feature(IVendorPort p, byte[] request, int waitMs, int replyLen)
        {
            request = Pad(request, Math.Max(request.Length, p.Info.FeatLen));
            if (!p.SetFeature(request)) { p.Note("set feature " + Hex(request, 8) + "  failed"); return null; }
            p.Note("set feature " + Hex(request, 8));
            p.Wait(waitMs);
            return GetFeature(p, request[0], replyLen);
        }

        public static byte[] GetFeature(IVendorPort p, byte id, int len)
        {
            len = Math.Max(len, p.Info.FeatLen);
            if (len <= 0) return null;
            byte[] b = new byte[len];
            b[0] = id;
            if (!p.GetFeature(b)) { p.Note("get feature " + id.ToString("X2") + "  failed"); return null; }
            p.Note("feature " + Hex(b, 8));
            return b;
        }

        public static bool Starts(byte[] f, params byte[] head)
        {
            if (f == null || f.Length < head.Length) return false;
            for (int i = 0; i < head.Length; i++) if (f[i] != head[i]) return false;
            return true;
        }

        public static string Hex(byte[] b, int max)
        {
            if (b == null) return "-";
            StringBuilder sb = new StringBuilder();
            int n = Math.Min(b.Length, max);
            for (int i = 0; i < n; i++) { if (i > 0) sb.Append(' '); sb.Append(b[i].ToString("X2")); }
            if (b.Length > n) sb.Append(" ..");
            return sb.ToString();
        }

        // CRC-16/CCITT-FALSE: polynomial 0x1021, start 0xFFFF, not reflected.
        public static ushort Crc16Ccitt(byte[] b, int off, int n)
        {
            int crc = 0xFFFF;
            for (int i = off; i < off + n; i++)
            {
                crc ^= b[i] << 8;
                for (int k = 0; k < 8; k++) crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x1021) & 0xFFFF : (crc << 1) & 0xFFFF;
            }
            return (ushort)crc;
        }

        // CRC-32 as zip has it, of one seed byte followed by the data: PlayStation controllers over
        // Bluetooth seal their reports so (0xA1 for an input report).
        public static uint Crc32(byte seed, byte[] b, int off, int n)
        {
            uint crc = 0xFFFFFFFF;
            crc = Crc32Step(crc, seed);
            for (int i = off; i < off + n; i++) crc = Crc32Step(crc, b[i]);
            return ~crc;
        }

        private static uint Crc32Step(uint crc, byte v)
        {
            crc ^= v;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            return crc;
        }

        public static int Sum(byte[] b, int off, int n)
        {
            int s = 0;
            for (int i = off; i < off + n; i++) s += b[i];
            return s & 0xFF;
        }
    }

    // A collection opened for one round of questions: an overlapped handle for reports in and out,
    // a plain one for feature reports. Opened when first needed, closed with the port.
    internal sealed class HidPort : IVendorPort, IDisposable
    {
        [DllImport("hid.dll")] private static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] private static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] private static extern bool HidD_GetInputReport(SafeFileHandle h, byte[] buf, int len);

        private const int ErrorAccessDenied = 5, ErrorSharingViolation = 32;

        private readonly HidInfo _hi;
        private readonly List<HidInfo> _all;
        private readonly List<string> _log;
        private HidChannel _ch;
        private bool _chTried;
        private SafeFileHandle _plain;
        private bool _plainTried;
        private readonly List<HidPort> _siblings = new List<HidPort>();

        public bool Blocked { get; private set; }

        public HidPort(HidInfo hi, List<HidInfo> all, List<string> log)
        {
            _hi = hi;
            _all = all ?? new List<HidInfo>();
            _log = log;
        }

        public HidInfo Info { get { return _hi; } }

        private HidChannel Channel()
        {
            if (_chTried) return _ch;
            _chTried = true;
            _ch = HidChannel.Open(_hi.Path, _hi.OutLen > 0);
            if (_ch == null) OpenFailed(Marshal.GetLastWin32Error());
            return _ch;
        }

        private SafeFileHandle Plain()
        {
            if (_plainTried) return _plain;
            _plainTried = true;
            // Read/write where Windows allows it; with no access rights at all on the collections it
            // keeps for itself (a mouse's, a keyboard's) - feature reports still work there.
            foreach (uint access in new uint[] { 0xC0000000, 0 })
            {
                SafeFileHandle h = HidInfo.CreateFileW(_hi.Path, access, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (!h.IsInvalid) { _plain = h; return h; }
                int err = Marshal.GetLastWin32Error();
                h.Dispose();
                if (access == 0) OpenFailed(err);
            }
            return null;
        }

        private void OpenFailed(int err)
        {
            Blocked = true;
            if (err == ErrorAccessDenied) Note("cannot open it: access denied (HidHide, or a program that hides it)");
            else if (err == ErrorSharingViolation) Note("cannot open it: another program holds it exclusively");
            else Note("cannot open it: error " + err.ToString(CultureInfo.InvariantCulture));
        }

        public void Flush() { HidChannel c = Channel(); if (c != null) c.Flush(); }

        public bool Write(byte[] report)
        {
            HidChannel c = Channel();
            return c != null && report.Length == _hi.OutLen && c.Write(report, 200);
        }

        public int Read(byte[] buf, int timeoutMs)
        {
            HidChannel c = Channel();
            return c == null ? -1 : c.Read(buf, timeoutMs);
        }

        public bool SetFeature(byte[] report) { SafeFileHandle h = Plain(); return h != null && HidD_SetFeature(h, report, report.Length); }
        public bool GetFeature(byte[] report) { SafeFileHandle h = Plain(); return h != null && HidD_GetFeature(h, report, report.Length); }
        public bool GetInput(byte[] report) { SafeFileHandle h = Plain(); return h != null && HidD_GetInputReport(h, report, report.Length); }

        public IVendorPort Sibling(Func<HidInfo, bool> which)
        {
            foreach (HidInfo o in _all)
            {
                if (o.Path == _hi.Path || o.Physical != _hi.Physical || o.Vid != _hi.Vid || o.Pid != _hi.Pid) continue;
                if (o.Path.IndexOf("&ig_", StringComparison.OrdinalIgnoreCase) >= 0 || !which(o)) continue;
                HidPort p = new HidPort(o, _all, _log);
                _siblings.Add(p);
                return p;
            }
            Note("its other collection is missing");
            return null;
        }

        public bool DeviceHas(Func<HidInfo, bool> which)
        {
            foreach (HidInfo o in _all)
            {
                if (o.Path == _hi.Path || o.Vid != _hi.Vid || o.Pid != _hi.Pid) continue;
                bool same = _hi.Container != Guid.Empty ? o.Container == _hi.Container : o.Physical == _hi.Physical;
                if (same && which(o)) return true;
            }
            return false;
        }

        public void Wait(int ms) { if (ms > 0) Thread.Sleep(ms); }

        public void Reopen()
        {
            if (_ch != null) _ch.Dispose();
            if (_plain != null) _plain.Dispose();
            _ch = null;
            _plain = null;
            _chTried = _plainTried = false;
        }

        public void Note(string line) { if (_log != null && _log.Count < 40) _log.Add(line); }

        public void Dispose()
        {
            foreach (HidPort s in _siblings) s.Dispose();
            if (_ch != null) _ch.Dispose();
            if (_plain != null) _plain.Dispose();
        }
    }
}
