using System;
using System.Collections.Generic;
using System.Globalization;

namespace LoadView
{
    // The mice and keyboards built on CompX, Sinowealth, RongYuan and similar firmware - Pulsar, VGN,
    // VXE, ATK, Lamzu, WLMouse, Glorious, AULA, Kysona and dozens more - plus Keychron, Endgame Gear,
    // Finalmouse, Apple and NuPhy.
    //
    // BatTray finds most of these by vendor ID or a word in the product name and sends its question to
    // any collection of the right page. Several of those IDs are shared by unrelated firmware, and on
    // some a report of that number is a firmware write. LoadView asks only listed models (from the
    // Linux kernel's hid-pulsar, OpenMouse, MyFinder, HaloBattery, BrimDeck and two Endgame Gear
    // reverse-engineering projects), only on a collection of exactly the documented shape, and only
    // when the device has exactly one such collection. Where BatTray's version would not work on
    // Windows (a wrong report ID, a buffer of the wrong size) or reads the wrong byte, it follows the
    // others.
    internal static partial class VendorCatalog
    {
        private static void AddCompx(List<VendorModel> l)
        {
            AddReport8(l);
            AddAurora(l);
            AddBy(l);
            AddRongYuan(l);
            AddKeychron(l);
            AddEndgame(l);
            AddFinalmouse(l);
            AddApple(l);
            AddNuphy(l);
        }

        // "pid name;pid/pid name;..." - a compact list.
        private static void Table(string table, Action<ushort, string> each)
        {
            foreach (string item in table.Split(';'))
            {
                string t = item.Trim();
                if (t.Length == 0) continue;
                int sp = t.IndexOf(' ');
                foreach (string pid in t.Substring(0, sp).Split('/'))
                    each(ushort.Parse(pid, NumberStyles.HexNumber, CultureInfo.InvariantCulture), t.Substring(sp + 1).Trim());
            }
        }

        // ---- A: CompX "report 8" (17 bytes, sum 0x55) -------------------------------------------------
        //
        // On interface 1, collection FF02:0002, input and output report 8 of exactly 17 bytes (Linux's
        // hid-pulsar checks the same). Battery 08 04, link 08 03 (both with zero payload: reads).

        private static void AddReport8(List<VendorModel> l)
        {
            VendorProto r8 = P("CompX report 8", "Other", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF02 && h.Usage == 0x0002 && h.InLen == 17 && h.OutLen == 17 && IfaceStarts(h, "mi_01");
            }, AskReport8);
            HashSet<string> seen = new HashSet<string>();
            Action<ushort, string, bool, ushort[]> add = delegate(ushort vid, string name, bool rx, ushort[] pids)
            {
                List<ushort> fresh = new List<ushort>();
                foreach (ushort p in pids) if (seen.Add(vid.ToString("X4") + p.ToString("X4"))) fresh.Add(p);
                if (fresh.Count == 0) return;
                VendorModel m = Add(l, r8, vid, name, BatteryKind.Mouse, rx, fresh.ToArray());
                m.NameFromProduct = true;
            };
            add(0x3554, "Pulsar mouse", false, new ushort[] { 0xF507 });
            add(0x3554, "Pulsar mouse", true, new ushort[] { 0xF508, 0xF509 });
            add(0x3554, "Kysona M600", true, new ushort[] { 0xF57C });
            add(0x3554, "Kysona M600", false, new ushort[] { 0xF57D });
            add(0x3554, "Kysona M600 V2", true, new ushort[] { 0xF5D5 });
            add(0x3554, "VXE Dragonfly R1 Pro", true, new ushort[] { 0xF58A });
            add(0x3554, "VXE Dragonfly R1 Pro", false, new ushort[] { 0xF58C });
            add(0x3554, "VXE R1 SE", true, new ushort[] { 0xF58E });
            add(0x3554, "VXE R1 SE", false, new ushort[] { 0xF58F });
            add(0x3554, "Scyrox mouse", true, new ushort[] { 0xF517 });
            add(0x3554, "Lamzu Atlantis", false, new ushort[] { 0xF50F });
            add(0x3554, "Lamzu Atlantis", true, new ushort[] { 0xF50D, 0xF510 });
            add(0x3554, "VGN F1 Moba", true, new ushort[] { 0xF503 });
            add(0x3554, "VGN F1 Moba", false, new ushort[] { 0xF506 });
            add(0x3554, "VGN Dragonfly F1 Pro", true, new ushort[] { 0xF505 });
            add(0x3554, "VGN Dragonfly F1 SE", true, new ushort[] { 0xFB50 });
            add(0x3554, "VGN Dragonfly F2", true, new ushort[] { 0xFB56 });
            add(0x3554, "VGN mouse", true, new ushort[] { 0xF50B, 0xFB3E, 0xFB49, 0xFB4A, 0xFB4B, 0xFB52, 0xFB54, 0xFB58 });
            add(0x3554, "Chimera V2", true, new ushort[] { 0xF512 });
            add(0x3554, "Wireless mouse", true, new ushort[] { 0xF524, 0xF52D });
            add(0x3554, "Red Square Kiro", true, new ushort[] { 0xFB5A });
            add(0x3554, "Red Square Kiro", false, new ushort[] { 0xF511 });
            add(0x3554, "GravaStar mouse", true, new ushort[] { 0xF575, 0xF577 });
            add(0x3554, "IO Aurora Pro", true, new ushort[] { 0xFB40 });
            add(0x3554, "Attack Shark R11 Ultra", false, new ushort[] { 0xFB43 });
            add(0x3554, "Attack Shark R11 Ultra", true, new ushort[] { 0xFB44 });
            add(0x3554, "Akko Pulse01", true, new ushort[] { 0xFB2A });
            add(0x391D, "VGN mouse", true, new ushort[] { 0x102D, 0x1039, 0x1A05, 0x1A1A, 0x1A2F, 0x1A30, 0x1A31, 0x1A32 });
            add(0x3710, "Pulsar X2 CrazyLight Mini", true, new ushort[] { 0x5406 });
            add(0x3710, "Pulsar X2 CrazyLight Mini", false, new ushort[] { 0x3414 });
            add(0x3710, "Pulsar mouse", true, new ushort[] { 0x5501 });
            add(0x3770, "Hitscan Hyperlight", true, new ushort[] { 0x0200 });
            add(0x3770, "Hitscan Hyperlight", false, new ushort[] { 0x0100 });
            add(0x35BB, "HECATE G5M Pro", true, new ushort[] { 0xD3FB });
            add(0x379A, "HATOR Quasar 3 Pro", true, new ushort[] { 0x3328 });
            add(0x379A, "HATOR Quasar 3 Ultra", true, new ushort[] { 0x0CEC });
            add(0x379A, "HATOR Quasar 3 Ultima", true, new ushort[] { 0x3319 });
            add(0x1B1C, "Corsair Sabre v2 Pro", true, new ushort[] { 0x2B34, 0x2B35 });
            add(0x1B1C, "Corsair Sabre v2 Pro", false, new ushort[] { 0x2B28, 0x2B29, 0x2B25 });
            add(0x046A, "CHERRY XTRFY mouse", true, new ushort[] { 0x0330 });
            add(0x373B, "VXE R1 SE", true, new ushort[] { 0x1085 });
            add(0x373B, "VXE MAD R", true, new ushort[] { 0x104D });
            add(0x373B, "VXE MAD R", false, new ushort[] { 0x103F });
            add(0x373B, "ATK X1 Pro Max", false, new ushort[] { 0x1017 });
            add(0x373B, "ATK A9 Plus", false, new ushort[] { 0x1115 });
            add(0x373B, "ATK F1 Ultimate 2.0", true, new ushort[] { 0x11E4 });
            add(0x373B, "ATK A9 Mini+", true, new ushort[] { 0x128E });
            add(0x373B, "VXE R1 Pro", false, new ushort[] { 0x1272 });
            add(0x373B, "ATK A9 Ultra Max 2.0", true, new ushort[] { 0x11FE });
            add(0x373B, "ATK mouse", true, new ushort[] { 0x101A });
            // ATK HUB's own list (it asks these on FF04); untested here, cable and receiver not told
            // apart. Some other ATK boards take firmware writes on this channel: never VID-wide.
            Table(AtkCatalog, delegate(ushort pid, string name)
            {
                add(0x373B, name.StartsWith("VXE", StringComparison.Ordinal) ? name : "ATK " + name, true, new ushort[] { pid });
            });
        }

        internal const string AtkCatalog =
            "1014 F1 PRO;1015 F1 PRO MAX;1016 X1 PRO;1018 Z1 PRO;1019 Z1 PRO MAX;102E F1 Ultimate;102F X1 Ultra;1030 FIERCE X;" +
            "103C F1 Ultra;103D X1 Ultimate;103E MAD R MAJOR;1045 F1 EXTREME;104A Z1 Ultra;104C MAD R MAJOR+;105B F1 LEVIATAN;" +
            "1065/1066/10C7/10C8 VXE R1 NK;1084 VXE R1S+;1086 U2 MINI;1087 U2 Ultimate;10AC U2 Ultra;10E9 X1 EXTREME;10FD Y9 PRO MAX;" +
            "1106 X1 S NK;1107 X1 SE NK;110D U2 Plus NK;110E U2 NK;1116 A9 NK;1117 A9 Pro Max;1119 A9 Ultra;1135 A9 SE NK;113E X1 Lite;" +
            "113F X1E;1149 U2 SE NK;114A DRAGONFLY F1 V2 Plus NK;114B DRAGONFLY F1 V2 NK;114C DRAGONFLY F1 V2 SE NK;1157 A9;" +
            "1158 U2 Pro Max;115B Y9 Plus NK;115C Y9 NK;115D Y9 SE NK;11A0 A9 X;11A6 Duckbill Ultra;11AA U2;11AB DRAGONFLY F1 V2 PRO MAX;" +
            "11CC ZERO EX;11CF Y9 Ultimate;11D2 VXE R1 Ultra;11DD A9 Ultra Max 2.0;11E3 F1 EXTREME 2.0;11E5 X1 EXTREME 2.0;" +
            "11E7 X1 Ultimate 2.0;11EC X1 Ultra Max 2.0;11ED F1 Ultra Max 2.0;11F0 F1 LEVIATAN 2.0;11F2 A9 Ultra Max 2.0 Tri-Mode;" +
            "11F3 A9 NB ULTRA;11F5 U2 Ultimate 2.0;11F6 U2 Mini 2.0;11F7 U2 Ultra Max 2.0;11F9 VXE R1 Ultra;1201 Z1 Ultimate 2.0;" +
            "120A A9 Air;120B X1 EXTREME GT;120D Ghost EXTREME;120E Ghost Ultimate;121F VXE R1 S NK;1230 Duckbill EXTREME;1245 A9 NB;" +
            "1248 VXE X3;1249 VXE X3 Pro;124A VXE X3 Turbo;124E ZERO;1256/125A A9 Mini;1266 X EXTREME;1269 A9 Mini +;126C U2 Plus NK;" +
            "126D U2 Pro Max;126E F1 Ultra Max 2.0;126F A9 Ultra Max 2.0;1270 A9 Ultra Max 2.0 Tri-Mode;1271 VXE R1;1274 X1 Ultra Max 2.0;" +
            "127C X1 Air +;127E A9 Ultimate +;127F A9 Air +;1285 X1 EXTREME 2.0 +;1286 X1 Ultimate 2.0 +;1289 ZERO EX +;" +
            "128A Ghost EXTREME +;128B Ghost Ultimate +;128C U2 Ultimate 2.0 +;128D U2 Mini 2.0 +;1292 A9 Ultimate +;1293 A9 Air +;" +
            "1296 PHANTOM ULTIMATE;129C F1 Ultimate 2.0 +;12A2 X1 Air +;12A8/12A9 F1 V3 ULTIMATE +;12AB A9 NB ULTRA +;" +
            "12B0 Z1 Ultimate 2.0 +;12B3 A9 Ultimate Silent;12B4 X1 Ultimate 2.0 Silent;12BF VXE R1SE+ Silent;12C6 A9 Wireless Charging;" +
            "12D7 Flow 7;12F7/12F9/12FB/1316/1363 mouse;12FA F1 V3 ULTIMATE;12FF X1 Ultra Max 2.0;131A X1 S NK;132A F1 V3 PIKACHU Edition;" +
            "132B MAD R;133B A9 Mini SPRIGATITO Edition;1340 A9 MAG;1341 X1 MAG;1358 VXE R1SE+;1359 VXE R1SE+ Silent";

        // ATK boards that speak something else on report 8 - never sent this (HaloBattery).
        internal static readonly ushort[] AtkNever = { 0x10D8, 0x10EC, 0x112D, 0x112E, 0x1175, 0x1156, 0x11B5, 0x1147, 0x1282, 0x1319, 0x12F5,
            0x1216, 0x124C, 0x124F, 0x1154, 0x1155 };

        internal static byte[] Report8(byte cmd)
        {
            byte[] q = new byte[17];
            q[0] = 0x08; q[1] = cmd;
            q[16] = (byte)(0x55 - VendorIo.Sum(q, 0, 16));
            return q;
        }

        private static bool Report8Shape(HidInfo h)
        {
            return h.UsagePage == 0xFF02 && h.Usage == 0x0002 && h.InLen == 17 && h.OutLen == 17 && IfaceStarts(h, "mi_01");
        }

        private static VendorLevel? AskReport8(IVendorPort p, VendorModel m)
        {
            // Two collections of this shape: not sure which is the mouse's - ask neither.
            if (p.DeviceHas(Report8Shape)) { p.Note("two report-8 collections: not asked"); return null; }
            // Is the mouse reachable? A receiver repeats the last level of a switched-off mouse; on
            // the cable the answer is 0 too, but then the level says "on power".
            byte[] link = VendorIo.Ask(p, Report8(0x03), 300, delegate(byte[] f) { return Report8Frame(f, 0x03); });
            bool unreachable = link != null && link[6] == 0;
            VendorLevel? r = VendorIo.Query(p, Report8(0x04), 300, ParseReport8);
            if (r.HasValue && unreachable && r.Value.State != Chg && r.Value.State != Full) return VendorLevel.Sleeping();
            return r;
        }

        private static bool Report8Frame(byte[] f, byte cmd)
        {
            return f.Length >= 17 && f[0] == 0x08 && f[1] == cmd && f[2] == 0x00 && f[16] == (byte)(0x55 - VendorIo.Sum(f, 0, 16));
        }

        // [6] the firmware's percentage, [7] 1 = on the cable (Linux refuses anything above 1;
        // BatTray reads 2 as full), [8..9] millivolts. 0 and 0: nothing to tell (asleep).
        internal static VendorLevel? ParseReport8(byte[] f)
        {
            if (!Report8Frame(f, 0x04) || f[6] > 100 || f[7] > 1) return null;
            if (f[6] == 0 && f[7] == 0) return VendorLevel.Sleeping();
            return VendorLevel.Of(f[6], f[7] == 1 ? VendorLevel.Powered(f[6]) : Dis);
        }

        // ---- B and C: the 0x83 feature mailbox (Lamzu, WLMouse, RAWM, LunaFury, Attack Shark, Glorious)

        internal sealed class AuroraInfo { public byte Target = 0x02; }

        private static void AddAurora(List<VendorModel> l)
        {
            Func<HidInfo, bool> fits = delegate(HidInfo h)
            {
                bool page = h.UsagePage == 0xFFFF || (h.UsagePage == 0xFFA0 && h.Usage == 1);
                return page && h.FeatLen == 65 && IfaceStarts(h, "mi_02");
            };
            VendorProto aurora = P("0x83 feature mailbox", "Other", fits, AskAurora);
            Action<ushort, string, bool, byte, ushort[]> add = delegate(ushort vid, string name, bool rx, byte target, ushort[] pids)
            {
                VendorModel m = Add(l, aurora, vid, name, BatteryKind.Mouse, rx, pids);
                AuroraInfo ai = new AuroraInfo();
                ai.Target = target;
                m.Data = ai;
            };
            add(0x36A7, "WLMouse Beast X Max", true, 2, new ushort[] { 0xA880 });
            add(0x36A7, "WLMouse Beast X Max", false, 2, new ushort[] { 0xA881 });
            add(0x36A7, "WLMouse Beast X Mini Pro", true, 2, new ushort[] { 0xA868 });
            add(0x36A7, "WLMouse Beast X V2", true, 2, new ushort[] { 0xA856 });
            add(0x36A7, "WLMouse Beast X V2", false, 2, new ushort[] { 0xA857 });
            add(0x36A7, "WLMouse Beast G", true, 2, new ushort[] { 0xA860 });
            add(0x36A7, "WLMouse Beast G", false, 2, new ushort[] { 0xA861 });
            add(0x36A7, "WLMouse Sword X", true, 2, new ushort[] { 0xA878 });
            add(0x36A7, "WLMouse Beast X Pro", true, 2, new ushort[] { 0xA870 });
            add(0x36A7, "WLMouse Beast X Pro", false, 2, new ushort[] { 0xA871 });
            add(0x36A7, "WLMouse Huan", true, 2, new ushort[] { 0xA863 });
            add(0x36A7, "WLMouse Huan", false, 2, new ushort[] { 0xA864, 0xA859 });
            add(0x36A7, "WLMouse Strider", true, 2, new ushort[] { 0xA872 });
            add(0x36A7, "WLMouse Strider", false, 2, new ushort[] { 0xA873 });
            add(0x36A7, "WLMouse Ying", true, 2, new ushort[] { 0xA874 });
            add(0x36A7, "WLMouse Ying", false, 2, new ushort[] { 0xA875 });
            // Not A882 (WLMouse's 1K receiver), nor A887 / A888, which are reported never to answer.
            add(0x373E, "Lamzu Maya X", false, 2, new ushort[] { 0x001C });
            add(0x373E, "Lamzu Maya X", true, 2, new ushort[] { 0x001D, 0x001E });
            add(0x373E, "RAWM Leviathan V4 GT", false, 2, new ushort[] { 0x0098 });
            add(0x373E, "RAWM Leviathan V4 GT", true, 2, new ushort[] { 0x0099 });
            add(0x373E, "CRDRAKO KO-ONE", false, 0, new ushort[] { 0x006A });   // a cable that answers as target 0
            add(0x373E, "CRDRAKO KO-ONE", true, 2, new ushort[] { 0x006B });
            add(0x373E, "LunaFury LUNA33", false, 0, new ushort[] { 0x0032 });
            add(0x373E, "LunaFury LUNA33", true, 2, new ushort[] { 0x0033 });
            add(0x373E, "LunaFury TYPE33", false, 0, new ushort[] { 0x0054 });
            add(0x373E, "LunaFury TYPE33", true, 2, new ushort[] { 0x0084 });
            add(0x373E, "Attack Shark R5 Ultra", false, 2, new ushort[] { 0x0046 });
            add(0x373E, "Attack Shark R5 Ultra", true, 2, new ushort[] { 0x0047 });
            add(0x373E, "Attack Shark R6", false, 2, new ushort[] { 0x0021 });
            add(0x373E, "Attack Shark R6", true, 2, new ushort[] { 0x0022 });
            add(0x373E, "Attack Shark R8", false, 2, new ushort[] { 0x003A });
            add(0x373E, "Attack Shark R8", true, 2, new ushort[] { 0x003B });
            add(0x373E, "Vancer Akitsu", false, 2, new ushort[] { 0x0066 });
            add(0x373E, "Vancer Akitsu", true, 2, new ushort[] { 0x0067 });
            add(0x37B0, "Lamzu Inca", false, 2, new ushort[] { 0x0009 });
            add(0x37B0, "Lamzu Inca", true, 2, new ushort[] { 0x000F, 0x0010 });
            add(0x37B0, "Lamzu Paro", false, 2, new ushort[] { 0x0007 });
            add(0x37B0, "Lamzu Paro", true, 2, new ushort[] { 0x000D, 0x000E });
            add(0x37B0, "Lamzu Maya", true, 2, new ushort[] { 0x0015 });
            // Receivers several Lamzu mice share, and Lamzu's other IDs: named by the product string.
            // Never the bootloaders (0002, 0004, 0008, 000A) or the Tachi IDs HaloBattery holds back.
            add(0x37B0, "Lamzu mouse", true, 2, new ushort[] { 0x0001, 0x0003, 0x003B, 0x003A, 0x001F, 0x001E, 0x001C, 0x0013, 0x0011,
                0x003C, 0x002C, 0x0019, 0x001B, 0x0017, 0x0023, 0x0032, 0x0021, 0x0030, 0x0040, 0x0027, 0x0025, 0x002B, 0x002A, 0x0028,
                0x0042, 0x0054, 0x0046, 0x002E, 0x0036, 0x0048 });
            foreach (VendorModel m in l) if (m.Proto == aurora && m.Name == "Lamzu mouse") m.NameFromProduct = true;

            // Glorious Model O / O- / D / D- Wireless (Sinowealth): the same mailbox, receivers only -
            // their old cables are not known to answer.
            VendorProto glorious = P("0x83 feature mailbox", "Glorious", fits, AskAurora);
            Action<string, ushort> gl = delegate(string name, ushort pid)
            {
                VendorModel m = Add(l, glorious, 0x258A, name, BatteryKind.Mouse, true, pid);
                m.Data = new AuroraInfo();
            };
            gl("Glorious Model O Wireless", 0x2022);
            gl("Glorious Model O- Wireless", 0x2024);
            gl("Glorious Model D Wireless", 0x2023);
            gl("Glorious Model D- Wireless", 0x2025);
            gl("Glorious Model O 2 Pro", 0x2035);
            gl("Glorious Model D 2 Pro", 0x2036);
            Add(l, glorious, 0x258A, "Glorious Model O 2 Pro", BatteryKind.Mouse, false, 0x201B).Data = new AuroraInfo();
            Add(l, glorious, 0x258A, "Glorious Model D 2 Pro", BatteryKind.Mouse, false, 0x201C).Data = new AuroraInfo();
        }

        internal static byte[] AuroraRequest(byte target)
        {
            byte[] q = new byte[65];
            q[3] = target; q[4] = 0x02; q[6] = 0x83;
            return q;
        }

        private static VendorLevel? AskAurora(IVendorPort p, VendorModel m)
        {
            byte target = ((AuroraInfo)m.Data).Target;
            byte[] req = AuroraRequest(target);
            if (!p.SetFeature(VendorIo.Pad(req, Math.Max(65, p.Info.FeatLen)))) { p.Note("set feature failed"); return null; }
            p.Note("set feature 00 00 00 " + target.ToString("X2") + " 02 00 83");
            int waited = 0;
            foreach (int at in new int[] { 30, 60, 100, 200 })
            {
                p.Wait(at - waited);
                waited = at;
                byte[] f = VendorIo.GetFeature(p, 0x00, 65);
                if (f == null) continue;
                int st;
                VendorLevel? r = ParseAurora(f, target, out st);
                if (r.HasValue) return r;
                if (st == 0xA0 || st == 0xA3) continue;     // still waking, busy: read again
                if (st == -1) { p.Note("someone else's answer (a vendor app or RGB tool)"); return null; }
                return null;
            }
            return null;
        }

        // [1] status: A1 answered, A4 the mouse is asleep, A0 / A3 waking / busy, A2 not supported.
        // [6] must echo 0x83 - anything else is another program's answer in the shared mailbox.
        // [7] charging, [8] the percentage.
        internal static VendorLevel? ParseAurora(byte[] f, byte target, out int status)
        {
            status = f.Length > 1 ? f[1] : 0;
            if (f.Length < 9 || f[0] != 0x00) return null;
            if (f[1] == 0xA4) return VendorLevel.Sleeping();
            if (f[1] != 0xA1) return null;
            if (f[3] != target || f[5] != 0x00 || f[6] != 0x83) { status = -1; return null; }
            if (f[8] < 1 || f[8] > 100) return null;
            return VendorLevel.Of(f[8], f[7] != 0 ? VendorLevel.Powered(f[8]) : Dis);
        }

        // ---- D: CompX "BY" keyboard receivers (AULA F75/F87/F99, MCHOSE, VGN V87, ...) --------------

        private static void AddBy(List<VendorModel> l)
        {
            VendorProto by = P("BY keyboard query", "Other", ByShape, delegate(IVendorPort p, VendorModel m)
            {
                if (p.DeviceHas(ByShape)) { p.Note("two report-13 collections: not asked"); return null; }
                byte[] q = new byte[20];
                q[0] = 0x13; q[1] = 0x4A; q[2] = 0x01;
                q[19] = (byte)VendorIo.Sum(q, 0, 19);
                return VendorIo.Query(p, q, 2200, ParseBy);
            });
            VendorModel a = Add(l, by, 0x3554, "2.4 GHz keyboard", BatteryKind.Keyboard, true, 0xFA09, 0xFB40);
            a.NameFromProduct = true;
            Add(l, by, 0x41E4, "MCHOSE keyboard", BatteryKind.Keyboard, true, 0x2001).NameFromProduct = true;
        }

        // Report 13, 20 bytes each way, on FF02 or FF04.
        private static bool ByShape(HidInfo h)
        {
            return (h.UsagePage == 0xFF02 || h.UsagePage == 0xFF04) && h.InLen == 20 && h.OutLen == 20;
        }

        // 13 4A 01 00 .. <level> <flags: high nibble charging, low nibble full>; the last byte is no
        // checksum on the way back (a real answer ends in 00 - BatTray would refuse it). The receiver
        // also pushes 13 0A 01 00 .. 05 <level> <flags> on its own.
        internal static VendorLevel? ParseBy(byte[] f)
        {
            if (f.Length < 8 || f[0] != 0x13 || f[2] != 0x01 || f[3] != 0x00) return null;
            int pct, flags;
            if ((f[1] & 0x7F) == 0x4A) { pct = f[5]; flags = f[6]; }
            else if (f[1] == 0x0A && f[5] == 0x05) { pct = f[6]; flags = f[7]; }
            else return null;
            if (pct > 100) return null;
            if (pct == 0) return VendorLevel.Sleeping();
            bool charging = (flags >> 4) == 1, full = (flags & 0x0F) == 1;
            ChargeState s = Dis;
            if (charging && pct < 100) s = Chg;
            else if ((charging || full) && pct == 100) s = Full;
            return VendorLevel.Of(pct, s);
        }

        // ---- G: RongYuan / Yichip receivers (Akko, MonsGeek, Epomaker, VGN, Valkyrie, ...) ------------

        private static void AddRongYuan(List<VendorModel> l)
        {
            VendorProto ry = P("RongYuan F7 status", "Other", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFFFF && h.Usage == 0x0002 && h.FeatLen == 65 && IfaceStarts(h, "mi_02");
            }, AskRongYuan);
            Action<ushort, string, bool, ushort[]> add = delegate(ushort vid, string name, bool mouse, ushort[] pids)
            {
                VendorModel m = Add(l, ry, vid, name, mouse ? BatteryKind.Mouse : BatteryKind.Keyboard, true, pids);
                m.NameFromProduct = true;
                m.Variant = mouse ? 1 : 0;
            };
            add(0x3151, "2.4 GHz keyboard", false, new ushort[] { 0x4014, 0x4017, 0x4021, 0x4027, 0x4038, 0x5006, 0x5008, 0x5037, 0x503D,
                0x503F, 0x5040, 0x5042, 0x5045, 0x504E, 0x5050, 0x5052, 0x505A, 0x5072, 0x502D });
            add(0x3151, "AJAZZ AK870", false, new ushort[] { 0x4011 });
            add(0x3151, "CAROTMAS Mars68", false, new ushort[] { 0x502B });
            add(0x3151, "MonsGeek FUN60 Pro", false, new ushort[] { 0x5026 });
            add(0x3151, "MonsGeek M2 V5 HE", false, new ushort[] { 0x5038 });
            add(0x3151, "VGN Neon75 Extreme", false, new ushort[] { 0x5055 });
            add(0x3151, "ZAP68", false, new ushort[] { 0x502F });
            add(0x3151, "EWEADN GS01", true, new ushort[] { 0x5031 });
            add(0x3151, "AJAZZ AJ159 APEX", true, new ushort[] { 0x5007 });
            add(0x3151, "2.4 GHz mouse", true, new ushort[] { 0x5020, 0x504B });
            add(0x391D, "VGN keyboard", false, new ushort[] { 0x1A34, 0x2017 });
            add(0x391D, "VGN Neon75 Air", false, new ushort[] { 0x2A05 });
            add(0x391D, "VGN Neon75 Turbo", false, new ushort[] { 0x2A07 });
            add(0x391D, "VGN mouse", true, new ushort[] { 0x1A04, 0x1A08, 0x1A0E, 0x1A13, 0x1A25, 0x1A2B, 0x1A41 });
            add(0x39AB, "2.4 GHz keyboard", false, new ushort[] { 0x7000, 0x7003, 0x7004, 0x7005, 0x7006, 0x7007, 0x7008, 0x7009, 0x9019 });
            add(0x342D, "Epomaker keyboard", false, new ushort[] { 0xE3E0, 0xE3E1, 0xE3E2, 0xE3E6, 0xE3E7, 0xE3E8, 0xE3F5, 0xE3F6, 0xE3F7,
                0xE3FB, 0xE3FC, 0xE3FD });
            add(0x374A, "Valkyrie keyboard", false, new ushort[] { 0xA205, 0xA217, 0xA220, 0xA223, 0xA226, 0xA229, 0xA234, 0xA237, 0xA251,
                0xA263, 0xA268, 0xA311, 0xA314, 0xA319, 0xA322, 0xA355, 0xA364, 0xA272, 0xA281 });
            add(0x374A, "Valkyrie mouse", true, new ushort[] { 0xA329 });
            add(0x38EE, "2.4 GHz keyboard", false, new ushort[] { 0x0000, 0x0002, 0x0004, 0x0039 });
            add(0x347A, "2.4 GHz keyboard", false, new ushort[] { 0xA302, 0xA305 });
            add(0x379A, "2.4 GHz keyboard", false, new ushort[] { 0x1804, 0x1807 });
            add(0x25AA, "2.4 GHz keyboard", false, new ushort[] { 0x2008, 0x4008, 0x4018 });
            add(0x0DB0, "MSI keyboard", false, new ushort[] { 0x197E, 0x8E9A });
            add(0x145F, "2.4 GHz keyboard", false, new ushort[] { 0x0376, 0x038D, 0x03B5, 0x03B6 });
            add(0x14A5, "2.4 GHz keyboard", false, new ushort[] { 0xC045 });
            add(0x046A, "CHERRY keyboard", false, new ushort[] { 0x012F });
            add(0x38A9, "FL·ESPORTS keyboard", false, new ushort[] { 0x0002 });
        }

        internal static byte[] RongYuanRequest(bool sum)
        {
            byte[] q = new byte[65];
            q[1] = 0xF7;
            if (sum) q[8] = 0x08;   // 0xFF - 0xF7: some receivers ignore the bare form
            return q;
        }

        private static VendorLevel? AskRongYuan(IVendorPort p, VendorModel m)
        {
            bool mouse = m.Variant == 1;
            foreach (bool sum in p.Info.Pid == 0x5007 ? new bool[] { false } : new bool[] { false, true })
            {
                byte[] f = VendorIo.Feature(p, RongYuanRequest(sum), 100, 65);
                VendorLevel? r = ParseRongYuan(f, mouse);
                if (r.HasValue) return r;
            }
            // MonsGeek FUN60 Pro / Veekos Shine 60: the level in its own feature report 0x83 (read only).
            if (p.Info.Pid == 0x5026)
            {
                byte[] f = VendorIo.GetFeature(p, 0x83, 65);
                if (f != null && f[0] == 0x83 && f[1] == 0x00 && f[3] == 100 && (f[7] == 1 || f[7] == 3) && f[2] >= 1 && f[2] <= 100)
                    return VendorLevel.Of(f[2], Unk);
            }
            return null;
        }

        // [1] answer waiting (0/1), [2] keyboard level, [3] mouse level, [4] / [5] keyboard / mouse
        // offline, [7] what is paired (1 keyboard, 2 mouse, 3 both), [9] 1 = updating. No charging byte
        // (BatTray reads "receiver ready" as charging).
        internal static VendorLevel? ParseRongYuan(byte[] f, bool mouseReceiver)
        {
            if (f == null || f.Length < 10 || f[0] != 0x00 || f[1] > 1 || f[9] == 1) return null;
            bool any = false;
            for (int i = 1; i < 10; i++) if (f[i] != 0) { any = true; break; }
            if (!any || f[7] < 1 || f[7] > 3) return null;
            bool mouse = mouseReceiver || f[7] == 2;
            if (mouse && (f[7] == 2 || f[7] == 3))
            {
                if (f[5] == 1) return VendorLevel.Sleeping();
                return f[3] >= 1 && f[3] <= 100 ? VendorLevel.Of(f[3], Unk) : (VendorLevel?)null;
            }
            if (f[7] != 1 && f[7] != 3) return null;
            if (f[4] == 1) return VendorLevel.Sleeping();
            return f[2] >= 1 && f[2] <= 100 ? VendorLevel.Of(f[2], Unk) : (VendorLevel?)null;
        }

        // ---- H: Keychron 8K mice and receivers (FFC1, B3 06 -> B4 06) -------------------------------

        private static void AddKeychron(List<VendorModel> l)
        {
            VendorProto kc = P("Keychron status", "Keychron", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFFC1 && h.Usage == 0x0001 && h.InLen >= 21 && (h.OutLen >= 3 || h.FeatLen >= 3);
            }, delegate(IVendorPort p, VendorModel m)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    VendorLevel? r;
                    if (p.Info.OutLen >= 3) r = VendorIo.Query(p, new byte[] { 0xB3, 0x06 }, 500, ParseKeychron);
                    else
                    {
                        // Some receivers take B3 as a feature report; the answer still comes as input B4.
                        p.Flush();
                        byte[] q = VendorIo.Pad(new byte[] { 0xB3, 0x06 }, p.Info.FeatLen);
                        if (!p.SetFeature(q)) { p.Note("set feature failed"); return null; }
                        r = VendorIo.Listen(p, 500, ParseKeychron);
                    }
                    if (r.HasValue) return r;
                }
                return null;
            });
            Add(l, kc, 0x3434, "Keychron M5 8K", BatteryKind.Mouse, false, 0xD048);
            Add(l, kc, 0x3434, "Keychron M6 8K", BatteryKind.Mouse, false, 0xD049);
            Add(l, kc, 0x3434, "Keychron M6", BatteryKind.Mouse, false, 0xD060);
            VendorModel rx = Add(l, kc, 0x3434, "Keychron mouse", BatteryKind.Mouse, true, 0xD028, 0xD026, 0xD029, 0xD05A, 0xD027, 0xD024);
            rx.NameFromProduct = true;
        }

        // B4 06 .. [20]: the level in bits 0..6, bit 7 charging (BatTray does not mask it, so a
        // charging mouse shows nothing).
        internal static VendorLevel? ParseKeychron(byte[] f)
        {
            if (f.Length < 21 || f[0] != 0xB4 || f[1] != 0x06) return null;
            int pct = f[20] & 0x7F;
            if (pct == 0 || pct > 100) return null;
            return VendorLevel.Of(pct, (f[20] & 0x80) != 0 ? VendorLevel.Powered(pct) : Dis);
        }

        // ---- E: Endgame Gear OP1w / XM2w 4K ---------------------------------------------------------
        //
        // Feature report A1 on FF01:0002 of the shared 4K dongle, in a buffer of the collection's full
        // feature length (1041 - BatTray's 64/65-byte buffer with report ID 0 cannot work). A failed
        // command leaves the dongle deaf until a successful 0F probe, which Endgame's own tool sends
        // before every command - so does LoadView, and it asks for the battery only when the probe
        // says the mouse is there. The first B4 answer is the dongle's cached one: asked twice.

        private static void AddEndgame(List<VendorModel> l)
        {
            VendorProto eg = P("Endgame Gear 4K", "Endgame Gear", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF01 && h.Usage == 0x0002 && h.FeatLen >= 64;
            }, AskEndgame);
            eg.EveryMin = 5;
            Add(l, eg, 0x3367, "Endgame Gear mouse", BatteryKind.Mouse, true, 0x1970).NameFromProduct = true;
        }

        private static byte[] EndgameCall(IVendorPort p, byte cmd, byte target, int waitMs)
        {
            byte[] q = VendorIo.Pad(new byte[] { 0xA1, cmd, target }, p.Info.FeatLen);
            if (!p.SetFeature(q)) { p.Note("set feature A1 " + cmd.ToString("X2") + " failed"); return null; }
            p.Wait(waitMs);
            byte[] f = VendorIo.GetFeature(p, 0xA1, p.Info.FeatLen);
            return f != null && f[0] == 0xA1 ? f : null;
        }

        private static VendorLevel? AskEndgame(IVendorPort p, VendorModel m)
        {
            byte[] probe = EndgameCall(p, 0x0F, 0x0F, 300);
            if (probe == null) return null;
            if (probe[1] != 0x01) return probe[1] == 0x08 || probe[1] == 0x11 ? VendorLevel.Sleeping() : (VendorLevel?)null;
            EndgameCall(p, 0xB4, 0x00, 350);            // the cached answer
            p.Wait(100);
            byte[] f = EndgameCall(p, 0xB4, 0x00, 350);
            if (f != null && f[1] == 0x03) { p.Wait(200); f = VendorIo.GetFeature(p, 0xA1, p.Info.FeatLen); }
            VendorLevel? r = ParseEndgame(f);
            if (!r.HasValue) EndgameCall(p, 0x0F, 0x0F, 300);   // leave the dongle answering
            return r;
        }

        // A1 <status: 01 fresh, 08 / 11 mouse unreachable> .. [16] the level in 5 % steps.
        internal static VendorLevel? ParseEndgame(byte[] f)
        {
            if (f == null || f.Length < 17 || f[0] != 0xA1) return null;
            if (f[1] == 0x08 || f[1] == 0x11) return VendorLevel.Sleeping();
            if (f[1] != 0x01 || f[16] < 1) return null;
            return VendorLevel.Coarse(Math.Min(100, (int)f[16]), Unk);
        }

        // ---- F: Finalmouse UltralightX ----------------------------------------------------------------
        //
        // Output report 04 [length, 0x80 | command, payload length], answer in input report 05 - the
        // framing of Finalmouse's own web app (BatTray's "00 05 04" cannot reach report 04). The
        // firmware's own state of charge (0x26) where it answers, the cell voltage (0x05) otherwise.

        private static void AddFinalmouse(List<VendorModel> l)
        {
            VendorProto fm = P("Finalmouse xpanel", "Finalmouse", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF00 && h.OutLen >= 4 && h.InLen >= 7;
            }, delegate(IVendorPort p, VendorModel m)
            {
                ChargeState s = Unk;
                byte[] c = VendorIo.Ask(p, new byte[] { 0x04, 0x02, 0xA5, 0x00 }, 300, delegate(byte[] f) { return f[0] == 0x05 && f[2] == 0x25; });
                if (c != null) s = c[4] == 0 ? Dis : Chg;
                VendorLevel? r = VendorIo.Query(p, new byte[] { 0x04, 0x02, 0xA6, 0x00 }, 300, delegate(byte[] f)
                {
                    if (f[0] != 0x05 || f[2] != 0x26 || f[4] < 1 || f[4] > 100) return null;
                    return VendorLevel.Of(f[4], s == Chg ? VendorLevel.Powered(f[4]) : s);
                });
                if (r.HasValue) return r;
                return VendorIo.Query(p, new byte[] { 0x04, 0x02, 0x85, 0x00 }, 300, delegate(byte[] f)
                {
                    if (f[0] != 0x05 || f[1] != 0x04 || f[2] != 0x05 || f[3] != 0x02) return null;
                    int pct = FinalmousePercent(f[4] | f[5] << 8);
                    return pct < 0 ? (VendorLevel?)null : VendorLevel.Coarse(pct, s == Chg ? VendorLevel.Powered(pct) : s);
                });
            });
            Add(l, fm, 0x361D, "Finalmouse UltralightX", BatteryKind.Mouse, true, 0x0100);
        }

        // Finalmouse's own curve: 3.00 3.62 3.66 3.74 3.88 4.17 4.38 V = 0 5 10 25 50 75 100 %.
        internal static int FinalmousePercent(int mv)
        {
            if (mv < 2500 || mv > 4600) return -1;
            int[] v = { 3000, 3620, 3660, 3740, 3880, 4170, 4380 };
            int[] pc = { 0, 5, 10, 25, 50, 75, 100 };
            if (mv <= v[0]) return 0;
            if (mv >= v[6]) return 100;
            for (int i = 1; i < v.Length; i++)
                if (mv <= v[i]) return (int)Math.Round(pc[i - 1] + (pc[i] - pc[i - 1]) * (mv - v[i - 1]) / (double)(v[i] - v[i - 1]));
            return 100;
        }

        // ---- J: Apple Magic Mouse / Keyboard / Trackpad -----------------------------------------------
        //
        // Input report 0x90 [status, level], fetched as Linux does (GET_REPORT input; BatTray asks
        // for a feature report of that number). Only Apple's own Magic devices - not the many
        // keyboards that borrow Apple's vendor ID.

        private static void AddApple(List<VendorModel> l)
        {
            VendorProto apple = P("Apple battery report", "Apple", delegate(HidInfo h) { return h.InLen >= 3; },
                delegate(IVendorPort p, VendorModel m)
                {
                    byte[] f = new byte[Math.Max(3, p.Info.InLen)];
                    f[0] = 0x90;
                    if (!p.GetInput(f)) return null;
                    p.Note("< " + VendorIo.Hex(f, 4));
                    return f[0] == 0x90 && f[2] >= 1 && f[2] <= 100 ? VendorLevel.Of(f[2], Unk) : (VendorLevel?)null;
                });
            apple.ListenOnly = true;
            foreach (ushort vid in new ushort[] { 0x05AC, 0x004C })
            {
                Add(l, apple, vid, "Magic Mouse", BatteryKind.Mouse, false, 0x030D, 0x0269, 0x0323).NameFromProduct = true;
                Add(l, apple, vid, "Magic Trackpad", BatteryKind.Mouse, false, 0x030E, 0x0265, 0x0324).NameFromProduct = true;
                Add(l, apple, vid, "Magic Keyboard", BatteryKind.Keyboard, false, 0x0267, 0x026C, 0x029C, 0x029A, 0x029F, 0x0320, 0x0321, 0x0322)
                    .NameFromProduct = true;
            }
        }

        // ---- K: NuPhy / Royal Kludge "IO" protocol ------------------------------------------------------
        //
        // 55 05 (get function) on the 64-byte collection 0001:0000; the answer AA 05 carries the level
        // with bit 7 as charging, in steps of 10 %. Not BatTray's feature probes, which nothing else
        // confirms; and not NuPhy's receivers, which speak the dongle protocol.

        private static void AddNuphy(List<VendorModel> l)
        {
            VendorProto io = P("NuPhy IO", "Other", delegate(HidInfo h)
            {
                return h.UsagePage == 0x0001 && h.Usage == 0x0000 && h.InLen == 65 && h.OutLen == 65 && (IfaceStarts(h, "mi_01") || IfaceStarts(h, "mi_03"));
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x00, 0x55, 0x05, 0x00, 0x21, 0x01, 0x20, 0x00, 0x00 }, 500, ParseNuphy);
            });
            Add(l, io, 0x19F5, "2.4 GHz keyboard", BatteryKind.Keyboard, true, 0x2620, 0x8F01).NameFromProduct = true;
            Add(l, io, 0x19F5, "Royal Kludge keyboard", BatteryKind.Keyboard, true, 0x8F0B).NameFromProduct = true;
            Add(l, io, 0x19F5, "AUSDOM A87", BatteryKind.Keyboard, true, 0x8F0D).NameFromProduct = true;
            Add(l, io, 0x19F5, "EVO75s", BatteryKind.Keyboard, true, 0x8F17).NameFromProduct = true;
        }

        // 00 AA 05 00 <sum of bytes 5..64> 01 20 00 00 <level | charging << 7>.
        internal static VendorLevel? ParseNuphy(byte[] f)
        {
            if (f.Length < 65 || f[0] != 0x00 || f[1] != 0xAA || f[2] != 0x05 || f[5] != 0x01 || f[6] != 0x20) return null;
            if (f[4] != VendorIo.Sum(f, 5, 60)) return null;
            int pct = f[9] & 0x7F;
            if (pct == 0 || pct > 100) return null;
            return VendorLevel.Coarse(pct, (f[9] & 0x80) != 0 ? VendorLevel.Powered(pct) : Dis);
        }
    }
}
