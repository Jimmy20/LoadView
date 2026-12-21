using System;
using System.Collections.Generic;

namespace LoadView
{
    // Mice, headsets and keyboards of smaller makers, most of them on 2.4 GHz receivers. Mostly one
    // question and one answer each; the hardware confirmations named are HaloBattery's and
    // BatteryHub's, where BatTray's own docs say a model still awaits one it is marked so.
    internal static partial class VendorCatalog
    {
        private static void AddOem(List<VendorModel> l)
        {
            AddBlk(l);
            AddEvision(l);
            AddFeatureMice(l);
            AddListeners(l);
            AddQueryMice(l);
            AddHeadsets(l);
        }

        // ---- "55 65": MCHOSE V9 Turbo, XIBERIA K03S/K05S, AULA A7Pro, Dark Project HS5 V2 -----------

        internal const int BlkMchose = 0, BlkXiberia = 1, BlkK05s = 2, BlkAula = 3, BlkDarkProject = 4;

        private static void AddBlk(List<VendorModel> l)
        {
            VendorProto blk = P("55 65 battery query", "Other", delegate(HidInfo h)
            {
                return (h.UsagePage == 0xFF90 || h.UsagePage == 0xFF82) && h.Usage == 1 && h.InLen == 64 && h.OutLen == 64;
            }, AskBlk);
            VendorProto blk90 = P("55 65 battery query", "Other", IC(0xFF90, 1, 64), AskBlk);
            Add(l, blk, 0x3837, "MCHOSE V9 Turbo", BatteryKind.Headset, true, 0x6009, 0x600A, 0x600D).Variant = BlkMchose;
            Add(l, blk, 0x291D, "MCHOSE headset", BatteryKind.Headset, true, 0x385D).Variant = BlkMchose;
            VendorModel k03 = Add(l, blk90, 0x36F9, "XIBERIA K03S", BatteryKind.Headset, true, 0xC001);
            k03.Variant = BlkXiberia;
            k03.Gate = delegate(HidInfo h) { return Same(h.Product, "XIBERIA K03S Wireless 7.1") && IfaceStarts(h, "mi_00"); };
            VendorModel k05 = Add(l, blk90, 0x36F9, "XIBERIA K05S", BatteryKind.Headset, true, 0xC001);
            k05.Variant = BlkK05s;
            k05.Gate = delegate(HidInfo h) { return Same(h.Product, "K05S") && h.Iface == "mi_00&col05"; };
            // The AULA A700 has the same IDs and is not the same thing (HaloBattery); BatTray asks both.
            VendorModel aula = Add(l, blk90, 0x38A6, "AULA A7Pro", BatteryKind.Headset, true, 0x0001);
            aula.Variant = BlkAula;
            aula.Gate = delegate(HidInfo h) { return Has(h.Product, "A7Pro"); };
            Add(l, blk90, 0x10D6, "Dark Project HS5 V2", BatteryKind.Headset, true, 0xB011).Variant = BlkDarkProject;
        }

        private static VendorLevel? AskBlk(IVendorPort p, VendorModel m)
        {
            int v = m.Variant;
            return VendorIo.Query(p, new byte[] { 0x55, 0x65, 0x01 }, 550, delegate(byte[] f) { return ParseBlk(f, v); });
        }

        // 55 65 <level> <state>: 2 on battery, 3 charging, 4 full, 0x1A asleep; 0 with a level above 1
        // "on the cable" (XIBERIA charging, AULA powered). Echoes of the question (55 65 00 00, 55 65 01
        // ..) are no answer, and neither is 0 % - a level no headset still talking has.
        internal static VendorLevel? ParseBlk(byte[] f, int v)
        {
            if (f.Length < 4 || f[0] != 0x55 || f[1] != 0x65) return null;
            int a = f[2], b = f[3];
            if (v == BlkDarkProject) return a == 1 && b >= 1 && b <= 100 ? VendorLevel.Of(b, Unk) : (VendorLevel?)null;
            if ((v == BlkMchose || v == BlkK05s) && b == 0x1A) return VendorLevel.Sleeping();
            if (a > 100) return null;
            if ((v == BlkXiberia || v == BlkK05s) && b == 0 && a > 1) return VendorLevel.Of(-1, Chg);
            if (b == 2) return a > 0 ? VendorLevel.Of(a, Dis) : (VendorLevel?)null;
            if (v == BlkAula && b == 0 && a > 1) return VendorLevel.Of(a, VendorLevel.Powered(a));
            if (v == BlkMchose && b == 3) return VendorLevel.Of(a, Chg);
            if ((v == BlkMchose || v == BlkK05s) && b == 4) return VendorLevel.Of(a, Full);
            return null;
        }

        // ---- Evision keyboards: Wobkey Rainy75, CHERRY MX 3.0S and MX-LP 2.1 -----------------------

        private static void AddEvision(List<VendorModel> l)
        {
            // The Rainy75's receiver answers only in short radio windows, so the question is repeated
            // for a few seconds - and therefore asked only every ten minutes (as BatteryHub does).
            VendorProto rainy = P("Evision battery query", "Wobkey", IC(0xFF1C, 0x92, 64), delegate(IVendorPort p, VendorModel m)
            {
                for (int i = 0; i < 32; i++)
                {
                    VendorLevel? r = VendorIo.Query(p, new byte[] { 0x04, 0x00, 0x00, 0x1A, 0x06 }, 150, ParseRainy);
                    if (r.HasValue) return r;
                    p.Wait(20);
                }
                return null;
            });
            rainy.EveryMin = 10;
            Add(l, rainy, 0x320F, "Wobkey Rainy75", BatteryKind.Keyboard, true, 0x5088).Gate =
                delegate(HidInfo h) { return Same(h.Product, "Wireless Gaming Keyboard") && h.Iface == "mi_02&col04"; };

            VendorProto cherry = P("Evision battery query", "CHERRY", IC(0xFF1C, 0x92, 64), delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x04, 0x72, 0x00, 0x1A, 0x03, 0x00, 0x00, 0x55 }, 950, ParseCherry);
            });
            Add(l, cherry, 0x046A, "CHERRY MX 3.0S Wireless", BatteryKind.Keyboard, true, 0x00EA);
            Add(l, cherry, 0x046A, "CHERRY MX 3.0S Wireless", BatteryKind.Keyboard, false, 0x00E3);
            Add(l, cherry, 0x046A, "CHERRY MX-LP 2.1 Compact Wireless", BatteryKind.Keyboard, true, 0x01B7);
            Add(l, cherry, 0x046A, "CHERRY MX-LP 2.1 Compact Wireless", BatteryKind.Keyboard, false, 0x01B2);
        }

        internal static VendorLevel? ParseRainy(byte[] f)
        {
            if (!VendorIo.Starts(f, 0x04, 0x00, 0x00, 0x1A, 0x06, 0x00, 0x00, 0x00) || f.Length < 10) return null;
            if (f[8] > 100 || f[9] > 1) return null;
            return VendorLevel.Of(f[8], f[9] != 0 ? VendorLevel.Powered(f[8]) : Dis);
        }

        // 04 xx xx 1A .. .. .. .. <level> <on USB power>; an acknowledgement (type AA) may come first.
        internal static VendorLevel? ParseCherry(byte[] f)
        {
            if (f.Length < 10 || f[0] != 0x04 || f[3] != 0x1A || f[8] > 100) return null;
            return VendorLevel.Of(f[8], f[9] != 0 ? VendorLevel.Powered(f[8]) : Dis);
        }

        // ---- feature-report mice and keyboards -------------------------------------------------------

        private static void AddFeatureMice(List<VendorModel> l)
        {
            // MCHOSE AX5 V2: a feature report whose answer comes back bit-inverted. BatTray-only, and
            // awaiting hardware by its own account.
            VendorProto ax5 = P("MCHOSE feature query", "MCHOSE", delegate(HidInfo h)
            {
                return IC(0xFF01, 1, 65)(h) && h.FeatLen == 65;
            }, delegate(IVendorPort p, VendorModel m)
            {
                byte[] req = new byte[65];
                req[0] = 0x11; req[1] = 0xF9;
                for (int i = 2; i <= 20; i++) req[i] = 0xFF;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    VendorLevel? r = ParseAx5(VendorIo.Feature(p, req, 120, 65));
                    if (r.HasValue) return r;
                }
                return null;
            });
            Add(l, ax5, 0x5253, "MCHOSE AX5 V2", BatteryKind.Mouse, true, 0x1020).Gate =
                delegate(HidInfo h) { return Same(h.Product, "MCHOSE AX5 V2") && h.Iface == "mi_02&col02"; };

            // VAXEE (ZYGEN): level in steps of 5 %, then whether it is charging. A sleeping mouse may
            // let the first question go by (HaloBattery): one more, a moment later.
            VendorProto vaxee = P("VAXEE feature query", "VAXEE", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF05 && h.Usage == 1 && h.FeatLen == 64;
            }, delegate(IVendorPort p, VendorModel m)
            {
                int level = VaxeeAsk(p, 0x0B);
                if (level < 0) { p.Wait(300); level = VaxeeAsk(p, 0x0B); }
                if (level < 0 || level > 20) return null;
                int pct = level * 5;
                int charge = VaxeeAsk(p, 0x10);
                return VendorLevel.Coarse(pct, charge < 0 ? Unk : charge == 0 ? Dis : VendorLevel.Powered(pct));
            });
            Add(l, vaxee, 0x3057, "VAXEE mouse", BatteryKind.Mouse, true, 0x1002, 0x2001, 0x2002);
            Add(l, vaxee, 0x3057, "VAXEE mouse", BatteryKind.Mouse, false, 0x1011, 0x1013, 0x1014, 0x1015);

            // MousePix (EWEADN, Royal Kludge M3): a checksummed feature exchange; a receiver is first
            // asked whether its mouse is there. The answer is read up to three times 100 ms apart
            // (HaloBattery, BatteryHub) rather than once after 45 ms.
            VendorProto mousepix = P("MousePix feature query", "Other", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF00 && h.Usage == 1 && h.FeatLen == 64;
            }, delegate(IVendorPort p, VendorModel m)
            {
                byte seq = (byte)m.Variant;
                if (m.Receiver)
                {
                    int link = MousePixAsk(p, seq, 0x47, 0x00);
                    if (link == 0) return VendorLevel.Sleeping();
                    if (link != 1) return null;
                }
                int v = MousePixAsk(p, seq, 0x4F, 0x81);
                return v < 0 ? null : VendorLevel.Packed(v);
            });
            Add(l, mousepix, 0x372E, "EWEADN mouse", BatteryKind.Mouse, true, 0x1026, 0x1033, 0x103D, 0x1055);
            Add(l, mousepix, 0x372E, "EWEADN mouse", BatteryKind.Mouse, false, 0x1027, 0x1029, 0x105E, 0x108D);
            Add(l, mousepix, 0x372E, "Royal Kludge M3", BatteryKind.Mouse, true, 0x1019).Variant = 2;
            Add(l, mousepix, 0x372E, "Royal Kludge M3", BatteryKind.Mouse, false, 0x102A).Variant = 2;

            // Machenike L7 Mix: report 0x51 with the device's signature (8A 24 4E FF) in the answer.
            VendorProto machenike = P("Machenike feature query", "Machenike", delegate(HidInfo h)
            {
                return h.UsagePage == 0x008C && h.Usage == 1 && h.InLen == 33 && h.OutLen == 33 && h.FeatLen == 1001;
            }, delegate(IVendorPort p, VendorModel m)
            {
                byte[] req = new byte[21];
                req[0] = 0x51; req[1] = 0x06;
                return ParseMachenike(VendorIo.Feature(p, req, 10, 21), m.Receiver);
            });
            Add(l, machenike, 0x248A, "Machenike L7 Mix", BatteryKind.Mouse, true, 0xFF4C).Gate = delegate(HidInfo h) { return Same(h.Product, "L7 Mix"); };
            Add(l, machenike, 0x248A, "Machenike L7 Mix", BatteryKind.Mouse, false, 0xFF4E).Gate = delegate(HidInfo h) { return Same(h.Product, "L7 Mix"); };

            // ROYUAN / MonsGeek 2.4 GHz keyboards: a level only (the charging byte is unreliable).
            VendorProto royuan = P("ROYUAN feature query", "MonsGeek", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFFFF && h.Usage == 2 && h.FeatLen == 65;
            }, delegate(IVendorPort p, VendorModel m)
            {
                byte[] req = new byte[65];
                req[1] = 0xF7; req[8] = 0x08;
                byte[] f = VendorIo.Feature(p, req, 20, 65);
                if (f == null || f[1] == 0 || f[2] < 1 || f[2] > 100 || f[6] != 1) return null;
                return VendorLevel.Of(f[2], Unk);
            });
            Add(l, royuan, 0x3151, "MonsGeek keyboard", BatteryKind.Keyboard, true, 0x4011).Gate =
                delegate(HidInfo h) { return Same(h.Product, "ROYUAN MonsGeek 2.4G Wireless Keyboard"); };

            // Pulsar Feinmann (Sonix-style mailbox): the level, then - HaloBattery's addition - whether
            // it is on its cable.
            VendorProto feinmann = P("Pulsar feature mailbox", "Pulsar", delegate(HidInfo h)
            {
                return IC(0xFFFF, 1, 65)(h) && h.FeatLen == 65;
            }, delegate(IVendorPort p, VendorModel m)
            {
                int pct = FeinmannAsk(p, 0x81);
                if (pct < 1 || pct > 100) return null;
                int cable = FeinmannAsk(p, 0x83);
                return VendorLevel.Of(pct, cable == 1 ? VendorLevel.Powered(pct) : cable == 0 ? Dis : Unk);
            });
            Add(l, feinmann, 0x3710, "Pulsar Feinmann F01", BatteryKind.Mouse, true, 0x5404).Gate = delegate(HidInfo h) { return IfaceStarts(h, "mi_03"); };
        }

        internal static VendorLevel? ParseAx5(byte[] f)
        {
            if (f == null || f.Length < 13 || f[0] != 0x11 || f[1] != 0xF9) return null;
            Func<int, int> inv = delegate(int i) { return ~f[i] & 0xFF; };
            int vid = inv(2) | inv(3) << 8, pid = inv(4) | inv(5) << 8;
            if ((vid != 0x5253 && vid != 0x3837) || pid == 0 || (inv(10) & 0x0F) != 9) return null;
            int pct = inv(11), charge = inv(12);
            if (pct > 100 || charge > 1) return null;
            return VendorLevel.Of(pct, charge == 1 ? VendorLevel.Powered(pct) : Dis);
        }

        private static int VaxeeAsk(IVendorPort p, byte cmd)
        {
            byte[] req = new byte[64];
            req[0] = 0x0E; req[1] = 0xA5; req[2] = cmd; req[3] = 0x01; req[4] = 0x01;
            byte[] f = VendorIo.Feature(p, req, 100, 64);
            if (f == null || f[1] != 0xA5 || f[2] != cmd || f[4] != 0x01) return -1;
            return f[5];
        }

        internal static byte[] MousePixRequest(byte seq, byte cmd, byte page)
        {
            byte[] req = new byte[64];
            req[0] = 0x03; req[2] = 0x50; req[3] = 0x00; req[4] = seq; req[5] = cmd; req[6] = page;
            req[1] = (byte)VendorIo.Sum(req, 2, 62);
            return req;
        }

        private static int MousePixAsk(IVendorPort p, byte seq, byte cmd, byte page)
        {
            byte[] req = MousePixRequest(seq, cmd, page);
            if (!p.SetFeature(req)) { p.Note("set feature failed"); return -1; }
            p.Wait(seq == 2 ? 100 : 0);
            for (int i = 0; i < 3; i++)
            {
                p.Wait(100);
                byte[] f = VendorIo.GetFeature(p, 0x03, 64);
                if (f != null && f[1] == 0x50 && f[2] == 0x00 && f[3] > 0 && 6 + f[3] <= 64 && f[4] == seq && f[5] == 0x01) return f[6];
            }
            return -1;
        }

        internal static VendorLevel? ParseMachenike(byte[] f, bool receiver)
        {
            if (f == null || f.Length < 13 || f[0] != 0x51 || f[1] != 0x06) return null;
            if (f[4] != 0x8A || f[5] != 0x24 || f[6] != 0x4E || f[7] != 0xFF) return null;
            if ((f[10] & 0x07) != (receiver ? 1 : 0)) return null;
            if (receiver && (f[10] & 0x08) == 0) return VendorLevel.Sleeping();
            if (f[11] > 100 || f[12] > 1) return null;
            return VendorLevel.Of(f[11], f[12] == 1 ? VendorLevel.Powered(f[11]) : Dis);
        }

        private static int FeinmannAsk(IVendorPort p, byte cmd)
        {
            byte[] req = new byte[65];
            req[2] = 0x08; req[3] = cmd; req[4] = 0x01; req[63] = (byte)(0x08 + cmd + 0x01);
            if (!p.SetFeature(req)) { p.Note("set feature failed"); return -1; }
            for (int i = 0; i < 6; i++)
            {
                p.Wait(50);
                byte[] f = VendorIo.GetFeature(p, 0x00, 65);
                if (f != null && VendorIo.Starts(f, 0x00, 0x01, 0x08, cmd, 0x01)) return f[7];
            }
            return -1;
        }

        // ---- devices that report on their own: only listened to ------------------------------------

        private static void AddListeners(List<VendorModel> l)
        {
            // Inphic IN10: a five-byte report every four seconds or so. A first 100 % after linking
            // can be wrong, so 100 % counts only when the next report says it too.
            VendorProto inphic = P("Inphic reports", "Inphic", delegate(HidInfo h)
            {
                return h.UsagePage == 0x000A && h.Usage == 0 && h.InLen == 5;
            }, delegate(IVendorPort p, VendorModel m)
            {
                p.Flush();
                VendorLevel? before = null;
                return VendorIo.Listen(p, 8700, delegate(byte[] f)
                {
                    VendorLevel? r = ParseInphic(f);
                    if (!r.HasValue) return null;
                    if (r.Value.Percent < 100) return r;
                    bool again = before.HasValue && before.Value.Percent == 100;
                    before = r;
                    return again ? r : null;
                });
            });
            inphic.ListenOnly = true;
            Add(l, inphic, 0x1D57, "Inphic mouse", BatteryKind.Mouse, true, 0xFA65).Gate = delegate(HidInfo h) { return IfaceStarts(h, "mi_02"); };

            // Attack Shark X11: the same kind of report; taken when two in a row agree. Model byte 0x55,
            // or 0x07 on some (HaloBattery, hardware).
            VendorProto shark = P("Attack Shark reports", "Attack Shark", delegate(HidInfo h)
            {
                return h.UsagePage == 0x000A && h.Usage == 0 && h.InLen == 5 && h.OutLen == 0 && h.FeatLen == 0;
            }, delegate(IVendorPort p, VendorModel m)
            {
                p.Flush();
                VendorLevel? before = null;
                return VendorIo.Listen(p, 8700, delegate(byte[] f)
                {
                    VendorLevel? r = ParseShark(f);
                    if (!r.HasValue) return null;
                    bool again = before.HasValue && before.Value.Percent == r.Value.Percent && before.Value.State == r.Value.State;
                    before = r;
                    return again ? r : null;
                });
            });
            shark.ListenOnly = true;
            Add(l, shark, 0x1D57, "Attack Shark X11", BatteryKind.Mouse, true, 0xFA60).Gate = delegate(HidInfo h) { return h.Iface == "mi_02&col03"; };
            Add(l, shark, 0x1D57, "Attack Shark X11", BatteryKind.Mouse, false, 0xFA55).Gate = delegate(HidInfo h) { return h.Iface == "mi_02&col03"; };

            // Rapoo VT: report 0x07 now and then. Listened to for three seconds, not BatTray's 0.4 -
            // on the cable they come only when the mouse is used (BatteryHub).
            VendorProto rapoo = P("Rapoo reports", "Rapoo", delegate(HidInfo h)
            {
                bool len = h.InLen == 16 || h.InLen == 19 || (h.InLen == 13 && h.Pid == 0x1417);
                return h.UsagePage == 0xFF00 && h.Usage == 2 && len && h.InLen == h.OutLen;
            }, delegate(IVendorPort p, VendorModel m)
            {
                bool receiver = m.Receiver;
                return VendorIo.Listen(p, 3000, delegate(byte[] f) { return ParseRapoo(f, receiver); });
            });
            rapoo.ListenOnly = true;
            Add(l, rapoo, 0x24AE, "Rapoo VT mouse", BatteryKind.Mouse, true, 0x1417, 0x1414);
            Add(l, rapoo, 0x24AE, "Rapoo VT mouse", BatteryKind.Mouse, false, 0x4617, 0x4614);

            // Redragon (Areson receivers): the question goes in as a feature report on one collection,
            // the answer comes out of another; both are summed to 0x55.
            VendorProto areson = P("Areson query", "Redragon", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF01 && h.Usage == 0 && h.InLen == 17 && IfaceStarts(h, "mi_01&col05");
            }, delegate(IVendorPort p, VendorModel m)
            {
                IVendorPort feat = p.Sibling(delegate(HidInfo h) { return h.UsagePage == 0xFF02 && h.Usage == 2 && h.FeatLen == 17 && IfaceStarts(h, "mi_01&col07"); });
                if (feat == null) return null;
                byte[] req = new byte[17];
                req[0] = 0x08; req[1] = 0x04; req[16] = 0x49;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    p.Flush();
                    if (!feat.SetFeature(req)) { p.Note("set feature failed"); return null; }
                    VendorLevel? r = VendorIo.Listen(p, 900, ParseAreson);
                    if (r.HasValue) return r;
                }
                return null;
            });
            Add(l, areson, 0x25A7, "Redragon mouse", BatteryKind.Mouse, true, 0xFA07, 0xFA08);
        }

        // 03 <model> 41 <state> <level>: model 0x73 IN10R MAX, 0x74 IN10 MAX; state 1 on battery,
        // 2 full, 3 charging.
        internal static VendorLevel? ParseInphic(byte[] f)
        {
            if (f.Length < 5 || f[0] != 0x03 || f[2] != 0x41 || f[4] > 100) return null;
            string name = f[1] == 0x73 ? "Inphic IN10R MAX" : f[1] == 0x74 ? "Inphic IN10 MAX" : null;
            if (name == null) return null;
            int pct = f[4];
            VendorLevel r;
            if (f[3] == 1) r = VendorLevel.Of(pct, Dis);
            else if (f[3] == 2 && pct == 100) r = VendorLevel.Of(100, Full);
            else if (f[3] == 3) r = VendorLevel.Of(pct, VendorLevel.Powered(pct));
            else return null;
            r.Name = name;
            return r;
        }

        // 03 55|07 40 <state> <level>: state 1 on battery, 2 on external power (full on most, only
        // "on the cable" on some - so neither is claimed), 3 charging.
        internal static VendorLevel? ParseShark(byte[] f)
        {
            if (f.Length < 5 || f[0] != 0x03 || (f[1] != 0x55 && f[1] != 0x07) || f[2] != 0x40 || f[4] > 100) return null;
            switch (f[3])
            {
                case 1: return VendorLevel.Of(f[4], Dis);
                case 2: return VendorLevel.Of(f[4], Unk);
                case 3: return VendorLevel.Of(f[4], Chg);
            }
            return null;
        }

        // 07 <mode> .. [7] state [8] level: mode 0 receiver, 2 cable. On the cable with the mouse
        // switched off it says 1 %: charging, level unknown.
        internal static VendorLevel? ParseRapoo(byte[] f, bool receiver)
        {
            if (f.Length < 9 || f[0] != 0x07 || (f[1] & 0x0F) != (receiver ? 0 : 2) || f[8] > 100) return null;
            if (f[7] == 1) return VendorLevel.Of(f[8], Dis);
            if (f[7] != 2) return null;
            if (!receiver && f[8] <= 1) return VendorLevel.Of(-1, Chg);
            return VendorLevel.Of(f[8], VendorLevel.Powered(f[8]));
        }

        // 09 04 00 00 00 02 <level 0..10> <charging> .. <sum>: all 17 bytes add up to 0x55.
        internal static VendorLevel? ParseAreson(byte[] f)
        {
            if (f.Length < 17 || f[0] != 0x09 || f[1] != 0x04 || f[5] != 0x02 || VendorIo.Sum(f, 0, 17) != 0x55 || f[6] > 10) return null;
            int pct = f[6] * 10;
            return VendorLevel.Coarse(pct, f[7] == 0 ? Dis : VendorLevel.Powered(pct));
        }

        // ---- one question, one answer --------------------------------------------------------------

        private static void AddQueryMice(List<VendorModel> l)
        {
            // 8BitDo Retro 87 keyboard: its receiver says first whether the keyboard is there.
            VendorProto retro = P("8BitDo keyboard query", "8BitDo", IC(0xFFA0, 1, 64), delegate(IVendorPort p, VendorModel m)
            {
                if (m.Receiver)
                {
                    byte[] link = VendorIo.Ask(p, new byte[] { 0x81, 0x04, 0x0B }, 300, delegate(byte[] f) { return VendorIo.Starts(f, 0x02, 0x04, 0x03, 0x0B, 0x01); });
                    if (link == null) return null;
                    if (link[10] == 0) return VendorLevel.Sleeping();
                    if (link[10] != 1) return null;
                }
                return VendorIo.Query(p, new byte[] { 0x81, 0x04, 0x0A }, 300, delegate(byte[] f)
                {
                    if (!VendorIo.Starts(f, 0x02, 0x04, 0x03, 0x0A, 0x06) || f[10] > 100) return null;
                    return VendorLevel.Of(f[10], Unk);
                });
            });
            Add(l, retro, 0x2DC8, "8BitDo Retro 87", BatteryKind.Keyboard, true, 0x202E).Gate = delegate(HidInfo h) { return Has(h.Product, "retro 87"); };
            Add(l, retro, 0x2DC8, "8BitDo Retro 87", BatteryKind.Keyboard, false, 0x2028);

            // DARKRIM (Jieli): a framed request with a CRC; the answer's payload is type-length-value,
            // type 1 the packed level. The second form (sequence 0) is BatTray's for the Kai Titanium.
            VendorProto darkrim = P("Jieli battery query", "Other", IC(0xFF02, 2, 65), delegate(IVendorPort p, VendorModel m)
            {
                VendorLevel? r = VendorIo.Query(p, DarkrimRequest(3, 1, 1), 450, ParseDarkrim);
                if (!r.HasValue) r = VendorIo.Query(p, DarkrimRequest(0, 2, 0), 450, ParseDarkrim);
                return r;
            });
            Add(l, darkrim, 0x3654, "DARKRIM Shadow", BatteryKind.Mouse, true, 0x6901).Gate = delegate(HidInfo h) { return IfaceStarts(h, "mi_03"); };
            Add(l, darkrim, 0x4C4A, "Gamepower Kai Titanium Ultra", BatteryKind.Headset, true, 0x4558).Gate = delegate(HidInfo h) { return IfaceStarts(h, "mi_03"); };

            // NZXT Lift Elite Wireless: read property 0xB0 (telemetry). NZXT CAM, while open, keeps the
            // receiver from answering anyone else.
            VendorProto nzxt = P("NZXT telemetry", "NZXT", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFFCA && h.Usage == 1 && ((h.InLen == 64 && h.OutLen == 64) || (h.InLen == 65 && h.OutLen == 65));
            }, delegate(IVendorPort p, VendorModel m)
            {
                byte[] q = p.Info.OutLen == 65 ? new byte[] { 0x00, 0x4E, 0x02, 0x81, 0x00, 0xB0 } : new byte[] { 0x4E, 0x02, 0x81, 0x00, 0xB0 };
                return VendorIo.Query(p, q, 550, ParseNzxt);
            });
            Add(l, nzxt, 0x1E71, "NZXT Lift Elite Wireless", BatteryKind.Mouse, true, 0x2101);
            Add(l, nzxt, 0x1E71, "NZXT Lift Elite Wireless", BatteryKind.Mouse, false, 0x2129);

            // Pulsar "B4": 00 B4 asks; the answer has the level and a charging byte.
            VendorProto pulsar = P("Pulsar B4 query", "Pulsar", IC(0x0001, 0, 65), delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x00, 0xB4 }, 700, delegate(byte[] f)
                {
                    if (f.Length < 8 || f[0] != 0x00 || f[1] != 0xB4 || f[2] > 100 || f[6] != 0x40 || f[7] > 1) return null;
                    return VendorLevel.Of(f[2], f[7] == 1 ? VendorLevel.Powered(f[2]) : Dis);
                });
            });
            Add(l, pulsar, 0x3710, "Pulsar mouse", BatteryKind.Mouse, true, 0x5405);
            Add(l, pulsar, 0x3710, "Pulsar ZywOo The Chosen", BatteryKind.Mouse, false, 0x7401);

            // HyperX Pulsefire Haste (first) and Dart: 00 51.
            VendorProto haste = P("HyperX mouse query", "HyperX", delegate(HidInfo h)
            {
                return IC(0xFF00, 1, 65)(h) && IfaceStarts(h, "mi_02");
            }, delegate(IVendorPort p, VendorModel m)
            {
                bool dart = m.Variant == 1;
                return VendorIo.Query(p, new byte[] { 0x00, 0x51 }, 800, delegate(byte[] f) { return ParseHaste(f, dart); });
            });
            Add(l, haste, 0x03F0, "HyperX Pulsefire Haste Wireless", BatteryKind.Mouse, true, 0x028E);
            Add(l, haste, 0x03F0, "HyperX Pulsefire Haste Wireless", BatteryKind.Mouse, false, 0x048E);
            Add(l, haste, 0x0951, "HyperX Pulsefire Dart", BatteryKind.Mouse, true, 0x16E1).Variant = 1;

            // HyperX Pulsefire Haste 2: the receiver first says whether the mouse is linked; a
            // waking receiver may answer FF for a while - asked again, up to four times.
            VendorProto haste2 = P("HyperX mouse query", "HyperX", IC(0xFF00, 1, 64), delegate(IVendorPort p, VendorModel m)
            {
                if (m.Receiver)
                {
                    // After a reconnect the receiver floods other reports: no answer here is no error.
                    byte[] link = VendorIo.Ask(p, new byte[] { 0x52, 0x01 }, 350, delegate(byte[] f) { return f[0] == 0x53 && f[1] == 0x01; });
                    if (link != null && link[2] == 0) return VendorLevel.Sleeping();
                }
                for (int i = 0; i < 4; i++)
                {
                    bool busy = false;
                    VendorLevel? r = VendorIo.Query(p, new byte[] { 0x50, 0x02 }, 350, delegate(byte[] f)
                    {
                        if (f[0] == 0xFF) { busy = true; return null; }
                        return ParseHaste2(f);
                    });
                    if (r.HasValue) return r;
                    if (!busy) return null;
                }
                return null;
            });
            Add(l, haste2, 0x03F0, "HyperX Pulsefire Haste 2 Core Wireless", BatteryKind.Mouse, true, 0x0AB5);
            Add(l, haste2, 0x03F0, "HyperX Pulsefire Haste 2 Wireless", BatteryKind.Mouse, true, 0x0F98);
            Add(l, haste2, 0x03F0, "HyperX Pulsefire Haste 2 Wireless", BatteryKind.Mouse, false, 0x0D97);
            Add(l, haste2, 0x03F0, "HyperX Pulsefire Haste 2 Mini", BatteryKind.Mouse, true, 0x0DA0);
            Add(l, haste2, 0x03F0, "HyperX Pulsefire Saga Pro", BatteryKind.Mouse, false, 0x06BF);

            // VXE NearLink and ATK Zero ("BITMOUSE"): 08 <sum> 72 02 00 <target> <command> 01.
            VendorProto bitmouse = P("BITMOUSE query", "Other", IC(0xFF05, 1, 64), AskBitmouse);
            Add(l, bitmouse, 0x373B, "VXE mouse", BatteryKind.Mouse, true, 0x1216, 0x11DC);
            Add(l, bitmouse, 0x373B, "VXE mouse", BatteryKind.Mouse, false, 0x124C);
            Add(l, bitmouse, 0x373B, "ATK Zero", BatteryKind.Mouse, true, 0x124F, 0x1155).Variant = 1;
            Add(l, bitmouse, 0x373B, "ATK Zero", BatteryKind.Mouse, false, 0x1154).Variant = 1;

            // ATK 8K Nano: a feature report asks, an input report answers, with a link byte.
            VendorProto nano = P("ATK query", "Other", delegate(HidInfo h)
            {
                return IC(0xFF10, 1, 65)(h) && h.FeatLen == 9;
            }, delegate(IVendorPort p, VendorModel m)
            {
                p.Flush();
                byte[] req = new byte[9];
                req[1] = 0x82;
                if (!p.SetFeature(req)) { p.Note("set feature failed"); return null; }
                return VendorIo.Listen(p, 700, delegate(byte[] f)
                {
                    if (f.Length < 11 || f[1] != 0x82) return null;
                    if (f[10] == 0) return VendorLevel.Sleeping();
                    return VendorLevel.Packed(f[9]);
                });
            });
            Add(l, nano, 0x373B, "ATK 8K Nano mouse", BatteryKind.Mouse, true, 0x1178);

            // ROCCAT Kone Pro Air: 00 90 0A. BatTray reads the level rounded down to 10 % and expects
            // a zero where the cable byte is (so it fails on the cable); the exact level is in byte
            // 11 (HaloBattery, OpenMouse).
            VendorProto kone = P("ROCCAT query", "ROCCAT", delegate(HidInfo h)
            {
                if (h.Pid == 0x2C92) return IC(0xFF13, 1, 65)(h) && IfaceStarts(h, "mi_01");
                return IC(0xFF00, 1, 65)(h);
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x00, 0x90, 0x0A }, 700, ParseKone);
            });
            Add(l, kone, 0x1E7D, "ROCCAT Kone Pro Air", BatteryKind.Mouse, true, 0x2C8E);
            Add(l, kone, 0x1E7D, "ROCCAT Kone Pro Air", BatteryKind.Mouse, false, 0x2C92);

            // Fantech Raigor: B5 05 reads a status page; a heartbeat (B5 67) carries the level too.
            VendorProto raigor = P("Raigor query", "Fantech", delegate(HidInfo h)
            {
                return IC(0xFFB5, 1, 8)(h) && h.FeatLen == 0;
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0xB5, 0x05 }, 1100, ParseRaigor);
            });
            Add(l, raigor, 0x1EA7, "Fantech Raigor mouse", BatteryKind.Mouse, true, 0x0064, 0x0066);
            Add(l, raigor, 0x32C2, "Wireless mouse", BatteryKind.Mouse, true, 0x0064, 0x0066).Gate = delegate(HidInfo h) { return Same(h.Product, "2.4G Mouse"); };
        }

        internal static byte[] DarkrimRequest(byte seq, byte type, byte count)
        {
            byte[] f = new byte[] { 0x00, 0xFE, seq, 0x10, 0x00, type, 0x00, count, 0x02, 0x00, 0x01, 0x00, 0, 0 };
            ushort crc = VendorIo.Crc16Ccitt(f, 1, 11);
            f[12] = (byte)(crc >> 8);
            f[13] = (byte)crc;
            return f;
        }

        // 00 FE <seq> <10|11> 00 <2|3> .. .. <len LE> <payload> <CRC BE>; the payload a list of
        // type-length-value, type 1 the packed level.
        internal static VendorLevel? ParseDarkrim(byte[] f)
        {
            if (f.Length < 13 || f[1] != 0xFE || (f[3] != 0x10 && f[3] != 0x11) || (f[5] != 2 && f[5] != 3)) return null;
            int len = f[8] | f[9] << 8;
            if (len == 0 || 12 + len > f.Length) return null;
            if (VendorIo.Crc16Ccitt(f, 1, 9 + len) != (f[10 + len] << 8 | f[11 + len])) return null;
            for (int i = 10; i + 2 <= 10 + len; )
            {
                int t = f[i], n = f[i + 1];
                if (i + 2 + n > 10 + len) break;
                if (t == 1 && n >= 1) return VendorLevel.Packed(f[i + 2]);
                i += 2 + n;
            }
            return null;
        }

        // 4E 02 97 ..: level at 17-18 (little-endian), bit 0 of byte 22 on power. Without the leading
        // report ID on the 64-byte collection.
        internal static VendorLevel? ParseNzxt(byte[] f)
        {
            int o = f.Length > 1 && f[0] == 0x00 && f[1] == 0x4E ? 1 : 0;
            if (f.Length < o + 23 || f[o] != 0x4E || f[o + 1] != 0x02 || f[o + 2] != 0x97) return null;
            int pct = f[o + 17] | f[o + 18] << 8;
            if (pct > 100) return null;
            return VendorLevel.Of(pct, (f[o + 22] & 1) != 0 ? VendorLevel.Powered(pct) : Dis);
        }

        // Haste: 00 51 .. .. .. <level> <state: 0 battery, 1 power, 2 full>. Dart: 00 51 00 00 03
        // <level> <state>; 00 51 00 02 EC is "asleep".
        internal static VendorLevel? ParseHaste(byte[] f, bool dart)
        {
            if (f.Length < 7 || f[0] != 0x00 || f[1] != 0x51) return null;
            if (dart)
            {
                if (f[3] == 0x02 && f[4] == 0xEC) return VendorLevel.Sleeping();
                if (f[4] != 0x03 || f[5] > 100 || f[6] > 1) return null;
                return VendorLevel.Of(f[5], f[6] == 1 ? VendorLevel.Powered(f[5]) : Dis);
            }
            if (f[5] < 1 || f[5] > 100) return null;
            switch (f[6])
            {
                case 0: return VendorLevel.Of(f[5], Dis);
                case 1: return VendorLevel.Of(f[5], VendorLevel.Powered(f[5]));
                case 2: return VendorLevel.Of(f[5], Full);
            }
            return null;
        }

        // 51 02 <level> <state: 0 battery, 1 power, 2 full>.
        internal static VendorLevel? ParseHaste2(byte[] f)
        {
            if (f.Length < 4 || f[0] != 0x51 || f[1] != 0x02 || f[2] > 100) return null;
            switch (f[3])
            {
                case 0: return VendorLevel.Of(f[2], Dis);
                case 1: return VendorLevel.Of(f[2], VendorLevel.Powered(f[2]));
                case 2: return VendorLevel.Of(f[2], Full);
            }
            return null;
        }

        private static VendorLevel? AskBitmouse(IVendorPort p, VendorModel m)
        {
            bool zero = m.Variant == 1;
            int pct = BitmouseAsk(p, m, 0x07);
            if (pct < 0 || pct > 100) return null;
            ChargeState s = Unk;
            if (!zero)
            {
                int c = BitmouseAsk(p, m, 0x0F);
                if (c == 0) s = Dis; else if (c == 1) s = VendorLevel.Powered(pct);
            }
            else if (!m.Receiver)
            {
                int c = BitmouseAsk(p, m, 0x08);
                if (c >= 0) s = c == 2 ? VendorLevel.Powered(pct) : Dis;
            }
            return VendorLevel.Of(pct, s);
        }

        internal static byte[] BitmouseRequest(bool zero, bool receiver, byte cmd)
        {
            byte target = (byte)(zero && !receiver ? 0 : 1);
            byte[] q = new byte[] { 0x08, 0x00, 0x72, 0x02, 0x00, target, cmd, 0x01 };
            q[1] = zero ? (byte)0x7D : (byte)VendorIo.Sum(q, 2, 6);
            return q;
        }

        private static int BitmouseAsk(IVendorPort p, VendorModel m, byte cmd)
        {
            bool zero = m.Variant == 1;
            byte[] f = VendorIo.Ask(p, BitmouseRequest(zero, m.Receiver, cmd), 700, delegate(byte[] r)
            {
                if (r.Length < 8 || r[0] != 0x08 || r[1] != 0x72 || r[4] != 0x00 || r[5] != cmd || r[6] != 0x01) return false;
                return zero ? r[2] == 0x00 : r[2] != 0xFF;
            });
            return f == null ? -1 : f[7];
        }

        internal static VendorLevel? ParseKone(byte[] f)
        {
            if (f.Length < 12 || f[0] != 0x00 || f[1] != 0x90 || f[2] != 0x0A) return null;
            if (f[3] == 0x03) return VendorLevel.Sleeping();
            if (f[3] != 0x04) return null;
            bool exact = f[11] >= 1 && f[11] <= 100;
            int pct = exact ? f[11] : f[6];
            if (pct > 100) return null;
            ChargeState s = f[7] == 1 || f[5] == 1 ? VendorLevel.Powered(pct) : Dis;
            return exact ? VendorLevel.Of(pct, s) : VendorLevel.Coarse(pct, s);
        }

        internal static VendorLevel? ParseRaigor(byte[] f)
        {
            if (f.Length < 8 || f[0] != 0xB5) return null;
            if (f[1] == 0x05 && f[2] == 0x94 && f[3] == 0x04 && f[6] >= 1 && f[6] <= 100) return VendorLevel.Of(f[6], Unk);
            if (f[1] == 0x67 && f[7] >= 1 && f[7] <= 100) return VendorLevel.Of(f[7], Unk);
            return null;
        }

        // ---- headsets ---------------------------------------------------------------------------

        private static void AddHeadsets(List<VendorModel> l)
        {
            // Audeze Maxwell and AKG N9 Hybrid (Airoha "RACE"): the question goes out as report 0x06,
            // the answer is fetched as input report 0x07; only the bytes its length says are new.
            VendorProto race = P("Airoha RACE query", "Audeze", IC(0xFF13, 1, 62), delegate(IVendorPort p, VendorModel m)
            {
                byte[] q = VendorIo.Out(p, 0x06, 0x07, 0x80, 0x05, 0x5A, 0x03, 0x00, 0xD6, 0x0C, 0x00);
                if (q == null || !p.Write(q)) { p.Note("question not sent"); return null; }
                p.Note("> 06 07 80 05 5A 03 00 D6");
                for (int i = 0; i < 8; i++)
                {
                    p.Wait(60);
                    byte[] f = new byte[62];
                    f[0] = 0x07;
                    if (!p.GetInput(f)) continue;
                    int pct = RaceLevel(f);
                    if (pct >= 0) { p.Note("< " + VendorIo.Hex(f, 8)); return VendorLevel.Of(pct, m.Receiver ? Unk : VendorLevel.Powered(pct)); }
                }
                p.Note("< no battery answer");
                return null;
            });
            // With no headset linked the receiver names itself "... Dongle" and repeats an old value.
            Add(l, race, 0x3329, "Audeze Maxwell", BatteryKind.Headset, true, 0x4B18, 0x4B19, 0x4B28, 0x4B29).Gate =
                delegate(HidInfo h) { return !(h.Product ?? "").Trim().EndsWith("dongle", StringComparison.OrdinalIgnoreCase); };
            Add(l, race, 0x3329, "Audeze Maxwell", BatteryKind.Headset, false, 0x4B1A, 0x4B1E);
            Add(l, race, 0x0ECB, "AKG N9 Hybrid", BatteryKind.Headset, true, 0x20D9);

            // Sony PULSE Explore on the PlayStation Link adaptor: three feature reads, as Sony's own
            // PC app does. Each earbud's level in a nibble; shown both, not only the weaker.
            VendorProto pulse = P("PlayStation Link reads", "Sony", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF01 && h.Usage == 0x20 && h.FeatLen >= 56 && h.FeatLen <= 128;
            }, delegate(IVendorPort p, VendorModel m)
            {
                int n = p.Info.FeatLen;
                byte[] link = VendorIo.GetFeature(p, 0x82, n);
                if (link == null || link[0] != 0x82) return null;
                if (link[1] != 1) return VendorLevel.Sleeping();
                VendorIo.GetFeature(p, 0xA0, n);
                byte[] st = VendorIo.GetFeature(p, 0xB0, n);
                return ParsePulse(st);
            });
            pulse.ListenOnly = true;
            Add(l, pulse, 0x054C, "PULSE Explore", BatteryKind.Headset, true, 0x0ECC);

            // Fractal Scape: "get device state" to the receiver (is the headset there?), then to the
            // headset. From Fractal's own web app; not confirmed on hardware anywhere yet.
            VendorProto fractal = P("Fractal device state", "Fractal", IC(0xFF00, 1, 64), delegate(IVendorPort p, VendorModel m)
            {
                if (m.Receiver)
                {
                    byte[] rx = VendorIo.Ask(p, new byte[] { 0x02, 0x11, 0x21 }, 850, delegate(byte[] f) { return VendorIo.Starts(f, 0x02, 0x11, 0x21); });
                    if (rx == null) return null;
                    if (rx[4] != 1) return VendorLevel.Sleeping();
                }
                return VendorIo.Query(p, new byte[] { 0x02, 0xF1, 0x21 }, 850, delegate(byte[] f)
                {
                    if (!VendorIo.Starts(f, 0x02, 0xF1, 0x21) || f.Length < 24 || f[15] > 100 || f[23] > 1) return null;
                    return VendorLevel.Of(f[15], f[23] == 1 ? VendorLevel.Powered(f[15]) : Dis);
                });
            });
            Add(l, fractal, 0x36BC, "Fractal Scape", BatteryKind.Headset, true, 0x0001);
            Add(l, fractal, 0x36BC, "Fractal Scape", BatteryKind.Headset, false, 0x2001);

            // ROCCAT Syn Max Air: the level from the cell voltage (as HaloBattery does), not BatTray's
            // steps of 20 %; the steps only when the voltage makes no sense.
            VendorProto syn = P("ROCCAT query", "ROCCAT", delegate(HidInfo h)
            {
                return IC(0xFF00, 1, 65)(h) && IfaceStarts(h, "mi_00");
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x00, 0x8A, 0x07, 0x06, 0x01 }, 1100, ParseSyn);
            });
            Add(l, syn, 0x1E7D, "ROCCAT Syn Max Air", BatteryKind.Headset, true, 0x3A3F);
        }

        // The answer is somewhere in the new bytes: 05 5D 05 00 D6 0C 00 00 <level>.
        internal static int RaceLevel(byte[] f)
        {
            if (f.Length < 4 || f[0] != 0x07) return -1;
            int end = Math.Min(f.Length, 3 + f[1]);
            byte[] w = { 0x05, 0x5D, 0x05, 0x00, 0xD6, 0x0C, 0x00, 0x00 };
            for (int i = 3; i + 9 <= end; i++)
            {
                bool hit = true;
                for (int k = 0; k < w.Length && hit; k++) hit = f[i + k] == w[k];
                if (hit && f[i + 8] <= 100) return f[i + 8];
            }
            return -1;
        }

        // Report 0xB0, byte 55: the left earbud in the low nibble, the right in the high, 0..15 each.
        internal static VendorLevel? ParsePulse(byte[] st)
        {
            if (st == null || st.Length < 56 || st[0] != 0xB0) return null;
            int lv = st[55] & 0x0F, rv = st[55] >> 4;
            if (lv == 0 && rv == 0) return null;
            VendorLevel r = VendorLevel.Coarse(0, Unk);
            if (lv > 0) r.Left = lv * 100 / 15;
            if (rv > 0) r.Right = rv * 100 / 15;
            r.Percent = Math.Min(r.Left ?? 100, r.Right ?? 100);
            return r;
        }

        // 00 8A 83 06 02 <steps> 00 <mV LE> <mV LE> <charging>.
        internal static VendorLevel? ParseSyn(byte[] f)
        {
            if (f.Length < 12 || f[0] != 0x00 || f[1] != 0x8A || f[2] != 0x83 || f[3] != 0x06 || f[4] != 0x02) return null;
            int steps = f[5], mv = f[7] | f[8] << 8, charging = f[11];
            if (charging == 1)
            {
                if (mv >= 4180 && mv < 4500) return VendorLevel.Coarse(100, Full);
                return steps <= 6 ? VendorLevel.Of(-1, Chg) : (VendorLevel?)null;
            }
            if (charging != 0) return null;
            if (mv >= 3000 && mv < 4500)
            {
                int pct = Math.Max(0, Math.Min(100, (mv - 3500) * 100 / 580));
                return VendorLevel.Coarse(pct, Dis);
            }
            return steps <= 5 ? VendorLevel.Coarse(steps * 20, Dis) : (VendorLevel?)null;
        }
    }
}
