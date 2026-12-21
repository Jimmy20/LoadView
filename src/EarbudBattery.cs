using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace LoadView
{
    // Earbuds and headphones that tell more over their makers' own Bluetooth channel than Windows
    // shows: each bud, the case, and whether they charge. Sony (the protocol of Sony's Headphones
    // Connect app), Samsung Galaxy Buds and Nothing / CMF. Experimental, behind Settings -> Batteries
    // -> Other makers.
    //
    // Facts checked against Gadgetbridge, GalaxyBudsClient, libmdr (Sony's tables) and ear-web /
    // noctalia's hardware-verified Nothing notes; the idea, and a reference for the formats, is
    // BatTray's (MIT). Where those disagreed with BatTray, they won - BatTray's Nothing reader waits
    // for a reply the buds do not send, and it drops a Sony reading when a bud is fully charged.
    //
    // How it keeps out of the way:
    //   * only a device Windows says is connected right now, and not in the first seconds after it
    //     connected - opening a channel to a disconnected one would page it and could pull it away
    //     from the phone;
    //   * the maker is told by the services Windows lists for the paired device, not by its name,
    //     which the user can change;
    //   * one short session at a time (a few seconds), on its own thread, at most every 5 minutes,
    //     and less often while it fails; "not supported" stops it until the device reconnects;
    //   * reads only. Sony's v1 protocol uses 0x22 for POWER OFF where v2 uses it for the battery,
    //     so 0x22 is sent only to a device that has proved it speaks v2.
    internal sealed class EarbudBattery : IDisposable
    {
        internal enum Maker { None, Sony, Galaxy, Nothing }

        internal static readonly Guid SonyV1 = new Guid("96CC203E-5068-46AD-B32D-E316F5E069BA");
        internal static readonly Guid SonyV2 = new Guid("956C7B26-D49A-4BA8-B03F-B17D393CB6E2");
        internal static readonly Guid GalaxyNew = new Guid("2E73A4AD-332D-41FC-90E2-16BEF06523F2");
        internal static readonly Guid GalaxyLegacy = new Guid("00001102-0000-1000-8000-00805F9B34FD");
        internal static readonly Guid SerialPort = new Guid("00001101-0000-1000-8000-00805F9B34FB");
        internal static readonly Guid NothingLink = new Guid("AEAC4A03-DFF5-498F-843A-34487CF133EB");

        private const int SettleMs = 5000;
        private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan Hold = TimeSpan.FromMinutes(15);
        private static readonly int[] BackoffMin = { 1, 2, 5, 15, 30 };

        // What one session found.
        internal sealed class Result
        {
            public bool Ok, Unsupported;
            public int? Left, Right, Case, Single;
            public ChargeState LeftState, RightState, CaseState, SingleState;
            public string Protocol;               // "Sony v2", "Galaxy Buds", "Nothing"
            public readonly List<string> Log = new List<string>();
        }

        private sealed class Entry
        {
            public BluetoothBattery.BtDevice Dev;
            public Maker Maker;
            public bool Connected;
            public DateTime ConnectedUtc, NextUtc, OkUtc;
            public int Fails;
            public bool Stopped;                  // unsupported: not again until it reconnects
            public Result Last, LastOk;
        }

        private readonly object _lock = new object();
        private readonly Dictionary<Guid, Entry> _entries = new Dictionary<Guid, Entry>();
        private readonly Thread _thread;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private volatile bool _stop, _enabled;
        private Socket _current;                  // closed from Dispose to cut a session short

        public EarbudBattery()
        {
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "LoadView.Earbuds";
            _thread.Start();
        }

        // Which maker's channel a paired device offers, from its service records; the name only
        // decides between Samsung's generic serial-port service and anybody else's.
        internal static Maker MakerOf(BluetoothBattery.BtDevice d)
        {
            if (d.Le || d.Address == 0) return Maker.None;
            if (d.Services.Contains(SonyV2) || d.Services.Contains(SonyV1)) return Maker.Sony;
            if (d.Services.Contains(NothingLink)) return Maker.Nothing;
            if (d.Services.Contains(GalaxyNew) || d.Services.Contains(GalaxyLegacy)) return Maker.Galaxy;
            string n = (d.Name ?? "").ToLowerInvariant();
            if (d.Services.Contains(SerialPort)
                && (n.Contains("galaxy buds") || n.Contains("buds live") || n.Contains("buds pro") || n.Contains("buds+")))
                return Maker.Galaxy;
            return Maker.None;
        }

        // From each provider pass: who is paired and connected now.
        public void Update(List<BluetoothBattery.BtDevice> devices, bool enabled)
        {
            _enabled = enabled;
            DateTime now = DateTime.UtcNow;
            bool wake = false;
            lock (_lock)
            {
                HashSet<Guid> seen = new HashSet<Guid>();
                foreach (BluetoothBattery.BtDevice d in devices)
                {
                    Maker m = MakerOf(d);
                    if (m == Maker.None) continue;
                    seen.Add(d.Container);
                    Entry e;
                    if (!_entries.TryGetValue(d.Container, out e)) { e = new Entry(); _entries[d.Container] = e; }
                    e.Dev = d;
                    e.Maker = m;
                    bool connected = !d.ConnectedKnown || d.Connected;
                    if (connected && !e.Connected)
                    {
                        // Just connected (or first seen): read soon, after it has settled; forget
                        // any back-off and "unsupported" from the last connection.
                        e.ConnectedUtc = now;
                        e.NextUtc = now.AddMilliseconds(SettleMs);
                        e.Fails = 0;
                        e.Stopped = false;
                        wake = true;
                    }
                    if (!connected) { e.LastOk = null; e.Last = null; }
                    e.Connected = connected;
                }
                List<Guid> gone = new List<Guid>();
                foreach (Guid g in _entries.Keys) if (!seen.Contains(g)) gone.Add(g);
                foreach (Guid g in gone) _entries.Remove(g);
            }
            if (wake && enabled) _wake.Set();
        }

        // The last good session for this device, while it stays connected and is not too old.
        public Result Get(Guid container)
        {
            lock (_lock)
            {
                Entry e;
                if (!_enabled || !_entries.TryGetValue(container, out e) || !e.Connected || e.LastOk == null) return null;
                return DateTime.UtcNow - e.OkUtc <= Hold ? e.LastOk : null;
            }
        }

        // For "Report a device": what the last session did.
        public Result LastSession(Guid container)
        {
            lock (_lock)
            {
                Entry e;
                return _entries.TryGetValue(container, out e) ? e.Last : null;
            }
        }

        private void Loop()
        {
            while (!_stop)
            {
                _wake.WaitOne(SettleMs);
                if (_stop) break;
                if (!_enabled) continue;
                Entry due = null;
                DateTime now = DateTime.UtcNow;
                lock (_lock)
                {
                    foreach (Entry e in _entries.Values)
                        if (e.Connected && !e.Stopped && now >= e.NextUtc
                            && (now - e.ConnectedUtc).TotalMilliseconds >= SettleMs
                            && (due == null || e.NextUtc < due.NextUtc))
                            due = e;
                }
                if (due == null) continue;

                Result r;
                try { r = Session(due.Dev, due.Maker); }
                catch (Exception ex)
                {
                    r = new Result();
                    r.Log.Add("error: " + ex.GetType().Name);
                    Log.Write("earbuds", ex);
                }
                lock (_lock)
                {
                    due.Last = r;
                    now = DateTime.UtcNow;
                    if (r.Ok) { due.LastOk = r; due.OkUtc = now; due.Fails = 0; due.NextUtc = now + Every; }
                    else if (r.Unsupported) due.Stopped = true;
                    else
                    {
                        due.NextUtc = now.AddMinutes(BackoffMin[Math.Min(due.Fails, BackoffMin.Length - 1)]);
                        due.Fails++;
                    }
                }
            }
        }

        private Result Session(BluetoothBattery.BtDevice d, Maker m)
        {
            switch (m)
            {
                case Maker.Sony: return Sony.Read(this, d);
                case Maker.Galaxy: return Galaxy.Read(this, d);
                case Maker.Nothing: return NothingEar.Read(this, d);
            }
            return new Result();
        }

        public void Dispose()
        {
            _stop = true;
            _wake.Set();
            Socket s = _current;
            if (s != null) try { s.Close(); } catch { }
            try { _thread.Join(2000); } catch { }
        }

        // ---------- the channel ----------

        // RFCOMM over Winsock (AF_BTH): the address and the service's UUID; Windows looks the
        // channel up itself. No administrator rights; the device must be paired.
        internal sealed class Channel : IDisposable
        {
            private readonly Socket _s;
            private readonly EarbudBattery _owner;

            private sealed class BtEndPoint : EndPoint
            {
                private readonly ulong _addr;
                private readonly Guid _service;
                public BtEndPoint(ulong addr, Guid service) { _addr = addr; _service = service; }
                public override AddressFamily AddressFamily { get { return (AddressFamily)32; } }
                public override SocketAddress Serialize()
                {
                    // SOCKADDR_BTH, packed: family(2) btAddr(8) serviceClassId(16) port(4) = 30 bytes.
                    SocketAddress sa = new SocketAddress((AddressFamily)32, 30);
                    byte[] a = BitConverter.GetBytes(_addr);
                    for (int i = 0; i < 8; i++) sa[2 + i] = a[i];
                    byte[] g = _service.ToByteArray();
                    for (int i = 0; i < 16; i++) sa[10 + i] = g[i];
                    return sa;
                }
                public override EndPoint Create(SocketAddress sa) { return this; }
            }

            private Channel(Socket s, EarbudBattery owner) { _s = s; _owner = owner; }

            // Null when it could not connect within the time.
            public static Channel Open(EarbudBattery owner, ulong addr, Guid service, int timeoutMs, List<string> log)
            {
                Stopwatch t = Stopwatch.StartNew();
                Socket s = null;
                try
                {
                    s = new Socket((AddressFamily)32, SocketType.Stream, (ProtocolType)3);
                    s.Blocking = false;
                    if (owner != null) owner._current = s;
                    try { s.Connect(new BtEndPoint(addr, service)); }
                    catch (SocketException ex)
                    {
                        if (ex.SocketErrorCode != SocketError.WouldBlock && ex.SocketErrorCode != SocketError.InProgress)
                        {
                            log.Add("connect " + Short(service) + ": error " + ex.ErrorCode);
                            s.Close();
                            return null;
                        }
                    }
                    if (!s.Poll(timeoutMs * 1000, SelectMode.SelectWrite))
                    {
                        log.Add("connect " + Short(service) + ": " + (s.Poll(0, SelectMode.SelectError) ? "refused" : "timed out"));
                        s.Close();
                        return null;
                    }
                    int err = (int)s.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Error);
                    if (err != 0) { log.Add("connect " + Short(service) + ": error " + err); s.Close(); return null; }
                    log.Add("connect " + Short(service) + " " + t.ElapsedMilliseconds + " ms");
                    return new Channel(s, owner);
                }
                catch (Exception ex)
                {
                    log.Add("connect " + Short(service) + ": " + ex.GetType().Name);
                    if (s != null) try { s.Close(); } catch { }
                    return null;
                }
            }

            private static string Short(Guid g) { return g.ToString("D").Substring(0, 8).ToUpperInvariant(); }

            public bool Send(byte[] data, int timeoutMs)
            {
                int sent = 0;
                Stopwatch t = Stopwatch.StartNew();
                while (sent < data.Length)
                {
                    int left = timeoutMs - (int)t.ElapsedMilliseconds;
                    if (left <= 0 || !_s.Poll(left * 1000, SelectMode.SelectWrite)) return false;
                    try { sent += _s.Send(data, sent, data.Length - sent, SocketFlags.None); }
                    catch (SocketException ex) { if (ex.SocketErrorCode != SocketError.WouldBlock) return false; }
                }
                return true;
            }

            // Appends what arrives within the time; false when the time ran out or the link closed.
            public bool Receive(List<byte> into, int timeoutMs)
            {
                if (timeoutMs <= 0) return false;
                try
                {
                    if (!_s.Poll(timeoutMs * 1000, SelectMode.SelectRead)) return false;
                    byte[] buf = new byte[512];
                    int n = _s.Receive(buf);
                    if (n <= 0) return false;
                    for (int i = 0; i < n; i++) into.Add(buf[i]);
                    return true;
                }
                catch (Exception) { return false; }
            }

            public void Dispose()
            {
                if (_owner != null && _owner._current == _s) _owner._current = null;
                try { _s.Close(); } catch { }
            }
        }

        internal static string Hex(IList<byte> b, int max)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < b.Count && i < max; i++) { if (i > 0) sb.Append(' '); sb.Append(b[i].ToString("X2")); }
            if (b.Count > max) sb.Append(" ...");
            return sb.ToString();
        }

        // ---------- Sony ----------

        internal static class Sony
        {
            // Frame: 3E, escaped(kind, seq, length (4 bytes, big-endian), payload, checksum), 3C. The
            // checksum is the low byte of the sum of everything before it; 3C/3D/3E inside are sent as
            // 3D followed by the byte AND 0xEF.
            internal static byte[] Frame(byte kind, byte seq, byte[] payload)
            {
                List<byte> c = new List<byte>();
                c.Add(kind); c.Add(seq);
                int len = payload.Length;
                c.Add((byte)(len >> 24)); c.Add((byte)(len >> 16)); c.Add((byte)(len >> 8)); c.Add((byte)len);
                c.AddRange(payload);
                int sum = 0;
                foreach (byte b in c) sum += b;
                c.Add((byte)sum);
                List<byte> f = new List<byte>();
                f.Add(0x3E);
                foreach (byte b in c)
                {
                    if (b == 0x3C || b == 0x3D || b == 0x3E) { f.Add(0x3D); f.Add((byte)(b & 0xEF)); }
                    else f.Add(b);
                }
                f.Add(0x3C);
                return f.ToArray();
            }

            internal sealed class Msg { public byte Kind, Seq; public byte[] Payload; }

            // The next whole frame from the stream, or null if none is complete yet. Garbage and
            // broken frames are dropped on the way.
            internal static Msg Take(List<byte> buf)
            {
                while (true)
                {
                    int start = buf.IndexOf(0x3E);
                    if (start < 0) { buf.Clear(); return null; }
                    if (start > 0) buf.RemoveRange(0, start);
                    int end = -1;
                    for (int i = 1; i < buf.Count; i++)
                        if (buf[i] == 0x3C || buf[i] == 0x3E) { end = i; break; }
                    if (end < 0) return null;
                    if (buf[end] == 0x3E) { buf.RemoveRange(0, end); continue; }
                    Msg m = Decode(buf, 1, end);
                    buf.RemoveRange(0, end + 1);
                    if (m != null) return m;
                }
            }

            private static Msg Decode(List<byte> buf, int from, int to)
            {
                List<byte> c = new List<byte>();
                for (int i = from; i < to; i++)
                {
                    byte b = buf[i];
                    if (b == 0x3D)
                    {
                        if (i + 1 >= to) return null;
                        byte x = buf[++i];
                        if (x != 0x2C && x != 0x2D && x != 0x2E) return null;
                        c.Add((byte)(x | 0x10));
                    }
                    else c.Add(b);
                }
                if (c.Count < 7) return null;
                int len = (c[2] << 24) | (c[3] << 16) | (c[4] << 8) | c[5];
                if (len < 0 || len != c.Count - 7) return null;
                int sum = 0;
                for (int i = 0; i < c.Count - 1; i++) sum += c[i];
                if ((byte)sum != c[c.Count - 1]) return null;
                Msg m = new Msg();
                m.Kind = c[0];
                m.Seq = c[1];
                m.Payload = c.GetRange(6, len).ToArray();
                return m;
            }

            private sealed class Conversation
            {
                public Channel Ch;
                public byte Seq;
                public readonly List<byte> Buf = new List<byte>();
                public Stopwatch Clock;
                public int DeadlineMs;
                public List<string> Log;

                // Sends a command and returns the reply's payload, or null. Every data frame from the
                // device is acknowledged, as the protocol wants. Notifications that carry the same
                // battery reply are accepted too.
                public byte[] Ask(byte[] cmd, byte reply, bool matchType, int waitMs)
                {
                    int until = Math.Min(DeadlineMs, (int)Clock.ElapsedMilliseconds + waitMs);
                    if (!Ch.Send(Frame(0x0C, Seq, cmd), until - (int)Clock.ElapsedMilliseconds)) return null;
                    byte notify = reply == 0x23 ? (byte)0x25 : reply == 0x11 ? (byte)0x13 : (byte)0xFF;
                    for (int guard = 0; guard < 64; guard++)
                    {
                        Msg m = Take(Buf);
                        if (m == null)
                        {
                            if (Buf.Count > 4096 || !Ch.Receive(Buf, until - (int)Clock.ElapsedMilliseconds)) return null;
                            continue;
                        }
                        if (m.Kind == 0x01 && m.Payload.Length == 0) { Seq = m.Seq; continue; }
                        if (m.Kind != 0x0C) continue;
                        if (!Ch.Send(Frame(0x01, (byte)(m.Seq ^ 1), new byte[0]), 500)) return null;
                        if (m.Payload.Length < 2) continue;
                        if ((m.Payload[0] == reply || m.Payload[0] == notify) && (!matchType || m.Payload[1] == cmd[1]))
                        {
                            Log.Add(Hex(cmd, 4) + " -> " + Hex(m.Payload, 12));
                            return m.Payload;
                        }
                    }
                    return null;
                }
            }

            public static Result Read(EarbudBattery owner, BluetoothBattery.BtDevice d)
            {
                Result r = new Result();
                Stopwatch clock = Stopwatch.StartNew();
                bool hasV2 = d.Services.Contains(SonyV2), hasV1 = d.Services.Contains(SonyV1);
                List<Guid> order = new List<Guid>();
                if (hasV2) order.Add(SonyV2);
                if (hasV1) order.Add(SonyV1);
                Channel ch = null;
                Guid used = Guid.Empty;
                foreach (Guid g in order)
                {
                    ch = Channel.Open(owner, d.Address, g, 1000, r.Log);
                    if (ch != null) { used = g; break; }
                }
                if (ch == null) return r;
                using (ch)
                {
                    Conversation c = new Conversation();
                    c.Ch = ch; c.Clock = clock; c.DeadlineMs = 4000; c.Log = r.Log;
                    // Headphones sometimes ignore the first request after connecting: ask twice.
                    byte[] init = c.Ask(new byte[] { 0x00, 0x00 }, 0x01, false, 800) ?? c.Ask(new byte[] { 0x00, 0x00 }, 0x01, false, 800);
                    if (init == null) { r.Log.Add("no reply to init"); return r; }
                    bool v1 = init.Length == 4, v2 = init.Length >= 8;
                    if (!v1 && !v2) { r.Unsupported = true; r.Log.Add("unknown init reply"); return r; }

                    byte[] funcs = null;
                    if (v2)
                    {
                        funcs = c.Ask(new byte[] { 0x06, 0x00 }, 0x07, true, 800);
                        // 0x22 powers a v1 headset off: v2 only when it has really shown it is v2.
                        if (used != SonyV2 && !ListsBattery(funcs))
                        { r.Unsupported = true; r.Log.Add("v2 not confirmed: no battery read sent"); return r; }
                    }
                    string n = (d.Name ?? "").Trim().ToLowerInvariant();
                    if (n.StartsWith("sony ")) n = n.Substring(5);
                    bool buds = n.StartsWith("wf-") || n.StartsWith("linkbuds")
                        || (funcs != null && (Lists(funcs, 0x21) || Lists(funcs, 0x29)));

                    byte get = v2 ? (byte)0x22 : (byte)0x10, rep = v2 ? (byte)0x23 : (byte)0x11;
                    List<byte> body = new List<byte>(), cases = new List<byte>();
                    if (v2)
                    {
                        if (funcs != null)
                        {
                            foreach (byte t in new byte[] { 0x09, 0x01, 0x08, 0x00 })
                                if (Lists(funcs, (byte)(0x20 | t))) body.Add(t);
                            if (Lists(funcs, 0x2A)) cases.Add(0x0A); else if (Lists(funcs, 0x22)) cases.Add(0x02);
                        }
                        if (body.Count == 0) body.AddRange(buds ? new byte[] { 0x09, 0x01 } : new byte[] { 0x08, 0x00 });
                        if (funcs == null && buds) cases.AddRange(new byte[] { 0x0A, 0x02 });
                    }
                    else
                    {
                        body.AddRange(buds ? new byte[] { 0x01, 0x00 } : new byte[] { 0x00 });
                        if (buds) cases.Add(0x02);
                    }

                    foreach (byte t in body)
                    {
                        byte[] p = c.Ask(new byte[] { get, t }, rep, true, 800);
                        if (p != null && ParseBody(p, v2, r)) break;
                    }
                    if (!r.Left.HasValue && !r.Right.HasValue && !r.Single.HasValue) { r.Log.Add("no battery reply"); return r; }
                    foreach (byte t in cases)
                    {
                        byte[] p = c.Ask(new byte[] { get, t }, rep, true, 800);
                        if (p != null && p.Length >= 4 && p[2] >= 1 && p[2] <= 100)
                        {
                            r.Case = p[2];
                            r.CaseState = State(p[3], p[2], v2);
                            break;
                        }
                    }
                    r.Protocol = v2 ? "Sony v2" : "Sony v1";
                    r.Ok = true;
                }
                return r;
            }

            private static bool Lists(byte[] funcs, byte code)
            {
                if (funcs == null || funcs.Length < 3) return false;
                int count = funcs[2];
                for (int i = 0; i < count && 3 + 2 * i < funcs.Length; i++)
                    if (funcs[3 + 2 * i] == code) return true;
                return false;
            }

            internal static bool ListsBattery(byte[] funcs)
            {
                foreach (byte f in new byte[] { 0x20, 0x21, 0x22, 0x28, 0x29, 0x2A }) if (Lists(funcs, f)) return true;
                return false;
            }

            // [code, type, level, status] or [code, type, L, Ls, R, Rs]. In the two-bud form a level
            // of 0 means that bud is not connected.
            internal static bool ParseBody(byte[] p, bool v2, Result r)
            {
                if (p.Length < 4) return false;
                byte type = p[1];
                if (type == 0x00 || type == 0x08)
                {
                    if (p[2] > 100) return false;
                    r.Single = p[2];
                    r.SingleState = State(p[3], p[2], v2);
                    return true;
                }
                if ((type == 0x01 || type == 0x09) && p.Length >= 6)
                {
                    if (p[2] >= 1 && p[2] <= 100) { r.Left = p[2]; r.LeftState = State(p[3], p[2], v2); }
                    if (p[4] >= 1 && p[4] <= 100) { r.Right = p[4]; r.RightState = State(p[5], p[4], v2); }
                    return r.Left.HasValue || r.Right.HasValue;
                }
                return false;
            }

            // v2: 0 not charging, 1 charging, 2 unknown, 3 charged. v1: 0, 1, 0xF0 unknown.
            internal static ChargeState State(byte s, int level, bool v2)
            {
                if (s == 0) return ChargeState.Discharging;
                if (s == 1) return level >= 100 ? ChargeState.Full : ChargeState.Charging;
                if (v2 && s == 3) return ChargeState.Full;
                return ChargeState.Unknown;
            }
        }

        // ---------- Samsung Galaxy Buds ----------

        internal static class Galaxy
        {
            // The buds announce their state by themselves right after the channel opens: nothing is
            // sent at all.
            public static Result Read(EarbudBattery owner, BluetoothBattery.BtDevice d)
            {
                Result r = new Result();
                Guid service;
                bool legacy = false;
                if (d.Services.Contains(GalaxyNew)) service = GalaxyNew;
                else if (d.Services.Contains(GalaxyLegacy)) { service = GalaxyLegacy; legacy = true; }
                else service = SerialPort;
                Channel ch = Channel.Open(owner, d.Address, service, 1200, r.Log);
                if (ch == null) return r;
                using (ch)
                {
                    List<byte> buf = new List<byte>();
                    Stopwatch t = Stopwatch.StartNew();
                    while (t.ElapsedMilliseconds < 1500 && buf.Count < 4096)
                    {
                        if (!ch.Receive(buf, 1500 - (int)t.ElapsedMilliseconds)) break;
                        byte[] status = Latest(buf, legacy);
                        if (status != null && Parse(status, legacy, d.Name, r))
                        {
                            r.Log.Add("status " + Hex(status, 12));
                            r.Protocol = "Galaxy Buds";
                            r.Ok = true;
                            return r;
                        }
                    }
                    r.Log.Add("no status frame (" + buf.Count + " bytes)");
                }
                return r;
            }

            // CRC-16/XMODEM: polynomial 0x1021, start 0, no reflection.
            internal static ushort Crc(IList<byte> b, int from, int count)
            {
                int crc = 0;
                for (int i = from; i < from + count; i++)
                {
                    crc ^= b[i] << 8;
                    for (int k = 0; k < 8; k++) crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x1021) : (crc << 1);
                    crc &= 0xFFFF;
                }
                return (ushort)crc;
            }

            // The newest valid status message (0x60 or 0x61): id byte first, then its data.
            internal static byte[] Latest(List<byte> b, bool legacy)
            {
                byte som = legacy ? (byte)0xFE : (byte)0xFD, eom = legacy ? (byte)0xEE : (byte)0xDD;
                for (int at = b.Count - 1; at >= 0; at--)
                {
                    if (b[at] != som || at + 3 >= b.Count) continue;
                    int size;
                    if (legacy) size = b[at + 2];
                    else
                    {
                        int header = b[at + 1] | (b[at + 2] << 8);
                        if ((header & 0x2000) != 0) continue;   // a fragment of something large
                        size = header & 0x3FF;
                    }
                    if (size < 3 || at + 3 + size >= b.Count || b[at + 3 + size] != eom) continue;
                    int idAt = at + 3, payload = size - 2;
                    ushort crc = (ushort)(b[idAt + payload] | (b[idAt + payload + 1] << 8));
                    if (Crc(b, idAt, payload) != crc) continue;
                    byte id = b[idAt];
                    if (id != 0x60 && id != 0x61) continue;
                    byte[] msg = new byte[payload];
                    for (int i = 0; i < payload; i++) msg[i] = b[idAt + i];
                    return msg;
                }
                return null;
            }

            // Positions from the id byte. 0x60: [2] left, [3] right, [7] case, [8] charging bits.
            // 0x61: [3] left, [4] right, [8] case. 0 = not connected; the case reports 101 when unknown.
            internal static bool Parse(byte[] m, bool legacy, string name, Result r)
            {
                int l, rr, c = -1;
                if (m[0] == 0x60)
                {
                    if (m.Length < 4) return false;
                    l = m[2]; rr = m[3];
                    if (!legacy && m.Length > 7) c = m[7];
                }
                else
                {
                    if (m.Length < 5) return false;
                    l = m[3]; rr = m[4];
                    if (!legacy && m.Length > 8) c = m[8];
                }
                if (l >= 1 && l <= 100) r.Left = l;
                if (rr >= 1 && rr <= 100) r.Right = rr;
                if (c >= 1 && c <= 100) r.Case = c;
                if (!r.Left.HasValue && !r.Right.HasValue) return false;
                r.LeftState = r.RightState = r.CaseState = ChargeState.Unknown;
                // Charging bits exist on the newer models only, and only in 0x60.
                if (m[0] == 0x60 && !legacy && m.Length > 8 && ReportsCharging(name, m[1]))
                {
                    byte bits = m[8];
                    if (r.Left.HasValue) r.LeftState = Bud((bits & 0x10) != 0, r.Left.Value);
                    if (r.Right.HasValue) r.RightState = Bud((bits & 0x04) != 0, r.Right.Value);
                    if (r.Case.HasValue) r.CaseState = Bud((bits & 0x01) != 0, r.Case.Value);
                }
                return true;
            }

            private static ChargeState Bud(bool charging, int level)
            {
                return charging ? (level >= 100 ? ChargeState.Full : ChargeState.Charging) : ChargeState.Discharging;
            }

            // Buds2 from revision 10, Buds2 Pro from 11, and every model after them.
            internal static bool ReportsCharging(string name, int revision)
            {
                string n = (name ?? "").ToLowerInvariant();
                if (n.Contains("buds2 pro")) return revision >= 11;
                if (n.Contains("buds2")) return revision >= 10;
                return n.Contains("buds fe") || n.Contains("buds3") || n.Contains("buds4") || n.Contains("buds core") || n.Contains("buds on");
            }
        }

        // ---------- Nothing / CMF ----------

        internal static class NothingEar
        {
            // 55, control (2, LE), command (2, LE), length (2, LE), sequence, payload, CRC-16/MODBUS
            // (LE, when control bit 0x20 is set) over everything before it. Battery: read 0xC007, the
            // reply is 0x4007 (or the unsolicited 0xE001).
            internal static byte[] Request(byte seq)
            {
                byte[] f = new byte[10];
                f[0] = 0x55; f[1] = 0x60; f[2] = 0x01; f[3] = 0x07; f[4] = 0xC0; f[5] = 0; f[6] = 0; f[7] = seq;
                ushort crc = Crc(f, 0, 8);
                f[8] = (byte)crc; f[9] = (byte)(crc >> 8);
                return f;
            }

            internal static ushort Crc(IList<byte> b, int from, int count)
            {
                int crc = 0xFFFF;
                for (int i = from; i < from + count; i++)
                {
                    crc ^= b[i];
                    for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1;
                }
                return (ushort)crc;
            }

            public static Result Read(EarbudBattery owner, BluetoothBattery.BtDevice d)
            {
                Result r = new Result();
                Channel ch = Channel.Open(owner, d.Address, NothingLink, 1200, r.Log);
                if (ch == null) return r;
                using (ch)
                {
                    if (!ch.Send(Request(1), 500)) { r.Log.Add("send failed"); return r; }
                    List<byte> buf = new List<byte>();
                    Stopwatch t = Stopwatch.StartNew();
                    while (t.ElapsedMilliseconds < 1500 && buf.Count < 4096)
                    {
                        if (!ch.Receive(buf, 1500 - (int)t.ElapsedMilliseconds)) break;
                        int outcome = Parse(buf, r);
                        if (outcome == 1) { r.Protocol = "Nothing"; r.Ok = true; return r; }
                        if (outcome == -1) { r.Unsupported = true; r.Log.Add("battery not supported"); return r; }
                    }
                    r.Log.Add("no battery reply (" + buf.Count + " bytes)");
                }
                return r;
            }

            // 1 = battery found, -1 = this model does not report it, 0 = not yet.
            internal static int Parse(List<byte> b, Result r)
            {
                int at = 0;
                while (at < b.Count)
                {
                    if (b[at] != 0x55) { at++; continue; }
                    if (b.Count - at < 8) return 0;
                    int len = b[at + 5] | (b[at + 6] << 8);
                    if (len > 4096) { at++; continue; }
                    int crcLen = (b[at + 1] & 0x20) != 0 ? 2 : 0;
                    int total = 8 + len + crcLen;
                    if (b.Count - at < total) return 0;
                    if (crcLen > 0 && Crc(b, at, 8 + len) != (b[at + 8 + len] | (b[at + 9 + len] << 8))) { at++; continue; }
                    int cmd = b[at + 3] | (b[at + 4] << 8);
                    if ((cmd | 0x8000) == 0xC007 || cmd == 0xE001)
                    {
                        if (len == 0) return -1;
                        byte[] p = new byte[len];
                        for (int i = 0; i < len; i++) p[i] = b[at + 8 + i];
                        r.Log.Add("battery " + Hex(p, 12));
                        if (Battery(p, r)) return 1;
                    }
                    at += total;
                }
                return 0;
            }

            // [count, (part, status) x count]: part 2 left, 3 right, 4 case, 6 a single battery;
            // status: level in the low 7 bits, charging in the top bit.
            internal static bool Battery(byte[] p, Result r)
            {
                if (p.Length < 1) return false;
                int n = p[0];
                for (int i = 0; i < n; i++)
                {
                    int at = 1 + 2 * i;
                    if (at + 1 >= p.Length) break;
                    byte part = p[at], st = p[at + 1];
                    int level = st & 0x7F;
                    if (level > 100) continue;
                    ChargeState s = (st & 0x80) != 0 ? (level >= 100 ? ChargeState.Full : ChargeState.Charging) : ChargeState.Discharging;
                    switch (part)
                    {
                        case 0x02: r.Left = level; r.LeftState = s; break;
                        case 0x03: r.Right = level; r.RightState = s; break;
                        case 0x04: r.Case = level; r.CaseState = s; break;
                        case 0x06: r.Single = level; r.SingleState = s; break;
                    }
                }
                return r.Left.HasValue || r.Right.HasValue || r.Single.HasValue;
            }
        }
    }
}
