using System;
using System.Collections.Generic;

namespace LoadView
{
    // The devices VendorBattery knows and how each is asked. Every entry is a fact about the device
    // - its IDs, the question its maker's app asks, where the answer has the level - written down
    // from BatTray (MIT) and checked against the Linux kernel, SDL, HaloBattery and BatteryHub; where
    // they disagree, the one shown right on real hardware wins, and the comment says so.
    //
    // A reply is only taken when it is unmistakably the answer: its header echoes the question, and
    // its values are in range. Anything else is someone else's report and goes by.
    internal static partial class VendorCatalog
    {
        public static List<VendorModel> All()
        {
            List<VendorModel> l = new List<VendorModel>();
            AddControllers(l);
            AddGaming(l);
            AddOem(l);
            AddHeadsetMakers(l);
            AddCompx(l);
            return l;
        }

        // ---- helpers ----------------------------------------------------------------------------

        private static VendorProto P(string name, string source, Func<HidInfo, bool> fits, VendorAsk ask)
        {
            VendorProto p = new VendorProto();
            p.Name = name;
            p.Source = source;
            p.Fits = fits;
            p.Ask = ask;
            return p;
        }

        private static VendorModel Add(List<VendorModel> l, VendorProto p, ushort vid, string name, BatteryKind kind, bool receiver, params ushort[] pids)
        {
            VendorModel m = new VendorModel();
            m.Vid = vid;
            m.Pids = pids;
            m.Name = name;
            m.Kind = kind;
            m.Receiver = receiver;
            m.Proto = p;
            l.Add(m);
            return m;
        }

        // A vendor collection that takes and gives reports of one size.
        private static Func<HidInfo, bool> IC(ushort page, ushort usage, int n)
        {
            return delegate(HidInfo h) { return h.UsagePage == page && h.Usage == usage && h.InLen == n && h.OutLen == n; };
        }

        private static bool Same(string a, string b) { return string.Equals((a ?? "").Trim(), b, StringComparison.OrdinalIgnoreCase); }
        private static bool Has(string a, string b) { return (a ?? "").IndexOf(b, StringComparison.OrdinalIgnoreCase) >= 0; }
        private static bool IfaceStarts(HidInfo h, string s) { return h.Iface.StartsWith(s, StringComparison.Ordinal); }

        private static bool Gamepad(HidInfo h) { return h.UsagePage == 1 && (h.Usage == 5 || h.Usage == 4); }

        private const ChargeState Dis = ChargeState.Discharging, Chg = ChargeState.Charging, Full = ChargeState.Full,
            Unk = ChargeState.Unknown;

        // =========================================================================================
        // Game controllers
        // =========================================================================================

        private static void AddControllers(List<VendorModel> l)
        {
            // ---- PlayStation (Sony) --------------------------------------------------------------
            // Only listened to. Over USB every report carries the battery. Over Bluetooth a freshly
            // connected controller sends a short report without it, and the only way to the full one
            // is to read one of its feature reports - which switches it for good (until it is turned
            // off): other games then stop seeing it through DirectInput. BatTray does that; LoadView
            // does not. Steam does it for its own reasons, and then LoadView reads along.
            VendorProto sony = P("PlayStation controller reports", "Sony", Gamepad, AskSony);
            sony.ListenOnly = true;
            sony.EveryMin = 1;
            Add(l, sony, 0x054C, "DualSense", BatteryKind.Gamepad, false, 0x0CE6).Variant = 5;
            Add(l, sony, 0x054C, "DualSense Edge", BatteryKind.Gamepad, false, 0x0DF2).Variant = 5;
            Add(l, sony, 0x054C, "DualShock 4", BatteryKind.Gamepad, false, 0x05C4, 0x09CC).Variant = 4;
            // The DualShock 4 USB wireless adaptor (not in BatTray): the same report, and a bit for
            // "no controller connected".
            Add(l, sony, 0x054C, "DualShock 4", BatteryKind.Gamepad, true, 0x0BA0).Variant = 41;

            // ---- Nintendo Switch Pro Controller, Joy-Con ------------------------------------------
            // Listened to as well: the battery is in the full report, which the controller sends once
            // Steam (or another program) has asked for it; the command for that changes its mode.
            VendorProto sw = P("Switch controller reports", "Nintendo", Gamepad, AskSwitch);
            sw.ListenOnly = true;
            sw.EveryMin = 1;
            Add(l, sw, 0x057E, "Switch Pro Controller", BatteryKind.Gamepad, false, 0x2009);
            Add(l, sw, 0x057E, "Joy-Con (L)", BatteryKind.Gamepad, false, 0x2006);
            Add(l, sw, 0x057E, "Joy-Con (R)", BatteryKind.Gamepad, false, 0x2007);

            // ---- 8BitDo in D-input mode: the battery byte in the controller's own input report -----
            // Never the 0x06 feature read SDL uses to switch older pads to that report (another
            // mode switch other games notice); never an Xbox-mode receiver's gamepad collection.
            VendorProto bitdo = P("8BitDo input report", "8BitDo", delegate(HidInfo h)
            {
                int min = h.Pid == 0x6012 ? 34 : 15;
                return h.UsagePage == 1 && h.Usage == 5 && h.InLen >= min && h.InLen <= 128;
            }, AskBitdo);
            bitdo.ListenOnly = true;
            bitdo.EveryMin = 1;
            // Variant 1: the controller's report 0x01 has the byte as well (SDL and HaloBattery
            // trust it there); the others only in report 0x04.
            Add(l, bitdo, 0x2DC8, "8BitDo Ultimate 2 Wireless", BatteryKind.Gamepad, false, 0x6012).Variant = 1;
            Add(l, bitdo, 0x2DC8, "8BitDo Ultimate 2 Wireless", BatteryKind.Gamepad, true, 0x6013);
            Add(l, bitdo, 0x2DC8, "8BitDo Ultimate", BatteryKind.Gamepad, false, 0x202F).Variant = 1;
            Add(l, bitdo, 0x2DC8, "8BitDo Ultimate", BatteryKind.Gamepad, false, 0x202E).Gate = delegate(HidInfo h) { return !Has(h.Product, "retro 87"); };
            Add(l, bitdo, 0x2DC8, "8BitDo Ultimate 3C+", BatteryKind.Gamepad, false, 0x2067).Variant = 1;
            Add(l, bitdo, 0x2DC8, "8BitDo Pro 3", BatteryKind.Gamepad, false, 0x6009).Variant = 1;
            Add(l, bitdo, 0x2DC8, "8BitDo Pro 2", BatteryKind.Gamepad, false, 0x6003, 0x6006);
            Add(l, bitdo, 0x2DC8, "8BitDo SN30 Pro", BatteryKind.Gamepad, false, 0x6001, 0x6101);
            Add(l, bitdo, 0x2DC8, "8BitDo SF30 Pro", BatteryKind.Gamepad, false, 0x6000, 0x6100);
            Add(l, bitdo, 0x2DC8, "8BitDo Ultimate 2.4G", BatteryKind.Gamepad, true, 0x3012, 0x3013, 0x3109);
            Add(l, bitdo, 0x2DC8, "8BitDo Ultimate Bluetooth", BatteryKind.Gamepad, false, 0x6007);
            Add(l, bitdo, 0x2DC8, "8BitDo controller", BatteryKind.Gamepad, false, 0x3106);
            // Not the Ultimate 2C (301A, 301B, 310A): neither SDL nor 8BitDo's own software reads a
            // battery from it.

            // The Ultimate 2 Wireless's 2.4 GHz receiver in Xbox mode: its own vendor channel
            // (confirmed on hardware by HaloBattery). BatTray first asks a link status (0x20) nobody
            // else confirms; a switched-off controller simply does not answer 0x21 with a level.
            VendorProto bitdoRx = P("8BitDo receiver", "8BitDo", delegate(HidInfo h)
            {
                return (h.UsagePage == 0xFF7A || h.UsagePage == 0xFFA0) && h.Usage == 1 && h.InLen == 64 && h.OutLen == 64;
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x81, 0x04, 0x21, 0x01, 0x00, 0x00, 0x06 }, 380, delegate(byte[] f)
                {
                    if (f[0] != 0x02 || f[1] != 0x04 || f[4] != 0x21 || f[6] != 6) return null;
                    return f[18] >= 1 && f[18] <= 100 ? VendorLevel.Of(f[18], Unk) : (VendorLevel?)null;
                });
            });
            Add(l, bitdoRx, 0x2DC8, "8BitDo Ultimate 2 Wireless", BatteryKind.Gamepad, true, 0x310B);
            // The Ultimate 3C+ receiver (HaloBattery, hardware; not in BatTray).
            VendorProto bitdo3c = P("8BitDo receiver", "8BitDo", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFFA0 && h.Usage == 1 && h.InLen >= 22 && h.OutLen >= 3;
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x81, 0x85, 0xC0 }, 380, delegate(byte[] f)
                {
                    if (f[0] != 0x02 || (f[1] != 0x04 && f[1] != 0x05) || f[4] != 0xC0) return null;
                    return f[21] >= 1 && f[21] <= 100 ? VendorLevel.Of(f[21], Unk) : (VendorLevel?)null;
                });
            });
            Add(l, bitdo3c, 0x2DC8, "8BitDo Ultimate 3C+", BatteryKind.Gamepad, true, 0x2069);

            // ---- GameSir: G7 Pro 8K, Cyclone 2 -----------------------------------------------------
            // GameSir Connect's "read current profile" (0F 0B), which answers with the state. For the
            // Cyclone 2 BatTray sends a "heartbeat" (0F F2) found nowhere else; HaloBattery reads it
            // with 0F 0B on hardware, and so does LoadView.
            VendorProto gsConnect = P("GameSir Connect", "GameSir", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFFF0 && h.Usage == 0x40 && h.InLen == 64 && h.OutLen == 64;
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x0F, 0x0B }, 400, delegate(byte[] f) { return ParseGameSir(f, m.Variant == 2); });
            });
            Add(l, gsConnect, 0x3537, "GameSir G7 Pro 8K", BatteryKind.Gamepad, false, 0x10C5, 0x10B7, 0x10C7, 0x10C9, 0x10CB, 0x10CD, 0x10FD);
            Add(l, gsConnect, 0x3537, "GameSir G7 Pro 8K", BatteryKind.Gamepad, true, 0x1035, 0x10B9, 0x10C6, 0x10C8, 0x10CA, 0x10CC, 0x10CE, 0x10FE);
            Add(l, gsConnect, 0x3537, "GameSir Cyclone 2", BatteryKind.Gamepad, true, 0x100B, 0x0575).Variant = 2;

            // ---- GameSir Tarantula Pro, Nova Pro (SAPJoy) ------------------------------------------
            // "Get device info"; the level is 0xFF while charging. One ID serves several models: the
            // name comes from the product string.
            VendorProto sapjoy = P("GameSir device info", "GameSir", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFFA0 && h.Usage == 1 && h.InLen == 64 && h.OutLen == 32 && h.FeatLen == 0;
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x07, 0x03, 0x0A, 0x01 }, 400, ParseSapjoy);
            });
            Add(l, sapjoy, 0x3537, "GameSir controller", BatteryKind.Gamepad, true, 0x103E, 0x1050).NameFromProduct = true;
            Add(l, sapjoy, 0x3537, "GameSir Nova Pro", BatteryKind.Gamepad, false, 0x100E);

            // ---- Flydigi Vader 5 Pro, Apex 5, Apex 6 -----------------------------------------------
            // Framing and the battery byte as SDL has them. Not the "acquire" command SDL sends to
            // take the controller over.
            VendorProto flydigi = P("Flydigi", "Flydigi", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFFA0 && h.Usage == 1 && h.InLen >= 12 && h.InLen <= 128 && h.OutLen >= 6 && h.OutLen <= 128;
            }, AskFlydigi);
            Add(l, flydigi, 0x37D7, "Flydigi Vader 5 Pro", BatteryKind.Gamepad, true, 0x2401);
            Add(l, flydigi, 0x37D7, "Flydigi Apex 5", BatteryKind.Gamepad, true, 0x2501);
            Add(l, flydigi, 0x37D7, "Flydigi Apex 6", BatteryKind.Gamepad, true, 0x2502);
        }

        // ---- PlayStation ------------------------------------------------------------------------

        private static VendorLevel? AskSony(IVendorPort p, VendorModel m)
        {
            bool ds5 = m.Variant == 5, dongle = m.Variant == 41, bt = p.Info.Bluetooth, basic = false;
            p.Flush();
            VendorLevel? l = VendorIo.Listen(p, 300, delegate(byte[] f)
            {
                if (bt && f[0] == 0x01) { basic = true; return null; }
                return ParseSony(f, ds5, bt, dongle);
            });
            if (!l.HasValue && basic)
                p.Note("Bluetooth basic mode: no battery in its reports (LoadView does not switch it; Steam does)");
            return l;
        }

        internal static VendorLevel? ParseSony(byte[] f, bool ds5, bool bt, bool dongle)
        {
            if (ds5)
            {
                if (!bt) return f[0] == 0x01 && f.Length >= 64 ? DualSense(f[53]) : null;
                if (f[0] != 0x31 || f.Length < 78 || !SonyCrcOk(f)) return null;
                return DualSense(f[54]);
            }
            if (!bt)
            {
                if (f[0] != 0x01 || f.Length < 64) return null;
                if (dongle && (f[31] & 0x04) != 0) return VendorLevel.Sleeping();   // the adaptor, no controller
                return DualShock4(f[30]);
            }
            if (f[0] != 0x11 || f.Length < 78 || (f[1] & 0x80) == 0 || !SonyCrcOk(f)) return null;
            return DualShock4(f[32]);
        }

        // A Bluetooth report ends in a CRC-32 of 0xA1 and the report's first 74 bytes.
        private static bool SonyCrcOk(byte[] f)
        {
            uint want = (uint)(f[74] | f[75] << 8 | f[76] << 16 | f[77] << 24);
            return VendorIo.Crc32(0xA1, f, 0, 74) == want;
        }

        // Level 0..10 in the low nibble, each a tenth (so the middle of it: 5, 15 .. 95, 100); state
        // in the high one: 0 on battery, 1 charging, 2 full, others errors.
        internal static VendorLevel? DualSense(byte b)
        {
            int level = b & 0x0F, state = b >> 4;
            if (state == 2) return VendorLevel.Coarse(100, Full);
            if ((state != 0 && state != 1) || level > 10) return null;
            return VendorLevel.Coarse(Math.Min(level * 10 + 5, 100), state == 1 ? Chg : Dis);
        }

        // Bit 4 is the cable, not charging. On the cable 11 is full, 14 and 15 are charging errors -
        // BatTray shows those as "full 100 %", and leaves out the middle of the step on the cable.
        internal static VendorLevel? DualShock4(byte b)
        {
            int level = b & 0x0F;
            bool cable = (b & 0x10) != 0;
            if (cable)
            {
                if (level <= 9) return VendorLevel.Coarse(level * 10 + 5, Chg);
                if (level == 10) return VendorLevel.Coarse(100, Chg);
                if (level == 11) return VendorLevel.Coarse(100, Full);
                return null;
            }
            if (level <= 9) return VendorLevel.Coarse(level * 10 + 5, Dis);
            if (level == 10) return VendorLevel.Coarse(100, Dis);
            return null;
        }

        // ---- Switch --------------------------------------------------------------------------------

        private static VendorLevel? AskSwitch(IVendorPort p, VendorModel m)
        {
            bool simple = false;
            p.Flush();
            VendorLevel? l = VendorIo.Listen(p, 300, delegate(byte[] f)
            {
                if (f[0] == 0x3F) { simple = true; return null; }
                return ParseSwitch(f);
            });
            if (!l.HasValue && simple) p.Note("simple mode: no battery in its reports (Steam switches it)");
            return l;
        }

        // Reports 0x21, 0x30, 0x31: byte 2's high nibble is the level in five steps (0, 2, 4, 6, 8)
        // plus a charging bit; bit 0 is "powered by the console or the cable". Five steps make 0, 25,
        // 50, 75 and 100 %, as SDL shows them (BatTray's 100/70/35/10/0 is its own).
        internal static VendorLevel? ParseSwitch(byte[] f)
        {
            if (f.Length < 3 || (f[0] != 0x21 && f[0] != 0x30 && f[0] != 0x31)) return null;
            int b = f[2], level = (b >> 4) & 0x0E;
            if (level > 8) return null;
            bool charging = (b & 0x10) != 0, powered = (b & 0x01) != 0;
            ChargeState s = charging ? (level == 8 ? Full : Chg) : (powered && level == 8 ? Full : Dis);
            return VendorLevel.Coarse(level * 100 / 8, s);
        }

        // ---- 8BitDo ------------------------------------------------------------------------------

        private static VendorLevel? AskBitdo(IVendorPort p, VendorModel m)
        {
            p.Flush();
            return VendorIo.Listen(p, 430, delegate(byte[] f) { return ParseBitdo(f, m.Variant == 1); });
        }

        // Byte 14: bit 7 charging, bits 0..6 the percentage (SDL, HaloBattery). Zero is refused.
        internal static VendorLevel? ParseBitdo(byte[] f, bool report1Too)
        {
            if (f.Length < 15 || !(f[0] == 0x04 || (f[0] == 0x01 && report1Too))) return null;
            int b = f[14], pct = b & 0x7F;
            if (pct == 0 || pct > 100) return null;
            return VendorLevel.Of(pct, (b & 0x80) != 0 ? VendorLevel.Powered(pct) : Dis);
        }

        // ---- GameSir -----------------------------------------------------------------------------

        // Report 0x12: byte 36 the percentage, byte 35 the state (0 on battery, 1 charging, 2 full).
        // A receiver with no controller paired sends the ID and zeros.
        internal static VendorLevel? ParseGameSir(byte[] f, bool cyclone)
        {
            if (f.Length < 37 || f[0] != 0x12) return null;
            bool any = false;
            for (int i = 1; i < (cyclone ? 5 : f.Length); i++) if (f[i] != 0) { any = true; break; }
            if (!any || f[36] > 100) return null;
            int pct = f[36];
            ChargeState s;
            switch (f[35])
            {
                case 0: s = Dis; break;
                case 1: s = VendorLevel.Powered(pct); break;
                case 2: s = Full; break;
                default: s = cyclone ? Chg : Unk; break;
            }
            return VendorLevel.Of(pct, s);
        }

        // Report 0x06 [length, 0A 01, id, firmware, address, battery, type]: 0xFF while charging.
        internal static VendorLevel? ParseSapjoy(byte[] f)
        {
            if (f.Length < 15 || f[0] != 0x06 || f[2] != 0x0A || f[3] != 0x01 || f[1] < 14 || f[1] > 63) return null;
            if (f[13] == 0xFF) return VendorLevel.Of(-1, Chg);
            return f[13] <= 100 ? VendorLevel.Of(f[13], Dis) : (VendorLevel?)null;
        }

        // ---- Flydigi -----------------------------------------------------------------------------

        private static VendorLevel? AskFlydigi(IVendorPort p, VendorModel m)
        {
            byte id = p.Info.Pid == 0x2501 ? (byte)0x03 : (byte)0x00;
            // Which generation of firmware: the link byte means different things.
            byte[] arch = FlydigiAsk(p, id, 0x07, 400);
            bool modern = arch != null && arch.Length > 4 && arch[3] == 0x01 && arch[4] == 0x00;
            byte[] info = FlydigiAsk(p, id, 0x01, 650);
            if (info == null) return null;
            VendorLevel? l = ParseFlydigiInfo(info, p.Info.Pid, modern);
            if (!l.HasValue && info.Length > 11) p.Note("model " + info[5] + ", link " + info[6] + ", battery 0x" + info[11].ToString("X2"));
            return l;
        }

        private static byte[] FlydigiAsk(IVendorPort p, byte id, byte cmd, int ms)
        {
            byte[] payload = null;
            VendorIo.Ask(p, new byte[] { id, 0x5A, 0xA5, cmd, (byte)(cmd == 0x01 ? 0x02 : 0x00), 0x00 }, ms, delegate(byte[] f)
            {
                byte[] pl = FlydigiPayload(f);
                if (pl == null || pl[2] != cmd) return false;
                payload = pl;
                return true;
            });
            return payload;
        }

        // The reply from 5A A5 on: with or without a report ID (0x00, or 0x04 for the Apex 5) first.
        internal static byte[] FlydigiPayload(byte[] f)
        {
            int at;
            if (f.Length >= 3 && f[0] == 0x5A && f[1] == 0xA5) at = 0;
            else if (f.Length >= 4 && (f[0] == 0x00 || f[0] == 0x04) && f[1] == 0x5A && f[2] == 0xA5) at = 1;
            else return null;
            byte[] pl = new byte[f.Length - at];
            Array.Copy(f, at, pl, 0, pl.Length);
            return pl.Length >= 12 ? pl : null;
        }

        // Byte 5 the model, byte 6 the link, byte 11 the battery: state in the high nibble (0 on
        // battery, 1 charging, 2 full), steps in the low one - of 20 %, of 10 % on the Apex 6.
        internal static VendorLevel? ParseFlydigiInfo(byte[] pl, ushort pid, bool modern)
        {
            if (pl == null || pl.Length < 12 || pl[2] != 0x01) return null;
            int model = pl[5];
            bool known;
            switch (pid)
            {
                case 0x2401: known = model == 130; break;
                case 0x2501: known = model == 128 || model == 129 || model == 133 || model == 134 || model == 135; break;
                case 0x2502: known = model == 149 || model == 150 || model == 152; break;
                default: known = false; break;
            }
            if (!known) return null;
            int link = pl[6];
            if (modern ? link > 1 : (link < 1 || link > 2)) return null;
            int state = pl[11] >> 4, step = pl[11] & 0x0F, max = pid == 0x2502 ? 10 : 5;
            if (state == 2) return VendorLevel.Coarse(100, Full);
            if (state > 1 || step > max) return null;
            return VendorLevel.Coarse(step * 100 / max, state == 1 ? Chg : Dis);
        }
    }
}
