using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace LoadView
{
    // Logitech mice, keyboards and headsets, through HID++ 2.0 - Logitech's own protocol, which its
    // receivers (Unifying, Bolt, Lightspeed) and its devices on a cable or over Bluetooth all speak.
    // Windows' own HID driver carries it: no Logitech software, no driver, no administrator rights.
    //
    // Written from the protocol as Solaar (the long-standing open-source Logitech manager) and
    // BatTray (github.com/MertBak/battray, MIT) implement it, and checked against both:
    //   * a request is [0x10 short | 0x11 long, device index, feature index, function << 4 | sw id,
    //     parameters...]; the reply echoes the first four bytes, an error has 0xFF (HID++ 2.0) or
    //     0x8F (HID++ 1.0) in place of the feature index;
    //   * the root feature (index 0) maps a feature ID to the index this device gives it;
    //   * device index 0xFF is the device on the end of the cable (or Bluetooth link); a receiver
    //     forwards indexes 1..6 to the devices paired with it.
    // The battery comes from whichever of four features the device has: Unified Battery (0x1004,
    // newer devices), Battery Status (0x1000), Battery Voltage (0x1001, older gaming mice) or ADC
    // Measurement (0x1F20, headsets). Only reading functions are ever sent.
    internal sealed class LogitechBattery
    {
        private const ushort Vid = 0x046D;
        // Our software ID, echoed in every reply. Others in use: 0x07 OpenRGB, 0x0A LGSTrayEx,
        // 0x0B Solaar, 0x0D G HUB, 0x0F device firmware.
        internal const byte SwId = 0x0C;
        private const int ReplyMs = 300;

        internal const ushort FeatRoot = 0x0000, FeatName = 0x0005, FeatUnified = 0x1004, FeatStatus = 0x1000,
            FeatVoltage = 0x1001, FeatAdc = 0x1F20;
        private static readonly ushort[] BatteryFeatures = { FeatUnified, FeatStatus, FeatVoltage, FeatAdc };

        // What was learnt about one device index on one receiver: which battery feature it has, at
        // which index, and what it is called. Cached, because finding out costs several round trips.
        private sealed class Known
        {
            public ushort Feature;          // 0 = has no battery feature
            public byte Index;
            public string Name;
            public BatteryKind Kind;
            public DateTime RetryUtc;       // for an index that did not answer: when to ask again
            public bool Absent;
        }
        private readonly Dictionary<string, Known> _known = new Dictionary<string, Known>();
        // Indexes that have had a battery before: a device that stops answering there is most likely
        // asleep, and is asked again on the next pass rather than in ten minutes.
        private readonly HashSet<string> _hadBattery = new HashSet<string>();

        public List<BatteryReading> Read(List<HidInfo> all)
        {
            List<BatteryReading> list = new List<BatteryReading>();
            if (!HidInfo.Usable) return list;

            // One channel per device interface: the long-report collection where there is one.
            Dictionary<string, HidInfo> pick = new Dictionary<string, HidInfo>();
            foreach (HidInfo hi in all)
            {
                if (hi.Vid != Vid || (hi.UsagePage != 0xFF00 && hi.UsagePage != 0xFF43)) continue;
                bool longR = hi.InLen == 20 && hi.OutLen == 20, shortR = hi.InLen == 7 && hi.OutLen == 7;
                if (!longR && !shortR) continue;
                HidInfo have;
                if (!pick.TryGetValue(hi.Physical, out have) || (longR && have.OutLen != 20)) pick[hi.Physical] = hi;
            }

            foreach (HidInfo hi in pick.Values)
            {
                HidChannel ch = HidChannel.Open(hi.Path, true);
                if (ch == null) continue;
                using (ch)
                {
                    Hidpp p = new Hidpp(ch, hi.OutLen == 20);
                    // On the end of a cable or a Bluetooth link the device itself answers at 0xFF
                    // (with protocol 2.0 or later). A receiver does not, and its devices are 1..6.
                    bool direct = Probe(hi, p, 0xFF, list, true);
                    if (direct) continue;
                    for (byte idx = 1; idx <= 6; idx++) Probe(hi, p, idx, list, false);
                }
            }
            return list;
        }

        // True when something answered at this index (whether or not it has a battery).
        private bool Probe(HidInfo hi, Hidpp p, byte idx, List<BatteryReading> into, bool direct)
        {
            string key = hi.Physical + "|" + idx;
            Known k;
            DateTime now = DateTime.UtcNow;
            if (_known.TryGetValue(key, out k) && k.Absent && now < k.RetryUtc) return false;

            if (k == null || k.Absent)
            {
                k = Learn(p, idx, direct ? hi.Product : null);
                if (k == null)
                {
                    Known gone = new Known();
                    gone.Absent = true;
                    // Nothing there: ask again in ten minutes, not on every pass - each silent index
                    // costs a timeout. A device that was there is probably asleep: next pass.
                    gone.RetryUtc = _hadBattery.Contains(key) ? now : now.AddMinutes(10);
                    _known[key] = gone;
                    return false;
                }
                _known[key] = k;
            }
            if (k.Feature == 0) return true;

            BatteryReading r;
            if (!ReadBattery(p, idx, k, out r))
            {
                // Asleep, switched off, or re-paired with different feature indexes: learn it
                // again next time rather than trust the cache.
                _known.Remove(key);
                return true;
            }
            r.Id = "logi:" + hi.Pid.ToString("x4") + ":" + idx + ":" + BatteryReading.IdPart(k.Name);
            into.Add(r);
            _hadBattery.Add(key);
            return true;
        }

        private static Known Learn(Hidpp p, byte idx, string product)
        {
            // Root feature, function 1: protocol version. Older HID++ 1.0 devices answer with an
            // error and are of no use here.
            byte[] v = p.Call(idx, 0, 1, new byte[] { 0, 0, 0x5A });
            if (v == null || v[4] < 2) return null;

            Known k = new Known();
            foreach (ushort f in BatteryFeatures)
            {
                byte fi = p.FeatureIndex(idx, f);
                if (fi != 0) { k.Feature = f; k.Index = fi; break; }
            }
            if (k.Feature == 0) return k;

            k.Kind = BatteryKind.Other;
            byte ni = p.FeatureIndex(idx, FeatName);
            if (ni != 0)
            {
                k.Name = p.Name(idx, ni);
                byte[] t = p.Call(idx, ni, 2, null);
                if (t != null) k.Kind = KindOf(t[4]);
            }
            if (string.IsNullOrEmpty(k.Name)) k.Name = string.IsNullOrEmpty(product) ? "Logitech device " + idx : product;
            if (k.Feature == FeatAdc) k.Kind = BatteryKind.Headset;
            else if (k.Kind == BatteryKind.Other) k.Kind = BluetoothBattery.KindFromName(k.Name);
            return k;
        }

        // DEVICE_NAME getDeviceType, as Solaar lists the values.
        internal static BatteryKind KindOf(byte t)
        {
            switch (t)
            {
                case 0: case 2: return BatteryKind.Keyboard;       // keyboard, numpad
                case 3: case 4: case 5: return BatteryKind.Mouse;  // mouse, touchpad, trackball
            }
            return BatteryKind.Other;                              // remote, presenter, receiver
        }

        private static bool ReadBattery(Hidpp p, byte idx, Known k, out BatteryReading r)
        {
            r = new BatteryReading();
            r.Name = k.Name;
            r.Kind = k.Kind;
            r.Source = "Logitech";
            // Unified Battery's status is function 1; the others report with function 0.
            byte[] a = p.Call(idx, k.Index, k.Feature == FeatUnified ? (byte)1 : (byte)0, null);
            if (a == null) return false;
            return Decode(k.Feature, a, 4, ref r);
        }

        // Pure, so it can be tested with the bytes Solaar documents. data[at..] are the reply's
        // parameters.
        internal static bool Decode(ushort feature, byte[] data, int at, ref BatteryReading r)
        {
            switch (feature)
            {
                case FeatUnified:
                {
                    int soc = data[at], level = data[at + 1];
                    r.State = StatusOf(data[at + 2]);
                    if (soc > 100) return false;
                    if (soc == 0)
                    {
                        // Some devices report only a level, as Solaar shows it: full, good, low,
                        // critical.
                        r.Approx = true;
                        soc = level >= 8 ? 90 : level >= 4 ? 50 : level >= 2 ? 20 : level >= 1 ? 5 : 0;
                        if (level == 0 && r.State != ChargeState.Charging) return false;
                    }
                    r.Percent = soc;
                    return true;
                }
                case FeatStatus:
                {
                    int level = data[at];
                    if (level == 0 || level > 100) return false;
                    r.Percent = level;
                    r.State = StatusOf(data[at + 2]);
                    return true;
                }
                case FeatVoltage:
                {
                    int mv = (data[at] << 8) | data[at + 1];
                    int flags = data[at + 2];
                    if (mv < 3000 || mv > 4500) return false;
                    r.Percent = Percent(mv);
                    r.Approx = true;
                    // Bit 7: on charge. Then bits 0-1: 0 charging, 1 full, 2 not charging.
                    if ((flags & 0x80) == 0) r.State = ChargeState.Discharging;
                    else r.State = (flags & 0x03) == 1 ? ChargeState.Full : ChargeState.Charging;
                    return true;
                }
                case FeatAdc:
                {
                    int mv = (data[at] << 8) | data[at + 1];
                    int flags = data[at + 2];
                    // Bit 0: the reading is valid (a headset that is on); bit 1: charging.
                    if ((flags & 0x01) == 0 || mv < 3000 || mv > 4500) return false;
                    r.Percent = Percent(mv);
                    r.Approx = true;
                    r.State = (flags & 0x02) != 0 ? ChargeState.Charging : ChargeState.Discharging;
                    return true;
                }
            }
            return false;
        }

        // Battery status byte shared by 0x1000 and 0x1004: discharging, recharging, almost full,
        // full, slow recharge, then two error states.
        internal static ChargeState StatusOf(byte s)
        {
            switch (s)
            {
                case 0: return ChargeState.Discharging;
                case 1: case 2: case 4: return ChargeState.Charging;
                case 3: return ChargeState.Full;
            }
            return ChargeState.Unknown;
        }

        // A lithium cell's voltage to a rough percentage: Solaar's table, interpolated.
        private static readonly int[,] Curve =
        {
            { 4186, 100 }, { 4067, 90 }, { 3989, 80 }, { 3922, 70 }, { 3859, 60 }, { 3811, 50 },
            { 3778, 40 }, { 3751, 30 }, { 3717, 20 }, { 3671, 10 }, { 3646, 5 }, { 3579, 2 }, { 3500, 0 }
        };

        internal static int Percent(int mv)
        {
            if (mv >= Curve[0, 0]) return 100;
            int last = Curve.GetLength(0) - 1;
            if (mv <= Curve[last, 0]) return 0;
            for (int i = 0; i < last; i++)
            {
                int vh = Curve[i, 0], ph = Curve[i, 1], vl = Curve[i + 1, 0], pl = Curve[i + 1, 1];
                if (mv >= vl && mv <= vh)
                    return (int)Math.Round(pl + (ph - pl) * (double)(mv - vl) / (vh - vl));
            }
            return 0;
        }

        // The request / reply exchange on one open collection.
        internal sealed class Hidpp
        {
            private readonly HidChannel _ch;
            private readonly bool _long;

            public Hidpp(HidChannel ch, bool longReports) { _ch = ch; _long = longReports; }

            public byte FeatureIndex(byte idx, ushort feature)
            {
                byte[] r = Call(idx, 0, 0, new byte[] { (byte)(feature >> 8), (byte)feature });
                return r == null ? (byte)0 : r[4];
            }

            public string Name(byte idx, byte nameIndex)
            {
                byte[] c = Call(idx, nameIndex, 0, null);
                if (c == null) return null;
                int len = Math.Min((int)c[4], 64);
                List<byte> bytes = new List<byte>();
                while (bytes.Count < len)
                {
                    byte[] part = Call(idx, nameIndex, 1, new byte[] { (byte)bytes.Count });
                    if (part == null) break;
                    int take = Math.Min(len - bytes.Count, part.Length - 4);
                    if (take <= 0) break;
                    for (int i = 0; i < take; i++) bytes.Add(part[4 + i]);
                }
                string s = Encoding.UTF8.GetString(bytes.ToArray());
                int nul = s.IndexOf('\0');
                if (nul >= 0) s = s.Substring(0, nul);
                s = s.Trim();
                return s.Length == 0 ? null : s;
            }

            // The reply (whole report, parameters from byte 4), or null on an error or no answer.
            public byte[] Call(byte idx, byte feature, byte function, byte[] args)
            {
                int len = _long ? 20 : 7;
                byte[] req = new byte[len];
                req[0] = (byte)(_long ? 0x11 : 0x10);
                req[1] = idx;
                req[2] = feature;
                req[3] = (byte)((function << 4) | SwId);
                if (args != null)
                    for (int i = 0; i < args.Length && 4 + i < len; i++) req[4 + i] = args[i];

                _ch.Flush();   // nothing left over from earlier requests or notifications
                if (!_ch.Write(req, ReplyMs)) return null;

                byte[] buf = new byte[64];
                Stopwatch sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < ReplyMs)
                {
                    int n = _ch.Read(buf, (int)Math.Max(1, ReplyMs - sw.ElapsedMilliseconds));
                    if (n < 0) return null;
                    switch (Match(buf, n, idx, feature, req[3]))
                    {
                        case 1:
                            byte[] r = new byte[Math.Max(n, 7)];
                            Array.Copy(buf, r, Math.Min(n, r.Length));
                            if (r.Length < 20) Array.Resize(ref r, 20);
                            return r;
                        case -1: return null;
                    }
                }
                return null;
            }

            // 1 = the reply to this request, -1 = an error reply to it, 0 = something else (a
            // notification, or the answer to somebody else's request).
            internal static int Match(byte[] b, int n, byte idx, byte feature, byte funcSw)
            {
                if (n < 7 || (b[0] != 0x10 && b[0] != 0x11)) return 0;
                // A Bluetooth device asked at 0xFF may answer as 0x00.
                if (b[1] != idx && !(idx == 0xFF && b[1] == 0x00)) return 0;
                if ((b[2] == 0xFF || b[2] == 0x8F) && b[3] == feature && b[4] == funcSw) return -1;
                return b[2] == feature && b[3] == funcSw ? 1 : 0;
            }
        }
    }
}
